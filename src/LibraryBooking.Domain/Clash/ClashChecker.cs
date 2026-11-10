using LibraryBooking.Domain.Common;
using LibraryBooking.Domain.Contracts;
using LibraryBooking.Domain.Scheduling;
using NodaTime;

namespace LibraryBooking.Domain.Clash;

public static class ClashChecker
{
    public static Result<IReadOnlyList<Conflict>> FindConflicts(
        ClashRequest? request,
        IEnumerable<BookingState>? existing,
        Instant now,
        long? excludeId = null)
    {
        if (request is null)
        {
            return Failure("required", "request", "A clash request is required.");
        }

        var errors = RuleValidator.ValidateTimeStructure(request.Time).ToList();
        if (request.RequestedDates is null || request.RequestedDates.Count == 0)
        {
            errors.Add(new ValidationError(
                "required", "requestedDates", "At least one requested date is required."));
        }

        if (errors.Count > 0)
        {
            return Result<IReadOnlyList<Conflict>>.Failure(errors);
        }

        var dates = request.RequestedDates!;
        return Find(request.BookId, new DateInterval(dates.Min(), dates.Max()),
            window => Result<IReadOnlyList<RequestedDate>>.Success(dates
                .Where(date => window.Contains(date))
                .Select(date => new RequestedDate(date, request.Time)).ToArray()),
            existing, now, excludeId);
    }

    public static Result<IReadOnlyList<Conflict>> FindConflicts(
        BookingState? request,
        IEnumerable<BookingState>? existing,
        Instant now,
        long? excludeId = null)
    {
        if (request is null)
        {
            return Failure("required", "request", "A clash request is required.");
        }

        var errors = RuleValidator.Validate(request.Time, request.Schedule);
        if (errors.Count > 0)
        {
            return Result<IReadOnlyList<Conflict>>.Failure(errors);
        }

        var stateErrors = ValidateState(request);
        if (stateErrors.Count > 0)
        {
            return Result<IReadOnlyList<Conflict>>.Failure(stateErrors);
        }

        return Find(request.BookId, Coverage(request, null), window =>
        {
            var occurrences = Expander.Occurrences(request, window);
            return occurrences.IsFailure
                ? Result<IReadOnlyList<RequestedDate>>.Failure(occurrences.Errors)
                : Result<IReadOnlyList<RequestedDate>>.Success(occurrences.Value
                    .Select(o => new RequestedDate(o.Date, new AppointmentTime(o.Start, o.End))).ToArray());
        }, existing, now, excludeId);
    }

