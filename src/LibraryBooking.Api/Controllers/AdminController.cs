using LibraryBooking.Api.Contracts;
using LibraryBooking.Api.Infrastructure;
using LibraryBooking.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LibraryBooking.Api.Controllers;

[ApiController]
[Authorize(Roles = ApplicationRoles.Admin)]
[Route("api/admin")]
public sealed class AdminController(AdminService admin) : QueryControllerBase
{
    [HttpGet("finance")]
    public Task<IActionResult> Finance(CancellationToken token) =>
        Query(async () => await admin.FinanceAsync(token));

    [HttpGet("finance/transactions")]
    public Task<IActionResult> Transactions(
        CancellationToken token, [FromQuery] string? kind = null,
        [FromQuery] int skip = 0, [FromQuery] int take = 30) =>
        Query(async () => await admin.TransactionsAsync(kind, skip, take, token));

    [HttpGet("rules")]
    public Task<IActionResult> Rules(CancellationToken token) =>
        Query(async () => await admin.CurrentRulesAsync(token));

    [HttpPut("rules")]
    public Task<IActionResult> UpdateRules(
        RuleSetUpdateRequest request, CancellationToken token) =>
        Command(() => admin.UpdateRulesAsync(request, token));

    [HttpGet("books")]
    public Task<IActionResult> Books(
        CancellationToken token, [FromQuery] int? libraryId = null,
        [FromQuery] int skip = 0, [FromQuery] int take = 30) =>
        Query(async () => await admin.BooksAsync(libraryId, skip, take, token));

    [HttpPut("books/{id:int}")]
    public Task<IActionResult> UpdateBook(
        int id, AdminBookUpdateRequest request, CancellationToken token) =>
        Command(() => admin.UpdateBookAsync(id, request, token));

    [HttpGet("accounts")]
    public Task<IActionResult> Accounts(
        CancellationToken token, [FromQuery] string? search = null,
        [FromQuery] int skip = 0, [FromQuery] int take = 30) =>
        Query(async () => await admin.AccountsAsync(search, skip, take, token));

    [HttpPut("accounts/{userId:guid}/role")]
    public Task<IActionResult> UpdateRole(
        Guid userId, AccountRoleUpdateRequest request, CancellationToken token) =>
        Command(() => admin.UpdateAccountRoleAsync(userId, request, token));

    private async Task<IActionResult> Command<T>(Func<Task<T>> command)
    {
        Response.Headers.CacheControl = "no-store";
        try
        {
            return Ok(await command());
        }
        catch (BookingValidationException exception)
        {
            return BadRequest(new ValidationProblemDetails(exception.Errors.GroupBy(error => error.Field)
                .ToDictionary(group => group.Key, group => group.Select(error => error.Code).Distinct().ToArray()))
            {
                Status = 400, Title = "Validation failed.", Extensions = { ["code"] = "validation" }
            });
        }
        catch (AdminNotFoundException)
        {
            return NotFound(new ProblemDetails
            {
                Status = 404, Title = "The requested resource was not found.",
                Extensions = { ["code"] = "not_found" }
            });
        }
        catch (LastAdminException)
        {
            return BadRequest(new ProblemDetails
            {
                Status = 400, Title = "The last administrator cannot be demoted.",
                Extensions = { ["code"] = "last_admin" }
            });
        }
    }
}
