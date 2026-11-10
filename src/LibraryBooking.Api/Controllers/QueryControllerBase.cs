using LibraryBooking.Api.Services;
using Microsoft.AspNetCore.Mvc;

namespace LibraryBooking.Api.Controllers;

public abstract class QueryControllerBase : ControllerBase
{
    protected async Task<IActionResult> Query(Func<Task<object?>> read)
    {
        Response.Headers.CacheControl = "no-store";
        try
        {
            var result = await read();
            return result is null
                ? NotFound(new ProblemDetails
                {
                    Status = 404, Title = "Not found.", Extensions = { ["code"] = "not_found" }
                })
                : Ok(result);
        }
        catch (BookingValidationException exception)
        {
            return BadRequest(new ValidationProblemDetails(exception.Errors.GroupBy(error => error.Field)
                .ToDictionary(group => group.Key, group => group.Select(error => error.Code).Distinct().ToArray()))
            {
                Status = 400, Title = "Validation failed.", Extensions = { ["code"] = "validation" }
            });
        }
    }
}
