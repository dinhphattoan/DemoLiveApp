using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LibraryBooking.Api.Infrastructure;
using LibraryBooking.Api.IntegrationTests.Concurrency;
using LibraryBooking.Domain.Contracts;
using LibraryBooking.Infrastructure.Entities;
using LibraryBooking.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using Npgsql;

namespace LibraryBooking.Api.IntegrationTests;

public sealed class AdminBalanceTests(DatabaseFixture fixture) : DatabaseTest(fixture)
{
    private static Dictionary<string, string?> Passwords() =>
        new[] { "admin", "alice", "bob", "carol" }
            .ToDictionary(name => name, _ => (string?)("A1!" + Guid.NewGuid().ToString("N")));

    private static HttpClient Client(WebApplicationFactory<Program> factory) => factory.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"),
        AllowAutoRedirect = false
    });

    private static async Task Token(HttpClient client)
    {
        var json = await client.GetFromJsonAsync<JsonElement>("/api/auth/antiforgery");
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", json.GetProperty("requestToken").GetString());
    }

    private static async Task Login(HttpClient client, string name, string password)
    {
        await Token(client);
        var response = await client.PostAsJsonAsync("/api/auth/login",
            new { email = $"{name}@demo.local", password });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await Token(client);
    }

    private async Task<ApiFactory> SeededFactory(Dictionary<string, string?> passwords)
    {
        var factory = new ApiFactory(Fixture.ConnectionString,
            seedReference: true, seedDemo: true, demoPasswords: passwords);
        using var client = Client(factory);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
        return factory;
    }

    [Fact]
    public async Task Balance_is_self_scoped_and_finance_sums_charges_and_completed_refunds()
    {
        var passwords = Passwords();
        await using var factory = await SeededFactory(passwords);
        Guid aliceId;
        Guid bobId;
        long aliceBookingId;
        long bobBookingId;
        await using (var db = Fixture.CreateContext())
        {
            aliceId = await db.Users.Where(user => user.UserName == "alice")
                .Select(user => user.Id).SingleAsync();
            bobId = await db.Users.Where(user => user.UserName == "bob")
                .Select(user => user.Id).SingleAsync();
            var book = await db.Books.OrderBy(item => item.Id).FirstAsync();
            var date = new LocalDate(2026, 11, 12);
            var aliceBooking = NewBooking("BK2026111000001", book.Id, book.LibraryId, aliceId, date, 12m);
            var bobBooking = NewBooking("BK2026111000002", book.Id, book.LibraryId, bobId, date.PlusDays(1), 8m);
            db.Bookings.AddRange(aliceBooking, bobBooking);
            await db.SaveChangesAsync();
            aliceBookingId = aliceBooking.Id;
            bobBookingId = bobBooking.Id;
            db.LedgerEntries.AddRange(
                new LedgerEntry
                {
                    UserId = aliceId, Kind = LedgerKind.Charge, Amount = -12m, Currency = "USD",
                    BookingId = aliceBookingId, OccurrenceDate = date, CreatedAt = Instant.FromUtc(2026, 11, 12, 12, 0),
                    Description = "Occurrence charge"
                },
                new LedgerEntry
                {
                    UserId = aliceId, Kind = LedgerKind.RefundCompleted, Amount = 3m, Currency = "USD",
                    BookingId = aliceBookingId, OccurrenceDate = date, CreatedAt = Instant.FromUtc(2026, 11, 12, 13, 0),
                    Description = "Completed refund"
                },
                new LedgerEntry
                {
                    UserId = bobId, Kind = LedgerKind.Charge, Amount = -8m, Currency = "USD",
                    BookingId = bobBookingId, OccurrenceDate = date.PlusDays(1),
                    CreatedAt = Instant.FromUtc(2026, 11, 12, 14, 0), Description = "Occurrence charge"
                });
            db.Refunds.AddRange(
                new Refund
                {
                    BookingId = aliceBookingId, OccurrenceDate = date, UserId = aliceId, ChargeAmount = 12m,
                    Percent = 25, Amount = 3m, RequestedAt = Instant.FromUtc(2026, 11, 12, 12, 0),
                    CompletesAt = Instant.FromUtc(2026, 11, 14, 12, 0), Status = RefundStatus.Completed,
                    CompletedAt = Instant.FromUtc(2026, 11, 13, 12, 0)
                },
                new Refund
                {
                    BookingId = bobBookingId, OccurrenceDate = date.PlusDays(1), UserId = bobId, ChargeAmount = 8m,
                    Percent = 50, Amount = 4m, RequestedAt = Instant.FromUtc(2026, 11, 12, 13, 0),
                    CompletesAt = Instant.FromUtc(2026, 11, 14, 13, 0), Status = RefundStatus.InProgress
                });
            await db.SaveChangesAsync();
        }

        using var alice = Client(factory);
        await Login(alice, "alice", passwords["alice"]!);
        using var balanceResponse = await alice.GetAsync("/api/balance");
        Assert.True(balanceResponse.StatusCode == HttpStatusCode.OK,
            await balanceResponse.Content.ReadAsStringAsync());
        using var balance = JsonDocument.Parse(await balanceResponse.Content.ReadAsStringAsync());
        Assert.Equal(991m, balance.RootElement.GetProperty("balance").GetDecimal());
        Assert.Equal(1, balance.RootElement.GetProperty("chargeCount").GetInt32());
        Assert.Equal(0, balance.RootElement.GetProperty("refundInProgressCount").GetInt32());

        using var chargeResponse = await alice.GetAsync("/api/balance/charges?skip=0&take=10");
        using var charges = JsonDocument.Parse(await chargeResponse.Content.ReadAsStringAsync());
        var charge = Assert.Single(charges.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal(aliceBookingId, charge.GetProperty("bookingId").GetInt64());
        Assert.Equal(12m, charge.GetProperty("amount").GetDecimal());

        using var refundResponse = await alice.GetAsync("/api/balance/refunds?status=Completed&order=requestedDesc");
        using var refunds = JsonDocument.Parse(await refundResponse.Content.ReadAsStringAsync());
        Assert.Equal(1, refunds.RootElement.GetProperty("total").GetInt32());
        using var forbidden = await alice.GetAsync(
            $"/api/balance/refunds/{bobBookingId}/2026-11-13");
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        using var admin = Client(factory);
        await Login(admin, "admin", passwords["admin"]!);
        using var financeResponse = await admin.GetAsync("/api/admin/finance");
        using var finance = JsonDocument.Parse(await financeResponse.Content.ReadAsStringAsync());
        Assert.Equal(20m, finance.RootElement.GetProperty("totalCharges").GetDecimal());
        Assert.Equal(3m, finance.RootElement.GetProperty("totalCompletedRefunds").GetDecimal());
        Assert.Equal(17m, finance.RootElement.GetProperty("net").GetDecimal());
        using var transactionsResponse = await admin.GetAsync(
            "/api/admin/finance/transactions?kind=Charge&skip=0&take=10");
        using var transactions = JsonDocument.Parse(await transactionsResponse.Content.ReadAsStringAsync());
        Assert.Equal(2, transactions.RootElement.GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task Admin_updates_versioned_rules_prices_and_exclusive_roles_with_session_revocation()
    {
        var passwords = Passwords();
        await using var factory = await SeededFactory(passwords);
        long bookingId;
        int bookId;
        Guid aliceId;
        Guid adminId;
        await using (var db = Fixture.CreateContext())
        {
            aliceId = await db.Users.Where(user => user.UserName == "alice")
                .Select(user => user.Id).SingleAsync();
            adminId = await db.Users.Where(user => user.UserName == "admin")
                .Select(user => user.Id).SingleAsync();
            var book = await db.Books.OrderBy(item => item.Id).FirstAsync();
            bookId = book.Id;
            var booking = NewBooking("BK2026111000001", book.Id, book.LibraryId, aliceId,
                new LocalDate(2026, 11, 12), 10m);
            db.Bookings.Add(booking);
            await db.SaveChangesAsync();
            bookingId = booking.Id;
        }

        using var admin = Client(factory);
        await Login(admin, "admin", passwords["admin"]!);
        using var currentRules = await admin.GetAsync("/api/admin/rules");
        Assert.Equal(HttpStatusCode.OK, currentRules.StatusCode);
        await Token(admin);
        using var rulesResponse = await admin.PutAsJsonAsync("/api/admin/rules", new
        {
            cancellationDeadlineMinutes = 90,
            refundMode = "RefundOnCancellation",
            refundPercent = 75,
            refundCompletionHours = 24
        });
        Assert.True(rulesResponse.StatusCode == HttpStatusCode.OK,
            await rulesResponse.Content.ReadAsStringAsync());
        using var priceResponse = await admin.PutAsJsonAsync($"/api/admin/books/{bookId}",
            new { hourlyPrice = 19.25m });
        Assert.True(priceResponse.StatusCode == HttpStatusCode.OK,
            await priceResponse.Content.ReadAsStringAsync());
        using var accountResponse = await admin.GetAsync("/api/admin/accounts?search=alice");
        using var accountPage = JsonDocument.Parse(await accountResponse.Content.ReadAsStringAsync());
        Assert.Equal(1, accountPage.RootElement.GetProperty("total").GetInt32());

        using var alice = Client(factory);
        await Login(alice, "alice", passwords["alice"]!);
        using var communityForbidden = await alice.GetAsync("/api/admin/finance");
        Assert.Equal(HttpStatusCode.Forbidden, communityForbidden.StatusCode);
        await Token(admin);
        using var promote = await admin.PutAsJsonAsync($"/api/admin/accounts/{aliceId}/role",
            new { role = "Admin" });
        Assert.Equal(HttpStatusCode.OK, promote.StatusCode);
        using var revoked = await alice.GetAsync("/api/balance");
        Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);

        using var verify = Fixture.CreateContext();
        var unchangedBooking = await verify.Bookings.SingleAsync(item => item.Id == bookingId);
        Assert.Equal(10m, unchangedBooking.HourlyPrice);
        Assert.Equal(1, unchangedBooking.RuleSetVersionId);
        Assert.Equal(2, await verify.BookingRuleSets.CountAsync());
        Assert.Equal(19.25m, await verify.Books.Where(item => item.Id == bookId)
            .Select(item => item.HourlyPrice).SingleAsync());

        using var newAdmin = Client(factory);
        await Login(newAdmin, "alice", passwords["alice"]!);
        await Token(newAdmin);
        using var demotePreviousAdmin = await newAdmin.PutAsJsonAsync($"/api/admin/accounts/{adminId}/role",
            new { role = "Community" });
        Assert.Equal(HttpStatusCode.OK, demotePreviousAdmin.StatusCode);
        using var revokedAdmin = await admin.GetAsync("/api/admin/finance");
        Assert.Equal(HttpStatusCode.Unauthorized, revokedAdmin.StatusCode);

        await Token(newAdmin);
        using var lastAdmin = await newAdmin.PutAsJsonAsync($"/api/admin/accounts/{aliceId}/role",
            new { role = "Community" });
        Assert.Equal(HttpStatusCode.BadRequest, lastAdmin.StatusCode);
        using var noAdmin = Client(factory);
        await Login(noAdmin, "admin", passwords["admin"]!);
        using var demotedSession = await noAdmin.GetAsync("/api/admin/finance");
        Assert.Equal(HttpStatusCode.Forbidden, demotedSession.StatusCode);
    }

    [Fact]
    public async Task Rules_put_waits_for_http_creator_share_lock_and_created_booking_keeps_old_version()
    {
        var passwords = Passwords();
        await using var seeded = await SeededFactory(passwords);
        var probe = new CreateLockProbe(CreatePause.RuleLock);
        await using var factory = seeded.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services =>
                services.AddDbContext<AppDbContext>(options => options.AddInterceptors(probe))));
        int bookId;
        decimal price;
        await using (var db = Fixture.CreateContext())
        {
            var book = await db.Books.OrderBy(item => item.Id).FirstAsync();
            bookId = book.Id;
            price = book.HourlyPrice;
        }

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var alice = Client(factory);
        using var admin = Client(factory);
        await Login(alice, "alice", passwords["alice"]!);
        await Login(admin, "admin", passwords["admin"]!);
        Task<HttpResponseMessage>? create = null;
        Task<HttpResponseMessage>? update = null;
        try
        {
            create = alice.PostAsJsonAsync("/api/bookings", new
            {
                bookIds = new[] { bookId },
                startTime = "14:00:00",
                endTime = "15:00:00",
                schedule = new
                {
                    type = "SingleDate",
                    periodStart = "2026-11-12",
                    periodEnd = "2026-11-12"
                },
                acceptedRuleSetVersion = 1,
                acceptedPrices = new Dictionary<int, decimal> { [bookId] = price },
                acceptedTerms = true
            }, deadline.Token);
            var creatorPid = await probe.Paused.WaitAsync(deadline.Token);
            await Token(admin);
            update = admin.PutAsJsonAsync("/api/admin/rules", new
            {
                cancellationDeadlineMinutes = 120,
                refundMode = "RefundOnCancellation",
                refundPercent = 75,
                refundCompletionHours = 24
            }, deadline.Token);
            await WaitForAdminRulesPutBlockAsync(creatorPid, deadline.Token);
            Assert.False(create.IsCompleted);
            Assert.False(update.IsCompleted);
            probe.Release();

            using var created = await create.WaitAsync(deadline.Token);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            using var updated = await update.WaitAsync(deadline.Token);
            Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
            await using var verify = Fixture.CreateContext();
            var booking = await verify.Bookings.SingleAsync();
            Assert.Equal(1, booking.RuleSetVersionId);
            Assert.Equal(1440, booking.CancellationDeadlineMinutes);
            Assert.Equal(2, (await verify.BookingRuleSets.SingleAsync(item => item.IsCurrent)).Id);
        }
        finally
        {
            probe.Release();
            await DrainRequestAsync(create);
            await DrainRequestAsync(update);
        }
    }

    private async Task WaitForAdminRulesPutBlockAsync(int blockerPid, CancellationToken token)
    {
        await using var observer = new NpgsqlConnection(Fixture.ConnectionString);
        await observer.OpenAsync(token);
        await using var command = new NpgsqlCommand("""
            SELECT EXISTS (
              SELECT 1 FROM pg_stat_activity
              WHERE datname = current_database() AND pid <> @blocker
                AND wait_event_type = 'Lock' AND @blocker = ANY(pg_blocking_pids(pid))
                AND query LIKE '%FROM booking_rule_sets WHERE is_current FOR UPDATE%')
            """, observer);
        command.Parameters.AddWithValue("blocker", blockerPid);
        using var poll = new PeriodicTimer(TimeSpan.FromMilliseconds(10));
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (await command.ExecuteScalarAsync(token) is true) return;
            await poll.WaitForNextTickAsync(token);
        }
    }

    private static async Task DrainRequestAsync(Task<HttpResponseMessage>? request)
    {
        if (request is null) return;
        try { (await request.WaitAsync(TimeSpan.FromSeconds(5))).Dispose(); }
        catch (OperationCanceledException) { }
        catch (TimeoutException) { }
    }

    private static Booking NewBooking(
        string reference, int bookId, int libraryId, Guid ownerId, LocalDate date, decimal hourlyPrice) => new()
    {
        ReferenceNumber = reference,
        BookId = bookId,
        LibraryId = libraryId,
        LibraryNameSnapshot = "Snapshot Library",
        TimeZoneId = "UTC",
        CreatedByUserId = ownerId,
        StartTime = new LocalTime(14, 0),
        EndTime = new LocalTime(15, 0),
        ScheduleType = ScheduleType.SingleDate,
        PeriodStart = date,
        PeriodEnd = date,
        HourlyPrice = hourlyPrice,
        CancellationDeadlineMinutes = 1440,
        RefundMode = RefundMode.RefundOnCancellation,
        RefundPercent = 50,
        RefundCompletionHours = 48,
        RuleSetVersionId = 1,
        Status = BookingStatus.Returned,
        CreatedAt = Instant.FromUtc(2026, 11, 10, 12, 0),
        UpdatedAt = Instant.FromUtc(2026, 11, 10, 12, 0)
    };
}
