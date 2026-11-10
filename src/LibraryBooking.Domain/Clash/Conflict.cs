using NodaTime;

namespace LibraryBooking.Domain.Clash;

public sealed record Conflict(
    int BookId,
    LocalDate Date,
    LocalTime Start,
    LocalTime End,
    long OtherBookingId,
    string OtherReferenceNumber,
    string? OtherOwnerName);
