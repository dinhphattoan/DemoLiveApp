using LibraryBooking.Domain.Contracts;
using NodaTime;

namespace LibraryBooking.Api.Contracts;

public sealed class CreateBookingRequest
{
    public int[]? BookIds { get; init; }
    public LocalTime? StartTime { get; init; }
    public LocalTime? EndTime { get; init; }
    public ScheduleDto? Schedule { get; init; }
    public string? Remark { get; init; }
    public int? AcceptedRuleSetVersion { get; init; }
    public Dictionary<int, decimal>? AcceptedPrices { get; init; }
    public bool AcceptedTerms { get; init; }
}

public sealed class ScheduleDto
{
    public ScheduleType? Type { get; init; }
    public LocalDate? PeriodStart { get; init; }
    public LocalDate? PeriodEnd { get; init; }
    public RecurrenceInterval? Interval { get; init; }
    public int? Every { get; init; }
    public int[]? Weekdays { get; init; }
    public int? DayOfMonth { get; init; }
}

public sealed record TermsDto(
    int RuleSetVersion,
    int CancellationDeadlineMinutes,
    RefundMode RefundMode,
    int RefundPercent,
    int RefundCompletionHours,
    string Currency);

public sealed record PreviewBookDto(
    int BookId,
    string BookTitle,
    int LibraryId,
    string LibraryName,
    string TimeZoneId,
    decimal HourlyPrice,
    decimal OccurrencePrice,
    int DateCount,
    LocalDate[] FirstDates,
    Instant? FirstDeadlineUtc);

public sealed record BookingPreviewDto(
    TermsDto Terms,
    PreviewBookDto[] Books,
    object[] InsideDeadline);

public sealed record ConflictDto(
    int BookId,
    string BookTitle,
    LocalDate Date,
    LocalTime StartTime,
    LocalTime EndTime,
    string OtherReferenceNumber,
    string? OtherUserName);

public sealed record DeadlineViolationDto(
    int BookId,
    string BookTitle,
    LocalDate Date,
    LocalTime StartTime,
    LocalTime EndTime,
    Instant DeadlineUtc);

public sealed record FrozenOccurrenceDto(
    LocalDate Date,
    LocalTime StartTime,
    LocalTime EndTime,
    Instant EndUtc);

public sealed record ExistingRuleDto(
    long BookingId,
    int BookId,
    string ReferenceNumber,
    string? OwnerName,
    string TimeZoneId,
    LocalTime StartTime,
    LocalTime EndTime,
    ScheduleDto Schedule,
    LocalDate[] RemovedDates,
    Instant? EffectiveFrom,
    FrozenOccurrenceDto[] FrozenOccurrences);

public sealed record CreatedBookingDto(
    long Id,
    string ReferenceNumber,
    int BookId,
    string BookTitle,
    int LibraryId,
    string LibraryName,
    string TimeZoneId,
    LocalTime StartTime,
    LocalTime EndTime,
    ScheduleDto Schedule,
    LocalDate[] RemovedDates,
    BookingStatus Status,
    decimal HourlyPrice,
    string Currency,
    decimal OccurrencePrice,
    TermsDto Terms,
    Instant CreatedAt);

public sealed record CreateBookingsDto(CreatedBookingDto[] Bookings);

public sealed class TimeEditRequest
{
    public LocalTime? StartTime { get; init; }
    public LocalTime? EndTime { get; init; }
}

public sealed class ScheduleEditRequest
{
    public ScheduleDto? Schedule { get; init; }
}

public sealed class CancelDateRequest
{
    public LocalDate? Date { get; init; }
}

public sealed record SplitBookingDto(
    long Id, string ReferenceNumber, LocalDate Date, LocalTime StartTime, LocalTime EndTime);

public sealed record EditResultDto(
    bool Changed, string Message, BookingDetailDto Booking, SplitBookingDto[] SplitBookings);
