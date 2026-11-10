using LibraryBooking.Domain.Contracts;
using LibraryBooking.Domain.Policies;
using LibraryBooking.Domain.Scheduling;
using LibraryBooking.Domain.Time;
using NodaTime;
using NodaTime.Text;

namespace LibraryBooking.Domain.Tests.Policies;

public sealed class PolicyPlannerTests
{
    private static readonly DateTimeZone Utc = DateTimeZone.Utc;
    private static readonly DateTimeZone HoChiMinh = DateTimeZoneProviders.Tzdb["Asia/Ho_Chi_Minh"];
    private static readonly AppointmentTime TwoToThree = Time(14, 0, 15, 0);

    [Fact]
    public void Same_day_time_edit_freezes_started_occurrence_and_reserves_future_dates_only()
    {
        var today = D(2026, 11, 17);
        var state = State(
            Daily(today, today.PlusDays(1)),
            Time(9, 0, 10, 0),
            deadlineMinutes: 0);
        var now = I(2026, 11, 17, 9, 30);

        var result = EditPlanner.PlanTimeEdit(
            state,
            Time(15, 0, 16, 0),
            [state],
            now);

        Assert.True(result.IsSuccess, Errors(result.Errors));
        var frozen = Assert.Single(result.Value.UpdatedBooking.Outcomes);
        Assert.True(frozen.Frozen);
        Assert.Equal(new LocalTime(9, 0), frozen.StartTime);
        Assert.Equal(new LocalTime(10, 0), frozen.EndTime);
        Assert.Equal([today.PlusDays(1)], result.Value.Reservation.RequestedDates.Order());

        var occurrences = Expander.Occurrences(
            result.Value.UpdatedBooking,
            pendingMovedDates: result.Value.PendingMovedDates);
        Assert.True(occurrences.IsSuccess, Errors(occurrences.Errors));
        Assert.Equal([today, today.PlusDays(1)], occurrences.Value.Select(item => item.Date));
        Assert.Equal(new LocalTime(9, 0), occurrences.Value[0].Start);
        Assert.Equal(new LocalTime(15, 0), occurrences.Value[1].Start);
    }

