using LibraryBooking.Api.Contracts;
using LibraryBooking.Domain.Contracts;
using LibraryBooking.Domain.Scheduling;
using LibraryBooking.Infrastructure.Entities;
using NodaTime;

namespace LibraryBooking.Api.Services;

internal static class BookingMapping
{
    internal static BookingState ToState(Booking booking, string? ownerName) => new(
        booking.Id, booking.BookId, booking.ReferenceNumber, ownerName, booking.Status,
        DateTimeZoneProviders.Tzdb[booking.TimeZoneId],
        new AppointmentTime(booking.StartTime, booking.EndTime),
        new ScheduleRule(booking.ScheduleType, booking.PeriodStart, booking.PeriodEnd,
            booking.RecurrenceInterval, booking.RecurrenceEvery,
            booking.RecurrenceWeekdays?.Select(value => (IsoDayOfWeek)value).ToHashSet(),
            booking.RecurrenceDayOfMonth),
        booking.RemovedDates.ToHashSet(), booking.OccurrenceOutcomes.ToArray(),
        booking.EffectiveFrom, booking.CancelledAt,
        new BookingTermsSnapshot(booking.HourlyPrice, booking.Currency,
            new RuleSetSnapshot(booking.RuleSetVersionId, booking.CancellationDeadlineMinutes,
                booking.RefundMode, booking.RefundPercent, booking.RefundCompletionHours)),
        booking.SplitFromBookingId);

    internal static ScheduleDto MapSchedule(Booking booking) => new()
    {
        Type = booking.ScheduleType,
        PeriodStart = booking.PeriodStart,
        PeriodEnd = booking.PeriodEnd,
        Interval = booking.RecurrenceInterval,
        Every = booking.RecurrenceEvery,
        Weekdays = booking.RecurrenceWeekdays?.Order().ToArray(),
        DayOfMonth = booking.RecurrenceDayOfMonth
    };

    internal static OccurrenceState State(Occurrence occurrence, Instant now) =>
        now >= occurrence.EndUtc ? OccurrenceState.Returned :
        now >= occurrence.StartUtc ? OccurrenceState.InProgress : OccurrenceState.Upcoming;
}
