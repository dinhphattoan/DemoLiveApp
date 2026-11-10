namespace LibraryBooking.Domain.Common;

public sealed record ValidationError(
    string Code,
    string Field,
    string Message,
    IReadOnlyDictionary<string, object?>? Meta = null);
