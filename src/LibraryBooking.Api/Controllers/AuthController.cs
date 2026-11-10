using LibraryBooking.Api.Contracts;
using LibraryBooking.Api.Infrastructure;
using LibraryBooking.Infrastructure.Entities;
using LibraryBooking.Infrastructure.Identity;
using LibraryBooking.Infrastructure.Persistence;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using Npgsql;

namespace LibraryBooking.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/auth")]
public sealed class AuthController(
    AppDbContext db, UserManager<ApplicationUser> users, SignInManager<ApplicationUser> signIn,
    IClock clock, ICurrentUser currentUser, AccountProvisioner provisioner,
    DemoConfiguration demo) : ControllerBase
{
    private static readonly ApplicationUser DummyUser = new() { Name = "" };
    private static readonly string DummyHash = new PasswordHasher<ApplicationUser>()
        .HashPassword(DummyUser, Guid.NewGuid().ToString());

    [HttpGet("antiforgery")]
    [AllowAnonymous]
    public IActionResult Antiforgery([FromServices] IAntiforgery antiforgery)
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(new { requestToken = antiforgery.GetAndStoreTokens(HttpContext).RequestToken });
    }

    [HttpPost("register")]
    [AllowAnonymous]
    public async Task<IActionResult> Register(RegisterRequest request, CancellationToken cancellationToken)
    {
        if (request.DateOfBirth > clock.GetCurrentInstant().InUtc().Date)
            ModelState.AddModelError("dateOfBirth", "future_date");
        if (request.DateOfBirth is { Year: < 1 or > 9999 })
            ModelState.AddModelError("dateOfBirth", "out_of_range");
        if (request.BranchId is { } branch &&
            !await db.Branches.AnyAsync(item => item.Id == branch, cancellationToken))
            ModelState.AddModelError("branchId", "not_found");
        var favorites = (request.FavoriteGenreIds ?? []).Distinct().ToArray();
        if (await db.GenreTags.CountAsync(item => favorites.Contains(item.Id), cancellationToken) != favorites.Length)
            ModelState.AddModelError("favoriteGenreIds", "not_found");
        if (!ModelState.IsValid) return ValidationFailure();

        var now = clock.GetCurrentInstant();
        var user = new ApplicationUser
        {
            UserName = request.Email.Trim(), Email = request.Email.Trim(), Name = request.Name,
            DateOfBirth = request.DateOfBirth!.Value, Bio = request.Bio, BranchId = request.BranchId,
            CreatedAt = now, UpdatedAt = now
        };
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var created = await provisioner.CreateInTransactionAsync(user, request.Password,
                ApplicationRoles.Community, favorites, NewEvent(LoginEventKind.Registered), cancellationToken);
            if (!created.Succeeded) return IdentityValidation(created);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException
               { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "ix_users_normalized_user_name" })
        {
            ModelState.AddModelError("email", "DuplicateEmail");
            return ValidationFailure();
        }
        await signIn.SignInAsync(user, isPersistent: false);
        Response.Headers.CacheControl = "no-store";
        return Created("/api/auth/me", await Me(user));
    }

    [HttpPost("login")]
    [AllowAnonymous]
    public async Task<IActionResult> Login(LoginRequest request, CancellationToken cancellationToken)
    {
        var user = await users.FindByEmailAsync(request.Email.Trim());
        var valid = false;
        if (user is not null)
            valid = (await signIn.CheckPasswordSignInAsync(user, request.Password, lockoutOnFailure: false)).Succeeded;
        else
            _ = users.PasswordHasher.VerifyHashedPassword(DummyUser, DummyHash, request.Password);
        RecordEvent(user?.Id, valid ? LoginEventKind.Login : LoginEventKind.LoginFailed);
        await db.SaveChangesAsync(cancellationToken);
        if (!valid)
            return Problem(statusCode: 401, title: "Invalid email or password.",
                extensions: new Dictionary<string, object?> { ["code"] = "invalid_credentials" });
        await signIn.SignInAsync(user!, isPersistent: false);
        Response.Headers.CacheControl = "no-store";
        return Ok(await Me(user!));
    }

    [HttpPost("logout")]
    public async Task<IActionResult> Logout(CancellationToken cancellationToken)
    {
        var user = await users.FindByIdAsync(currentUser.Id!.Value.ToString());
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        // Revoke replayed cookies as well as deleting the browser cookie (all sessions for this user).
        var result = await users.UpdateSecurityStampAsync(user!);
        if (!result.Succeeded)
            throw new InvalidOperationException("Session revocation failed.");
        RecordEvent(user!.Id, LoginEventKind.Logout);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        await signIn.SignOutAsync();
        return NoContent();
    }

    [HttpGet("me")]
    public async Task<IActionResult> GetMe()
    {
        var user = await users.FindByIdAsync(currentUser.Id!.Value.ToString());
        Response.Headers.CacheControl = "no-store";
        return Ok(await Me(user!));
    }

    [HttpGet("demo-accounts")]
    [AllowAnonymous]
    public async Task<IActionResult> DemoAccounts()
    {
        Response.Headers.CacheControl = "no-store";
        if (!demo.ShowCredentials) return Ok(Array.Empty<object>());
        var entries = new List<object>();
        foreach (var account in demo.Accounts())
        {
            var user = await users.FindByNameAsync(account.UserName);
            if (user is not null && user.Email == account.Email &&
                (await users.GetRolesAsync(user)).SequenceEqual([account.Role]) &&
                await users.CheckPasswordAsync(user, account.Password))
                entries.Add(new { account.Email, account.Password, account.Role });
        }
        return Ok(entries);
    }

    private async Task<MeDto> Me(ApplicationUser user) =>
        new(user.Id, user.Email!, user.Name, await users.GetRolesAsync(user));

    private void RecordEvent(Guid? userId, LoginEventKind kind)
    {
        var entry = NewEvent(kind);
        entry.UserId = userId;
        db.UserLoginEvents.Add(entry);
    }

    private UserLoginEvent NewEvent(LoginEventKind kind)
    {
        var userAgent = Request.Headers.UserAgent.ToString();
        return new UserLoginEvent
        {
            Event = kind, OccurredAt = clock.GetCurrentInstant(),
            Ip = HttpContext.Connection.RemoteIpAddress?.ToString(),
            UserAgent = userAgent.Length == 0 ? null : userAgent[..Math.Min(userAgent.Length, 512)]
        };
    }

    private IActionResult IdentityValidation(IdentityResult result)
    {
        foreach (var error in result.Errors)
        {
            var field = error.Code.StartsWith("Password", StringComparison.Ordinal) ? "password" : "email";
            ModelState.AddModelError(field, error.Code);
        }
        return ValidationFailure();
    }

    private IActionResult ValidationFailure() => BadRequest(new ValidationProblemDetails(ModelState)
    {
        Status = 400, Title = "Validation failed.", Extensions = { ["code"] = "validation" }
    });
}
