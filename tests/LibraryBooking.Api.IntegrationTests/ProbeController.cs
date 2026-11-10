using LibraryBooking.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using Npgsql;

namespace LibraryBooking.Api.IntegrationTests;

// This controller is registered only by the test factory, never by the production API.
[ApiController]
[Route("_probe")]
public sealed class ProbeController(IClock clock, AppDbContext context) : ControllerBase
{
    [HttpGet("clock")]
    public object Clock() => new { now = clock.GetCurrentInstant(), date = new LocalDate(2026, 11, 10) };

    [HttpGet("error/{state}")]
    public IActionResult Error(string state) => throw state switch
    {
        "concurrency" => new DbUpdateConcurrencyException("sensitive concurrency data"),
        "unknown" => new Exception("sensitive database password SQL"),
        _ => new DbUpdateException("sensitive SQL", new PostgresException(
            "sensitive password SQL", "ERROR", "ERROR", state))
    };

    [HttpGet("lock/{id:int}")]
    public async Task<IActionResult> Lock(int id, CancellationToken cancellationToken)
    {
        var work = HttpContext.RequestServices.GetRequiredService<LibraryBooking.Infrastructure.Repositories.IUnitOfWork>();
        await work.BeginTransactionAsync(cancellationToken);
        var books = HttpContext.RequestServices.GetRequiredService<LibraryBooking.Infrastructure.Repositories.IBookLockRepository>();
        await books.LockBooksAsync([id], cancellationToken: cancellationToken);
        await work.CommitAsync(cancellationToken);
        return Ok();
    }

    [HttpGet("database-error")]
    public async Task<IActionResult> DatabaseError()
    {
        await context.Database.ExecuteSqlRawAsync("SELECT * FROM deliberately_missing_test_table");
        return Ok();
    }
}
