using LibraryBooking.Domain.Common;
using LibraryBooking.Domain.Contracts;
using LibraryBooking.Domain.Scheduling;
using NodaTime;

namespace LibraryBooking.Domain.Time;

public static class TemporalValidator
{
    public static IReadOnlyList<ValidationError> ValidateNotPast(
        AppointmentTime? time, ScheduleRule? schedule, DateTimeZone? zone, Instant now)
    {
        var occurrences = Resolve(time, schedule, zone);
        if (occurrences.IsFailure)
        {
            return occurrences.Errors;
        }

        return NotPastErrors(schedule!, zone!, occurrences.Value, now);
    }

    public static Result<IReadOnlyList<DeadlineViolation>> FindInsideDeadline(
        int bookId, IReadOnlyList<Occurrence>? occurrences, int deadlineMinutes, Instant now)
    {
        if (occurrences is null)
        {
            return Result<IReadOnlyList<DeadlineViolation>>.Failure(
                [new ValidationError("required", "occurrences", "Requested occurrences are required.")]);
        }

        var errors = new List<ValidationError>();
        // Validate even an empty reservation set.
        if (deadlineMinutes < 0)
        {
            return Result<IReadOnlyList<DeadlineViolation>>.Failure(
                [new ValidationError("deadline_negative", "cancellationDeadlineMinutes", "The cancellation deadline cannot be negative.")]);
        }

        var violations = new List<DeadlineViolation>();
        foreach (var occurrence in occurrences)
        {
            if (occurrence is null)
            {
                errors.Add(new ValidationError("required", "occurrences", "Requested occurrences cannot contain null values."));
                continue;
            }

            var timeErrors = RuleValidator.ValidateTimeStructure(new AppointmentTime(occurrence.Start, occurrence.End));
            if (timeErrors.Count > 0)
            {
                errors.AddRange(timeErrors);
                continue;
            }

            var deadline = DeadlineCalculator.Deadline(occurrence.StartUtc, deadlineMinutes);
            if (deadline.IsFailure)
            {
                errors.AddRange(deadline.Errors);
            }
            else if (now >= deadline.Value)
            {
                violations.Add(new DeadlineViolation(bookId, occurrence.Date, occurrence.Start, occurrence.End, deadline.Value));
            }
        }

        return errors.Count > 0
            ? Result<IReadOnlyList<DeadlineViolation>>.Failure(errors)
            : Result<IReadOnlyList<DeadlineViolation>>.Success(Array.AsReadOnly(
                violations.OrderBy(item => item.Date).ThenBy(item => item.StartTime).ToArray()));
    }

    public static Result<IReadOnlyList<Occurrence>> ValidateCreate(
        int bookId, AppointmentTime? time, ScheduleRule? schedule, DateTimeZone? zone,
        int deadlineMinutes, Instant now)
    {
        var occurrences = Resolve(time, schedule, zone);
        if (occurrences.IsFailure)
        {
            return occurrences;
        }

        var errors = NotPastErrors(schedule!, zone!, occurrences.Value, now).ToList();
        errors.AddRange(DeadlineErrors(bookId, occurrences.Value, deadlineMinutes, now));
        return errors.Count > 0
            ? Result<IReadOnlyList<Occurrence>>.Failure(errors)
            : occurrences;
    }

    // M6 supplies only newly reserved (date,time) pairs, excluding unchanged,
    // frozen and split/moved charged dates. This helper makes no edit/split policy.
    public static Result<IReadOnlyList<Occurrence>> ValidateNewlyReserved(
        int bookId, IReadOnlyList<Occurrence>? occurrences, int snapshotDeadlineMinutes, Instant now)
    {
        var errors = DeadlineErrors(bookId, occurrences, snapshotDeadlineMinutes, now).ToList();
        if (occurrences is not null && occurrences.All(item => item is not null))
        {
            errors.AddRange(PastErrors(occurrences, now));
        }

        return errors.Count > 0
            ? Result<IReadOnlyList<Occurrence>>.Failure(errors)
            : Result<IReadOnlyList<Occurrence>>.Success(Array.AsReadOnly(occurrences!.ToArray()));
    }

    private static IReadOnlyList<ValidationError> DeadlineErrors(
        int bookId, IReadOnlyList<Occurrence>? occurrences, int minutes, Instant now)
    {
        var violations = FindInsideDeadline(bookId, occurrences, minutes, now);
        if (violations.IsFailure)
        {
            return violations.Errors;
        }

        return violations.Value.Count == 0
            ? Array.Empty<ValidationError>()
            : [new ValidationError(
                "inside_cancellation_deadline", "dates", "Choose occurrences outside the cancellation deadline.",
                new Dictionary<string, object?> { ["dates"] = violations.Value })];
    }

    private static IReadOnlyList<ValidationError> PastErrors(IReadOnlyList<Occurrence> occurrences, Instant now)
    {
        var dates = occurrences.Where(item => item.StartUtc <= now).Select(item => item.Date).Distinct().Order().ToArray();
        return dates.Length == 0
            ? Array.Empty<ValidationError>()
            : [new ValidationError(
                "time_in_past", "time.start", "Every newly reserved occurrence must start after now.",
                new Dictionary<string, object?> { ["dates"] = Array.AsReadOnly(dates) })];
    }

    private static IReadOnlyList<ValidationError> NotPastErrors(
        ScheduleRule schedule, DateTimeZone zone, IReadOnlyList<Occurrence> occurrences, Instant now)
    {
        var errors = new List<ValidationError>();
        if (schedule.PeriodStart < OwnerCalendar.Today(now, zone))
        {
            errors.Add(new ValidationError(
                "date_in_past", schedule.Type == ScheduleType.SingleDate ? "date" : "period.start",
                "The requested date cannot be before today in the owner time zone."));
        }

        errors.AddRange(PastErrors(occurrences, now));
        return errors.AsReadOnly();
    }

    private static Result<IReadOnlyList<Occurrence>> Resolve(
        AppointmentTime? time, ScheduleRule? schedule, DateTimeZone? zone)
    {
        var errors = RuleValidator.Validate(time, schedule).ToList();
        if (zone is null)
        {
            errors.Add(new ValidationError("required", "zone", "The booking owner time zone is required."));
        }

        if (errors.Count > 0)
        {
            return Result<IReadOnlyList<Occurrence>>.Failure(errors);
        }

        var occurrences = new List<Occurrence>();
        foreach (var date in Expander.ExpandRaw(schedule).Value)
        {
            var occurrence = OccurrenceClock.Resolve(date, time, zone);
            if (occurrence.IsFailure)
            {
                errors.AddRange(occurrence.Errors);
            }
            else
            {
                occurrences.Add(occurrence.Value);
            }
        }

        return errors.Count > 0
            ? Result<IReadOnlyList<Occurrence>>.Failure(errors)
            : Result<IReadOnlyList<Occurrence>>.Success(occurrences.AsReadOnly());
    }
}
