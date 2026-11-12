using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using LibraryBooking.Domain.Contracts;
using LibraryBooking.Domain.References;
using LibraryBooking.Infrastructure.Entities;
using LibraryBooking.Infrastructure.Persistence;
using LibraryBooking.Infrastructure.Repositories;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using NodaTime;

using Npgsql;

using Xunit.Abstractions;

namespace LibraryBooking.Api.IntegrationTests.Concurrency;

public sealed class CreateConcurrencyTests(DatabaseFixture fixture, ITestOutputHelper output) : DatabaseTest(fixture)
{
    private static readonly LocalDate AppointmentDate = new(2026, 11, 12);
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);
    private const string Password = "Valid-test-Password1!";

    private WebApplicationFactory<Program> Factory(CreateLockProbe probe, int timeoutMs = 10000) =>
        Fixture.Factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.Configure<BookingPersistenceOptions>(options =>
            {
                options.LockTimeoutMs = timeoutMs;
                // Force multiple actual lock commands, not just sorted parameters in a single batch.
                options.LockBatchSize = 1;
            });
            services.AddDbContext<AppDbContext>(options => options.AddInterceptors(probe));
        }));

    private async Task SeedAsync(int books = 1, bool differentZones = false)
    {
        await using var db = Fixture.CreateContext();
        await TestData.SeedAsync(db, books);
        if (!differentZones) return;
        db.Libraries.Add(new Library { Id = 2, Name = "London", TimeZoneId = "Europe/London" });
        (await db.Libraries.SingleAsync(item => item.Id == 1)).TimeZoneId = "Asia/Ho_Chi_Minh";
        (await db.Books.SingleAsync(item => item.Id == 2)).LibraryId = 2;
        await db.SaveChangesAsync();
    }

    private static async Task<(HttpClient Client, Guid UserId)> LoginAsync(
        WebApplicationFactory<Program> factory, CancellationToken token)
    {
        var id = Guid.NewGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = new ApplicationUser
            {
                Id = id,
                Name = $"Owner {id:N}",
                UserName = $"{id:N}@example.test",
                Email = $"{id:N}@example.test",
                DateOfBirth = new LocalDate(1990, 1, 1)
            };
            Assert.True((await manager.CreateAsync(user, Password)).Succeeded);
            Assert.True((await manager.AddToRoleAsync(user, "Community")).Succeeded);
        }
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });
        try
        {
            await TokenAsync(client, token);
            using var login = await client.PostAsJsonAsync("/api/auth/login",
                new { email = $"{id:N}@example.test", password = Password }, token);
            Assert.Equal(HttpStatusCode.OK, login.StatusCode);
            await TokenAsync(client, token);
            return (client, id);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private static async Task TokenAsync(HttpClient client, CancellationToken token)
    {
        var body = await client.GetFromJsonAsync<JsonElement>("/api/auth/antiforgery", token);
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", body.GetProperty("requestToken").GetString());
    }

    private static Task<HttpResponseMessage> CreateAsync(
        HttpClient client, int[] ids, CancellationToken token, string start = "14:00:00",
        string end = "15:00:00") =>
        client.PostAsJsonAsync("/api/bookings", new
        {
            bookIds = ids,
            startTime = start,
            endTime = end,
            schedule = new { type = "SingleDate", periodStart = "2026-11-12", periodEnd = "2026-11-12" },
            acceptedRuleSetVersion = 1,
            acceptedPrices = ids.ToDictionary(id => id, _ => 10m),
            acceptedTerms = true
        }, token);

    private static Task<JsonElement> BodyAsync(HttpResponseMessage response, CancellationToken token) =>
        response.Content.ReadFromJsonAsync<JsonElement>(token);

    private async Task WaitForBlockAsync(int blocker, Func<int?> waitingPid, string sql, CancellationToken token)
    {
        await using var observer = new NpgsqlConnection(Fixture.ConnectionString);
        await observer.OpenAsync(token);
        await using var command = new NpgsqlCommand("""
            SELECT EXISTS (
              SELECT 1 FROM pg_stat_activity
              WHERE datname = current_database() AND pid = @waiter AND wait_event_type = 'Lock'
                AND @blocker = ANY(pg_blocking_pids(pid)) AND query LIKE @sql)
            """, observer);
        command.Parameters.AddWithValue("waiter", 0);
        command.Parameters.AddWithValue("blocker", blocker);
        command.Parameters.AddWithValue("sql", $"%{sql}%");
        // Poll observable server state, never infer concurrency from a startup delay.
        using var poll = new PeriodicTimer(TimeSpan.FromMilliseconds(10));
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (waitingPid() is { } pid)
            {
                Assert.NotEqual(blocker, pid);
                command.Parameters["waiter"].Value = pid;
                if (await command.ExecuteScalarAsync(token) is true)
                {
                    output.WriteLine($"Database {Fixture.DatabaseName}: PostgreSQL PID {pid} " +
                                     $"waits on PID {blocker}: {sql}");
                    return;
                }
            }
            await poll.WaitForNextTickAsync(token);
        }
    }

    private static int? OtherPid(CreateLockProbe probe, int firstPid) =>
        probe.Attempts.FirstOrDefault(attempt => attempt.Pid != firstPid)?.Pid;

    private static async Task DrainAsync(CreateLockProbe probe, CancellationTokenSource cancellation,
        params Task<HttpResponseMessage>?[] requests)
    {
        probe.Release();
        await cancellation.CancelAsync();
        foreach (var request in requests)
        {
            if (request is null) continue;
            try { (await request.WaitAsync(Limit)).Dispose(); }
            catch (OperationCanceledException) { }
        }
    }

    private async Task AssertStateAsync(int count, Guid[] owners, int booksPerSave = 1)
    {
        await using var db = Fixture.CreateContext();
        var bookings = await db.Bookings.OrderBy(item => item.ReferenceNumber).ToArrayAsync();
        Assert.Equal(count, bookings.Length);
        var references = bookings.Select(item => item.ReferenceNumber).Distinct().ToArray();
        var saveCount = count / booksPerSave;
        Assert.Equal(saveCount, references.Length);
        Assert.Equal(Enumerable.Range(1, saveCount).Select(number =>
            ReferenceNumberFormat.Format(TestData.Date, number).Value),
            references);
        Assert.All(bookings.GroupBy(item => item.ReferenceNumber), group => Assert.Equal(booksPerSave, group.Count()));
        if (count == 0) Assert.Empty(await db.BookingReferenceSequences.ToArrayAsync());
        else
        {
            var sequence = Assert.Single(await db.BookingReferenceSequences.ToArrayAsync());
            Assert.Equal(TestData.Date, sequence.SeqDate);
            Assert.Equal(saveCount, sequence.LastValue);
        }
        Assert.All(bookings, booking =>
        {
            Assert.Contains(booking.CreatedByUserId, owners);
            Assert.Equal(AppointmentDate, booking.PeriodStart);
            Assert.Equal(AppointmentDate, booking.PeriodEnd);
            Assert.Equal(ScheduleType.SingleDate, booking.ScheduleType);
            Assert.Equal(BookingStatus.Active, booking.Status);
            Assert.Equal(10m, booking.HourlyPrice);
            Assert.Equal(1, booking.RuleSetVersionId);
            Assert.Empty(booking.RemovedDates);
            Assert.Empty(booking.OccurrenceOutcomes);
        });
        Assert.Empty(await db.LedgerEntries.ToArrayAsync());
        Assert.Empty(await db.Refunds.ToArrayAsync());
    }

    private void AssertLockOrder(CreateLockProbe probe, params int[][] expected)
    {
        var connections = probe.Attempts.GroupBy(attempt => (attempt.Pid, attempt.ContextId)).ToArray();
        Assert.Equal(expected.Length, connections.Length);
        Assert.Equal(expected.Length, connections.Select(group => group.Key.Pid).Distinct().Count());
        Assert.Equal(expected.Length, connections.Select(group => group.Key.ContextId).Distinct().Count());
        for (var index = 0; index < connections.Length; index++)
        {
            Assert.Equal(expected[index], connections[index].SelectMany(attempt => attempt.BookIds));
            Assert.All(connections[index], attempt =>
            {
                Assert.Single(attempt.BookIds);
                Assert.Contains("ORDER BY id FOR UPDATE", attempt.Sql);
                Assert.DoesNotContain("SKIP LOCKED", attempt.Sql);
            });
            output.WriteLine($"PID {connections[index].Key.Pid}, context {connections[index].Key.ContextId}: " +
                             string.Join(",", connections[index].SelectMany(attempt => attempt.BookIds)));
        }
    }

    private static async Task AssertClashAsync(HttpResponseMessage response,
        IReadOnlyDictionary<int, string> references, CancellationToken token)
    {
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var body = await BodyAsync(response, token);
        Assert.Equal("clash", body.GetProperty("code").GetString());
        Assert.False(body.GetProperty("saved").GetBoolean());
        var conflicts = body.GetProperty("conflicts").EnumerateArray().ToArray();
        Assert.Equal(references.Count, conflicts.Length);
        Assert.All(conflicts, conflict =>
        {
            Assert.Equal("2026-11-12", conflict.GetProperty("date").GetString());
            var book = conflict.GetProperty("bookId").GetInt32();
            Assert.Equal(references[book], conflict.GetProperty("otherReferenceNumber").GetString());
        });
    }

    [Fact]
    public async Task Same_book_overlapping_creates_wait_then_recheck_committed_rule()
    {
        await SeedAsync();
        var probe = new CreateLockProbe(CreatePause.BookLock);
        await using var factory = Factory(probe);
        using var deadline = new CancellationTokenSource(Limit);
        var (first, owner) = await LoginAsync(factory, deadline.Token);
        var (second, loser) = await LoginAsync(factory, deadline.Token);
        using var firstClient = first;
        using var secondClient = second;
        Assert.NotEqual(owner, loser);
        Task<HttpResponseMessage>? winner = null, waiting = null;
        try
        {
            winner = CreateAsync(first, [1], deadline.Token);
            var winnerPid = await probe.Paused.WaitAsync(deadline.Token);
            waiting = CreateAsync(second, [1], deadline.Token, "14:30:00", "15:30:00");
            await WaitForBlockAsync(winnerPid, () => OtherPid(probe, winnerPid),
                "FROM books WHERE id = ANY", deadline.Token);
            Assert.False(winner.IsCompleted);
            Assert.False(waiting.IsCompleted);
            await AssertStateAsync(0, []);
            probe.Release();
            using var created = await winner;
            using var rejected = await waiting;
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var saved = Assert.Single((await BodyAsync(created, deadline.Token))
                .GetProperty("bookings").EnumerateArray());
            await AssertClashAsync(rejected, new Dictionary<int, string>
            {
                [1] = saved.GetProperty("referenceNumber").GetString()!
            }, deadline.Token);
            AssertLockOrder(probe, [1], [1]);
            await AssertStateAsync(1, [owner]);
            await using var db = Fixture.CreateContext();
            Assert.Equal(new LocalTime(14, 0), (await db.Bookings.SingleAsync()).StartTime);
        }
        finally { await DrainAsync(probe, deadline, winner, waiting); }
    }

    [Fact]
    public async Task External_book_lock_times_out_without_consuming_reference_then_retry_succeeds()
    {
        await SeedAsync();
        var probe = new CreateLockProbe(CreatePause.None);
        await using var factory = Factory(probe, timeoutMs: 2000);
        using var deadline = new CancellationTokenSource(Limit);
        var (client, owner) = await LoginAsync(factory, deadline.Token);
        using var userClient = client;
        await using var holder = new NpgsqlConnection(Fixture.ConnectionString);
        await holder.OpenAsync(deadline.Token);
        await using var transaction = await holder.BeginTransactionAsync(deadline.Token);
        await using (var hold = new NpgsqlCommand("SELECT id FROM books WHERE id=1 FOR UPDATE", holder, transaction))
            await hold.ExecuteScalarAsync(deadline.Token);
        Task<HttpResponseMessage>? request = null;
        try
        {
            request = CreateAsync(client, [1], deadline.Token);
            await WaitForBlockAsync(holder.ProcessID, () => probe.Attempts.FirstOrDefault()?.Pid,
                "FROM books WHERE id = ANY", deadline.Token);
            using var response = await request;
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal("lock_timeout", (await BodyAsync(response, deadline.Token)).GetProperty("code").GetString());
            await AssertStateAsync(0, []);
            await transaction.RollbackAsync(deadline.Token);
            using var retry = await CreateAsync(client, [1], deadline.Token);
            Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
            await AssertStateAsync(1, [owner]);
        }
        finally { await DrainAsync(probe, deadline, request); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Opposite_multi_book_orders_lock_ascending_and_commit_atomically(bool clash)
    {
        await SeedAsync(2);
        var probe = new CreateLockProbe(CreatePause.BookLock);
        await using var factory = Factory(probe);
        using var deadline = new CancellationTokenSource(Limit);
        var (first, owner) = await LoginAsync(factory, deadline.Token);
        var (second, otherOwner) = await LoginAsync(factory, deadline.Token);
        using var firstClient = first;
        using var secondClient = second;
        Task<HttpResponseMessage>? winner = null, waiting = null;
        try
        {
            winner = CreateAsync(first, [2, 1], deadline.Token);
            var winnerPid = await probe.Paused.WaitAsync(deadline.Token);
            Assert.Equal(1, Assert.Single(probe.Attempts).BookIds.Single());
            waiting = CreateAsync(second, [1, 2], deadline.Token,
                clash ? "14:30:00" : "15:00:00", "16:00:00");
            await WaitForBlockAsync(winnerPid, () => OtherPid(probe, winnerPid),
                "FROM books WHERE id = ANY", deadline.Token);
            Assert.False(winner.IsCompleted);
            Assert.False(waiting.IsCompleted);
            await AssertStateAsync(0, []);
            probe.Release();
            using var created = await winner;
            using var other = await waiting;
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            if (clash)
            {
                var references = (await BodyAsync(created, deadline.Token)).GetProperty("bookings")
                    .EnumerateArray().ToDictionary(item => item.GetProperty("bookId").GetInt32(),
                        item => item.GetProperty("referenceNumber").GetString()!);
                await AssertClashAsync(other, references, deadline.Token);
            }
            else Assert.Equal(HttpStatusCode.Created, other.StatusCode);
            AssertLockOrder(probe, [1, 2], [1, 2]);
            await AssertStateAsync(clash ? 2 : 4, clash ? [owner] : [owner, otherOwner], booksPerSave: 2);
            await using var db = Fixture.CreateContext();
            var bookings = await db.Bookings.ToArrayAsync();
            foreach (var group in bookings.GroupBy(item => item.CreatedByUserId))
            {
                Assert.Equal([1, 2], group.Select(item => item.BookId).Order());
                Assert.All(group, item => Assert.Equal(
                    new LocalTime(group.Key == owner ? 14 : 15, 0), item.StartTime));
            }
        }
        finally { await DrainAsync(probe, deadline, winner, waiting); }
    }

    [Fact]
    public async Task Different_owner_zones_with_same_calendar_date_wait_on_sequence_and_get_contiguous_references()
    {
        await SeedAsync(2, differentZones: true);
        var probe = new CreateLockProbe(CreatePause.BookingInsert);
        await using var factory = Factory(probe);
        using var deadline = new CancellationTokenSource(Limit);
        var (first, owner) = await LoginAsync(factory, deadline.Token);
        var (second, otherOwner) = await LoginAsync(factory, deadline.Token);
        using var firstClient = first;
        using var secondClient = second;
        Task<HttpResponseMessage>? winner = null, waiting = null;
        try
        {
            winner = CreateAsync(first, [1], deadline.Token);
            var winnerPid = await probe.Paused.WaitAsync(deadline.Token);
            waiting = CreateAsync(second, [2], deadline.Token);
            await WaitForBlockAsync(winnerPid, () => OtherPid(probe, winnerPid),
                "INSERT INTO booking_reference_sequences", deadline.Token);
            Assert.False(winner.IsCompleted);
            Assert.False(waiting.IsCompleted);
            await AssertStateAsync(0, []);
            probe.Release();
            using var created = await winner;
            using var other = await waiting;
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            Assert.Equal(HttpStatusCode.Created, other.StatusCode);
            await AssertStateAsync(2, [owner, otherOwner]);
            AssertLockOrder(probe, [1], [2]);
            await using var db = Fixture.CreateContext();
            Assert.Equal(["Asia/Ho_Chi_Minh", "Europe/London"],
                await db.Bookings.OrderBy(item => item.BookId).Select(item => item.TimeZoneId).ToArrayAsync());
        }
        finally { await DrainAsync(probe, deadline, winner, waiting); }
    }

    [Fact]
    public async Task Rule_version_switch_waits_for_real_creator_share_lock_and_preserves_snapshot()
    {
        await SeedAsync();
        var probe = new CreateLockProbe(CreatePause.RuleLock);
        await using var factory = Factory(probe);
        using var deadline = new CancellationTokenSource(Limit);
        var (client, owner) = await LoginAsync(factory, deadline.Token);
        using var userClient = client;
        await using var writer = new NpgsqlConnection(Fixture.ConnectionString);
        await writer.OpenAsync(deadline.Token);
        await using var transaction = await writer.BeginTransactionAsync(deadline.Token);
        await using var update = new NpgsqlCommand("""
            UPDATE booking_rule_sets SET is_current=false WHERE id=1;
            INSERT INTO booking_rule_sets
              (id, cancellation_deadline_minutes, refund_mode, refund_percent, refund_completion_hours,
               created_at, created_by_user_id, is_current)
            SELECT 2, 120, refund_mode, refund_percent, refund_completion_hours,
                   created_at, created_by_user_id, true FROM booking_rule_sets WHERE id=1
            """, writer, transaction);
        Task<HttpResponseMessage>? create = null;
        Task<int>? switchRules = null;
        try
        {
            create = CreateAsync(client, [1], deadline.Token);
            var creatorPid = await probe.Paused.WaitAsync(deadline.Token);
            switchRules = update.ExecuteNonQueryAsync(deadline.Token);
            await WaitForBlockAsync(creatorPid, () => writer.ProcessID,
                "UPDATE booking_rule_sets", deadline.Token);
            Assert.False(create.IsCompleted);
            Assert.False(switchRules.IsCompleted);
            probe.Release();
            using var response = await create;
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            Assert.Equal(2, await switchRules);
            await transaction.CommitAsync(deadline.Token);
            await AssertStateAsync(1, [owner]);
            await using var db = Fixture.CreateContext();
            Assert.Equal(2, (await db.BookingRuleSets.SingleAsync(item => item.IsCurrent)).Id);
            Assert.Equal(60, (await db.Bookings.SingleAsync()).CancellationDeadlineMinutes);
        }
        finally
        {
            await DrainAsync(probe, deadline, create);
            if (switchRules is not null)
            {
                try { await switchRules.WaitAsync(Limit); }
                catch (OperationCanceledException) { }
            }
        }

    }

    [Fact]
    public async Task External_reverse_lock_cycle_maps_real_deadlock_to_409_and_rolls_back_create()
    {
        await SeedAsync(2);
        var probe = new CreateLockProbe(CreatePause.BookLock);
        await using var factory = Factory(probe);
        using var deadline = new CancellationTokenSource(Limit);
        var (client, owner) = await LoginAsync(factory, deadline.Token);
        using var userClient = client;
        await using var holder = new NpgsqlConnection(Fixture.ConnectionString);
        await holder.OpenAsync(deadline.Token);
        await using var transaction = await holder.BeginTransactionAsync(deadline.Token);
        // Let the API backend detect the cycle first; no artificial PostgreSQL exception is injected.
        await using (var setup = new NpgsqlCommand("""
            SET LOCAL deadlock_timeout='10s';
            SELECT id FROM books WHERE id=2 FOR UPDATE
            """, holder, transaction))
            await setup.ExecuteNonQueryAsync(deadline.Token);
        Task<HttpResponseMessage>? create = null;
        Task<object?>? reverseLock = null;
        await using var reverse = new NpgsqlCommand("SELECT id FROM books WHERE id=1 FOR UPDATE", holder, transaction);
        try
        {
            create = CreateAsync(client, [2, 1], deadline.Token);
            var creatorPid = await probe.Paused.WaitAsync(deadline.Token);
            probe.Release();
            await WaitForBlockAsync(holder.ProcessID, () => creatorPid,
                "FROM books WHERE id = ANY", deadline.Token);
            reverseLock = reverse.ExecuteScalarAsync(deadline.Token);
            await WaitForBlockAsync(creatorPid, () => holder.ProcessID,
                "SELECT id FROM books WHERE id=1 FOR UPDATE", deadline.Token);
            using var response = await create;
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal("deadlock", (await BodyAsync(response, deadline.Token)).GetProperty("code").GetString());
            Assert.Equal(1, await reverseLock);
            await AssertStateAsync(0, []);
            await transaction.RollbackAsync(deadline.Token);
            using var retry = await CreateAsync(client, [2, 1], deadline.Token);
            Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
            await AssertStateAsync(2, [owner], booksPerSave: 2);
        }
        finally
        {
            await DrainAsync(probe, deadline, create);
            if (reverseLock is not null)
            {
                try { await reverseLock.WaitAsync(Limit); }
                catch (OperationCanceledException) { }
            }
        }
    }
}