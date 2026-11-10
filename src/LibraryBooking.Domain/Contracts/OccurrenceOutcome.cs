using NodaTime;

namespace LibraryBooking.Domain.Contracts;

public sealed record OccurrenceOutcome(
    LocalDate Date,
    bool Frozen,
    LocalTime StartTime,
    LocalTime EndTime,
    Instant StartUtc,
    Instant EndUtc,
    Instant? ChargedAt,
    decimal? ChargeAmount,
    long? ChargeLedgerEntryId,
    Instant? CancelledAt,
    CancellationKind? Cancellation,
    decimal? RefundAmount,
    Instant? ReturnedAt,
    long? MovedToBookingId,
    Instant? MovedAt);
