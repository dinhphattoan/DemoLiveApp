using System.Data;
using System.Globalization;
using LibraryBooking.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;

namespace LibraryBooking.Infrastructure.Repositories;

public interface IUnitOfWork : IAsyncDisposable
{
    Task BeginTransactionAsync(CancellationToken cancellationToken = default);
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
    Task CommitAsync(CancellationToken cancellationToken = default);
    Task RollbackAsync(CancellationToken cancellationToken = default);
}

public sealed class UnitOfWork(
    AppDbContext context, IOptions<BookingPersistenceOptions> options) : IUnitOfWork
{
    private IDbContextTransaction? _transaction;

    public async Task BeginTransactionAsync(CancellationToken cancellationToken = default)
    {
        if (_transaction is not null || context.Database.CurrentTransaction is not null)
            throw new InvalidOperationException("A transaction is already active.");

        _transaction = await context.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        try
        {
            var timeout = options.Value.LockTimeoutMs.ToString(CultureInfo.InvariantCulture) + "ms";
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT set_config('lock_timeout', {timeout}, true)", cancellationToken);
        }
        catch
        {
            await RollbackAsync(CancellationToken.None);
            throw;
        }
    }

    public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) =>
        context.SaveChangesAsync(cancellationToken);

    public async Task CommitAsync(CancellationToken cancellationToken = default)
    {
        RequireTransaction();
        try
        {
            await SaveChangesAsync(cancellationToken);
            await _transaction!.CommitAsync(cancellationToken);
            await _transaction.DisposeAsync();
            _transaction = null;
        }
        catch
        {
            await RollbackAsync(CancellationToken.None);
            throw;
        }
    }

    public async Task RollbackAsync(CancellationToken cancellationToken = default)
    {
        if (_transaction is null) return;
        try
        {
            if (context.Database.CurrentTransaction == _transaction)
                await _transaction.RollbackAsync(cancellationToken);
        }
        finally
        {
            await _transaction.DisposeAsync();
            _transaction = null;
            context.ChangeTracker.Clear();
        }
    }

    public async ValueTask DisposeAsync() => await RollbackAsync();

    private void RequireTransaction()
    {
        if (_transaction is null || context.Database.CurrentTransaction != _transaction)
            throw new InvalidOperationException("Begin a unit-of-work transaction first.");
    }
}
