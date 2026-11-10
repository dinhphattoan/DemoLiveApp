using LibraryBooking.Api.Infrastructure;
using LibraryBooking.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LibraryBooking.Api.Controllers;

[ApiController]
[Authorize(Roles = ApplicationRoles.Community)]
[Route("api/balance")]
public sealed class BalanceController(BalanceService balance) : QueryControllerBase
{
    [HttpGet]
    public Task<IActionResult> Get(CancellationToken token) =>
        Query(async () => await balance.ReadAsync(token));

    [HttpGet("charges")]
    public Task<IActionResult> Charges(
        CancellationToken token, [FromQuery] int skip = 0, [FromQuery] int take = 30) =>
        Query(async () => await balance.ChargesAsync(skip, take, token));

    [HttpGet("refunds")]
    public Task<IActionResult> Refunds(
        CancellationToken token,
        [FromQuery] string? status = "All",
        [FromQuery] string? order = "completesAsc",
        [FromQuery] int skip = 0,
        [FromQuery] int take = 30) =>
        Query(async () => await balance.RefundsAsync(status, order, skip, take, token));

    [HttpGet("refunds/{bookingId:long}/{date}")]
    public async Task<IActionResult> RefundDetail(
        long bookingId, string date, CancellationToken token)
    {
        Response.Headers.CacheControl = "no-store";
        try
        {
            var parsedDate = QueryValidation.Date(date, "date");
            var result = await balance.RefundDetailAsync(bookingId, parsedDate!.Value, token);
            return result is null ? NotFound(new ProblemDetails
            {
                Status = 404, Title = "Refund not found.", Extensions = { ["code"] = "not_found" }
            }) : Ok(result);
        }
        catch (BookingValidationException exception)
        {
            return BadRequest(new ValidationProblemDetails(exception.Errors.GroupBy(error => error.Field)
                .ToDictionary(group => group.Key, group => group.Select(error => error.Code).Distinct().ToArray()))
            {
                Status = 400, Title = "Validation failed.", Extensions = { ["code"] = "validation" }
            });
        }
        catch (BookingForbiddenException)
        {
            return StatusCode(403, new ProblemDetails
            {
                Status = 403, Title = "The refund belongs to another user.",
                Extensions = { ["code"] = "forbidden" }
            });
        }
    }
}
