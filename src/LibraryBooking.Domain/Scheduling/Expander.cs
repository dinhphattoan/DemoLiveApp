using LibraryBooking.Domain.Common;
using LibraryBooking.Domain.Contracts;
using LibraryBooking.Domain.Time;
using NodaTime;

namespace LibraryBooking.Domain.Scheduling;

public static class Expander
{
    public static Result<IReadOnlyList<LocalDate>> ExpandRaw(
        ScheduleRule? schedule,
        DateInterval? window = null)
    {
        var validationErrors = RuleValidator.ValidateScheduleStructure(schedule);
        if (validationErrors.Count > 0)
        {
            return Result<IReadOnlyList<LocalDate>>.Failure(validationErrors);
        }

        if (schedule is null)
        {
            return Result<IReadOnlyList<LocalDate>>.Failure(
                [new ValidationError("required", "schedule", "A schedule is required.")]);
        }

        var start = schedule.PeriodStart;
        var end = schedule.PeriodEnd;
        if (window is { } bounds)
        {
            start = Max(start, bounds.Start);
            end = Min(end, bounds.End);
        }

        if (start > end)
        {
            return Result<IReadOnlyList<LocalDate>>.Success(Array.Empty<LocalDate>());
        }

        try
        {
            IReadOnlyList<LocalDate> dates = schedule.Type switch
            {
                ScheduleType.SingleDate => new[] { schedule.PeriodStart },
                ScheduleType.Recurrence => schedule.Interval switch
                {
                    RecurrenceInterval.Daily => ExpandDaily(schedule, start, end),
                    RecurrenceInterval.Weekly => ExpandWeekly(schedule, start, end),
                    RecurrenceInterval.Monthly => ExpandMonthly(schedule, start, end),
                    _ => Array.Empty<LocalDate>()
                },
                _ => Array.Empty<LocalDate>()
            };

            return Result<IReadOnlyList<LocalDate>>.Success(Array.AsReadOnly(dates.ToArray()));
        }
        catch (ArgumentOutOfRangeException)
        {
            return Result<IReadOnlyList<LocalDate>>.Failure(
                [new ValidationError(
                    "date_out_of_range",
                    "period",
                    "The schedule cannot be expanded within the supported date range.")]);
        }
        catch (OverflowException)
        {
            return Result<IReadOnlyList<LocalDate>>.Failure(
                [new ValidationError(
                    "date_out_of_range",
                    "period",
                    "The schedule cannot be expanded within the supported date range.")]);
        }
    }

