namespace LibraryBooking.Domain.Contracts;

public sealed record RuleSetSnapshot(
    int Version,
    int CancellationDeadlineMinutes,
    RefundMode Mode,
    int RefundPercent,
    int RefundCompletionHours);
