using LibraryBooking.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace LibraryBooking.Api.Controllers;

[ApiController]
[AllowAnonymous]
[Route("health")]
public sealed class HealthController(AppDbContext context) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken cancellationToken)
    {
        bool connected;
        try
        {
            connected = await context.Database.CanConnectAsync(cancellationToken);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            connected = false;
        }
        return connected
            ? Ok(new { status = "Healthy" })
            : Problem(statusCode: StatusCodes.Status503ServiceUnavailable,
                title: "Database unavailable.", extensions: new Dictionary<string, object?>
                {
                    ["code"] = "database_unavailable",
                    ["databaseStatus"] = "Unhealthy"
                });
    }
}
