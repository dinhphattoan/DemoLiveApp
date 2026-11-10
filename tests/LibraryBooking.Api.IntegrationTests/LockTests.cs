using System.Data.Common;
using System.Net;
using System.Text.Json;
using LibraryBooking.Api.Infrastructure;
using LibraryBooking.Infrastructure.Entities;
using LibraryBooking.Infrastructure.Persistence;
using LibraryBooking.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace LibraryBooking.Api.IntegrationTests;

public sealed class LockTests(DatabaseFixture fixture) : DatabaseTest(fixture)
{
    [Fact]
    public async Task All_specialized_repositories_require_an_existing_transaction()
    {
        await using var context = Fixture.CreateContext();
        await Assert.ThrowsAsync<InvalidOperationException>(() => TestData.Books(context).LockBooksAsync([1]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => new RuleSetLockRepository(context).LockCurrentForShareAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new ReferenceNumberRepository(context).AllocateAsync([(TestData.Date, 1)]));
    }

    [Fact]
    public async Task Book_locks_cover_2500_ids_in_sorted_batches_without_a_count_cap()
    {
        await using (var seed = Fixture.CreateContext()) await TestData.SeedAsync(seed, 2500);
        var commands = new LockCommandRecorder();
        await using var context = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>(Fixture.Options)
            .AddInterceptors(commands).Options);
        await using var work = TestData.Work(context);
        await work.BeginTransactionAsync();
        var ids = Enumerable.Range(1, 2500).Reverse().Concat([1, 1000]);
        var locked = await TestData.Books(context).LockBooksAsync(ids);
        Assert.Equal(Enumerable.Range(1, 2500), locked.Select(book => book.Id));
        Assert.Equal([1000, 1000, 500], commands.Batches.Select(batch => batch.Length));
        Assert.Equal(Enumerable.Range(1, 2500), commands.Batches.SelectMany(batch => batch));
        Assert.All(commands.Sql, sql => Assert.Contains("ORDER BY id FOR UPDATE", sql));
        await work.RollbackAsync();
    }

    [Fact]
    public async Task Book_lock_reloads_tracked_price_before_snapshot_validation()
    {
        await using var context = Fixture.CreateContext();
        await TestData.SeedAsync(context);
        var stale = await context.Books.SingleAsync();
        await using (var writer = Fixture.CreateContext())
        {
            var book = await writer.Books.SingleAsync();
            book.HourlyPrice = 42;
            await writer.SaveChangesAsync();
        }
        Assert.Equal(10, stale.HourlyPrice);
        await using var work = TestData.Work(context);
        await work.BeginTransactionAsync();
        var locked = Assert.Single(await TestData.Books(context).LockBooksAsync([1]));
        Assert.Same(stale, locked);
        Assert.Equal(42, locked.HourlyPrice);
        Assert.Equal(42m, context.Entry(locked).OriginalValues[nameof(Book.HourlyPrice)]);
        await work.RollbackAsync();
    }

    [Fact]
    public async Task Skip_locked_skips_busy_rows_and_rollback_releases_locks()
    {
        await using var first = Fixture.CreateContext();
        await TestData.SeedAsync(first, 2);
        await using var firstWork = TestData.Work(first);
        await firstWork.BeginTransactionAsync();
        await TestData.Books(first).LockBooksAsync([1]);
        await using var second = Fixture.CreateContext();
        await using var secondWork = TestData.Work(second);
        await secondWork.BeginTransactionAsync();
        Assert.Equal(2, Assert.Single(await TestData.Books(second).LockBooksAsync([2, 1], skipLocked: true)).Id);
        await firstWork.RollbackAsync();
        Assert.Equal([1, 2], (await TestData.Books(second).LockBooksAsync([2, 1])).Select(book => book.Id));
        await secondWork.RollbackAsync();
    }

    [Fact]
    public async Task Real_lock_timeout_maps_to_http_409_and_sanitized_problem()
    {
        await using var context = Fixture.CreateContext();
        await TestData.SeedAsync(context);
        await using var work = TestData.Work(context);
        await work.BeginTransactionAsync();
        await TestData.Books(context).LockBooksAsync([1]);
        using var client = Fixture.Factory.CreateClient();
        var response = await client.GetAsync("/_probe/lock/1");
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal("lock_timeout", JsonDocument.Parse(body).RootElement.GetProperty("code").GetString());
        Assert.DoesNotContain("SELECT", body);
        await work.RollbackAsync();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/_probe/lock/1")).StatusCode);
    }

