using NodaTime;

namespace LibraryBooking.Domain.Scheduling;

public sealed record AppointmentTime(LocalTime? Start, LocalTime? End);
