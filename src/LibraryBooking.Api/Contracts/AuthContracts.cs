using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using NodaTime;

namespace LibraryBooking.Api.Contracts;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class RegisterRequest
{
    [Required, EmailAddress, StringLength(256)]
    public required string Email { get; init; }
    [Required]
    public required string Password { get; init; }
    [Required]
    public required string Name { get; init; }
    [Required]
    public LocalDate? DateOfBirth { get; init; }
    public string? Bio { get; init; }
    public int? BranchId { get; init; }
    public int[] FavoriteGenreIds { get; init; } = [];
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class LoginRequest
{
    [Required, EmailAddress, StringLength(256)]
    public required string Email { get; init; }
    [Required]
    public required string Password { get; init; }
}

public sealed record MeDto(Guid Id, string Email, string Name, IList<string> Roles);