    public static Result<IReadOnlyList<LocalDate>> Generated(
        BookingState? state,
        DateInterval? window = null,
        IReadOnlySet<LocalDate>? pendingMovedDates = null)
    {
        if (state is null)
        {
            return Result<IReadOnlyList<LocalDate>>.Failure(
                [new ValidationError("required", "booking", "A booking is required.")]);
        }

        if (state.RemovedDates is null || state.Outcomes is null)
        {
            return Result<IReadOnlyList<LocalDate>>.Failure(
                [new ValidationError(
                    "required",
                    "booking",
                    "Removed dates and occurrence outcomes are required.")]);
        }

        var expansion = ExpandRaw(state.Schedule, window);
        if (expansion.IsFailure)
        {
            return Result<IReadOnlyList<LocalDate>>.Failure(expansion.Errors);
        }

        var frozenDates = new HashSet<LocalDate>();
        var movedDates = new HashSet<LocalDate>();
        foreach (var outcome in state.Outcomes)
        {
            if (outcome is null)
            {
                return Result<IReadOnlyList<LocalDate>>.Failure(
                    [new ValidationError(
                        "invalid_outcome",
                        "outcomes",
                        "Occurrence outcomes cannot contain null values.")]);
            }

            if (outcome.Frozen)
            {
                frozenDates.Add(outcome.Date);
            }

            if (outcome.MovedToBookingId is not null)
            {
                movedDates.Add(outcome.Date);
            }
        }

        if (pendingMovedDates is not null)
        {
            movedDates.UnionWith(pendingMovedDates);
        }

        if (state.EffectiveFrom is null)
        {
            return Result<IReadOnlyList<LocalDate>>.Success(Array.AsReadOnly(
                expansion.Value
                    .Where(date =>
                        !state.RemovedDates.Contains(date) &&
                        !frozenDates.Contains(date) &&
                        !movedDates.Contains(date))
                    .ToArray()));
        }

        if (state.Time?.Start is not { } startTime)
        {
            return Result<IReadOnlyList<LocalDate>>.Failure(
                [new ValidationError("required", "time.start", "An appointment start time is required.")]);
        }

        if (state.Zone is null)
        {
            return Result<IReadOnlyList<LocalDate>>.Failure(
                [new ValidationError("required", "zone", "The booking owner time zone is required.")]);
        }

        var generated = new List<LocalDate>();
        foreach (var date in expansion.Value)
        {
            if (state.RemovedDates.Contains(date) ||
                frozenDates.Contains(date) ||
                movedDates.Contains(date))
            {
                continue;
            }

            var startInstant = OccurrenceClock.Start(date, startTime, state.Zone);
            if (startInstant >= state.EffectiveFrom.Value)
            {
                generated.Add(date);
            }
        }

        return Result<IReadOnlyList<LocalDate>>.Success(Array.AsReadOnly(generated.ToArray()));
    }

    public static Result<IReadOnlyList<Occurrence>> Occurrences(
        BookingState? state,
        DateInterval? window = null,
        IReadOnlySet<LocalDate>? pendingMovedDates = null)
    {
        if (state is null)
        {
            return Result<IReadOnlyList<Occurrence>>.Failure(
                [new ValidationError("required", "booking", "A booking is required.")]);
        }

        var timeErrors = RuleValidator.ValidateTimeStructure(state.Time);
        if (timeErrors.Count > 0)
        {
            return Result<IReadOnlyList<Occurrence>>.Failure(timeErrors);
        }

        if (state.Zone is null)
        {
            return Result<IReadOnlyList<Occurrence>>.Failure(
                [new ValidationError("required", "zone", "The booking owner time zone is required.")]);
        }

        if (state.Outcomes is null)
        {
            return Result<IReadOnlyList<Occurrence>>.Failure(
                [new ValidationError("required", "outcomes", "Occurrence outcomes are required.")]);
        }

        var duplicateOutcomeDate = state.Outcomes
            .Where(outcome => outcome is not null)
            .GroupBy(outcome => outcome.Date)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicateOutcomeDate is not null)
        {
            return Result<IReadOnlyList<Occurrence>>.Failure(
                [new ValidationError(
                    "duplicate_outcome_date",
                    "outcomes",
                    "There can be only one occurrence outcome per date.")]);
        }

        var generated = Generated(state, window, pendingMovedDates);
        if (generated.IsFailure)
        {
            return Result<IReadOnlyList<Occurrence>>.Failure(generated.Errors);
        }

        var start = state.Time.Start!.Value;
        var end = state.Time.End!.Value;
        var occurrences = new List<Occurrence>(generated.Value.Count + state.Outcomes.Count);
        foreach (var date in generated.Value)
        {
            occurrences.Add(new Occurrence(
                date,
                start,
                end,
                OccurrenceClock.Start(date, start, state.Zone),
                OccurrenceClock.End(date, end, state.Zone),
                Frozen: false));
        }

        foreach (var outcome in state.Outcomes)
        {
            if (outcome is null || !outcome.Frozen || outcome.MovedToBookingId is not null)
            {
                continue;
            }

            if (window is { } bounds && (outcome.Date < bounds.Start || outcome.Date > bounds.End))
            {
                continue;
            }

            occurrences.Add(new Occurrence(
                outcome.Date,
                outcome.StartTime,
                outcome.EndTime,
                outcome.StartUtc,
                outcome.EndUtc,
                Frozen: true));
        }

