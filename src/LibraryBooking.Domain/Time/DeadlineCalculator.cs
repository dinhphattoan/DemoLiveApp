using LibraryBooking.Domain.Common;
using NodaTime;

namespace LibraryBooking.Domain.Time;

public static class DeadlineCalculator
{
    public static Result<Instant> Deadline(Instant startUtc, int minutes)
    {
        if (minutes < 0)
        {
            return Result<Instant>.Failure(
                [new ValidationError("deadline_negative", "cancellationDeadlineMinutes", "The cancellation deadline cannot be negative.")]);
        }

        try
        {
            return Result<Instant>.Success(startUtc - Duration.FromMinutes(minutes));
        }
        catch (Exception exception) when (exception is ArgumentOutOfRangeException or OverflowException)
        {
            return Result<Instant>.Failure(
                [new ValidationError("deadline_out_of_range", "cancellationDeadlineMinutes", "The deadline is outside the supported instant range.")]);
        }
    }
}
