using LibraryBooking.Infrastructure.Entities;
using LibraryBooking.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.Extensions.Options;

namespace LibraryBooking.Infrastructure.Repositories;

public interface IBookLockRepository
{
    Task<IReadOnlyList<Book>> LockBooksAsync(
        IEnumerable<int> ids, bool skipLocked = false, CancellationToken cancellationToken = default);
}

public interface IRuleSetLockRepository
{
    Task<BookingRuleSet?> LockCurrentForShareAsync(CancellationToken cancellationToken = default);
}

public sealed class BookLockRepository(
    AppDbContext context, IOptions<BookingPersistenceOptions> options) : IBookLockRepository
{
    public async Task<IReadOnlyList<Book>> LockBooksAsync(
        IEnumerable<int> ids, bool skipLocked = false, CancellationToken cancellationToken = default)
    {
        LockState.RequireTransaction(context);
        var sorted = ids.Distinct().Order().ToArray();
        if (sorted.Any(id => id <= 0)) throw new ArgumentOutOfRangeException(nameof(ids));
        var batchSize = options.Value.LockBatchSize;
        if (batchSize <= 0) throw new InvalidOperationException("LockBatchSize must be positive.");

        var tracked = context.ChangeTracker.Entries<Book>().ToDictionary(entry => entry.Entity.Id);
        var result = new List<Book>(sorted.Length);
        foreach (var batch in sorted.Chunk(batchSize))
        {
            var rows = skipLocked
                ? await context.Books.FromSqlInterpolated(
                        $"SELECT b.*, b.xmin FROM books AS b WHERE b.id = ANY({batch}) ORDER BY b.id FOR UPDATE SKIP LOCKED")
                    .AsNoTracking().ToListAsync(cancellationToken)
                : await context.Books.FromSqlInterpolated(
                        $"SELECT b.*, b.xmin FROM books AS b WHERE b.id = ANY({batch}) ORDER BY b.id FOR UPDATE")
                    .AsNoTracking().ToListAsync(cancellationToken);
            foreach (var row in rows)
                result.Add(LockState.Refresh(context, row, tracked.GetValueOrDefault(row.Id)));
        }
        return result;
    }
}

public sealed class RuleSetLockRepository(AppDbContext context) : IRuleSetLockRepository
{
    public async Task<BookingRuleSet?> LockCurrentForShareAsync(CancellationToken cancellationToken = default)
    {
        LockState.RequireTransaction(context);
        while (true)
        {
            var rows = await context.BookingRuleSets.FromSqlRaw(
                    "SELECT * FROM booking_rule_sets WHERE is_current FOR SHARE")
                .AsNoTracking().ToListAsync(cancellationToken);
            if (rows.Count != 0)
            {
                var row = rows.Single();
                var tracked = context.ChangeTracker.Entries<BookingRuleSet>()
                    .SingleOrDefault(entry => entry.Entity.Id == row.Id);
                return LockState.Refresh(context, row, tracked);
            }
            // A version switch while this statement waited may hide the old row.
            // Read a fresh snapshot before deciding that no current version exists.
            if (!await context.BookingRuleSets.AnyAsync(row => row.IsCurrent, cancellationToken)) return null;
        }
    }
}

internal static class LockState
{
    internal static void RequireTransaction(AppDbContext context)
    {
        if (context.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Row locks require an existing transaction.");
    }

    internal static T Refresh<T>(AppDbContext context, T fresh, EntityEntry<T>? tracked) where T : class
    {
        if (tracked is null)
        {
            context.Attach(fresh);
            return fresh;
        }

        if (tracked.State != EntityState.Unchanged)
            throw new InvalidOperationException("Lock rows before modifying their tracked state.");
        tracked.CurrentValues.SetValues(fresh);
        tracked.OriginalValues.SetValues(fresh);
        return tracked.Entity;
    }
}
