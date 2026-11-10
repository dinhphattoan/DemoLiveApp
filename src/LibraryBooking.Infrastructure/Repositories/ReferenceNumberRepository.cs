using LibraryBooking.Domain.References;
using LibraryBooking.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using NodaTime;
using Npgsql;

namespace LibraryBooking.Infrastructure.Repositories;

public interface IReferenceNumberRepository
{
    // One global counter per owner-zone calendar date, not per user.
    Task<IReadOnlyDictionary<LocalDate, IReadOnlyList<string>>> AllocateAsync(
        IReadOnlyList<(LocalDate date, int count)> requests, CancellationToken cancellationToken = default);
}

public sealed class SequenceExhaustedException() : Exception("The daily reference sequence is exhausted.");

public sealed class ReferenceNumberRepository(AppDbContext context) : IReferenceNumberRepository
{
    public async Task<IReadOnlyDictionary<LocalDate, IReadOnlyList<string>>> AllocateAsync(
        IReadOnlyList<(LocalDate date, int count)> requests, CancellationToken cancellationToken = default)
    {
        LockState.RequireTransaction(context);
        foreach (var (date, count) in requests)
        {
            if (count <= 0 || !ReferenceNumberFormat.Format(date, 1).IsSuccess)
                throw new ArgumentOutOfRangeException(nameof(requests), "Use positive counts and valid ISO reference dates.");
        }
        var groups = requests.GroupBy(request => request.date)
            .OrderBy(group => group.Key)
            .Select(group => (date: group.Key, count: group.Sum(request => (long)request.count))).ToArray();
        var result = new Dictionary<LocalDate, IReadOnlyList<string>>();
        try
        {
            foreach (var (date, count) in groups)
            {
                if (count > 99999) throw new SequenceExhaustedException();
                await using var command = context.Database.GetDbConnection().CreateCommand();
                command.Transaction = context.Database.CurrentTransaction!.GetDbTransaction();
                command.CommandText = """
                    INSERT INTO booking_reference_sequences(seq_date, last_value) VALUES (@date, @count)
                    ON CONFLICT (seq_date) DO UPDATE
                    SET last_value = booking_reference_sequences.last_value + EXCLUDED.last_value
                    WHERE booking_reference_sequences.last_value <= 99999 - EXCLUDED.last_value
                    RETURNING last_value
                    """;
                command.Parameters.Add(new NpgsqlParameter<LocalDate>("date", date));
                command.Parameters.Add(new NpgsqlParameter<int>("count", (int)count));
                var value = await command.ExecuteScalarAsync(cancellationToken);
                if (value is not int last) throw new SequenceExhaustedException();
                result[date] = Enumerable.Range(last - (int)count + 1, (int)count)
                    .Select(counter => ReferenceNumberFormat.Format(date, counter).Value!).ToArray();
                // Raw SQL must not leave a previously tracked counter stale.
                foreach (var entry in context.ChangeTracker.Entries<Entities.BookingReferenceSequence>()
                             .Where(entry => entry.Entity.SeqDate == date).ToArray())
                    await entry.ReloadAsync(cancellationToken);
            }
            return result;
        }
        catch
        {
            await context.Database.RollbackTransactionAsync(CancellationToken.None);
            context.ChangeTracker.Clear();
            throw;
        }
    }
}
