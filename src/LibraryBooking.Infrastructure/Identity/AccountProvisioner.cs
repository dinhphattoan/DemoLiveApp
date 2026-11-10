using LibraryBooking.Domain.Contracts;
using LibraryBooking.Infrastructure.Entities;
using LibraryBooking.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using NodaTime;

namespace LibraryBooking.Infrastructure.Identity;

public sealed class AccountProvisioner(
    AppDbContext db, UserManager<ApplicationUser> users, IClock clock)
{
    public async Task<IdentityResult> CreateInTransactionAsync(
        ApplicationUser user, string password, string role, IEnumerable<int> favoriteIds,
        UserLoginEvent registration, CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Account provisioning requires a transaction.");
        if (role is not ("Admin" or "Community"))
            throw new ArgumentOutOfRangeException(nameof(role));
        var created = await users.CreateAsync(user, password);
        if (!created.Succeeded) return created;
        var membership = await users.AddToRoleAsync(user, role);
        if (!membership.Succeeded) return membership;
        db.UserFavoriteGenres.AddRange(favoriteIds.Distinct().Select(id => new UserFavoriteGenre
        {
            UserId = user.Id, GenreTagId = id
        }));
        db.LedgerEntries.Add(new LedgerEntry
        {
            UserId = user.Id, Kind = LedgerKind.InitialGrant, Amount = 1000m, Currency = "USD",
            CreatedAt = clock.GetCurrentInstant(), Description = "Initial account grant"
        });
        registration.UserId = user.Id;
        db.UserLoginEvents.Add(registration);
        await db.SaveChangesAsync(cancellationToken);
        return IdentityResult.Success;
    }
}
