using LibraryBooking.Api.Contracts;
using LibraryBooking.Infrastructure.Entities;
using LibraryBooking.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NodaTime;

namespace LibraryBooking.Api.Controllers;

[ApiController]
[Authorize]
[Route("api")]
public sealed class ReferenceController(AppDbContext db, IClock clock) : ControllerBase
{
    [HttpGet("branches")]
    public async Task<IActionResult> Branches(CancellationToken cancellationToken)
    {
        var branches = await db.Branches.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync(cancellationToken);
        var links = await db.BranchLibraries.AsNoTracking().ToArrayAsync(cancellationToken);
        return Ok(branches.Select(x => new
        {
            x.Id, x.Name, x.Facilities,
            LibraryIds = links.Where(link => link.BranchId == x.Id).Select(link => link.LibraryId).Order().ToArray()
        }));
    }

    [HttpGet("libraries")]
    public async Task<IActionResult> Libraries([FromQuery] int[] branchIds, CancellationToken cancellationToken)
    {
        await ValidateIds(branchIds, db.Branches.Select(x => x.Id), "branchIds", cancellationToken);
        if (!ModelState.IsValid) return ValidationFailure();
        var query = db.Libraries.AsNoTracking();
        if (branchIds.Length != 0)
            query = query.Where(library => db.BranchLibraries.Any(
                link => link.LibraryId == library.Id && branchIds.Contains(link.BranchId)));
        var libraries = await query.OrderBy(x => x.Id).ToArrayAsync(cancellationToken);
        var links = await db.BranchLibraries.AsNoTracking().ToArrayAsync(cancellationToken);
        var now = clock.GetCurrentInstant();
        return Ok(libraries.Select(x => new
        {
            x.Id, x.Name, x.TimeZoneId, NowLocal = now.InZone(DateTimeZoneProviders.Tzdb[x.TimeZoneId]).LocalDateTime,
            BranchIds = links.Where(link => link.LibraryId == x.Id).Select(link => link.BranchId).Order().ToArray()
        }));
    }

    [HttpGet("genres")]
    public async Task<IActionResult> Genres(CancellationToken cancellationToken) =>
        Ok((await GenreQuery().OrderBy(x => x.Id).ToArrayAsync(cancellationToken)).Select(MapGenre));

    [HttpGet("books")]
    public async Task<IActionResult> Books(
        [FromQuery] BookFilter filter, CancellationToken cancellationToken,
        [FromQuery] int skip = 0, [FromQuery] int take = 30)
    {
        if (skip < 0) ModelState.AddModelError("skip", "out_of_range");
        if (take is < 1 or > 100) ModelState.AddModelError("take", "out_of_range");
        await ValidateFilter(filter, cancellationToken);
        if (!ModelState.IsValid) return ValidationFailure();
        var query = Filter(filter);
        var total = await query.CountAsync(cancellationToken);
        var books = await query.OrderBy(x => x.Id).Skip(skip).Take(take)
            .Join(db.Libraries, book => book.LibraryId, library => library.Id, (book, library) => new
            {
                book.Id, book.Title, book.AuthorName, book.Version, book.LibraryId,
                LibraryName = library.Name, library.TimeZoneId, book.HourlyPrice
            }).OrderBy(x => x.Id).ToArrayAsync(cancellationToken);
        var ids = books.Select(x => x.Id).ToArray();
        var genres = await db.BookGenres.AsNoTracking().Where(x => ids.Contains(x.BookId))
            .Join(GenreQuery(), link => link.GenreTagId, genre => genre.Id,
                (link, genre) => new { link.BookId, Genre = genre })
            .ToArrayAsync(cancellationToken);
        var items = books.Select(x =>
        {
            var details = genres.Where(g => g.BookId == x.Id).Select(g => g.Genre).OrderBy(g => g.Id)
                .Select(MapGenre).ToArray();
            return new BookDto(x.Id, x.Title, x.AuthorName, x.Version, x.LibraryId, x.LibraryName,
                x.TimeZoneId, x.HourlyPrice, details.Select(g => g.Id).ToArray(), details);
        }).ToArray();
        var hasMore = (long)skip + items.Length < total;
        return Ok(new Page<BookDto>(items, total, skip, take, hasMore, hasMore ? skip + items.Length : null));
    }

    [HttpGet("books/ids")]
    public async Task<IActionResult> BookIds([FromQuery] BookFilter filter, CancellationToken cancellationToken)
    {
        await ValidateFilter(filter, cancellationToken);
        if (!ModelState.IsValid) return ValidationFailure();
        return Ok(await Filter(filter).OrderBy(x => x.Id).Select(x => x.Id).ToArrayAsync(cancellationToken));
    }

    private IQueryable<GenreTag> GenreQuery() => db.GenreTags.AsNoTracking();

    private static GenreDto MapGenre(GenreTag genre) =>
        new(genre.Id, genre.Name, genre.Category, genre.Code, genre.Color);

    private IQueryable<Book> Filter(BookFilter filter)
    {
        var query = db.Books.AsNoTracking();
        if (filter.BranchIds.Length != 0)
            query = query.Where(book => db.BranchLibraries.Any(link =>
                link.LibraryId == book.LibraryId && filter.BranchIds.Contains(link.BranchId)));
        if (filter.LibraryIds.Length != 0)
            query = query.Where(book => filter.LibraryIds.Contains(book.LibraryId));
        if (filter.GenreIds.Length != 0)
            query = query.Where(book => db.BookGenres.Any(link =>
                link.BookId == book.Id && filter.GenreIds.Contains(link.GenreTagId)));
        if (!string.IsNullOrWhiteSpace(filter.Q))
        {
            var q = filter.Q.Trim().ToLowerInvariant();
            query = query.Where(book => book.Title.ToLower().Contains(q) || book.AuthorName.ToLower().Contains(q));
        }
        return query;
    }

    private async Task ValidateFilter(BookFilter filter, CancellationToken cancellationToken)
    {
        await ValidateIds(filter.BranchIds, db.Branches.Select(x => x.Id), "branchIds", cancellationToken);
        await ValidateIds(filter.LibraryIds, db.Libraries.Select(x => x.Id), "libraryIds", cancellationToken);
        await ValidateIds(filter.GenreIds, db.GenreTags.Select(x => x.Id), "genreIds", cancellationToken);
    }

    private async Task ValidateIds(int[] values, IQueryable<int> known, string field, CancellationToken cancellationToken)
    {
        var ids = values.Distinct().ToArray();
        if (ids.Any(id => id <= 0))
            ModelState.AddModelError(field, "out_of_range");
        else if (ids.Length != 0 && await known.CountAsync(id => ids.Contains(id), cancellationToken) != ids.Length)
            ModelState.AddModelError(field, "not_found");
    }

    private IActionResult ValidationFailure() => BadRequest(new ValidationProblemDetails(ModelState)
    {
        Status = 400, Title = "Validation failed.", Extensions = { ["code"] = "validation" }
    });
}
