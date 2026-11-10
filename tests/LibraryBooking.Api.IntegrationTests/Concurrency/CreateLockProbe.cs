using System.Collections.Concurrent;
using System.Data.Common;

using Microsoft.EntityFrameworkCore.Diagnostics;

using Npgsql;

namespace LibraryBooking.Api.IntegrationTests.Concurrency;

internal enum CreatePause { BookLock, RuleLock, BookingInsert, None }

internal sealed class CreateLockProbe(CreatePause pause) : DbCommandInterceptor
{
    internal sealed record Attempt(int Pid, Guid ContextId, int[] BookIds, string Sql);

    private readonly ConcurrentQueue<Attempt> _attempts = new();
    private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<int> _paused = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _claimed;

    internal IReadOnlyList<Attempt> Attempts => _attempts.ToArray();
    internal Task<int> Paused => _paused.Task;
    internal void Release() => _release.TrySetResult();

    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default)
    {
        if (IsBookLock(command))
            _attempts.Enqueue(new Attempt(((NpgsqlConnection)command.Connection!).ProcessID,
                eventData.Context!.ContextId.InstanceId,
                Assert.IsType<int[]>(command.Parameters[0].Value).ToArray(), command.CommandText));
        if (pause == CreatePause.BookingInsert &&
            command.CommandText.Contains("INSERT INTO bookings", StringComparison.Ordinal))
            await PauseAsync(command, cancellationToken);
        return result;
    }

    public override async ValueTask<DbDataReader> ReaderExecutedAsync(
        DbCommand command, CommandExecutedEventData eventData, DbDataReader result,
        CancellationToken cancellationToken = default)
    {
        // The real PostgreSQL command has completed: this transaction already owns the row lock.
        if ((pause == CreatePause.BookLock && IsBookLock(command)) ||
            (pause == CreatePause.RuleLock &&
             command.CommandText.Contains("FROM booking_rule_sets WHERE is_current FOR SHARE",
                 StringComparison.Ordinal)))
            await PauseAsync(command, cancellationToken);
        return result;
    }

    private async Task PauseAsync(DbCommand command, CancellationToken cancellationToken)
    {
        if (Interlocked.CompareExchange(ref _claimed, 1, 0) != 0) return;
        _paused.TrySetResult(((NpgsqlConnection)command.Connection!).ProcessID);
        await _release.Task.WaitAsync(TimeSpan.FromSeconds(20), cancellationToken);
    }

    private static bool IsBookLock(DbCommand command) =>
        command.CommandText.Contains("FROM books WHERE id = ANY", StringComparison.Ordinal) &&
        command.CommandText.Contains("FOR UPDATE", StringComparison.Ordinal);
}