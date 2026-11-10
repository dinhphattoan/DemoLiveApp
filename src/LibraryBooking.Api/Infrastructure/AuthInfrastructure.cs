using System.Security.Claims;
using LibraryBooking.Infrastructure.Entities;
using LibraryBooking.Infrastructure.Persistence;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;

namespace LibraryBooking.Api.Infrastructure;

public static class ApplicationRoles
{
    public const string Community = "Community";
    public const string Admin = "Admin";
}

public interface ICurrentUser
{
    Guid? Id { get; }
    bool IsInRole(string role);
}

public sealed class CurrentUser(IHttpContextAccessor accessor) : ICurrentUser
{
    public Guid? Id => Guid.TryParse(
        accessor.HttpContext?.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    public bool IsInRole(string role) => accessor.HttpContext?.User.IsInRole(role) == true;
}

public sealed class AuthOptions
{
    public SameSiteMode CookieSameSite { get; set; } = SameSiteMode.Lax;
    public CookieSecurePolicy CookieSecure { get; set; } = CookieSecurePolicy.Always;
}

public sealed class RoleSeeder(IServiceScopeFactory scopes) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => SeedAsync(cancellationToken);
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task SeedAsync(CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        // Serialize role initialization across API instances within this database.
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(917003009)", cancellationToken);
        foreach (var name in new[] { ApplicationRoles.Community, ApplicationRoles.Admin })
        {
            if (await roles.RoleExistsAsync(name)) continue;
            var result = await roles.CreateAsync(new IdentityRole<Guid>(name));
            if (!result.Succeeded)
                throw new InvalidOperationException("Role initialization failed: " +
                    string.Join(", ", result.Errors.Select(error => error.Code)));
        }
        await transaction.CommitAsync(cancellationToken);
    }
}

public sealed class AntiforgeryFilter(IAntiforgery antiforgery) : IAsyncAuthorizationFilter
{
    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        var method = context.HttpContext.Request.Method;
        if (HttpMethods.IsGet(method) || HttpMethods.IsHead(method) ||
            HttpMethods.IsOptions(method) || HttpMethods.IsTrace(method)) return;
        try
        {
            await antiforgery.ValidateRequestAsync(context.HttpContext);
        }
        catch (AntiforgeryValidationException)
        {
            context.Result = new ObjectResult(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "A valid antiforgery token is required.",
                Extensions = { ["code"] = "csrf_invalid" }
            }) { StatusCode = StatusCodes.Status400BadRequest };
        }
    }
}

public static class AuthProblems
{
    public static Task WriteAsync(HttpContext context, int status, string code)
    {
        context.Response.StatusCode = status;
        return context.RequestServices.GetRequiredService<IProblemDetailsService>()
            .WriteAsync(new ProblemDetailsContext
            {
                HttpContext = context,
                ProblemDetails = new ProblemDetails
                {
                    Status = status,
                    Title = status == 401 ? "Authentication required." : "Access forbidden.",
                    Extensions = { ["code"] = code }
                }
            }).AsTask();
    }
}
