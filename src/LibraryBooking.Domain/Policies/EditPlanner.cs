using System.Collections.Frozen;
using LibraryBooking.Domain.Common;
using LibraryBooking.Domain.Clash;
using LibraryBooking.Domain.Contracts;
using LibraryBooking.Domain.Scheduling;
using LibraryBooking.Domain.Time;
using NodaTime;

namespace LibraryBooking.Domain.Policies;

public static class EditPlanner
{
    public static Result<EditPlan> PlanTimeEdit(
        BookingState? state,
        AppointmentTime? proposedTime,
        IEnumerable<BookingState>? existingBookings,
        Instant now,
        IReadOnlyList<RefundDue>? refundsDue = null) =>
        Plan(state, proposedTime, state?.Schedule, existingBookings, now, refundsDue, scheduleChanged: false);

    public static Result<EditPlan> PlanScheduleEdit(
        BookingState? state,
        ScheduleRule? proposedSchedule,
        IEnumerable<BookingState>? existingBookings,
        Instant now,
        IReadOnlyList<RefundDue>? refundsDue = null) =>
        Plan(state, state?.Time, proposedSchedule, existingBookings, now, refundsDue, scheduleChanged: true);

    private static Result<EditPlan> Plan(
        BookingState? state,
        AppointmentTime? proposedTime,
        ScheduleRule? proposedSchedule,
        IEnumerable<BookingState>? existingBookings,
        Instant now,
        IReadOnlyList<RefundDue>? refundsDue,
        bool scheduleChanged)
    {
        if (state is null)
        {
            return Failure("required", "booking", "A booking is required.");
        }

        if (state.SplitFromBookingId is not null)
        {
            return Failure("occurrence_charged", "booking", "A split occurrence cannot be edited.");
        }

        if (existingBookings is null)
        {
            return Failure("required", "existing", "Existing bookings are required.");
        }

        var existing = existingBookings.ToArray();
        if (existing.Any(booking => booking is null))
        {
            return Failure("required", "existing", "Existing bookings cannot contain null values.");
        }

        if (state.Terms?.Rules is null)
        {
            return Failure("required", "terms", "The booking terms snapshot is required.");
        }

        var settlement = SettlementPlanner.Plan(state, refundsDue ?? Array.Empty<RefundDue>(), now);
        if (settlement.IsFailure)
        {
            return Result<EditPlan>.Failure(settlement.Errors);
        }

        var working = settlement.Value.UpdatedBooking;
        var beforeEditOccurrences = Expander.Occurrences(working);
        if (beforeEditOccurrences.IsFailure)
        {
            return Result<EditPlan>.Failure(beforeEditOccurrences.Errors);
        }

        var outcomes = working.Outcomes.ToDictionary(outcome => outcome.Date);
        foreach (var occurrence in beforeEditOccurrences.Value.Where(item => item.StartUtc <= now))
        {
            var oldOutcome = outcomes.GetValueOrDefault(occurrence.Date);
            if (oldOutcome is not null && oldOutcome.Frozen)
            {
                continue;
            }

            outcomes[occurrence.Date] = (oldOutcome ?? NewOutcome(occurrence)) with
            {
                Frozen = true,
                StartTime = occurrence.Start,
                EndTime = occurrence.End,
                StartUtc = occurrence.StartUtc,
                EndUtc = occurrence.EndUtc
            };
        }

        working = working with
        {
            Outcomes = Array.AsReadOnly(outcomes.Values.OrderBy(outcome => outcome.Date).ToArray()),
            EffectiveFrom = now
        };

        var currentOccurrences = Expander.Occurrences(working);
        if (currentOccurrences.IsFailure)
        {
            return Result<EditPlan>.Failure(currentOccurrences.Errors);
        }

        var splitRows = new List<PendingSplitRow>();
        var pendingMoves = new List<PendingMovedOutcome>();
        var movedDates = new HashSet<LocalDate>();
        var currentByDate = currentOccurrences.Value.ToDictionary(occurrence => occurrence.Date);
        foreach (var outcome in working.Outcomes
                     .Where(item => item.ChargedAt is not null && item.CancelledAt is null))
        {
            if (working.RemovedDates.Contains(outcome.Date) ||
                !currentByDate.TryGetValue(outcome.Date, out var occurrence) ||
                occurrence.StartUtc <= now)
            {
                continue;
            }

            if (outcome.ChargeAmount is null)
            {
                return Failure("invalid_charge", "outcomes", "A charged occurrence must have a charge amount.");
            }

            var key = new SplitRowKey(working.Id, outcome.Date);
            var chargedOutcome = outcome with
            {
                Frozen = false,
                StartTime = occurrence.Start,
                EndTime = occurrence.End,
                StartUtc = occurrence.StartUtc,
                EndUtc = occurrence.EndUtc
            };
            var splitSchedule = new ScheduleRule(
                ScheduleType.SingleDate,
                outcome.Date,
                outcome.Date,
                Interval: null,
                Every: null,
                Weekdays: null,
                DayOfMonth: null);
            splitRows.Add(new PendingSplitRow(
                key,
                working.BookId,
                working.OwnerName,
                working.Zone,
                new AppointmentTime(occurrence.Start, occurrence.End),
                splitSchedule,
                working.Terms,
                chargedOutcome));
            pendingMoves.Add(new PendingMovedOutcome(key, chargedOutcome, now));
            movedDates.Add(outcome.Date);
        }

        var timeErrors = RuleValidator.ValidateTimeStructure(proposedTime);
        var scheduleErrors = RuleValidator.ValidateScheduleStructure(proposedSchedule);
        if (timeErrors.Count > 0 || scheduleErrors.Count > 0)
        {
            return Result<EditPlan>.Failure(timeErrors.Concat(scheduleErrors));
        }

        var rawDates = Expander.ExpandRaw(proposedSchedule);
        if (rawDates.IsFailure)
        {
            return Result<EditPlan>.Failure(rawDates.Errors);
        }

        if (rawDates.Value.Count == 0)
        {
            return Failure("expands_to_nothing", "schedule", "The proposed schedule has no dates.");
        }

        var frozenDates = working.Outcomes
            .Where(outcome => outcome.Frozen)
            .Select(outcome => outcome.Date)
            .ToHashSet();
        IReadOnlySet<LocalDate> removedDates;
        if (!scheduleChanged)
        {
            removedDates = working.RemovedDates;
        }
        else if (proposedSchedule!.Type != working.Schedule.Type)
        {
            removedDates = FrozenSet<LocalDate>.Empty;
        }
        else
        {
            removedDates = working.RemovedDates
                .Where(date => rawDates.Value.Contains(date) &&
                    OccurrenceClock.Start(date, proposedTime!.Start!.Value, working.Zone) > now)
                .ToFrozenSet();
        }

        var today = OwnerCalendar.Today(now, working.Zone);
        var cancelledDates = working.Outcomes
            .Where(outcome => outcome.CancelledAt is not null)
            .Select(outcome => outcome.Date)
            .ToHashSet();
        var candidates = rawDates.Value
            .Where(date =>
            {
                if (frozenDates.Contains(date) ||
                    movedDates.Contains(date) ||
                    removedDates.Contains(date))
                {
                    return false;
                }

                if (!scheduleChanged)
                {
                    return true;
                }

                if (date < today)
                {
                    return false;
                }

                var start = OccurrenceClock.Start(date, proposedTime!.Start!.Value, working.Zone);
                return !(date == today &&
                    start <= now &&
                    (working.RemovedDates.Contains(date) || cancelledDates.Contains(date)));
            })
            .ToArray();

        if (candidates.Length == 0)
        {
            var eligibleBeforeSplit = rawDates.Value
                .Where(date => !frozenDates.Contains(date) && !removedDates.Contains(date))
                .ToArray();
            if (eligibleBeforeSplit.Length > 0 && eligibleBeforeSplit.All(movedDates.Contains))
            {
                return Failure(
                    "occurrence_charged",
                    "schedule",
                    "A charged occurrence cannot be reserved again on the original booking.");
            }

            return Failure(
                "expands_to_nothing",
                "schedule",
                "The proposed rule has no future occurrences to reserve.");
        }

        if (scheduleChanged && proposedSchedule!.PeriodStart != working.Schedule.PeriodStart)
        {
            var notPastErrors = TemporalValidator.ValidateNotPast(
                proposedTime, proposedSchedule, working.Zone, now);
            if (notPastErrors.Count > 0)
            {
                return Result<EditPlan>.Failure(notPastErrors);
            }
        }

        var proposedOccurrences = new List<Occurrence>(candidates.Length);
        foreach (var date in candidates)
        {
            var occurrence = OccurrenceClock.Resolve(date, proposedTime, working.Zone);
            if (occurrence.IsFailure)
            {
                return Result<EditPlan>.Failure(occurrence.Errors);
            }

            proposedOccurrences.Add(occurrence.Value);
        }

        var oldPairs = beforeEditOccurrences.Value
            .Select(OccurrencePair.From)
            .ToHashSet();
        var newlyReserved = proposedOccurrences
            .Where(occurrence => !oldPairs.Contains(OccurrencePair.From(occurrence)))
            .ToArray();
        var temporal = TemporalValidator.ValidateNewlyReserved(
            working.BookId,
            newlyReserved,
            working.Terms.Rules.CancellationDeadlineMinutes,
            now);
        if (temporal.IsFailure)
        {
            return Result<EditPlan>.Failure(temporal.Errors);
        }

        var reservation = new ClashRequest(
            working.BookId,
            proposedTime!,
            candidates.ToFrozenSet());
        var updatedOutcomes = working.Outcomes
            .Where(outcome => !movedDates.Contains(outcome.Date))
            .OrderBy(outcome => outcome.Date)
            .ToArray();
        var updated = working with
        {
            Time = proposedTime!,
            Schedule = proposedSchedule! with
            {
                Weekdays = proposedSchedule.Weekdays?.ToFrozenSet()
            },
            RemovedDates = removedDates.ToFrozenSet(),
            Outcomes = Array.AsReadOnly(updatedOutcomes)
        };

        var stagedSplits = splitRows
            .Select(split => split.Materialize(working.Id, working.ReferenceNumber))
            .Cast<BookingState>();
        var clashCandidates = existing
            .Where(booking => booking.Id != working.Id)
            .Concat(stagedSplits);
        var conflicts = ClashChecker.FindConflicts(reservation, clashCandidates, now);
        if (conflicts.IsFailure)
        {
            return Result<EditPlan>.Failure(conflicts.Errors);
        }

        if (conflicts.Value.Count > 0)
        {
            return Result<EditPlan>.Failure(
            [
                new ValidationError(
                    "clash",
                    "dates",
                    "The proposed reservation conflicts with another active booking.",
                    new Dictionary<string, object?> { ["conflicts"] = conflicts.Value })
            ]);
        }

        var resolvedStatus = StatusResolver.Resolve(updated, now);
        if (resolvedStatus.IsFailure)
        {
            return Result<EditPlan>.Failure(resolvedStatus.Errors);
        }

        updated = updated with { Status = resolvedStatus.Value };
        return Result<EditPlan>.Success(new EditPlan(
            updated,
            reservation,
            settlement.Value,
            Array.AsReadOnly(splitRows.OrderBy(row => row.Key.Date).ToArray()),
            Array.AsReadOnly(pendingMoves.OrderBy(move => move.SplitRow.Date).ToArray())));
    }

    private static OccurrenceOutcome NewOutcome(Occurrence occurrence) =>
        new(
            occurrence.Date,
            Frozen: false,
            occurrence.Start,
            occurrence.End,
            occurrence.StartUtc,
            occurrence.EndUtc,
            ChargedAt: null,
            ChargeAmount: null,
            ChargeLedgerEntryId: null,
            CancelledAt: null,
            Cancellation: null,
            RefundAmount: null,
            ReturnedAt: null,
            MovedToBookingId: null,
            MovedAt: null);

    private static Result<EditPlan> Failure(string code, string field, string message) =>
        Result<EditPlan>.Failure([new ValidationError(code, field, message)]);

    private readonly record struct OccurrencePair(
        LocalDate Date,
        LocalTime Start,
        LocalTime End)
    {
        public static OccurrencePair From(Occurrence occurrence) =>
            new(occurrence.Date, occurrence.Start, occurrence.End);
    }
}
