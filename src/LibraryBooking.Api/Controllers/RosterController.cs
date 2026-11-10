using LibraryBooking.Api.Contracts;
using LibraryBooking.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LibraryBooking.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/roster")]
public sealed class RosterController(RosterService roster) : QueryControllerBase
{
    [HttpGet]
    public Task<IActionResult> Roster([FromQuery] RosterFilter filter, CancellationToken token) =>
        Query(async () => await roster.ReadAsync(filter, null, token));

    [HttpGet("libraries/{libraryId:int:min(1)}")]
    public Task<IActionResult> Library(int libraryId, [FromQuery] RosterFilter filter, CancellationToken token) =>
        Query(async () => (await roster.ReadAsync(filter, libraryId, token)).Sections.FirstOrDefault());
}
