using LibraryBooking.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LibraryBooking.Api.Infrastructure;

public sealed record ApiError(int Status, string Code, string Title);

public static class DbExceptionMapper
{
    public static ApiError Map(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is SequenceExhaustedException)
                return new(409, "sequence_exhausted", "The daily reference sequence is exhausted.");
            if (current is DbUpdateConcurrencyException)
                return new(409, "concurrent_update", "The resource changed. Retry the request.");
            if (current is PostgresException postgres)
                return postgres.SqlState switch
                {
                    PostgresErrorCodes.LockNotAvailable => new(409, "lock_timeout", "The resource is busy. Retry the request."),
                    PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.SerializationFailure =>
                        new(409, "deadlock", "A concurrent transaction interrupted the request. Retry the request."),
                    PostgresErrorCodes.UniqueViolation => new(409, "concurrent_update", "The resource already exists or changed."),
                    _ => new(500, "internal_error", "An unexpected error occurred.")
                };
        }
        return new(500, "internal_error", "An unexpected error occurred.");
    }
}
