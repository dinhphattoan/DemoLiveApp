using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using LibraryBooking.Domain.Contracts;
using LibraryBooking.Domain.Time;
using LibraryBooking.Infrastructure.Entities;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;

namespace LibraryBooking.Api.IntegrationTests;

public sealed class SettlementReadTests(DatabaseFixture fixture) : DatabaseTest(fixture)
{
    private const string Password = "Valid-test-Password1!";
    private static readonly LocalDate Date = new(2026, 11, 12);

    [Fact]
    public async Task Testing_clock_and_owner_reads_catch_up_charge_return_and_status_once()
    {
        Fixture.Factory.Clock.Reset(Instant.FromUtc(2026, 11, 10, 12, 0));
        await using var db = Fixture.CreateContext();
        await TestData.SeedAsync(db);
        var (client, ownerId) = await Login();
        var booking = TestData.Booking("BK2026111000001");
        booking.CreatedByUserId = ownerId;
        booking.PeriodStart = booking.PeriodEnd = Date;
        booking.StartTime = new LocalTime(14, 0);
        booking.EndTime = new LocalTime(15, 0);
        booking.CancellationDeadlineMinutes = 60;
        booking.RefundMode = RefundMode.RefundOnCancellation;
        booking.RefundPercent = 50;
        booking.Status = BookingStatus.Active;
        booking.CreatedAt = booking.UpdatedAt = Fixture.Factory.Clock.GetCurrentInstant();
        booking.NextDueAt = Instant.FromUtc(2026, 11, 12, 13, 0);
        db.Bookings.Add(booking);
        await db.SaveChangesAsync();

        await SetClock(client, """{"now":"2026-11-12T13:00:00Z"}""");
        using (var response = await client.GetAsync($"/api/bookings/{booking.Id}"))
            Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        await using (var verify = Fixture.CreateContext())
        {
            var outcome = Assert.Single((await verify.Bookings.SingleAsync(item => item.Id == booking.Id))
                .OccurrenceOutcomes);
            Assert.NotNull(outcome.ChargedAt);
            Assert.Null(outcome.ReturnedAt);
            Assert.Equal(1, await verify.LedgerEntries.CountAsync(item =>
                item.BookingId == booking.Id && item.Kind == LedgerKind.Charge));
        }

        await SetClock(client, """{"advance":"PT2H"}""");
        var clock = await client.GetFromJsonAsync<JsonElement>("/api/testing/clock");
        Assert.Equal("2026-11-12T15:00:00Z", clock.GetProperty("now").GetString());
        using (var history = await client.GetAsync("/api/bookings/mine?status=Returned"))
        {
            Assert.Equal(HttpStatusCode.OK, history.StatusCode);
            using var payload = JsonDocument.Parse(await history.Content.ReadAsStringAsync());
            Assert.True(payload.RootElement.GetProperty("total").GetInt32() == 1,
                payload.RootElement.GetRawText());
        }
        using (var repeated = await client.GetAsync($"/api/bookings/{booking.Id}"))
            Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);

        await using var final = Fixture.CreateContext();
        var saved = await final.Bookings.SingleAsync(item => item.Id == booking.Id);
        Assert.Equal(BookingStatus.Returned, saved.Status);
        Assert.Equal(Instant.FromUtc(2026, 11, 12, 15, 0), saved.OccurrenceOutcomes.Single().ReturnedAt);
        Assert.Equal(1, await final.LedgerEntries.CountAsync(item =>
            item.BookingId == booking.Id && item.Kind == LedgerKind.Charge));
    }

    private async Task<(HttpClient Client, Guid UserId)> Login()
    {
        var id = Guid.NewGuid();
        await using (var scope = Fixture.Factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = new ApplicationUser
            {
                Id = id, Name = "Read owner", UserName = $"{id:N}@example.test",
                Email = $"{id:N}@example.test", DateOfBirth = new LocalDate(1990, 1, 1)
            };
            Assert.True((await users.CreateAsync(user, Password)).Succeeded);
            Assert.True((await users.AddToRoleAsync(user, "Community")).Succeeded);
        }

        var client = Fixture.Factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false
        });
        await Token(client);
        var response = await client.PostAsJsonAsync("/api/auth/login",
            new { email = $"{id:N}@example.test", password = Password });
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        await Token(client);
        return (client, id);
    }

    private static async Task SetClock(HttpClient client, string json)
    {
        await Token(client);
        using var response = await client.PostAsync("/api/testing/clock",
            new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    private static async Task Token(HttpClient client)
    {
        var token = await client.GetFromJsonAsync<JsonElement>("/api/auth/antiforgery");
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", token.GetProperty("requestToken").GetString());
    }
}
