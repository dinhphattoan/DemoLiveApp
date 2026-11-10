using LibraryBooking.Domain.Contracts;
using NodaTime;

namespace LibraryBooking.Infrastructure.Entities;

public sealed class BookingRuleSet
{
    public int Id { get; set; }
    public int CancellationDeadlineMinutes { get; set; }
    public RefundMode RefundMode { get; set; }
    public int RefundPercent { get; set; }
    public int RefundCompletionHours { get; set; }
    public Instant CreatedAt { get; set; }
    public Guid CreatedByUserId { get; set; }
    public bool IsCurrent { get; set; }
}

public sealed class Booking
{
    public long Id { get; set; }
    public required string ReferenceNumber { get; set; }
    public int BookId { get; set; }
    public int LibraryId { get; set; }
    public required string LibraryNameSnapshot { get; set; }
    public required string TimeZoneId { get; set; }
    public Guid CreatedByUserId { get; set; }
    public LocalTime StartTime { get; set; }
    public LocalTime EndTime { get; set; }
    public ScheduleType ScheduleType { get; set; }
    public LocalDate PeriodStart { get; set; }
    public LocalDate PeriodEnd { get; set; }
    public RecurrenceInterval? RecurrenceInterval { get; set; }
    public int? RecurrenceEvery { get; set; }
    public int[]? RecurrenceWeekdays { get; set; }
    public int? RecurrenceDayOfMonth { get; set; }
    public Instant? EffectiveFrom { get; set; }
    public List<LocalDate> RemovedDates { get; set; } = [];
    public List<OccurrenceOutcome> OccurrenceOutcomes { get; set; } = [];
    public decimal HourlyPrice { get; set; }
    public string Currency { get; set; } = "USD";
    public int CancellationDeadlineMinutes { get; set; }
    public RefundMode RefundMode { get; set; }
    public int RefundPercent { get; set; }
    public int RefundCompletionHours { get; set; }
    public int RuleSetVersionId { get; set; }
    public BookingStatus Status { get; set; }
    public long? SplitFromBookingId { get; set; }
    public Instant? CancelledAt { get; set; }
    public string? Remark { get; set; }
    public Instant CreatedAt { get; set; }
    public Instant UpdatedAt { get; set; }
    public Instant? NextDueAt { get; set; }
    public uint Xmin { get; private set; }
}

public sealed class BookingReferenceSequence
{
    public LocalDate SeqDate { get; set; }
    public int LastValue { get; set; }
}

public sealed class LedgerEntry
{
    public long Id { get; set; }
    public Guid UserId { get; set; }
    public LedgerKind Kind { get; set; }
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "USD";
    public long? BookingId { get; set; }
    public LocalDate? OccurrenceDate { get; set; }
    public Instant CreatedAt { get; set; }
    public required string Description { get; set; }
}

public sealed class Refund
{
    public long BookingId { get; set; }
    public LocalDate OccurrenceDate { get; set; }
    public Guid UserId { get; set; }
    public decimal ChargeAmount { get; set; }
    public int Percent { get; set; }
    public decimal Amount { get; set; }
    public Instant RequestedAt { get; set; }
    public Instant CompletesAt { get; set; }
    public Instant? CompletedAt { get; set; }
    public RefundStatus Status { get; set; }
    public long? CompletionLedgerEntryId { get; set; }
}
