using LibraryBooking.Domain.Common;
using LibraryBooking.Domain.Contracts;
using NodaTime;

namespace LibraryBooking.Domain.Scheduling;

public static class RuleValidator
{
    public static IReadOnlyList<ValidationError> Validate(
        AppointmentTime? time,
        ScheduleRule? schedule)
    {
        var errors = new List<ValidationError>();

        errors.AddRange(ValidateTimeStructure(time));
        var scheduleErrors = ValidateScheduleStructure(schedule);
        errors.AddRange(scheduleErrors);

        if (schedule is not null && scheduleErrors.Count == 0)
        {
            var expansion = Expander.ExpandRaw(schedule);
            if (expansion.IsFailure)
            {
                errors.AddRange(expansion.Errors);
            }
            else if (expansion.Value.Count == 0)
            {
                errors.Add(new ValidationError(
                    "expands_to_nothing",
                    "schedule",
                    "The schedule must expand to at least one date before removed dates are applied."));
            }
        }

        return errors.AsReadOnly();
    }

    internal static IReadOnlyList<ValidationError> ValidateTimeStructure(AppointmentTime? time)
    {
        var errors = new List<ValidationError>();
        if (time?.Start is null)
        {
            errors.Add(new ValidationError(
                "required",
                "time.start",
                "An appointment start time is required."));
        }

        if (time?.End is null)
        {
            errors.Add(new ValidationError(
                "required",
                "time.end",
                "An appointment end time is required."));
        }

        if (time?.Start is not { } start || time.End is not { } end)
        {
            return errors.AsReadOnly();
        }

        if (end == LocalTime.Midnight)
        {
            errors.Add(new ValidationError(
                "end_midnight_not_allowed",
                "time.end",
                "An appointment cannot end at midnight."));
        }

        if (end < start)
        {
            errors.Add(new ValidationError(
                "crosses_midnight",
                "time.end",
                "Overnight appointments are not allowed."));
        }
        else if (start >= end)
        {
            errors.Add(new ValidationError(
                "start_not_before_end",
                "time.start",
                "The start time must be before the end time."));
        }

        return errors.AsReadOnly();
    }

    internal static IReadOnlyList<ValidationError> ValidateScheduleStructure(ScheduleRule? schedule)
    {
        var errors = new List<ValidationError>();
        if (schedule is null)
        {
            errors.Add(new ValidationError(
                "required",
                "schedule",
                "A schedule is required."));
            return errors.AsReadOnly();
        }

        if (schedule.PeriodStart > schedule.PeriodEnd)
        {
            errors.Add(new ValidationError(
                "period_inverted",
                "period.start",
                "The period start must not be after the period end."));
        }

        if (!Enum.IsDefined(schedule.Type))
        {
            errors.Add(new ValidationError(
                "invalid_schedule_type",
                "schedule.type",
                "The schedule type is not supported."));
            return errors.AsReadOnly();
        }

        if (schedule.Type == ScheduleType.SingleDate)
        {
            if (schedule.PeriodStart != schedule.PeriodEnd)
            {
                errors.Add(new ValidationError(
                    "single_date_period",
                    "period.end",
                    "A single-date schedule must have matching period bounds."));
            }

            return errors.AsReadOnly();
        }

        if (schedule.Every is null)
        {
            errors.Add(new ValidationError(
                "required",
                "schedule.every",
                "A recurrence interval count is required."));
        }
        else if (schedule.Every < 1)
        {
            errors.Add(new ValidationError(
                "every_min_1",
                "schedule.every",
                "The recurrence interval count must be at least one.",
                new Dictionary<string, object?> { ["minimum"] = 1 }));
        }

        if (schedule.Interval is null)
        {
            errors.Add(new ValidationError(
                "required",
                "schedule.interval",
                "A recurrence interval is required."));
            return errors.AsReadOnly();
        }

        if (!Enum.IsDefined(schedule.Interval.Value))
        {
            errors.Add(new ValidationError(
                "invalid_recurrence_interval",
                "schedule.interval",
                "The recurrence interval is not supported."));
            return errors.AsReadOnly();
        }

        switch (schedule.Interval.Value)
        {
            case RecurrenceInterval.Weekly:
                ValidateWeekdays(schedule.Weekdays, errors);
                break;
            case RecurrenceInterval.Monthly:
                ValidateDayOfMonth(schedule.DayOfMonth, errors);
                break;
        }

        return errors.AsReadOnly();
    }

    private static void ValidateWeekdays(
        IReadOnlySet<IsoDayOfWeek>? weekdays,
        ICollection<ValidationError> errors)
    {
        if (weekdays is null || weekdays.Count == 0)
        {
            errors.Add(new ValidationError(
                "weekday_required",
                "schedule.weekdays",
                "At least one weekday is required for a weekly schedule."));
            return;
        }

        if (weekdays.Any(day => !Enum.IsDefined(day)))
        {
            errors.Add(new ValidationError(
                "weekday_invalid",
                "schedule.weekdays",
                "Weekly schedules must use ISO weekdays from Monday through Sunday."));
        }
    }

    private static void ValidateDayOfMonth(int? dayOfMonth, ICollection<ValidationError> errors)
    {
        if (dayOfMonth is null)
        {
            errors.Add(new ValidationError(
                "required",
                "schedule.dayOfMonth",
                "A day of month is required for a monthly schedule."));
        }
        else if (dayOfMonth is < 1 or > 31)
        {
            errors.Add(new ValidationError(
                "day_of_month_range",
                "schedule.dayOfMonth",
                "The day of month must be between 1 and 31.",
                new Dictionary<string, object?> { ["minimum"] = 1, ["maximum"] = 31 }));
        }
    }
}
