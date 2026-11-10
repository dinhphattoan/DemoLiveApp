using NodaTime;

namespace LibraryBooking.Domain.Time;

public sealed record DeadlineViolation(
    int BookId,
    LocalDate Date,
    LocalTime StartTime,
    LocalTime EndTime,
    Instant DeadlineUtc);
