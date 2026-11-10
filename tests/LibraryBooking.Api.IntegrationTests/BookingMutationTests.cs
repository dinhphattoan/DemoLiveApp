using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using LibraryBooking.Domain.Contracts;
using LibraryBooking.Infrastructure.Entities;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;

namespace LibraryBooking.Api.IntegrationTests;

public sealed class BookingMutationTests(DatabaseFixture fixture) : DatabaseTest(fixture)
{
    private const string Password = "Valid-test-Password1!";
    private static readonly LocalDate Date = new(2026, 11, 12);

    private HttpClient Client() => Fixture.Factory.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"),
        AllowAutoRedirect = false
    });

    private async Task<(HttpClient Client, Guid UserId)> Login(string name)
    {
        var id = Guid.NewGuid();
        await using (var scope = Fixture.Factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = new ApplicationUser
            {
                Id = id, Name = name, UserName = $"{id:N}@example.test",
                Email = $"{id:N}@example.test", DateOfBirth = new LocalDate(1990, 1, 1)
            };
            Assert.True((await users.CreateAsync(user, Password)).Succeeded);
            Assert.True((await users.AddToRoleAsync(user, "Community")).Succeeded);
        }

        var client = Client();
        await Token(client);
        var login = await client.PostAsJsonAsync("/api/auth/login",
            new { email = $"{id:N}@example.test", password = Password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        await Token(client);
        return (client, id);
    }

    [Fact]
    public async Task Edit_keeps_booking_identity_and_owner_check_forbids_other_users()
    {
        Fixture.Factory.Clock.Reset(Instant.FromUtc(2026, 11, 10, 12, 0));
        await using var db = Fixture.CreateContext();
        await TestData.SeedAsync(db);
        var (owner, ownerId) = await Login("Owner");
        var (other, _) = await Login("Other");
        var booking = await AddBooking(ownerId);

        await Token(owner);
        using var edit = await owner.PutAsync($"/api/bookings/{booking.Id}/time",
            JsonContent.Create(new { startTime = "15:00:00", endTime = "16:00:00" }));
        Assert.True(edit.StatusCode == HttpStatusCode.OK, await edit.Content.ReadAsStringAsync());
        using var payload = JsonDocument.Parse(await edit.Content.ReadAsStringAsync());
        Assert.Equal(booking.Id, payload.RootElement.GetProperty("booking").GetProperty("id").GetInt64());
        Assert.Empty(payload.RootElement.GetProperty("splitBookings").EnumerateArray());

        await Token(other);
        using var forbidden = await other.PostAsync($"/api/bookings/{booking.Id}/cancel",
            new StringContent("{}", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        await using var verify = Fixture.CreateContext();
        var saved = await verify.Bookings.SingleAsync(item => item.Id == booking.Id);
        Assert.Equal("BK2026111000001", saved.ReferenceNumber);
        Assert.Equal(new LocalTime(15, 0), saved.StartTime);
        Assert.Equal(new LocalTime(16, 0), saved.EndTime);
        Assert.Empty(verify.Bookings.Where(item => item.SplitFromBookingId == booking.Id));
    }

    [Fact]
    public async Task Late_cancel_settles_one_charge_and_creates_snapshot_refund_atomically()
    {
        Fixture.Factory.Clock.Reset(Instant.FromUtc(2026, 11, 12, 13, 1));
        await using var db = Fixture.CreateContext();
        await TestData.SeedAsync(db);
        var (owner, ownerId) = await Login("Late owner");
        var booking = await AddBooking(ownerId);

        await Token(owner);
        using var response = await owner.PostAsync($"/api/bookings/{booking.Id}/cancel-date",
            new StringContent("""{"date":"2026-11-12"}""", Encoding.UTF8, "application/json"));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        await using var verify = Fixture.CreateContext();
        var saved = await verify.Bookings.SingleAsync(item => item.Id == booking.Id);
        var outcome = Assert.Single(saved.OccurrenceOutcomes);
        Assert.True(outcome.Cancellation == CancellationKind.Late,
            $"Expected a late cancellation at {outcome.CancelledAt}; outcome: {outcome.Cancellation}.");
        Assert.Equal(10m, outcome.ChargeAmount);
        Assert.NotNull(outcome.ChargeLedgerEntryId);
        Assert.Equal(1, await verify.LedgerEntries.CountAsync(item =>
            item.BookingId == booking.Id && item.Kind == LedgerKind.Charge));
        var charge = await verify.LedgerEntries.SingleAsync(item =>
            item.BookingId == booking.Id && item.Kind == LedgerKind.Charge);
        Assert.Equal(-10m, charge.Amount);
        var refund = await verify.Refunds.SingleAsync(item => item.BookingId == booking.Id);
        Assert.Equal(5m, refund.Amount);
        Assert.Equal(RefundStatus.InProgress, refund.Status);
    }

    [Fact]
    public async Task Editing_a_charged_occurrence_moves_its_charge_to_one_fixed_split_row()
    {
        Fixture.Factory.Clock.Reset(Instant.FromUtc(2026, 11, 12, 13, 1));
        await using var db = Fixture.CreateContext();
        await TestData.SeedAsync(db);
        var (owner, ownerId) = await Login("Split owner");
        var booking = await AddBooking(ownerId);
        await using (var update = Fixture.CreateContext())
        {
            var row = await update.Bookings.SingleAsync(item => item.Id == booking.Id);
            row.ScheduleType = ScheduleType.Recurrence;
            row.RecurrenceInterval = RecurrenceInterval.Weekly;
            row.RecurrenceEvery = 1;
            row.RecurrenceWeekdays = [4];
            row.PeriodEnd = Date.PlusDays(7);
            await update.SaveChangesAsync();
        }

        await Token(owner);
        using var response = await owner.PutAsync($"/api/bookings/{booking.Id}/time",
            JsonContent.Create(new { startTime = "15:00:00", endTime = "16:00:00" }));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var splits = payload.RootElement.GetProperty("splitBookings").EnumerateArray().ToArray();
        Assert.True(splits.Length == 1, payload.RootElement.GetRawText());
        var split = splits[0];
        var splitId = split.GetProperty("id").GetInt64();
        Assert.Equal(Date.ToString("yyyy-MM-dd", null), split.GetProperty("date").GetString());
        Assert.True(payload.RootElement.GetProperty("booking").GetProperty("outcomes").GetArrayLength() == 1,
            payload.RootElement.GetProperty("booking").GetRawText());

        await using var verify = Fixture.CreateContext();
        var source = await verify.Bookings.SingleAsync(item => item.Id == booking.Id);
        var stub = Assert.Single(source.OccurrenceOutcomes);
        Assert.Equal(splitId, stub.MovedToBookingId);
        var child = await verify.Bookings.SingleAsync(item => item.Id == splitId);
        Assert.Equal(booking.Id, child.SplitFromBookingId);
        Assert.Equal(ScheduleType.SingleDate, child.ScheduleType);
        Assert.Equal(new LocalTime(14, 0), child.StartTime);
        Assert.Equal(1, await verify.LedgerEntries.CountAsync(item =>
            item.BookingId == booking.Id && item.Kind == LedgerKind.Charge));
        Assert.Null(stub.ChargeLedgerEntryId);
        Assert.NotNull(child.OccurrenceOutcomes.Single().ChargeLedgerEntryId);
    }

    private async Task<Booking> AddBooking(Guid ownerId)
    {
        await using var db = Fixture.CreateContext();
        var booking = TestData.Booking("BK2026111000001");
        booking.CreatedByUserId = ownerId;
        booking.PeriodStart = booking.PeriodEnd = Date;
        booking.StartTime = new LocalTime(14, 0);
        booking.EndTime = new LocalTime(15, 0);
        booking.Status = BookingStatus.Active;
        booking.CancellationDeadlineMinutes = 60;
        booking.RefundMode = RefundMode.RefundOnCancellation;
        booking.RefundPercent = 50;
        booking.RefundCompletionHours = 48;
        booking.CreatedAt = booking.UpdatedAt = Instant.FromUtc(2026, 11, 10, 12, 0);
        db.Bookings.Add(booking);
        await db.SaveChangesAsync();
        return booking;
    }

    private static async Task Token(HttpClient client)
    {
        var token = await client.GetFromJsonAsync<JsonElement>("/api/auth/antiforgery");
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", token.GetProperty("requestToken").GetString());
    }
}
