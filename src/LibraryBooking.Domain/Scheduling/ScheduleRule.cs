using LibraryBooking.Domain.Contracts;
using NodaTime;

namespace LibraryBooking.Domain.Scheduling;

public sealed record ScheduleRule(
    ScheduleType Type,
    LocalDate PeriodStart,
    LocalDate PeriodEnd,
    RecurrenceInterval? Interval,
    int? Every,
    IReadOnlySet<IsoDayOfWeek>? Weekdays,
    int? DayOfMonth);
