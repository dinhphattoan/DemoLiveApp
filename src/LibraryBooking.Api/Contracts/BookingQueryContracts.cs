using System.Text.Json.Serialization;
using LibraryBooking.Domain.Contracts;
using NodaTime;

namespace LibraryBooking.Api.Contracts;

public sealed class RosterFilter
{
    public int[] BranchIds { get; init; } = [];
    public int[] LibraryIds { get; init; } = [];
    public int[] GenreIds { get; init; } = [];
    public string? Ref { get; init; }
    public int? BookId { get; init; }
    public string? From { get; init; }
    public string? To { get; init; }
    public int Skip { get; init; }
    public int Take { get; init; } = 30;
}

public sealed record RosterDto(LibrarySectionDto[] Sections);
public sealed record LibrarySectionDto(
    int LibraryId, string LibraryName, string TimeZoneId, int TotalBooks, bool HasMore, RosterBookDto[] Books);
public sealed record RosterBookDto(int BookId, string Title, int[] GenreIds, RosterEntryDto[] Entries);
public sealed record RosterEntryDto(
    long BookingId, string ReferenceNumber, LocalDate Date, LocalTime StartTime, LocalTime EndTime,
    bool IsMine, string? OwnerName, OccurrenceState State);
public sealed record BookingOwnerDto(Guid Id, string Name);
public sealed record BookingLinkDto(long Id, string ReferenceNumber);
public sealed record SplitBookingLinkDto(long Id, string ReferenceNumber, LocalDate Date);
public sealed record QueryOccurrenceDto(
    LocalDate Date, LocalTime StartTime, LocalTime EndTime, Instant StartUtc, Instant EndUtc,
    Instant DeadlineUtc, OccurrenceState State,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Charged);
public sealed record BookingSummaryDto(
    long Id, string ReferenceNumber, int BookId, string BookTitle, int LibraryId, string LibraryName,
    string TimeZoneId, LocalTime StartTime, LocalTime EndTime, ScheduleDto Schedule,
    BookingStatus Status, Instant CreatedAt, BookingLinkDto? SplitFrom);
public sealed record BookingDetailDto(
    long Id, string ReferenceNumber, int BookId, string BookTitle, int LibraryId, string LibraryName,
    string TimeZoneId, LocalTime StartTime, LocalTime EndTime, ScheduleDto Schedule,
    LocalDate[] RemovedDates, Instant? EffectiveFrom, BookingStatus Status, Instant? CancelledAt,
    string? Remark, Instant CreatedAt, BookingOwnerDto Owner, bool IsMine,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TermsDto? Terms,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? OccurrencePrice,
    QueryOccurrenceDto[] NextOccurrences,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] OccurrenceOutcome[]? Outcomes,
    bool IsEditable, BookingLinkDto? SplitFrom, SplitBookingLinkDto[] SplitInto);
