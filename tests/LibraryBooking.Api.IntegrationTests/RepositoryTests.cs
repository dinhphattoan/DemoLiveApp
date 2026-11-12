using LibraryBooking.Infrastructure.Entities;
using LibraryBooking.Infrastructure.Repositories;
using LibraryBooking.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace LibraryBooking.Api.IntegrationTests;

public sealed class RepositoryTests(DatabaseFixture fixture) : DatabaseTest(fixture)
{
    [Fact]
    public async Task Shared_reference_migration_preserves_existing_bookings_and_counters_without_data_rewrites()
    {
        await using var db = Fixture.CreateContext();
        var migrations = db.Database.GetMigrations().ToArray();
        var sharedMigration = Array.FindIndex(migrations, migration => migration.EndsWith("_SharedBookingReferences"));
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(migrations[sharedMigration - 1]);
        try
        {
            await TestData.SeedAsync(db, 2);
            var first = TestData.Booking("BK2026111000001");
            var second = TestData.Booking("BK2026111000002");
            second.BookId = 2;
            db.Bookings.AddRange(first, second);
            db.BookingReferenceSequences.Add(new BookingReferenceSequence { SeqDate = TestData.Date, LastValue = 2 });
            await db.SaveChangesAsync();
            var original = new[] { first, second }
                .Select(booking => (booking.Id, booking.ReferenceNumber, booking.BookId, booking.Xmin)).ToArray();

            await migrator.MigrateAsync(migrations[sharedMigration]);
            db.ChangeTracker.Clear();
            var persisted = await db.Bookings.OrderBy(booking => booking.Id).ToArrayAsync();
            Assert.Equal(original, persisted.Select(booking =>
                (booking.Id, booking.ReferenceNumber, booking.BookId, booking.Xmin)).ToArray());
            Assert.Equal(2, (await db.BookingReferenceSequences.SingleAsync()).LastValue);

            var shared = TestData.Booking(first.ReferenceNumber);
            shared.BookId = 2;
            db.Bookings.Add(shared);
            await db.SaveChangesAsync();
            Assert.Equal(2, await db.Bookings.CountAsync(booking => booking.ReferenceNumber == first.ReferenceNumber));
        }
        finally
        {
            await migrator.MigrateAsync();
        }
    }

    [Fact]
    public async Task Schema_has_real_jsonb_timestamptz_and_composite_primary_keys()
    {
        await using var connection = new NpgsqlConnection(Fixture.ConnectionString);
        await connection.OpenAsync();
        await using var columns = new NpgsqlCommand("""
            SELECT table_name || '.' || column_name, udt_name
            FROM information_schema.columns WHERE table_schema = 'public'
            """, connection);
        var types = new Dictionary<string, string>();
        await using (var reader = await columns.ExecuteReaderAsync())
            while (await reader.ReadAsync()) types.Add(reader.GetString(0), reader.GetString(1));
        Assert.Equal("jsonb", types["branches.facilities"]);
        Assert.Equal("jsonb", types["bookings.removed_dates"]);
        Assert.Equal("jsonb", types["bookings.occurrence_outcomes"]);
        Assert.Equal("timestamptz", types["bookings.created_at"]);
        Assert.Equal("timestamptz", types["refunds.completes_at"]);
        Assert.Equal("date", types["booking_reference_sequences.seq_date"]);
        await using var keys = new NpgsqlCommand("""
            SELECT c.relname, array_agg(a.attname::text ORDER BY k.ordinality)
            FROM pg_constraint p JOIN pg_class c ON c.oid=p.conrelid
            JOIN pg_namespace n ON n.oid=c.relnamespace
            CROSS JOIN LATERAL unnest(p.conkey) WITH ORDINALITY AS k(attnum, ordinality)
            JOIN pg_attribute a ON a.attrelid=c.oid AND a.attnum=k.attnum
            WHERE p.contype='p' AND n.nspname='public'
            GROUP BY c.relname
            """, connection);
        var primaryKeys = new Dictionary<string, string[]>();
        await using (var reader = await keys.ExecuteReaderAsync())
            while (await reader.ReadAsync()) primaryKeys.Add(reader.GetString(0), reader.GetFieldValue<string[]>(1));
        Assert.Equal(["branch_id", "library_id"], primaryKeys["branch_libraries"]);
        Assert.Equal(["book_id", "genre_tag_id"], primaryKeys["book_genres"]);
        Assert.Equal(["user_id", "genre_tag_id"], primaryKeys["user_favorite_genres"]);
        Assert.Equal(["booking_id", "occurrence_date"], primaryKeys["refunds"]);
    }

