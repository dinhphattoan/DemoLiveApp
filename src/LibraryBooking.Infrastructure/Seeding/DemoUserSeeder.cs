using LibraryBooking.Domain.Contracts;
using LibraryBooking.Infrastructure.Entities;
using LibraryBooking.Infrastructure.Identity;
using LibraryBooking.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using NodaTime;

namespace LibraryBooking.Infrastructure.Seeding;

public sealed record DemoAccount(string UserName, string Email, string Password, string Role)
{
    public override string ToString() => $"DemoAccount {{ UserName = {UserName}, Role = {Role} }}";
}

public sealed class DemoUserSeeder(
    AppDbContext db, UserManager<ApplicationUser> users, AccountProvisioner provisioner, IClock clock)
{
    public async Task SeedAsync(IReadOnlyList<DemoAccount> accounts, CancellationToken cancellationToken = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(917003011)", cancellationToken);
        ApplicationUser? admin = null;
        foreach (var account in accounts)
        {
            var user = await users.FindByNameAsync(account.UserName);
            if (user is null)
            {
                if (await users.FindByEmailAsync(account.Email) is not null)
                    throw new InvalidOperationException("Demo account email is already in use.");
                var now = clock.GetCurrentInstant();
                user = new ApplicationUser
                {
                    UserName = account.UserName, Email = account.Email, Name = account.UserName,
                    DateOfBirth = new LocalDate(1995, 6, 15), CreatedAt = now, UpdatedAt = now
                };
                var result = await provisioner.CreateInTransactionAsync(user, account.Password, account.Role, [],
                    new UserLoginEvent { Event = LoginEventKind.Registered, OccurredAt = now }, cancellationToken);
                if (!result.Succeeded)
                    throw new InvalidOperationException("Demo account initialization failed: " +
                        string.Join(", ", result.Errors.Select(error => error.Code)));
            }
            // Never take over, reset passwords or change privileges of an existing account.
            if (user.Email != account.Email ||
                !(await users.GetRolesAsync(user)).SequenceEqual([account.Role]) ||
                !await users.CheckPasswordAsync(user, account.Password) ||
                !await db.LedgerEntries.AnyAsync(x => x.UserId == user.Id &&
                    x.Kind == LedgerKind.InitialGrant && x.Amount == 1000m && x.Currency == "USD", cancellationToken))
                throw new InvalidOperationException("Existing demo account does not match the enabled configuration.");
            if (account.Role == "Admin") admin = user;
        }
        if (admin is null) throw new InvalidOperationException("Demo initialization requires its administrator.");
        if (!await db.BookingRuleSets.AnyAsync(x => x.Id == 1, cancellationToken))
        {
            if (await db.BookingRuleSets.AnyAsync(cancellationToken))
                throw new InvalidOperationException("Cannot initialize demo rule v1 over existing rules.");
            db.BookingRuleSets.Add(new BookingRuleSet
            {
                Id = 1, CancellationDeadlineMinutes = 1440, RefundMode = RefundMode.RefundOnCancellation,
                RefundPercent = 50, RefundCompletionHours = 48, IsCurrent = true,
                CreatedByUserId = admin.Id, CreatedAt = clock.GetCurrentInstant()
            });
        }
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }
}
