namespace LibraryBooking.Domain.Contracts;

public sealed record BookingTermsSnapshot(
    decimal HourlyPrice,
    string Currency,
    RuleSetSnapshot Rules);
