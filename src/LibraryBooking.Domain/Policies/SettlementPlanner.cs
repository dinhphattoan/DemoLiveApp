using System.Collections.Frozen;
using LibraryBooking.Domain.Common;
using LibraryBooking.Domain.Contracts;
using LibraryBooking.Domain.Pricing;
using LibraryBooking.Domain.Scheduling;
using LibraryBooking.Domain.Time;
using NodaTime;

namespace LibraryBooking.Domain.Policies;

public static class SettlementPlanner
{
    public static Result<SettlementPlan> Plan(
        BookingState? state,
        IReadOnlyList<RefundDue>? refundsDue,
        Instant now)
    {
        if (state is null)
        {
            return Failure("required", "booking", "A booking is required.");
        }

        if (refundsDue is null)
        {
            return Failure("required", "refundsDue", "Refunds are required.");
        }

        if (state.Terms?.Rules is null)
        {
            return Failure("required", "terms", "The booking terms snapshot is required.");
        }

        if (refundsDue.Any(refund => refund is null || refund.Key is null))
        {
            return Failure("required", "refundsDue", "Refunds cannot contain null values.");
        }

        if (refundsDue.GroupBy(refund => refund.Key).Any(group => group.Count() > 1))
        {
            return Failure("duplicate_refund", "refundsDue", "A refund can appear only once.");
        }

        foreach (var refund in refundsDue)
        {
            if (refund.Key.BookingId != state.Id)
            {
                return Failure("refund_booking_mismatch", "refundsDue", "A refund must belong to this booking.");
            }

            if (refund.Amount < 0)
            {
                return Failure("negative_price", "refundsDue.amount", "A refund amount cannot be negative.");
            }

            if (!Enum.IsDefined(refund.Status))
            {
                return Failure("invalid_refund_status", "refundsDue.status", "A refund status is not supported.");
            }
        }

        var occurrences = Expander.Occurrences(state);
        if (occurrences.IsFailure)
        {
            return Result<SettlementPlan>.Failure(occurrences.Errors);
        }

        var outcomes = state.Outcomes.ToDictionary(outcome => outcome.Date);
        var charges = new List<ChargeOperation>();
        var returns = new List<ReturnOperation>();
        foreach (var occurrence in occurrences.Value)
        {
            outcomes.TryGetValue(occurrence.Date, out var outcome);
            if (outcome?.CancelledAt is not null)
            {
                continue;
            }

            if (outcome?.ChargedAt is null)
            {
                var deadline = DeadlineCalculator.Deadline(
                    occurrence.StartUtc, state.Terms.Rules.CancellationDeadlineMinutes);
                if (deadline.IsFailure)
                {
                    return Result<SettlementPlan>.Failure(deadline.Errors);
                }

                if (now >= deadline.Value)
                {
                    var amount = PriceCalculator.OccurrencePrice(
                        state.Terms.HourlyPrice, occurrence.Start, occurrence.End);
                    if (amount.IsFailure)
                    {
                        return Result<SettlementPlan>.Failure(amount.Errors);
                    }

                    charges.Add(new ChargeOperation(
                        new PolicyOperationKey(state.Id, occurrence.Date, PolicyOperationKind.Charge),
                        occurrence.Date,
                        now,
                        amount.Value));
                    outcome = MakeOutcome(outcome, occurrence) with
                    {
                        ChargedAt = now,
                        ChargeAmount = amount.Value
                    };
                    outcomes[occurrence.Date] = outcome;
                }
            }

            if (occurrence.StartUtc <= now &&
                occurrence.EndUtc <= now &&
                outcome?.ReturnedAt is null)
            {
                returns.Add(new ReturnOperation(
                    new PolicyOperationKey(state.Id, occurrence.Date, PolicyOperationKind.Return),
                    occurrence.Date,
                    occurrence.EndUtc));
                outcome = MakeOutcome(outcome, occurrence) with
                {
                    Frozen = true,
                    ReturnedAt = occurrence.EndUtc
                };
                outcomes[occurrence.Date] = outcome;
            }
        }

        var refundCompletions = refundsDue
            .Where(refund => refund.Status == RefundStatus.InProgress && refund.CompletesAt <= now)
            .OrderBy(refund => refund.CompletesAt)
            .ThenBy(refund => refund.Key.Date)
            .Select(refund => new RefundCompletionOperation(
                refund.Key,
                refund.Amount,
                refund.CompletesAt,
                new PolicyOperationKey(state.Id, refund.Key.Date, PolicyOperationKind.RefundCompletion)))
            .ToArray();

        var outcomeUpdates = outcomes.Values
            .Where(outcome => !state.Outcomes.Contains(outcome))
            .OrderBy(outcome => outcome.Date)
            .ToArray();
        var updatedBooking = state with
        {
            RemovedDates = state.RemovedDates.ToFrozenSet(),
            Outcomes = Array.AsReadOnly(outcomes.Values.OrderBy(outcome => outcome.Date).ToArray())
        };
        var status = StatusResolver.Resolve(updatedBooking, now);
        if (status.IsFailure)
        {
            return Result<SettlementPlan>.Failure(status.Errors);
        }

        updatedBooking = updatedBooking with { Status = status.Value };
        var nextDueAt = FindNextDue(updatedBooking, refundsDue, now);
        if (nextDueAt.IsFailure)
        {
            return Result<SettlementPlan>.Failure(nextDueAt.Errors);
        }

        return Result<SettlementPlan>.Success(new SettlementPlan(
            updatedBooking,
            status.Value,
            nextDueAt.Value,
            Array.AsReadOnly(charges.ToArray()),
            Array.AsReadOnly(returns.ToArray()),
            Array.AsReadOnly(refundCompletions),
            Array.AsReadOnly(outcomeUpdates)));
    }

