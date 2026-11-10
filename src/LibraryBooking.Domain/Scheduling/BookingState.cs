using LibraryBooking.Domain.Contracts;
using NodaTime;

namespace LibraryBooking.Domain.Scheduling;

public sealed record BookingState(
    long Id,
    int BookId,
    string ReferenceNumber,
    string? OwnerName,
    BookingStatus Status,
    DateTimeZone Zone,
    AppointmentTime Time,
    ScheduleRule Schedule,
    IReadOnlySet<LocalDate> RemovedDates,
    IReadOnlyList<OccurrenceOutcome> Outcomes,
    Instant? EffectiveFrom,
    Instant? CancelledAt,
    BookingTermsSnapshot Terms,
    long? SplitFromBookingId);
