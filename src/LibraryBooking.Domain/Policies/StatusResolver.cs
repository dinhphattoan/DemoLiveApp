using LibraryBooking.Domain.Common;
using LibraryBooking.Domain.Contracts;
using LibraryBooking.Domain.Scheduling;
using LibraryBooking.Domain.Time;
using NodaTime;

namespace LibraryBooking.Domain.Policies;

public static class StatusResolver
{
    public static Result<BookingStatus> Resolve(BookingState? state, Instant now)
    {
        if (state is null)
        {
            return Result<BookingStatus>.Failure(
                [new ValidationError("required", "booking", "A booking is required.")]);
        }

        var occurrences = Expander.Occurrences(state);
        if (occurrences.IsFailure)
        {
            return Result<BookingStatus>.Failure(occurrences.Errors);
        }

        if (occurrences.Value.Any(occurrence => occurrence.EndUtc > now))
        {
            return Result<BookingStatus>.Success(BookingStatus.Active);
        }

        if (state.CancelledAt is not null)
        {
            return Result<BookingStatus>.Success(BookingStatus.Cancelled);
        }

        var outcomesByDate = state.Outcomes.ToDictionary(outcome => outcome.Date);
        var held = occurrences.Value
            .Where(occurrence => occurrence.StartUtc <= now &&
                !state.RemovedDates.Contains(occurrence.Date) &&
                (!outcomesByDate.TryGetValue(occurrence.Date, out var outcome) ||
                    outcome.CancelledAt is null))
            .ToArray();

        if (held.Length > 0 &&
            held.All(occurrence =>
                outcomesByDate.TryGetValue(occurrence.Date, out var outcome) &&
                outcome.ReturnedAt is not null))
        {
            return Result<BookingStatus>.Success(BookingStatus.Returned);
        }

        var raw = Expander.ExpandRaw(state.Schedule);
        if (raw.IsFailure)
        {
            return Result<BookingStatus>.Failure(raw.Errors);
        }

        if (held.Length == 0 && raw.Value.Count > 0)
        {
            var lastDate = raw.Value[^1];
            var lastEnd = OccurrenceClock.End(lastDate, state.Time.End!.Value, state.Zone);
            if (lastEnd <= now)
            {
                return Result<BookingStatus>.Success(BookingStatus.Cancelled);
            }
        }

        return Result<BookingStatus>.Success(BookingStatus.Active);
    }
}
