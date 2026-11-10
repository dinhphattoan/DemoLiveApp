using System.Collections.Frozen;
using LibraryBooking.Domain.Clash;
using LibraryBooking.Domain.Contracts;
using LibraryBooking.Domain.Scheduling;
using NodaTime;

namespace LibraryBooking.Domain.Policies;

public enum PolicyOperationKind
{
    Charge,
    Return,
    RefundCompletion,
    Cancellation
}

public sealed record PolicyOperationKey(long BookingId, LocalDate Date, PolicyOperationKind Kind)
{
    public override string ToString() =>
        $"{BookingId}:{Date:yyyy-MM-dd}:{Kind}";
}

public sealed record RefundRequestKey(long BookingId, LocalDate Date)
{
    public override string ToString() => $"{BookingId}:{Date:yyyy-MM-dd}:refund";
}

public sealed record RefundDue(
    RefundRequestKey Key,
    decimal Amount,
    Instant CompletesAt,
    RefundStatus Status);

public sealed record ChargeOperation(
    PolicyOperationKey Key,
    LocalDate Date,
    Instant ChargedAt,
    decimal Amount);

public sealed record ReturnOperation(
    PolicyOperationKey Key,
    LocalDate Date,
    Instant ReturnedAt);

public sealed record RefundCompletionOperation(
    RefundRequestKey Key,
    decimal Amount,
    Instant CompletedAt,
    PolicyOperationKey OperationKey);

public sealed record SettlementPlan(
    BookingState UpdatedBooking,
    BookingStatus Status,
    Instant? NextDueAt,
    IReadOnlyList<ChargeOperation> Charges,
    IReadOnlyList<ReturnOperation> Returns,
    IReadOnlyList<RefundCompletionOperation> RefundCompletions,
    IReadOnlyList<OccurrenceOutcome> OutcomeUpdates);

public sealed record CancellationOperation(
    PolicyOperationKey Key,
    LocalDate Date,
    CancellationKind Kind,
    Instant CancelledAt,
    decimal? RefundAmount);

public sealed record RefundRequest(
    RefundRequestKey Key,
    decimal Amount,
    Instant RequestedAt,
    Instant CompletesAt);

public sealed record CancellationPlan(
    BookingState UpdatedBooking,
    BookingStatus Status,
    SettlementPlan Settlement,
    IReadOnlyList<CancellationOperation> Cancellations,
    IReadOnlyList<RefundRequest> RefundRequests);

public sealed record SplitRowKey(long SourceBookingId, LocalDate Date)
{
    public override string ToString() => $"{SourceBookingId}:{Date:yyyy-MM-dd}:split";
}

public sealed record PendingSplitRow(
    SplitRowKey Key,
    int BookId,
    string? OwnerName,
    DateTimeZone Zone,
    AppointmentTime Time,
    ScheduleRule Schedule,
    BookingTermsSnapshot Terms,
    OccurrenceOutcome ChargedOutcome)
{
    public BookingState Materialize(long id, string referenceNumber)
    {
        if (id <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(id), "A persisted split-row ID must be positive.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(referenceNumber);
        return new BookingState(
            id,
            BookId,
            referenceNumber,
            OwnerName,
            BookingStatus.Active,
            Zone,
            Time,
            Schedule,
            FrozenSet<LocalDate>.Empty,
            Array.AsReadOnly([ChargedOutcome]),
            EffectiveFrom: null,
            CancelledAt: null,
            Terms,
            SplitFromBookingId: Key.SourceBookingId);
    }
}

public sealed record PendingMovedOutcome(
    SplitRowKey SplitRow,
    OccurrenceOutcome ChargedOutcome,
    Instant MovedAt)
{
    public OccurrenceOutcome MaterializeStub(long persistedSplitBookingId)
    {
        if (persistedSplitBookingId <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(persistedSplitBookingId),
                "A persisted split-row ID must be positive.");
        }

        return new OccurrenceOutcome(
            ChargedOutcome.Date,
            Frozen: false,
            ChargedOutcome.StartTime,
            ChargedOutcome.EndTime,
            ChargedOutcome.StartUtc,
            ChargedOutcome.EndUtc,
            ChargedAt: null,
            ChargeAmount: null,
            ChargeLedgerEntryId: null,
            CancelledAt: null,
            Cancellation: null,
            RefundAmount: null,
            ReturnedAt: null,
            MovedToBookingId: persistedSplitBookingId,
            MovedAt);
    }
}

public sealed record EditPlan(
    BookingState UpdatedBooking,
    ClashRequest Reservation,
    SettlementPlan Settlement,
    IReadOnlyList<PendingSplitRow> SplitRows,
    IReadOnlyList<PendingMovedOutcome> PendingMovedOutcomes)
{
    public IReadOnlySet<LocalDate> PendingMovedDates =>
        PendingMovedOutcomes.Select(item => item.ChargedOutcome.Date).ToFrozenSet();
}
