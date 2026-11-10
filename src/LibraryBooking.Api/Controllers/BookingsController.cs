using LibraryBooking.Api.Contracts;
using LibraryBooking.Api.Infrastructure;
using LibraryBooking.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LibraryBooking.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/bookings")]
public sealed class BookingsController(BookingCommandService commands, BookingQueryService queries) : QueryControllerBase
{
    [HttpGet("mine")]
    public Task<IActionResult> Mine(CancellationToken cancellationToken,
        [FromQuery] string? status = null, [FromQuery] int skip = 0, [FromQuery] int take = 30) =>
        Query(async () => await queries.MineAsync(status, skip, take, cancellationToken));

    [HttpGet("{id:long}")]
    public Task<IActionResult> Detail(long id, CancellationToken cancellationToken) =>
        Query(async () => await queries.DetailAsync(id, cancellationToken));

    [HttpPut("{id:long}/time")]
    [Authorize(Roles = ApplicationRoles.Community)]
    public Task<IActionResult> EditTime(long id, TimeEditRequest request, CancellationToken cancellationToken) =>
        Edit(id, () => commands.EditTimeAsync(id, request, cancellationToken), cancellationToken);

    [HttpPut("{id:long}/schedule")]
    [Authorize(Roles = ApplicationRoles.Community)]
    public Task<IActionResult> EditSchedule(long id, ScheduleEditRequest request, CancellationToken cancellationToken) =>
        Edit(id, () => commands.EditScheduleAsync(id, request, cancellationToken), cancellationToken);

    [HttpPost("{id:long}/cancel-date")]
    [Authorize(Roles = ApplicationRoles.Community)]
    public Task<IActionResult> CancelDate(long id, CancelDateRequest request, CancellationToken cancellationToken)
    {
        if (request.Date is null)
            return Task.FromResult<IActionResult>(ValidationFailure(
                [new("required", "date", "A cancellation date is required.")]));
        return Edit(id, () => commands.CancelDateAsync(id, request.Date.Value, cancellationToken), cancellationToken);
    }

    [HttpPost("{id:long}/cancel")]
    [Authorize(Roles = ApplicationRoles.Community)]
    public Task<IActionResult> Cancel(long id, CancellationToken cancellationToken) =>
        Edit(id, () => commands.CancelAsync(id, cancellationToken), cancellationToken);

    [HttpPost("preview")]
    [Authorize(Roles = ApplicationRoles.Community)]
    public async Task<IActionResult> Preview(
        CreateBookingRequest request, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        try
        {
            return Ok(await commands.PreviewAsync(request, cancellationToken));
        }
        catch (BookingValidationException exception)
        {
            return ValidationFailure(exception.Errors);
        }
    }

    [HttpPost]
    [Authorize(Roles = ApplicationRoles.Community)]
    public async Task<IActionResult> Create(
        CreateBookingRequest request, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        try
        {
            return StatusCode(StatusCodes.Status201Created,
                await commands.CreateAsync(request, cancellationToken));
        }
        catch (BookingValidationException exception)
        {
            return ValidationFailure(exception.Errors);
        }
        catch (BookingNotFoundException)
        {
            return NotFound(new ProblemDetails
            {
                Status = 404, Title = "One or more books were not found.",
                Extensions = { ["code"] = "not_found" }
            });
        }
        catch (BookingClashException exception)
        {
            return Conflict(new ProblemDetails
            {
                Status = 409, Title = "The requested dates conflict.",
                Extensions = { ["code"] = "clash", ["saved"] = false, ["conflicts"] = exception.Conflicts }
            });
        }
        catch (TermsChangedException exception)
        {
            return Conflict(new ProblemDetails
            {
                Status = 409, Title = "Booking terms have changed.",
                Extensions = { ["code"] = "terms_changed", ["current"] = exception.Current }
            });
        }
    }

    [HttpGet("active-rules")]
    [Authorize(Roles = ApplicationRoles.Community)]
    public async Task<IActionResult> ActiveRules(
        [FromQuery] int[] bookIds, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        try
        {
            return Ok(await commands.ActiveRulesAsync(bookIds, cancellationToken));
        }
        catch (BookingValidationException exception)
        {
            return ValidationFailure(exception.Errors);
        }
    }

    [HttpPost("active-rules/query")]
    [Authorize(Roles = ApplicationRoles.Community)]
    public async Task<IActionResult> ActiveRulesQuery(
        [FromBody] ActiveRulesQuery request, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        try
        {
            return Ok(await commands.ActiveRulesAsync(request.BookIds ?? [], cancellationToken));
        }
        catch (BookingValidationException exception)
        {
            return ValidationFailure(exception.Errors);
        }
    }

    private IActionResult ValidationFailure(
        IReadOnlyList<LibraryBooking.Domain.Common.ValidationError> errors)
    {
        var fields = errors.GroupBy(error => error.Field)
            .ToDictionary(group => group.Key, group => group.Select(error => error.Message).Distinct().ToArray());
        var codes = errors.Select(error => error.Code).Distinct().ToArray();
        var code = codes.Length == 1 ? codes[0] : "validation";
        var problem = new ValidationProblemDetails(fields)
        {
            Status = 400, Title = "Validation failed."
        };
        problem.Extensions["code"] = code;
        var dates = errors.SelectMany(error => error.Meta is not null &&
                error.Meta.TryGetValue("dates", out var value) &&
                value is System.Collections.IEnumerable values && value is not string
                    ? values.Cast<object>() : Array.Empty<object>())
            .ToArray();
        if (dates.Length != 0) problem.Extensions["dates"] = dates;
        return BadRequest(problem);
    }

    private async Task<IActionResult> Edit(
        long id, Func<Task<EditCommandResult>> command, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        try
        {
            var result = await command();
            var booking = await queries.DetailAsync(id, cancellationToken);
            return booking is null ? NotFound() :
                Ok(new EditResultDto(true, "Booking updated.", booking, result.SplitBookings));
        }
        catch (BookingValidationException exception)
        {
            return ValidationFailure(exception.Errors);
        }
        catch (BookingForbiddenException)
        {
            return StatusCode(StatusCodes.Status403Forbidden, new ProblemDetails
            {
                Status = 403, Title = "This booking belongs to another user.",
                Extensions = { ["code"] = "forbidden" }
            });
        }
        catch (BookingNotFoundException)
        {
            return NotFound(new ProblemDetails
            {
                Status = 404, Title = "The booking was not found.",
                Extensions = { ["code"] = "not_found" }
            });
        }
        catch (BookingClashException exception)
        {
            return Conflict(new ProblemDetails
            {
                Status = 409, Title = "The requested dates conflict.",
                Extensions = { ["code"] = "clash", ["saved"] = false, ["conflicts"] = exception.Conflicts }
            });
        }
    }
}

public sealed class ActiveRulesQuery
{
    public int[]? BookIds { get; init; }
}
