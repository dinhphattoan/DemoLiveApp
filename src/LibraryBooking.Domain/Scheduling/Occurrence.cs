using NodaTime;

namespace LibraryBooking.Domain.Scheduling;

public sealed record Occurrence(
    LocalDate Date,
    LocalTime Start,
    LocalTime End,
    Instant StartUtc,
    Instant EndUtc,
    bool Frozen);
