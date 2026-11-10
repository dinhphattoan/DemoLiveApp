using LibraryBooking.Api.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NodaTime;
using System.Text.Json;
using System.Xml;

namespace LibraryBooking.Api.Controllers;

[ApiController]
[AllowAnonymous]
[Route("api/testing/clock")]
public sealed class TestingController(IWebHostEnvironment environment, IServiceProvider services) : ControllerBase
{
    [HttpGet]
    public IActionResult Get()
    {
        if (!TryGetClock(out var clock)) return NotFound();
        return Ok(new TestingClockResponse(clock.GetCurrentInstant()));
    }

    [HttpPost]
    public IActionResult Set(TestingClockRequest request)
    {
        if (!TryGetClock(out var clock)) return NotFound();
        var hasAdvance = request.Advance is { ValueKind: not JsonValueKind.Null };
        if ((request.Now is not null) == hasAdvance)
            return BadRequest(new ProblemDetails
            {
                Status = 400, Title = "Specify exactly one of now or advance.",
                Extensions = { ["code"] = "validation" }
            });

        if (request.Now is { } instant) clock.SetInstant(instant);
        else if (!TryGetAdvance(request.Advance!.Value, out var duration))
            return BadRequest(new ProblemDetails
            {
                Status = 400, Title = "Advance must be a duration in seconds or ISO-8601 format.",
                Extensions = { ["code"] = "validation" }
            });
        else clock.Advance(duration);
        return Ok(new TestingClockResponse(clock.GetCurrentInstant()));
    }

    private static bool TryGetAdvance(JsonElement value, out Duration duration)
    {
        try
        {
            if (value.ValueKind == JsonValueKind.Number)
            {
                duration = Duration.FromSeconds(value.GetDouble());
                return true;
            }
            if (value.ValueKind == JsonValueKind.String)
            {
                duration = Duration.FromTimeSpan(XmlConvert.ToTimeSpan(value.GetString()!));
                return true;
            }
        }
        catch (Exception exception) when (
            exception is ArgumentOutOfRangeException or OverflowException or FormatException)
        {
        }

        duration = Duration.Zero;
        return false;
    }

    private bool TryGetClock(out IAdjustableClock clock)
    {
        if (environment.IsEnvironment("Testing") &&
            services.GetService<IAdjustableClock>() is { } adjustable)
        {
            clock = adjustable;
            return true;
        }

        clock = null!;
        return false;
    }
}

public sealed class TestingClockRequest
{
    public Instant? Now { get; init; }
    public JsonElement? Advance { get; init; }
}

public sealed record TestingClockResponse(Instant Now);
