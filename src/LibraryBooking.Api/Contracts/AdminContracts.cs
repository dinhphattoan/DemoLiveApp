using LibraryBooking.Domain.Contracts;
using NodaTime;

namespace LibraryBooking.Api.Contracts;

public sealed record FinanceDto(decimal TotalCharges, decimal TotalCompletedRefunds, decimal Net);

public sealed record LedgerEntryDto(
    long LedgerId,
    LedgerKind Kind,
    decimal Amount,
    string Currency,
    long? BookingId,
    LocalDate? OccurrenceDate,
    Instant CreatedAt,
    string Description);

public sealed record RuleSetDto(
    int Version,
    int CancellationDeadlineMinutes,
    RefundMode RefundMode,
    int RefundPercent,
    int RefundCompletionHours,
    string Currency,
    Instant CreatedAt);

public sealed class RuleSetUpdateRequest
{
    public int? CancellationDeadlineMinutes { get; init; }
    public RefundMode? RefundMode { get; init; }
    public int? RefundPercent { get; init; }
    public int? RefundCompletionHours { get; init; }
}

public sealed record AdminBookDto(
    int Id,
    string Title,
    string Author,
    string Version,
    int LibraryId,
    string LibraryName,
    string TimeZoneId,
    decimal HourlyPrice,
    int[] GenreIds);

public sealed class AdminBookUpdateRequest
{
    public decimal? HourlyPrice { get; init; }
}

public sealed record AdminAccountDto(Guid Id, string Email, string Name, string Role);

public sealed class AccountRoleUpdateRequest
{
    public string? Role { get; init; }
}
