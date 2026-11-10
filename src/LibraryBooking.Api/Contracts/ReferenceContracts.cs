namespace LibraryBooking.Api.Contracts;

public sealed class BookFilter
{
    public int[] BranchIds { get; init; } = [];
    public int[] LibraryIds { get; init; } = [];
    public int[] GenreIds { get; init; } = [];
    public string? Q { get; init; }
}

public sealed record GenreDto(int Id, string Name, string Category, int Code, int Color);
public sealed record BookDto(
    int Id, string Title, string Author, string Version, int LibraryId, string LibraryName,
    string TimeZoneId, decimal HourlyPrice, int[] GenreIds, GenreDto[] Genres);
public sealed record Page<T>(T[] Items, int Total, int Skip, int Take, bool HasMore, int? NextSkip);
