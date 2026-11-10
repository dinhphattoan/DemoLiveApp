using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using NodaTime;

namespace LibraryBooking.Api.Contracts;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class UpdateProfileRequest
{
    [Required]
    public required string Name { get; init; }
    [Required]
    public LocalDate? DateOfBirth { get; init; }
    public string? Bio { get; init; }
    public int? BranchId { get; init; }
    public int[] FavoriteGenreIds { get; init; } = [];
}

public sealed record ProfileDto(
    string Name, string Email, int Age, LocalDate DateOfBirth, string? Bio, int? BranchId,
    int[] FavoriteGenreIds, GenreDto[] FavoriteGenres, Instant CreatedAt, Instant UpdatedAt);
