using NodaTime;

namespace LibraryBooking.Infrastructure.Entities;

public sealed class Branch
{
    public int Id { get; set; }
    public required string Name { get; set; }
    public List<string> Facilities { get; set; } = [];
    public Instant CreatedAt { get; set; }
    public Instant ModifiedAt { get; set; }
}

public sealed class Library
{
    public int Id { get; set; }
    public required string Name { get; set; }
    public required string TimeZoneId { get; set; }
    public Instant CreatedAt { get; set; }
    public Instant ModifiedAt { get; set; }
}

public sealed class GenreTag
{
    public int Id { get; set; }
    public required string Name { get; set; }
    public required string Category { get; set; }
    public int Code { get; set; }
    public int Color { get; set; }
}

public sealed class Book
{
    public int Id { get; set; }
    public int LibraryId { get; set; }
    public required string Title { get; set; }
    public string? Remark { get; set; }
    public string? Summary { get; set; }
    public required string AuthorName { get; set; }
    public Guid? AuthorUserId { get; set; }
    public required string Version { get; set; }
    public decimal HourlyPrice { get; set; }
    public Instant CreatedAt { get; set; }
    public Instant ModifiedAt { get; set; }
}

public sealed class BranchLibrary
{
    public int BranchId { get; set; }
    public int LibraryId { get; set; }
}

public sealed class BookGenre
{
    public int BookId { get; set; }
    public int GenreTagId { get; set; }
}

public sealed class UserFavoriteGenre
{
    public Guid UserId { get; set; }
    public int GenreTagId { get; set; }
}
