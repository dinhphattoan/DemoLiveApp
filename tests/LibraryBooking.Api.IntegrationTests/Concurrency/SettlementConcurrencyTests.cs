using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using LibraryBooking.Api.Hosted;
using LibraryBooking.Api.Services;
using LibraryBooking.Domain.Contracts;
using LibraryBooking.Infrastructure.Entities;
using LibraryBooking.Infrastructure.Persistence;
using LibraryBooking.Infrastructure.Repositories;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NodaTime;
using Npgsql;

namespace LibraryBooking.Api.IntegrationTests.Concurrency;

public sealed class SettlementConcurrencyTests(DatabaseFixture fixture) : DatabaseTest(fixture)
{
    private const string Password = "Valid-test-Password1!";
    private static readonly LocalDate Date = new(2026, 11, 12);
    private static readonly Instant Deadline = Instant.FromUtc(2026, 11, 12, 13, 0);
    private static readonly Instant AtDeadline = Instant.FromUtc(2026, 11, 12, 13, 1);
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);

    [Fact]
    public async Task Read_settlement_racing_late_cancel_creates_one_charge_and_one_refund()
    {
        Fixture.Factory.Clock.Reset(AtDeadline);
        await SeedAsync();
        var probe = new CreateLockProbe(CreatePause.BookLock);
        await using var factory = LockProbeFactory(probe);
        var (client, ownerId) = await LoginAsync(factory);
        var booking = await AddBookingAsync(ownerId);
        await TokenAsync(client);

        using var timeout = new CancellationTokenSource(Limit);
        var read = client.GetAsync($"/api/bookings/{booking.Id}", timeout.Token);
        var blocker = await probe.Paused.WaitAsync(Limit, timeout.Token);
        var cancel = client.PostAsync($"/api/bookings/{booking.Id}/cancel-date",
            new StringContent("""{"date":"2026-11-12"}""", Encoding.UTF8, "application/json"),
            timeout.Token);
        try
        {
            await WaitForBlockAsync(blocker, probe, timeout.Token);
        }
        finally
        {
            probe.Release();
        }

        using var readResponse = await read.WaitAsync(Limit, timeout.Token);
        using var cancelResponse = await cancel.WaitAsync(Limit, timeout.Token);
        Assert.Equal(HttpStatusCode.OK, readResponse.StatusCode);
        Assert.Equal(HttpStatusCode.OK, cancelResponse.StatusCode);
        await AssertLateChargeAndRefundAsync(booking.Id);
    }

    [Fact]
    public async Task Held_book_lock_times_out_cancel_as_retryable_conflict_then_retry_succeeds()
    {
        Fixture.Factory.Clock.Reset(Instant.FromUtc(2026, 11, 10, 12, 0));
        await SeedAsync();
        var (client, ownerId) = await LoginAsync(Fixture.Factory);
        var booking = await AddBookingAsync(ownerId);

        await using var connection = new NpgsqlConnection(Fixture.ConnectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using (var hold = new NpgsqlCommand("SELECT id FROM books WHERE id = 1 FOR UPDATE",
                         connection, transaction))
            await hold.ExecuteScalarAsync();
        await TokenAsync(client);
        using (var response = await client.PostAsync($"/api/bookings/{booking.Id}/cancel",
                   new StringContent("{}", Encoding.UTF8, "application/json")))
        {
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal("lock_timeout", body.RootElement.GetProperty("code").GetString());
        }
        await transaction.RollbackAsync();

        await TokenAsync(client);
        using var retry = await client.PostAsync($"/api/bookings/{booking.Id}/cancel",
            new StringContent("{}", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
    }

    [Fact]
    public async Task Read_settlement_racing_time_edit_splits_charged_date_without_second_charge()
    {
        Fixture.Factory.Clock.Reset(AtDeadline);
        await SeedAsync();
        var probe = new CreateLockProbe(CreatePause.BookLock);
        await using var factory = LockProbeFactory(probe);
        var (client, ownerId) = await LoginAsync(factory);
        var booking = await AddBookingAsync(ownerId, recurring: true);
        await TokenAsync(client);

        using var timeout = new CancellationTokenSource(Limit);
        var read = client.GetAsync($"/api/bookings/{booking.Id}", timeout.Token);
        var blocker = await probe.Paused.WaitAsync(Limit, timeout.Token);
        var edit = client.PutAsync($"/api/bookings/{booking.Id}/time",
            JsonContent.Create(new { startTime = "15:00:00", endTime = "16:00:00" }), timeout.Token);
        try
        {
            await WaitForBlockAsync(blocker, probe, timeout.Token);
        }
        finally
        {
            probe.Release();
        }

        using var readResponse = await read.WaitAsync(Limit, timeout.Token);
        using var editResponse = await edit.WaitAsync(Limit, timeout.Token);
        Assert.Equal(HttpStatusCode.OK, readResponse.StatusCode);
        Assert.Equal(HttpStatusCode.OK, editResponse.StatusCode);
        using var payload = JsonDocument.Parse(await editResponse.Content.ReadAsStringAsync());
        var split = Assert.Single(payload.RootElement.GetProperty("splitBookings").EnumerateArray());
        var splitId = split.GetProperty("id").GetInt64();
        await using var db = Fixture.CreateContext();
        var child = await db.Bookings.SingleAsync(item => item.Id == splitId);
        Assert.NotNull(child.SplitFromBookingId);
        Assert.NotNull(child.OccurrenceOutcomes.Single().ChargedAt);
        Assert.NotNull(child.OccurrenceOutcomes.Single().ChargeLedgerEntryId);
        Assert.Equal(1, await db.LedgerEntries.CountAsync(item =>
            item.BookingId == booking.Id && item.Kind == LedgerKind.Charge));
    }

    [Fact]
    public async Task Background_settlement_and_parallel_read_catch_up_are_idempotent()
    {
        Fixture.Factory.Clock.Reset(AtDeadline);
        await SeedAsync();
        var (_, ownerId) = await LoginAsync(Fixture.Factory);
        var booking = await AddBookingAsync(ownerId);
        using var worker = new SettlementBackgroundService(
            Fixture.Factory.Services.GetRequiredService<IServiceScopeFactory>(),
            Fixture.Factory.Clock,
            Options.Create(new SettlementOptions { IntervalSeconds = 30, BatchSize = 100 }),
            NullLogger<SettlementBackgroundService>.Instance);
        await worker.StartAsync(CancellationToken.None);
        await using var readScope = Fixture.Factory.Services.CreateAsyncScope();
        var read = readScope.ServiceProvider.GetRequiredService<SettlementCatchUp>()
            .ForBookingAsync(booking.Id, CancellationToken.None);
        await read;
        await worker.StopAsync(CancellationToken.None);

        await using var db = Fixture.CreateContext();
        var outcome = Assert.Single((await db.Bookings.SingleAsync(item => item.Id == booking.Id))
            .OccurrenceOutcomes);
        Assert.NotNull(outcome.ChargedAt);
        Assert.Equal(1, await db.LedgerEntries.CountAsync(item =>
            item.BookingId == booking.Id && item.Kind == LedgerKind.Charge));
    }

    private async Task SeedAsync()
    {
        await using var db = Fixture.CreateContext();
        await TestData.SeedAsync(db);
    }

    private async Task<Booking> AddBookingAsync(Guid ownerId, bool recurring = false)
    {
        await using var db = Fixture.CreateContext();
        var booking = TestData.Booking("BK2026111000001");
        booking.CreatedByUserId = ownerId;
        booking.PeriodStart = Date;
        booking.PeriodEnd = recurring ? Date.PlusDays(7) : Date;
        booking.StartTime = new LocalTime(14, 0);
        booking.EndTime = new LocalTime(15, 0);
        booking.ScheduleType = recurring ? ScheduleType.Recurrence : ScheduleType.SingleDate;
        if (recurring)
        {
            booking.RecurrenceInterval = RecurrenceInterval.Weekly;
            booking.RecurrenceEvery = 1;
            booking.RecurrenceWeekdays = [4];
        }
        booking.CancellationDeadlineMinutes = 60;
        booking.RefundMode = RefundMode.RefundOnCancellation;
        booking.RefundPercent = 50;
        booking.RefundCompletionHours = 48;
        booking.Status = BookingStatus.Active;
        booking.CreatedAt = booking.UpdatedAt = Instant.FromUtc(2026, 11, 10, 12, 0);
        booking.NextDueAt = Deadline;
        db.Bookings.Add(booking);
        await db.SaveChangesAsync();
        return booking;
    }

    private WebApplicationFactory<Program> LockProbeFactory(CreateLockProbe probe) =>
        Fixture.Factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.Configure<BookingPersistenceOptions>(options => options.LockTimeoutMs = 10000);
            services.AddDbContext<AppDbContext>(options => options.AddInterceptors(probe));
            var hosted = services.SingleOrDefault(item =>
                item.ImplementationType == typeof(SettlementBackgroundService));
            if (hosted is not null) services.Remove(hosted);
        }));

    private async Task<(HttpClient Client, Guid UserId)> LoginAsync(WebApplicationFactory<Program> factory)
    {
        var id = Guid.NewGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = new ApplicationUser
            {
                Id = id, Name = "Concurrency owner", UserName = $"{id:N}@example.test",
                Email = $"{id:N}@example.test", DateOfBirth = new LocalDate(1990, 1, 1)
            };
            Assert.True((await users.CreateAsync(user, Password)).Succeeded);
            Assert.True((await users.AddToRoleAsync(user, "Community")).Succeeded);
        }

        var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false
        });
        await TokenAsync(client);
        using var response = await client.PostAsJsonAsync("/api/auth/login",
            new { email = $"{id:N}@example.test", password = Password });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await TokenAsync(client);
        return (client, id);
    }

    private async Task WaitForBlockAsync(
        int blocker, CreateLockProbe probe, CancellationToken token)
    {
        await using var observer = new NpgsqlConnection(Fixture.ConnectionString);
        await observer.OpenAsync(token);
        await using var command = new NpgsqlCommand("""
            SELECT EXISTS (
              SELECT 1 FROM pg_stat_activity
              WHERE datname = current_database() AND pid = @waiter AND wait_event_type = 'Lock'
                AND @blocker = ANY(pg_blocking_pids(pid)) AND query LIKE '%FROM books WHERE id = ANY%')
            """, observer);
        command.Parameters.AddWithValue("waiter", 0);
        command.Parameters.AddWithValue("blocker", blocker);
        using var poll = new PeriodicTimer(TimeSpan.FromMilliseconds(10));
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var waiter = probe.Attempts.FirstOrDefault(item => item.Pid != blocker)?.Pid;
            if (waiter is { } pid)
            {
                command.Parameters["waiter"].Value = pid;
                if (await command.ExecuteScalarAsync(token) is true) return;
            }
            await poll.WaitForNextTickAsync(token);
        }
    }

    private async Task AssertLateChargeAndRefundAsync(long bookingId)
    {
        await using var db = Fixture.CreateContext();
        var outcome = Assert.Single((await db.Bookings.SingleAsync(item => item.Id == bookingId))
            .OccurrenceOutcomes);
        Assert.Equal(CancellationKind.Late, outcome.Cancellation);
        Assert.Equal(1, await db.LedgerEntries.CountAsync(item =>
            item.BookingId == bookingId && item.Kind == LedgerKind.Charge));
        Assert.Single(await db.Refunds.Where(item => item.BookingId == bookingId).ToArrayAsync());
    }

    private static async Task TokenAsync(HttpClient client)
    {
        var body = await client.GetFromJsonAsync<JsonElement>("/api/auth/antiforgery");
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", body.GetProperty("requestToken").GetString());
    }
}
