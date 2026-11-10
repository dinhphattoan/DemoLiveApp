using LibraryBooking.Domain.Contracts;
using NodaTime;

namespace LibraryBooking.Api.Contracts;

public sealed record BalanceDto(
    decimal Balance,
    string Currency,
    ChargeDto[] RecentCharges,
    RefundDto[] RefundsInProgress,
    int ChargeCount,
    int RefundInProgressCount);

public sealed record ChargeDto(
    long LedgerId,
    long BookingId,
    long CurrentBookingId,
    string ReferenceNumber,
    LocalDate OccurrenceDate,
    decimal Amount,
    Instant CreatedAt);

public sealed record RefundDto(
    long BookingId,
    string ReferenceNumber,
    LocalDate OccurrenceDate,
    decimal Amount,
    decimal ChargeAmount,
    int Percent,
    Instant RequestedAt,
    Instant CompletesAt,
    Instant? CompletedAt,
    RefundStatus Status);

public sealed record RefundDetailDto(
    decimal Amount,
    int Percent,
    decimal ChargeAmount,
    Instant RequestedAt,
    Instant CompletesAt,
    Instant? CompletedAt,
    RefundStatus Status,
    BookingLinkDto Booking);