    private static Result<IReadOnlyList<Conflict>> Find(
        int bookId,
        DateInterval requestPeriod,
        Func<DateInterval, Result<IReadOnlyList<RequestedDate>>> expandRequest,
        IEnumerable<BookingState>? existing,
        Instant now,
        long? excludeId)
    {
        if (existing is null)
        {
            return Failure("required", "existing", "Existing bookings are required.");
        }

        var conflicts = new List<Conflict>();
        foreach (var other in existing)
        {
            if (other is null)
            {
                return Failure("required", "existing", "Existing bookings cannot contain null values.");
            }

            if (other.BookId != bookId || other.Status != BookingStatus.Active || other.Id == excludeId)
            {
                continue;
            }

            var errors = RuleValidator.ValidateTimeStructure(other.Time)
                .Concat(RuleValidator.ValidateScheduleStructure(other.Schedule)).ToArray();
            if (errors.Length > 0)
            {
                return Result<IReadOnlyList<Conflict>>.Failure(errors);
            }

            var stateErrors = ValidateState(other);
            if (stateErrors.Count > 0)
            {
                return Result<IReadOnlyList<Conflict>>.Failure(stateErrors);
            }

            var otherPeriod = Coverage(other, now);
            if (!Filters.PeriodOverlap(requestPeriod, otherPeriod))
            {
                continue;
            }

            var window = new DateInterval(
                requestPeriod.Start > otherPeriod.Start ? requestPeriod.Start : otherPeriod.Start,
                requestPeriod.End < otherPeriod.End ? requestPeriod.End : otherPeriod.End);
            var requestExpansion = expandRequest(window);
            if (requestExpansion.IsFailure)
            {
                return Result<IReadOnlyList<Conflict>>.Failure(requestExpansion.Errors);
            }

            var requested = requestExpansion.Value;
            var requestedByDate = requested.ToDictionary(r => r.Date, r => r.Time);
            var rulePasses = Filters.PeriodOverlap(
                    window, new DateInterval(other.Schedule.PeriodStart, other.Schedule.PeriodEnd)) &&
                requested.Any(r => Filters.TimeOverlap(r.Time, other.Time));

            if (rulePasses)
            {
                // Expander clips generated dates, not the rule's original recurrence anchor.
                var expansion = Expander.Occurrences(other, window);
                if (expansion.IsFailure)
                {
                    return Result<IReadOnlyList<Conflict>>.Failure(expansion.Errors);
                }

                foreach (var occurrence in expansion.Value.Where(o => !o.Frozen))
                {
                    AddConflict(occurrence.Date, occurrence.Start, occurrence.End);
                }
            }

            // Frozen occurrences can be outside the edited rule's period and time.
            foreach (var outcome in other.Outcomes.Where(o =>
                         o.Frozen && o.MovedToBookingId is null && o.EndUtc > now))
            {
                AddConflict(outcome.Date, outcome.StartTime, outcome.EndTime);
            }

            void AddConflict(LocalDate date, LocalTime start, LocalTime end)
            {
                if (requestedByDate.TryGetValue(date, out var time) &&
                    Filters.TimeOverlap(time, new AppointmentTime(start, end)))
                {
                    conflicts.Add(new Conflict(
                        bookId, date, start, end, other.Id,
                        other.ReferenceNumber, other.OwnerName));
                }
            }
        }

        return Result<IReadOnlyList<Conflict>>.Success(Array.AsReadOnly(
            conflicts.OrderBy(c => c.Date)
                .ThenBy(c => c.OtherReferenceNumber, StringComparer.Ordinal)
                .ThenBy(c => c.OtherBookingId)
                .ThenBy(c => c.Start)
                .ThenBy(c => c.End)
                .ToArray()));
    }

    private static Result<IReadOnlyList<Conflict>> Failure(string code, string field, string message) =>
        Result<IReadOnlyList<Conflict>>.Failure([new ValidationError(code, field, message)]);

    private static DateInterval Coverage(BookingState state, Instant? now)
    {
        var dates = state.Outcomes.Where(o => o.Frozen && o.MovedToBookingId is null &&
                (now is null || o.EndUtc > now.Value)).Select(o => o.Date)
            .Append(state.Schedule.PeriodStart).Append(state.Schedule.PeriodEnd).ToArray();
        return new DateInterval(dates.Min(), dates.Max());
    }

    private static IReadOnlyList<ValidationError> ValidateState(BookingState state)
    {
        var errors = new List<ValidationError>();
        if (state.Zone is null)
        {
            errors.Add(new ValidationError("required", "zone", "A booking time zone is required."));
        }

        if (state.RemovedDates is null)
        {
            errors.Add(new ValidationError("required", "removedDates", "Removed dates are required."));
        }

        if (state.Outcomes is null || state.Outcomes.Any(o => o is null))
        {
            errors.Add(new ValidationError("required", "outcomes", "Occurrence outcomes are required and cannot contain null values."));
        }
        else if (state.Outcomes.GroupBy(o => o.Date).Any(group => group.Count() > 1))
        {
            errors.Add(new ValidationError("duplicate_outcome_date", "outcomes", "There can be only one occurrence outcome per date."));
        }

        return errors.AsReadOnly();
    }

    private sealed record RequestedDate(LocalDate Date, AppointmentTime Time);
}
