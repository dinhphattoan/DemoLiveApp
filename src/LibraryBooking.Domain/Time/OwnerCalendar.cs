using NodaTime;

namespace LibraryBooking.Domain.Time;

public static class OwnerCalendar
{
    public static LocalDate Today(Instant now, DateTimeZone zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        return now.InZone(zone).Date;
    }
}
