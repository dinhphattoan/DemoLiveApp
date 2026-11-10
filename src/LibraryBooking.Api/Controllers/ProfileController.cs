using LibraryBooking.Api.Contracts;
using LibraryBooking.Api.Infrastructure;
using LibraryBooking.Infrastructure.Entities;
using LibraryBooking.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NodaTime;

namespace LibraryBooking.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/profile")]
public sealed class ProfileController(
    AppDbContext db, UserManager<ApplicationUser> users, ICurrentUser currentUser, IClock clock) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        var user = await users.FindByIdAsync(currentUser.Id!.Value.ToString());
        return Ok(await Map(user!, cancellationToken));
    }

    [HttpPut]
    public async Task<IActionResult> Put(UpdateProfileRequest request, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var now = clock.GetCurrentInstant();
        if (request.DateOfBirth > now.InUtc().Date)
            ModelState.AddModelError("dateOfBirth", "future_date");
        if (request.DateOfBirth is { Year: < 1 or > 9999 })
            ModelState.AddModelError("dateOfBirth", "out_of_range");
        if (request.BranchId is { } branch &&
            !await db.Branches.AnyAsync(x => x.Id == branch, cancellationToken))
            ModelState.AddModelError("branchId", "not_found");
        var ids = (request.FavoriteGenreIds ?? []).Distinct().ToArray();
        if (await db.GenreTags.CountAsync(x => ids.Contains(x.Id), cancellationToken) != ids.Length)
            ModelState.AddModelError("favoriteGenreIds", "not_found");
        if (!ModelState.IsValid) return ValidationFailure();
        var user = (await users.FindByIdAsync(currentUser.Id!.Value.ToString()))!;
        user.Name = request.Name;
        user.DateOfBirth = request.DateOfBirth!.Value;
        user.Bio = request.Bio;
        user.BranchId = request.BranchId;
        user.UpdatedAt = now;
        var favorites = await db.UserFavoriteGenres.Where(x => x.UserId == user.Id).ToArrayAsync(cancellationToken);
        db.UserFavoriteGenres.RemoveRange(favorites.Where(x => !ids.Contains(x.GenreTagId)));
        var existing = favorites.Select(x => x.GenreTagId).ToHashSet();
        db.UserFavoriteGenres.AddRange(ids.Where(id => !existing.Contains(id))
            .Select(id => new UserFavoriteGenre { UserId = user.Id, GenreTagId = id }));
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Ok(await Map(user, cancellationToken));
    }

    private async Task<ProfileDto> Map(ApplicationUser user, CancellationToken cancellationToken)
    {
        var genres = await db.UserFavoriteGenres.AsNoTracking().Where(x => x.UserId == user.Id)
            .Join(db.GenreTags, favorite => favorite.GenreTagId, genre => genre.Id,
                (_, genre) => genre)
            .OrderBy(x => x.Id)
            .Select(genre => new GenreDto(genre.Id, genre.Name, genre.Category, genre.Code, genre.Color))
            .ToArrayAsync(cancellationToken);
        return new ProfileDto(user.Name, user.Email!,
            Period.Between(user.DateOfBirth, clock.GetCurrentInstant().InUtc().Date, PeriodUnits.Years).Years,
            user.DateOfBirth, user.Bio, user.BranchId, genres.Select(x => x.Id).ToArray(), genres,
            user.CreatedAt, user.UpdatedAt);
    }

    private IActionResult ValidationFailure() => BadRequest(new ValidationProblemDetails(ModelState)
    {
        Status = 400, Title = "Validation failed.", Extensions = { ["code"] = "validation" }
    });
}