    [Fact]
    public void Time_edit_splits_charged_date_and_keeps_pending_identity_safe()
    {
        var state = State(
            WeeklyTuesday(D(2026, 11, 17), D(2026, 11, 24)),
            TwoToThree,
            HoChiMinh,
            deadlineMinutes: 1440);
        var now = HoChiMinh.AtStrictly(D(2026, 11, 16).At(new LocalTime(15, 0))).ToInstant();

        var result = EditPlanner.PlanTimeEdit(
            state,
            Time(16, 0, 17, 0),
            [state],
            now);

        Assert.True(result.IsSuccess, Errors(result.Errors));
        var split = Assert.Single(result.Value.SplitRows);
        Assert.Equal(new SplitRowKey(state.Id, D(2026, 11, 17)), split.Key);
        Assert.Equal(ScheduleType.SingleDate, split.Schedule.Type);
        Assert.Equal(D(2026, 11, 17), split.Schedule.PeriodStart);
        Assert.Equal(TwoToThree, split.Time);
        Assert.Null(split.ChargedOutcome.ChargeLedgerEntryId);
        Assert.Single(result.Value.Settlement.Charges);
        Assert.Equal(D(2026, 11, 17), Assert.Single(result.Value.Settlement.Charges).Date);
        Assert.Equal(D(2026, 11, 17), Assert.Single(result.Value.PendingMovedOutcomes).ChargedOutcome.Date);
        Assert.Equal([D(2026, 11, 24)], result.Value.Reservation.RequestedDates.Order());

        var unchangedTimeEdit = EditPlanner.PlanTimeEdit(
            state,
            TwoToThree,
            [state],
            now);
        Assert.True(unchangedTimeEdit.IsSuccess, Errors(unchangedTimeEdit.Errors));
        Assert.Equal([D(2026, 11, 24)], unchangedTimeEdit.Value.Reservation.RequestedDates.Order());
        Assert.Equal(D(2026, 11, 17), Assert.Single(unchangedTimeEdit.Value.SplitRows).Key.Date);

        var generated = Expander.Generated(
            result.Value.UpdatedBooking,
            pendingMovedDates: result.Value.PendingMovedDates);
        Assert.True(generated.IsSuccess, Errors(generated.Errors));
        Assert.Equal([D(2026, 11, 24)], generated.Value);

        var materialized = split.Materialize(42, "BK2026111700042");
        Assert.Equal(42, materialized.Id);
        Assert.Equal(state.ReferenceNumber, result.Value.UpdatedBooking.ReferenceNumber);
        Assert.Equal(state.Id, materialized.SplitFromBookingId);
        Assert.Throws<ArgumentOutOfRangeException>(() => split.Materialize(0, "fake"));
        Assert.Throws<ArgumentException>(() => split.Materialize(42, ""));
        var stub = Assert.Single(result.Value.PendingMovedOutcomes).MaterializeStub(42);
        Assert.Equal(42, stub.MovedToBookingId);
        Assert.Null(stub.ChargedAt);
        Assert.Null(stub.ChargeLedgerEntryId);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            Assert.Single(result.Value.PendingMovedOutcomes).MaterializeStub(0));
    }

    [Fact]
    public void Existing_charge_ledger_link_and_terms_snapshot_follow_the_split()
    {
        var date = D(2026, 11, 17);
        var schedule = WeeklyTuesday(date, D(2026, 11, 24));
        var template = State(schedule, TwoToThree, HoChiMinh, deadlineMinutes: 1440);
        var occurrence = OccurrenceClock.Resolve(date, TwoToThree, HoChiMinh).Value;
        var charged = Outcome(
            occurrence,
            chargedAt: I(2026, 11, 16, 7, 0),
            amount: 60m,
            ledgerId: 9876);
        var state = template with { Outcomes = [charged] };
        var now = HoChiMinh.AtStrictly(date.PlusDays(-1).At(new LocalTime(15, 0))).ToInstant();

        var result = EditPlanner.PlanTimeEdit(
            state,
            Time(16, 0, 17, 0),
            [state],
            now);

        Assert.True(result.IsSuccess, Errors(result.Errors));
        var split = Assert.Single(result.Value.SplitRows);
        Assert.Equal(9876, split.ChargedOutcome.ChargeLedgerEntryId);
        Assert.Same(state.Terms, split.Terms);
        Assert.Equal(state.Terms, result.Value.UpdatedBooking.Terms);
        Assert.Empty(result.Value.Settlement.Charges);
    }

    [Fact]
    public void Time_edit_rejects_all_conflicts_and_does_not_mutate_source()
    {
        var state = State(Daily(D(2026, 11, 17), D(2026, 11, 19)), TwoToThree, deadlineMinutes: 0);
        var firstConflict = State(
            Single(D(2026, 11, 17)),
            Time(15, 0, 16, 0),
            id: 2,
            reference: "BK00002");
        var secondConflict = State(
            Daily(D(2026, 11, 18), D(2026, 11, 19)),
            Time(15, 0, 16, 0),
            id: 3,
            reference: "BK00003");
        var now = I(2026, 11, 1, 0, 0);

        var result = EditPlanner.PlanTimeEdit(
            state,
            Time(15, 0, 16, 0),
            [state, firstConflict, secondConflict],
            now);

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Errors);
        Assert.Equal("clash", error.Code);
        var conflicts = Assert.IsAssignableFrom<IReadOnlyList<LibraryBooking.Domain.Clash.Conflict>>(
            error.Meta!["conflicts"]);
        Assert.Equal([D(2026, 11, 17), D(2026, 11, 18), D(2026, 11, 19)], conflicts.Select(item => item.Date));
        Assert.Empty(state.Outcomes);
        Assert.Null(state.EffectiveFrom);
    }

    [Fact]
    public void Time_edit_remains_allowed_when_only_the_old_time_is_occupied()
    {
        var state = State(Single(D(2026, 11, 17)), TwoToThree);
        var oldTimeBooking = State(
            Single(D(2026, 11, 17)),
            TwoToThree,
            id: 2,
            reference: "BK00002");

        var result = EditPlanner.PlanTimeEdit(
            state,
            Time(15, 0, 16, 0),
            [state, oldTimeBooking],
            I(2026, 11, 1, 0, 0));

        Assert.True(result.IsSuccess, Errors(result.Errors));
        Assert.Equal(Time(15, 0, 16, 0), result.Value.UpdatedBooking.Time);
    }

    [Fact]
    public void Newly_reserved_date_inside_deadline_is_rejected_with_complete_violations()
    {
        var state = State(
            Daily(D(2026, 11, 18), D(2026, 11, 19)),
            Time(15, 0, 16, 0),
            deadlineMinutes: 1440);
        var proposed = Daily(D(2026, 11, 17), D(2026, 11, 19));
        var now = I(2026, 11, 16, 15, 0);

        var result = EditPlanner.PlanScheduleEdit(
            state,
            proposed,
            [state],
            now);

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Errors);
        Assert.Equal("inside_cancellation_deadline", error.Code);
        var violations = Assert.IsAssignableFrom<IReadOnlyList<DeadlineViolation>>(error.Meta!["dates"]);
        var violation = Assert.Single(violations);
        Assert.Equal(D(2026, 11, 17), violation.Date);
        Assert.Equal(now, violation.DeadlineUtc);
        Assert.Empty(state.Outcomes);
        Assert.Null(state.EffectiveFrom);
    }

    [Fact]
    public void Finished_series_cannot_be_edited_into_a_new_occurrence()
    {
        var first = D(2026, 11, 17);
        var state = State(Daily(first, first.PlusDays(1)), TwoToThree);
        var now = I(2026, 11, 19, 0, 0);

        var result = EditPlanner.PlanTimeEdit(
            state,
            Time(15, 0, 16, 0),
            [state],
            now);

        Assert.True(result.IsFailure);
        Assert.Equal("expands_to_nothing", Assert.Single(result.Errors).Code);
        Assert.Empty(state.Outcomes);
        Assert.Null(state.EffectiveFrom);
    }

    [Fact]
    public void Conflict_on_staged_split_rolls_back_the_entire_edit_plan()
    {
        var state = State(
            WeeklyTuesday(D(2026, 11, 17), D(2026, 11, 24)),
            TwoToThree,
            HoChiMinh,
            deadlineMinutes: 1440);
        var conflict = State(
            Single(D(2026, 11, 24)),
            Time(16, 0, 17, 0),
            HoChiMinh,
            id: 9,
            reference: "BK-CONFLICT") with { SplitFromBookingId = 8 };
        var now = HoChiMinh.AtStrictly(D(2026, 11, 16).At(new LocalTime(15, 0))).ToInstant();

        var result = EditPlanner.PlanTimeEdit(
            state,
            Time(16, 0, 17, 0),
            [state, conflict],
            now);

        Assert.True(result.IsFailure);
        Assert.Equal("clash", Assert.Single(result.Errors).Code);
        Assert.Empty(state.Outcomes);
        Assert.Null(state.EffectiveFrom);
        Assert.Empty(state.RemovedDates);
    }

    [Fact]
    public void Recurrence_to_single_switch_splits_every_charged_date()
    {
        var state = State(
            WeeklyTuesday(D(2026, 11, 24), D(2026, 12, 1)),
            TwoToThree,
            HoChiMinh,
            deadlineMinutes: 11520);
        var now = HoChiMinh.AtStrictly(D(2026, 11, 23).At(new LocalTime(15, 0))).ToInstant();

        var result = EditPlanner.PlanScheduleEdit(
            state,
            Single(D(2026, 12, 2)),
            [state],
            now);

        Assert.True(result.IsSuccess, Errors(result.Errors));
        Assert.Equal(2, result.Value.SplitRows.Count);
        Assert.Equal([D(2026, 11, 24), D(2026, 12, 1)],
            result.Value.SplitRows.Select(row => row.Key.Date));
        Assert.Equal(ScheduleType.SingleDate, result.Value.UpdatedBooking.Schedule.Type);
        Assert.Equal(D(2026, 12, 2), Assert.Single(result.Value.Reservation.RequestedDates));
    }

    [Fact]
    public void Selecting_a_moved_charged_date_and_editing_a_split_row_are_rejected()
    {
        var state = State(
            WeeklyTuesday(D(2026, 11, 17), D(2026, 11, 17)),
            TwoToThree,
            HoChiMinh,
            deadlineMinutes: 1440);
        var now = HoChiMinh.AtStrictly(D(2026, 11, 16).At(new LocalTime(15, 0))).ToInstant();
        var movedDate = EditPlanner.PlanScheduleEdit(
            state,
            Single(D(2026, 11, 17)),
            [state],
            now);
        Assert.True(movedDate.IsFailure);
        Assert.Equal("occurrence_charged", Assert.Single(movedDate.Errors).Code);

        var splitState = State(
            Single(D(2026, 11, 17)),
            TwoToThree,
            HoChiMinh,
            id: 30) with { SplitFromBookingId = 1 };
        var splitEdit = EditPlanner.PlanTimeEdit(
            splitState,
            Time(16, 0, 17, 0),
            [splitState],
            now);
        Assert.True(splitEdit.IsFailure);
        Assert.Equal("occurrence_charged", Assert.Single(splitEdit.Errors).Code);

        var chargedSingle = EditPlanner.PlanTimeEdit(
            State(
                Single(D(2026, 11, 17)),
                TwoToThree,
                HoChiMinh,
                deadlineMinutes: 1440),
            Time(16, 0, 17, 0),
            Array.Empty<BookingState>(),
            now);
        Assert.True(chargedSingle.IsFailure);
        Assert.Equal("occurrence_charged", Assert.Single(chargedSingle.Errors).Code);
    }

    [Fact]
    public void Single_to_recurrence_switch_clears_removals_and_keeps_only_new_rule()
    {
        var date = D(2026, 11, 17);
        var state = State(Single(date), TwoToThree) with
        {
            RemovedDates = new HashSet<LocalDate> { date }
        };
        var recurrence = Daily(date.PlusDays(1), date.PlusDays(2));

        var result = EditPlanner.PlanScheduleEdit(
            state,
            recurrence,
            [state],
            I(2026, 11, 1, 0, 0));

        Assert.True(result.IsSuccess, Errors(result.Errors));
        Assert.Equal(recurrence, result.Value.UpdatedBooking.Schedule);
        Assert.Empty(result.Value.UpdatedBooking.RemovedDates);
        Assert.Empty(result.Value.UpdatedBooking.Outcomes);
    }

    [Fact]
    public void Same_type_schedule_edit_retains_only_future_removed_dates_still_generated()
    {
        var start = D(2026, 11, 17);
        var removedFuture = start.PlusDays(1);
        var removedNotGenerated = start.PlusDays(3);
        var state = State(Daily(start, start.PlusDays(3)), TwoToThree) with
        {
            RemovedDates = new HashSet<LocalDate> { removedFuture, removedNotGenerated, start }
        };
        var proposed = Daily(start, start.PlusDays(2));

        var result = EditPlanner.PlanScheduleEdit(
            state,
            proposed,
            [state],
            I(2026, 11, 17, 14, 30));

        Assert.True(result.IsSuccess, Errors(result.Errors));
        Assert.Equal([removedFuture], result.Value.UpdatedBooking.RemovedDates.Order());
    }

    [Fact]
    public void Switching_schedule_type_clears_removed_dates()
    {
        var date = D(2026, 11, 17);
        var state = State(
            Daily(date, date.PlusDays(2)),
            TwoToThree,
            deadlineMinutes: 0) with { RemovedDates = new HashSet<LocalDate> { date.PlusDays(1) } };

        var result = EditPlanner.PlanScheduleEdit(
            state,
            Single(date.PlusDays(3)),
            [state],
            I(2026, 11, 1, 0, 0));

        Assert.True(result.IsSuccess, Errors(result.Errors));
        Assert.Empty(result.Value.UpdatedBooking.RemovedDates);
    }

    [Fact]
    public void Cancellation_is_free_before_deadline_and_late_at_deadline_equality()
    {
        var date = D(2026, 11, 17);
        var state = State(Single(date), TwoToThree, deadlineMinutes: 60);
        var start = Instant.FromUtc(2026, 11, 17, 14, 0);
        var deadline = start - Duration.FromHours(1);

        var before = CancellationPlanner.CancelDate(
            state, date, deadline - Duration.FromNanoseconds(1));
        Assert.True(before.IsSuccess, Errors(before.Errors));
        Assert.Equal(CancellationKind.BeforeDeadline, Assert.Single(before.Value.Cancellations).Kind);
        Assert.Empty(before.Value.Settlement.Charges);
        Assert.Empty(before.Value.RefundRequests);

        var at = CancellationPlanner.CancelDate(state, date, deadline);
        Assert.True(at.IsSuccess, Errors(at.Errors));
        Assert.Equal(CancellationKind.Late, Assert.Single(at.Value.Cancellations).Kind);
        Assert.Single(at.Value.Settlement.Charges);
        Assert.Equal(30m, Assert.Single(at.Value.RefundRequests).Amount);
        Assert.Equal(deadline + Duration.FromHours(48), Assert.Single(at.Value.RefundRequests).CompletesAt);
        Assert.Equal(30m, Assert.Single(at.Value.UpdatedBooking.Outcomes).RefundAmount);
        Assert.Contains(date, at.Value.UpdatedBooking.RemovedDates);
    }

    [Fact]
    public void Cancellation_rejects_started_removed_and_non_generated_dates()
    {
        var date = D(2026, 11, 17);
        var state = State(Daily(date, date.PlusDays(1)), TwoToThree, deadlineMinutes: 0);

        foreach (var now in new[]
                 {
                     I(2026, 11, 17, 14, 0),
                     I(2026, 11, 19, 0, 0)
                 })
        {
            var result = CancellationPlanner.CancelDate(state, date, now);
            Assert.True(result.IsFailure);
            Assert.Equal("date_not_cancellable", Assert.Single(result.Errors).Code);
        }

        var removedState = state with { RemovedDates = new HashSet<LocalDate> { date } };
        var removed = CancellationPlanner.CancelDate(
            removedState, date, I(2026, 11, 1, 0, 0));
        Assert.True(removed.IsFailure);
        Assert.Equal("date_not_cancellable", Assert.Single(removed.Errors).Code);
    }

    [Fact]
    public void Late_zero_refund_creates_no_refund_request()
    {
        var date = D(2026, 11, 17);
        var state = State(Single(date), TwoToThree, deadlineMinutes: 60, hourlyPrice: 0m);
        var deadline = I(2026, 11, 17, 13, 0);

        var result = CancellationPlanner.CancelDate(state, date, deadline);

        Assert.True(result.IsSuccess, Errors(result.Errors));
        Assert.Empty(result.Value.RefundRequests);
        Assert.Equal(0m, Assert.Single(result.Value.UpdatedBooking.Outcomes).RefundAmount);
        Assert.Equal(0m, Assert.Single(result.Value.Settlement.Charges).Amount);
    }

    [Fact]
    public void Cancellation_refund_uses_half_up_percentage_without_a_penalty()
    {
        var date = D(2026, 11, 17);
        var state = State(
            Single(date),
            TwoToThree,
            deadlineMinutes: 60,
            hourlyPrice: 0.05m) with
        {
            Terms = new BookingTermsSnapshot(
                0.05m,
                "USD",
                new RuleSetSnapshot(1, 60, RefundMode.RefundOnCancellation, 33, 48))
        };

        var result = CancellationPlanner.CancelDate(
            state, date, I(2026, 11, 17, 13, 0));

        Assert.True(result.IsSuccess, Errors(result.Errors));
        Assert.Equal(0.05m, Assert.Single(result.Value.Settlement.Charges).Amount);
        Assert.Equal(0.02m, Assert.Single(result.Value.RefundRequests).Amount);
    }

    [Fact]
    public void Split_occurrence_can_be_cancelled_late_without_another_charge()
    {
        var date = D(2026, 11, 17);
        var occurrence = OccurrenceClock.Resolve(date, TwoToThree, Utc).Value;
        var charge = Outcome(occurrence, chargedAt: I(2026, 11, 16, 13, 0), amount: 60m, ledgerId: 123);
        var split = State(
            Single(date),
            TwoToThree,
            deadlineMinutes: 60,
            outcomes: [charge],
            id: 30) with { SplitFromBookingId = 1 };

        var result = CancellationPlanner.CancelDate(
            split, date, I(2026, 11, 17, 13, 30));

        Assert.True(result.IsSuccess, Errors(result.Errors));
        Assert.Empty(result.Value.Settlement.Charges);
        Assert.Equal(30m, Assert.Single(result.Value.RefundRequests).Amount);
        Assert.Equal(123, Assert.Single(result.Value.UpdatedBooking.Outcomes).ChargeLedgerEntryId);
    }

    [Fact]
    public void Whole_cancel_preserves_in_progress_occurrence_then_resolves_to_cancelled()
    {
        var date = D(2026, 11, 17);
        var state = State(Daily(date, date.PlusDays(1)), TwoToThree, deadlineMinutes: 0);
        var during = CancellationPlanner.CancelWhole(state, I(2026, 11, 17, 14, 30));

        Assert.True(during.IsSuccess, Errors(during.Errors));
        Assert.Equal(BookingStatus.Active, during.Value.Status);
        Assert.Equal([date.PlusDays(1)], during.Value.UpdatedBooking.RemovedDates.Order());
        Assert.Null(during.Value.UpdatedBooking.Outcomes.Single(outcome => outcome.Date == date).ReturnedAt);

        var ended = SettlementPlanner.Plan(
            during.Value.UpdatedBooking,
            Array.Empty<RefundDue>(),
            I(2026, 11, 17, 15, 0));
        Assert.True(ended.IsSuccess, Errors(ended.Errors));
        Assert.Equal(date, Assert.Single(ended.Value.Returns).Date);
        Assert.Equal(BookingStatus.Cancelled, ended.Value.Status);
        Assert.Equal(
            I(2026, 11, 17, 15, 0),
            ended.Value.UpdatedBooking.Outcomes.Single(outcome => outcome.Date == date).ReturnedAt);
    }

    [Fact]
    public void Settlement_charges_at_deadline_once_and_allows_negative_balance()
    {
        var date = D(2026, 11, 17);
        var state = State(Single(date), TwoToThree, deadlineMinutes: 60);
        var deadline = I(2026, 11, 17, 13, 0);

        var first = SettlementPlanner.Plan(state, Array.Empty<RefundDue>(), deadline);

        Assert.True(first.IsSuccess, Errors(first.Errors));
        var charge = Assert.Single(first.Value.Charges);
        Assert.Equal(60m, charge.Amount);
        Assert.Equal(PolicyOperationKind.Charge, charge.Key.Kind);
        Assert.Equal(I(2026, 11, 17, 15, 0), first.Value.NextDueAt);
        var second = SettlementPlanner.Plan(
            first.Value.UpdatedBooking,
            Array.Empty<RefundDue>(),
            deadline);
        Assert.True(second.IsSuccess, Errors(second.Errors));
        Assert.Empty(second.Value.Charges);
        Assert.Empty(second.Value.OutcomeUpdates);
    }

    [Fact]
    public void Refund_completion_is_idempotent_and_next_due_tracks_elapsed_boundary()
    {
        var date = D(2026, 11, 17);
        var state = State(Single(date), TwoToThree, deadlineMinutes: 60);
        var completes = I(2026, 11, 19, 13, 0);
        var refund = new RefundDue(
            new RefundRequestKey(state.Id, date),
            30m,
            completes,
            RefundStatus.InProgress);

        var before = SettlementPlanner.Plan(
            state,
            [refund],
            completes - Duration.FromNanoseconds(1));
        Assert.True(before.IsSuccess, Errors(before.Errors));
        Assert.Equal(completes, before.Value.NextDueAt);
        Assert.Empty(before.Value.RefundCompletions);

        var at = SettlementPlanner.Plan(state, [refund], completes);
        Assert.True(at.IsSuccess, Errors(at.Errors));
        Assert.Equal(completes, Assert.Single(at.Value.RefundCompletions).CompletedAt);
        Assert.Equal(PolicyOperationKind.RefundCompletion, Assert.Single(at.Value.RefundCompletions).OperationKey.Kind);
        Assert.NotEqual(completes, at.Value.NextDueAt);

        var replanned = SettlementPlanner.Plan(
            at.Value.UpdatedBooking,
            [refund with { Status = RefundStatus.Completed }],
            completes);
        Assert.True(replanned.IsSuccess, Errors(replanned.Errors));
        Assert.Empty(replanned.Value.RefundCompletions);
    }

    [Fact]
    public void Automatic_return_occurs_at_end_boundary()
    {
        var date = D(2026, 11, 17);
        var state = State(Single(date), TwoToThree, deadlineMinutes: 0);
        var end = I(2026, 11, 17, 15, 0);

        var before = SettlementPlanner.Plan(
            state, Array.Empty<RefundDue>(), end - Duration.FromNanoseconds(1));
        Assert.True(before.IsSuccess, Errors(before.Errors));
        Assert.Empty(before.Value.Returns);
        Assert.Equal(end, before.Value.NextDueAt);

        var at = SettlementPlanner.Plan(state, Array.Empty<RefundDue>(), end);
        Assert.True(at.IsSuccess, Errors(at.Errors));
        Assert.Equal(end, Assert.Single(at.Value.Returns).ReturnedAt);
        Assert.Equal(BookingStatus.Returned, at.Value.Status);
    }

    [Fact]
    public void Fully_removed_future_rule_stays_active_until_last_possible_date_passes()
    {
        var first = D(2026, 11, 17);
        var last = D(2026, 11, 18);
        var state = State(Daily(first, last), TwoToThree, deadlineMinutes: 0) with
        {
            RemovedDates = new HashSet<LocalDate> { first, last }
        };

        var future = StatusResolver.Resolve(state, I(2026, 11, 1, 0, 0));
        Assert.True(future.IsSuccess);
        Assert.Equal(BookingStatus.Active, future.Value);
        var finished = StatusResolver.Resolve(state, I(2026, 11, 18, 15, 0));
        Assert.True(finished.IsSuccess);
        Assert.Equal(BookingStatus.Cancelled, finished.Value);
    }

    [Fact]
    public void Status_precedence_returns_cancelled_after_previous_hold()
    {
        var date = D(2026, 11, 17);
        var occurrence = OccurrenceClock.Resolve(date, TwoToThree, Utc).Value;
        var outcome = Outcome(occurrence) with { ReturnedAt = occurrence.EndUtc };
        var state = State(Single(date), TwoToThree, outcomes: [outcome]) with
        {
            CancelledAt = occurrence.EndUtc
        };

        var result = StatusResolver.Resolve(state, occurrence.EndUtc);

        Assert.True(result.IsSuccess);
        Assert.Equal(BookingStatus.Cancelled, result.Value);
        Assert.DoesNotContain("Completed", Enum.GetNames<BookingStatus>());
    }

    [Fact]
    public void Temporal_validation_reuses_dst_resolution_for_new_reservations()
    {
        var gapDate = D(2027, 3, 14);
        var state = State(
            Single(gapDate),
            Time(2, 30, 3, 30),
            DateTimeZoneProviders.Tzdb["America/New_York"],
            deadlineMinutes: 0);
        var now = I(2027, 3, 13, 0, 0);

        var result = EditPlanner.PlanScheduleEdit(
            state,
            Single(gapDate),
            [state],
            now);

        Assert.True(result.IsSuccess, Errors(result.Errors));
        Assert.Equal(
            OccurrenceClock.Start(gapDate, new LocalTime(3, 30), state.Zone),
            OccurrenceClock.Start(gapDate, new LocalTime(2, 30), state.Zone));
    }

    private static BookingState State(
        ScheduleRule schedule,
        AppointmentTime time,
        DateTimeZone? zone = null,
        int deadlineMinutes = 0,
        decimal hourlyPrice = 60m,
        IReadOnlyList<OccurrenceOutcome>? outcomes = null,
        long id = 1,
        string? reference = null) =>
        new(
            id,
            BookId: 7,
            reference ?? $"BK{id:00000}",
            OwnerName: null,
            BookingStatus.Active,
            zone ?? Utc,
            time,
            schedule,
            new HashSet<LocalDate>(),
            outcomes ?? Array.Empty<OccurrenceOutcome>(),
            EffectiveFrom: null,
            CancelledAt: null,
            new BookingTermsSnapshot(
                hourlyPrice,
                "USD",
                new RuleSetSnapshot(1, deadlineMinutes, RefundMode.RefundOnCancellation, 50, 48)),
            SplitFromBookingId: null);

    private static ScheduleRule Single(LocalDate date) =>
        new(ScheduleType.SingleDate, date, date, null, null, null, null);

    private static ScheduleRule Daily(LocalDate start, LocalDate end) =>
        new(ScheduleType.Recurrence, start, end, RecurrenceInterval.Daily, 1, null, null);

    private static ScheduleRule WeeklyTuesday(LocalDate start, LocalDate end) =>
        new(
            ScheduleType.Recurrence,
            start,
            end,
            RecurrenceInterval.Weekly,
            1,
            new HashSet<IsoDayOfWeek> { IsoDayOfWeek.Tuesday },
            null);

    private static AppointmentTime Time(int startHour, int startMinute, int endHour, int endMinute) =>
        new(new LocalTime(startHour, startMinute), new LocalTime(endHour, endMinute));

    private static OccurrenceOutcome Outcome(
        Occurrence occurrence,
        Instant? chargedAt = null,
        decimal? amount = null,
        long? ledgerId = null) =>
        new(
            occurrence.Date,
            Frozen: false,
            occurrence.Start,
            occurrence.End,
            occurrence.StartUtc,
            occurrence.EndUtc,
            chargedAt,
            amount,
            ledgerId,
            CancelledAt: null,
            Cancellation: null,
            RefundAmount: null,
            ReturnedAt: null,
            MovedToBookingId: null,
            MovedAt: null);

    private static LocalDate D(int year, int month, int day) => new(year, month, day);
    private static Instant I(int year, int month, int day, int hour, int minute) =>
        Instant.FromUtc(year, month, day, hour, minute);

    private static string Errors(IReadOnlyList<LibraryBooking.Domain.Common.ValidationError> errors) =>
        string.Join("; ", errors.Select(error => $"{error.Field}:{error.Code}"));
}