    [Fact]
    public async Task Generic_crud_has_explicit_tracked_find_and_no_tracking_query()
    {
        await using var context = Fixture.CreateContext();
        var repository = new Repository<Branch>(context);
        var branch = new Branch { Name = "First" };
        await repository.AddAsync(branch);
        await context.SaveChangesAsync();
        Assert.Same(branch, await repository.GetByIdAsync([branch.Id]));
        var readOnly = await repository.Query().SingleAsync();
        Assert.NotSame(branch, readOnly);
        Assert.Equal(EntityState.Detached, context.Entry(readOnly).State);
        branch.Name = "Tracked update";
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        readOnly.Name = "Explicit update";
        repository.Update(readOnly);
        await context.SaveChangesAsync();
        Assert.Equal("Explicit update", (await repository.Query().SingleAsync()).Name);
        repository.Remove(readOnly);
        await repository.AddRangeAsync([new Branch { Name = "Second" }, new Branch { Name = "Third" }]);
        await context.SaveChangesAsync();
        Assert.Equal(2, await repository.Query().CountAsync());
        Assert.Null(await repository.GetByIdAsync([branch.Id]));
    }

    [Fact]
    public async Task Composite_key_find_uses_all_keys_in_model_order()
    {
        await using var context = Fixture.CreateContext();
        await TestData.SeedAsync(context);
        var branch = new Branch { Name = "Branch" };
        context.Add(branch);
        await context.SaveChangesAsync();
        var repository = new Repository<BranchLibrary>(context);
        var join = new BranchLibrary { BranchId = branch.Id, LibraryId = 1 };
        await repository.AddAsync(join);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        Assert.NotNull(await repository.GetByIdAsync([branch.Id, 1]));
    }

    [Fact]
    public async Task Rollback_and_disposal_undo_saved_and_pending_changes_and_allow_reuse()
    {
        await using var context = Fixture.CreateContext();
        await using var work = TestData.Work(context);
        await work.BeginTransactionAsync();
        context.Branches.Add(new Branch { Name = "Rolled back" });
        await work.SaveChangesAsync();
        context.Branches.Add(new Branch { Name = "Never saved" });
        await work.RollbackAsync();
        Assert.Empty(context.ChangeTracker.Entries());
        Assert.False(await context.Branches.AnyAsync());
        await work.BeginTransactionAsync();
        context.Branches.Add(new Branch { Name = "Committed" });
        await work.CommitAsync();
        Assert.Equal(1, await context.Branches.CountAsync());
        await using (var other = TestData.Work(context))
        {
            await other.BeginTransactionAsync();
            context.Branches.Add(new Branch { Name = "Disposed" });
            await other.SaveChangesAsync();
        }
        Assert.Equal(1, await context.Branches.CountAsync());
    }

    [Fact]
    public async Task Transaction_uses_read_committed_and_local_configured_timeout()
    {
        await using var context = Fixture.CreateContext();
        await using var work = TestData.Work(context, 321);
        await work.BeginTransactionAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => work.BeginTransactionAsync());
        Assert.Equal("read committed", await context.Database.SqlQueryRaw<string>(
            """SELECT current_setting('transaction_isolation') AS "Value" """).SingleAsync());
        Assert.Equal("321ms", await context.Database.SqlQueryRaw<string>(
            """SELECT current_setting('lock_timeout') AS "Value" """).SingleAsync());
        await work.RollbackAsync();
    }

    [Fact]
    public async Task Real_xmin_concurrency_failure_maps_to_conflict()
    {
        await using var first = Fixture.CreateContext();
        await TestData.SeedAsync(first);
        await using (var work = TestData.Work(first))
        {
            await work.BeginTransactionAsync();
            var reference = (await new ReferenceNumberRepository(first)
                .AllocateAsync([(TestData.Date, 1)]))[TestData.Date][0];
            first.Bookings.Add(TestData.Booking(reference));
            await work.CommitAsync();
        }
        first.ChangeTracker.Clear();
        var firstCopy = await first.Bookings.SingleAsync();
        await using var second = Fixture.CreateContext();
        var stale = await second.Bookings.SingleAsync();
        firstCopy.Remark = "First writer";
        await first.SaveChangesAsync();
        stale.Remark = "Second writer";
        var exception = await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());
        Assert.Equal("concurrent_update", DbExceptionMapper.Map(exception).Code);
        Assert.Equal(409, DbExceptionMapper.Map(exception).Status);
    }
}
