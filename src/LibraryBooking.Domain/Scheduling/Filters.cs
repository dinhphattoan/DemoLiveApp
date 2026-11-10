using NodaTime;

namespace LibraryBooking.Domain.Scheduling;

public static class Filters
{
    public static bool TimeOverlap(AppointmentTime a, AppointmentTime b) =>
        a.Start < b.End && b.Start < a.End;

    public static bool PeriodOverlap(DateInterval a, DateInterval b) =>
        a.Start <= b.End && b.Start <= a.End;
}