    [Fact]
    public async Task Current_rule_share_locks_allow_readers_and_block_admin_version_switch()
    {
        await using var first = Fixture.CreateContext();
        await TestData.SeedAsync(first);
        await using var firstWork = TestData.Work(first);
        await firstWork.BeginTransactionAsync();
        Assert.True((await new RuleSetLockRepository(first).LockCurrentForShareAsync())!.IsCurrent);
        await using var second = Fixture.CreateContext();
        await using var secondWork = TestData.Work(second);
        await secondWork.BeginTransactionAsync();
        Assert.NotNull(await new RuleSetLockRepository(second).LockCurrentForShareAsync());
        await secondWork.RollbackAsync();
        await using var writer = Fixture.CreateContext();
        await using var writerWork = TestData.Work(writer);
        await writerWork.BeginTransactionAsync();
        var exception = await Assert.ThrowsAsync<PostgresException>(() =>
            writer.Database.ExecuteSqlRawAsync("UPDATE booking_rule_sets SET is_current=false WHERE is_current"));
        Assert.Equal("lock_timeout", DbExceptionMapper.Map(exception).Code);
        await writerWork.RollbackAsync();
        await firstWork.RollbackAsync();
        await writerWork.BeginTransactionAsync();
        Assert.Equal(1, await writer.Database.ExecuteSqlRawAsync(
            "UPDATE booking_rule_sets SET is_current=false WHERE is_current"));
        await writerWork.RollbackAsync();
    }

    [Fact]
    public async Task Current_rule_lock_refreshes_stale_tracked_current_flag()
    {
        await using var context = Fixture.CreateContext();
        await TestData.SeedAsync(context);
        context.BookingRuleSets.Add(new BookingRuleSet
        {
            Id = 2, CreatedByUserId = TestData.UserId, CancellationDeadlineMinutes = 120
        });
        await context.SaveChangesAsync();
        var stale = await context.BookingRuleSets.SingleAsync(row => row.Id == 2);
        await using (var writer = Fixture.CreateContext())
        await using (var work = TestData.Work(writer))
        {
            await work.BeginTransactionAsync();
            await writer.Database.ExecuteSqlRawAsync("UPDATE booking_rule_sets SET is_current=false WHERE id=1");
            await writer.Database.ExecuteSqlRawAsync("UPDATE booking_rule_sets SET is_current=true WHERE id=2");
            await work.CommitAsync();
        }
        Assert.False(stale.IsCurrent);
        await using var read = TestData.Work(context);
        await read.BeginTransactionAsync();
        var locked = await new RuleSetLockRepository(context).LockCurrentForShareAsync();
        Assert.Same(stale, locked);
        Assert.True(locked!.IsCurrent);
        Assert.Equal(120, locked.CancellationDeadlineMinutes);
        await read.RollbackAsync();
    }

    [Fact]
    public async Task Missing_current_rule_returns_null_and_dirty_lock_rows_are_not_silently_discarded()
    {
        await using var context = Fixture.CreateContext();
        await using var work = TestData.Work(context);
        await work.BeginTransactionAsync();
        Assert.Null(await new RuleSetLockRepository(context).LockCurrentForShareAsync());
        await work.RollbackAsync();
        await TestData.SeedAsync(context);
        var book = await context.Books.SingleAsync();
        book.HourlyPrice = 99;
        await work.BeginTransactionAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => TestData.Books(context).LockBooksAsync([1]));
        await work.RollbackAsync();
    }

    private sealed class LockCommandRecorder : DbCommandInterceptor
    {
        internal List<int[]> Batches { get; } = [];
        internal List<string> Sql { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("FROM books WHERE id = ANY", StringComparison.Ordinal))
            {
                Batches.Add(Assert.IsType<int[]>(command.Parameters[0].Value));
                Sql.Add(command.CommandText);
            }
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