    private static Result<Instant?> FindNextDue(
        BookingState state,
        IReadOnlyList<RefundDue> refundsDue,
        Instant now)
    {
        var occurrences = Expander.Occurrences(state);
        if (occurrences.IsFailure)
        {
            return Result<Instant?>.Failure(occurrences.Errors);
        }

        var dueInstants = new List<Instant>();
        var outcomes = state.Outcomes.ToDictionary(outcome => outcome.Date);
        foreach (var occurrence in occurrences.Value)
        {
            outcomes.TryGetValue(occurrence.Date, out var outcome);
            if (outcome?.CancelledAt is not null) continue;
            if (occurrence.StartUtc > now && outcome?.ChargedAt is null)
            {
                var deadline = DeadlineCalculator.Deadline(
                    occurrence.StartUtc, state.Terms.Rules.CancellationDeadlineMinutes);
                if (deadline.IsFailure)
                {
                    return Result<Instant?>.Failure(deadline.Errors);
                }

                if (deadline.Value > now)
                {
                    dueInstants.Add(deadline.Value);
                }
            }
            else if (occurrence.StartUtc > now &&
                     outcome?.ChargedAt is not null && outcome.ReturnedAt is null)
            {
                dueInstants.Add(occurrence.EndUtc);
            }

            if (occurrence.StartUtc <= now &&
                occurrence.EndUtc > now &&
                outcome?.ReturnedAt is null)
            {
                dueInstants.Add(occurrence.EndUtc);
            }
        }

        dueInstants.AddRange(refundsDue
            .Where(refund => refund.Status == RefundStatus.InProgress && refund.CompletesAt > now)
            .Select(refund => refund.CompletesAt));
        return Result<Instant?>.Success(
            dueInstants.Count == 0 ? null : dueInstants.Min());
    }

    private static OccurrenceOutcome MakeOutcome(OccurrenceOutcome? current, Occurrence occurrence) =>
        current ?? new OccurrenceOutcome(
            occurrence.Date,
            occurrence.Frozen,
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

    private static Result<SettlementPlan> Failure(string code, string field, string message) =>
        Result<SettlementPlan>.Failure([new ValidationError(code, field, message)]);
}
