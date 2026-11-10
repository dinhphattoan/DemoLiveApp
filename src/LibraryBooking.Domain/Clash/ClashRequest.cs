using LibraryBooking.Domain.Scheduling;
using NodaTime;

namespace LibraryBooking.Domain.Clash;

public sealed record ClashRequest(
    int BookId,
    AppointmentTime Time,
    IReadOnlySet<LocalDate> RequestedDates);
