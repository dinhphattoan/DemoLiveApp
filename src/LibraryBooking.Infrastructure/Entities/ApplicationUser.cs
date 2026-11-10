using Microsoft.AspNetCore.Identity;
using NodaTime;

namespace LibraryBooking.Infrastructure.Entities;

public sealed class ApplicationUser : IdentityUser<Guid>
{
    public required string Name { get; set; }
    public LocalDate DateOfBirth { get; set; }
    public int Age { get; private set; }
    public string? Bio { get; set; }
    public int? BranchId { get; set; }
    public Instant CreatedAt { get; set; }
    public Instant UpdatedAt { get; set; }

    internal void UpdateAge(LocalDate today)
    {
        if (DateOfBirth > today)
        {
            throw new InvalidOperationException("Date of birth cannot be in the future.");
        }

        Age = Period.Between(DateOfBirth, today, PeriodUnits.Years).Years;
    }
}

public enum LoginEventKind
{
    Registered,
    Login,
    Logout,
    LoginFailed
}

public sealed class UserLoginEvent
{
    public long Id { get; set; }
    public Guid? UserId { get; set; }
    public LoginEventKind Event { get; set; }
    public Instant OccurredAt { get; set; }
    public string? Ip { get; set; }
    public string? UserAgent { get; set; }
}