        return Result<IReadOnlyList<Occurrence>>.Success(Array.AsReadOnly(
            occurrences.OrderBy(occurrence => occurrence.Date).ToArray()));
    }

    private static IReadOnlyList<LocalDate> ExpandDaily(
        ScheduleRule schedule,
        LocalDate start,
        LocalDate end)
    {
        var every = schedule.Every!.Value;
        var daysFromAnchor = Period.Between(schedule.PeriodStart, start, PeriodUnits.Days).Days;
        var remainder = daysFromAnchor % every;
        var firstOffset = remainder == 0 ? 0 : every - remainder;
        var daysInWindow = Period.Between(start, end, PeriodUnits.Days).Days;
        if (firstOffset > daysInWindow)
        {
            return Array.Empty<LocalDate>();
        }

        var dates = new List<LocalDate>();
        var current = start.PlusDays(firstOffset);
        while (true)
        {
            dates.Add(current);
            var remainingDays = Period.Between(current, end, PeriodUnits.Days).Days;
            if (every > remainingDays)
            {
                break;
            }

            current = current.PlusDays(every);
        }

        return dates;
    }

    private static IReadOnlyList<LocalDate> ExpandWeekly(
        ScheduleRule schedule,
        LocalDate start,
        LocalDate end)
    {
        var every = schedule.Every!.Value;
        var weekdays = schedule.Weekdays!;
        var dates = new List<LocalDate>();
        var current = start;

        while (true)
        {
            var daysFromPeriodStart = (long)Period
                .Between(schedule.PeriodStart, current, PeriodUnits.Days)
                .Days;
            var daysFromWeekZeroMonday = daysFromPeriodStart + (int)schedule.PeriodStart.DayOfWeek - 1;
            var weekIndex = daysFromWeekZeroMonday / 7;
            if (weekIndex % every == 0 && weekdays.Contains(current.DayOfWeek))
            {
                dates.Add(current);
            }

            if (current == end)
            {
                break;
            }

            current = current.PlusDays(1);
        }

        return dates;
    }

    private static IReadOnlyList<LocalDate> ExpandMonthly(
        ScheduleRule schedule,
        LocalDate start,
        LocalDate end)
    {
        var every = schedule.Every!.Value;
        var dayOfMonth = schedule.DayOfMonth!.Value;
        var firstMonthIndex = MonthIndex(schedule.PeriodStart, start);
        var lastMonthIndex = MonthIndex(schedule.PeriodStart, end);
        var firstAlignedIndex = ((long)firstMonthIndex + every - 1) / every * every;
        if (firstAlignedIndex > lastMonthIndex)
        {
            return Array.Empty<LocalDate>();
        }

        var dates = new List<LocalDate>();
        for (var monthIndex = firstAlignedIndex; monthIndex <= lastMonthIndex; monthIndex += every)
        {
            var monthsFromAnchor = (int)monthIndex;
            var zeroBasedMonth = schedule.PeriodStart.Month - 1 + monthsFromAnchor;
            var year = schedule.PeriodStart.Year + zeroBasedMonth / 12;
            var month = zeroBasedMonth % 12 + 1;
            var daysInMonth = CalendarSystem.Iso.GetDaysInMonth(year, month);
            if (dayOfMonth > daysInMonth)
            {
                continue;
            }

            var date = new LocalDate(year, month, dayOfMonth);
            if (date >= start && date <= end)
            {
                dates.Add(date);
            }
        }

        return dates;
    }

    private static int MonthIndex(LocalDate anchor, LocalDate date) =>
        (date.Year - anchor.Year) * 12 + date.Month - anchor.Month;

    private static LocalDate Max(LocalDate left, LocalDate right) => left > right ? left : right;

    private static LocalDate Min(LocalDate left, LocalDate right) => left < right ? left : right;
}
