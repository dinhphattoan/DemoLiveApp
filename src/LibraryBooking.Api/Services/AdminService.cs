using LibraryBooking.Api.Contracts;
using LibraryBooking.Api.Infrastructure;
using LibraryBooking.Domain.Contracts;
using LibraryBooking.Infrastructure.Entities;
using LibraryBooking.Infrastructure.Persistence;
using LibraryBooking.Infrastructure.Repositories;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using NodaTime;

namespace LibraryBooking.Api.Services;

public sealed class AdminService(
    AppDbContext db,
    IUnitOfWork unitOfWork,
    IBookLockRepository bookLocks,
    UserManager<ApplicationUser> users,
    ICurrentUser currentUser,
    IClock clock,
    SettlementCatchUp settlementCatchUp)
{
    private const string Currency = "USD";

    public async Task<FinanceDto> FinanceAsync(CancellationToken token)
    {
        await settlementCatchUp.ForAllAsync(token);
        var charges = await db.LedgerEntries.AsNoTracking()
            .Where(item => item.Kind == LedgerKind.Charge)
            .SumAsync(item => -item.Amount, token);
        var refunds = await db.LedgerEntries.AsNoTracking()
            .Where(item => item.Kind == LedgerKind.RefundCompleted)
            .SumAsync(item => item.Amount, token);
        return new FinanceDto(charges, refunds, charges - refunds);
    }

    public async Task<Page<LedgerEntryDto>> TransactionsAsync(
        string? kind, int skip, int take, CancellationToken token)
    {
        QueryValidation.Paging(skip, take);
        await settlementCatchUp.ForAllAsync(token);
        var query = db.LedgerEntries.AsNoTracking().AsQueryable();
        if (kind is not null)
        {
            if (!Enum.TryParse<LedgerKind>(kind, ignoreCase: false, out var selected) ||
                !Enum.IsDefined(selected))
                QueryValidation.Fail("kind", "invalid_kind");
            query = query.Where(item => item.Kind == selected);
        }
        var total = await query.CountAsync(token);
        var rows = await query.OrderByDescending(item => item.CreatedAt)
            .ThenByDescending(item => item.Id).Skip(skip).Take(take).ToArrayAsync(token);
        var items = rows.Select(item => new LedgerEntryDto(
            item.Id, item.Kind, item.Amount, item.Currency, item.BookingId,
            item.OccurrenceDate, item.CreatedAt, item.Description)).ToArray();
        return MakePage(items, total, skip, take);
    }

    public async Task<RuleSetDto?> CurrentRulesAsync(CancellationToken token)
    {
        var rules = await db.BookingRuleSets.AsNoTracking()
            .SingleOrDefaultAsync(item => item.IsCurrent, token);
        return rules is null ? null : MapRules(rules);
    }

    public async Task<RuleSetDto> UpdateRulesAsync(
        RuleSetUpdateRequest request, CancellationToken token)
    {
        var errors = new List<LibraryBooking.Domain.Common.ValidationError>();
        if (request.CancellationDeadlineMinutes is null or < 0 or > 525600)
            errors.Add(new("out_of_range", "cancellationDeadlineMinutes", "Must be between 0 and 525600."));
        if (request.RefundMode is null || !Enum.IsDefined(request.RefundMode.Value))
            errors.Add(new("invalid_value", "refundMode", "A supported refund mode is required."));
        if (request.RefundPercent is null or < 0 or > 100)
            errors.Add(new("out_of_range", "refundPercent", "Must be between 0 and 100."));
        if (request.RefundCompletionHours is null or < 0 or > 8760)
            errors.Add(new("out_of_range", "refundCompletionHours", "Must be between 0 and 8760."));
        if (errors.Count != 0) throw new BookingValidationException(errors);

        await unitOfWork.BeginTransactionAsync(token);
        try
        {
            var current = await LockCurrentRulesAsync(token)
                ?? throw new InvalidOperationException("No current booking rule set is configured.");
            current.IsCurrent = false;
            await unitOfWork.SaveChangesAsync(token);
            var nextVersion = checked(await db.BookingRuleSets.MaxAsync(item => item.Id, token) + 1);
            var created = new BookingRuleSet
            {
                Id = nextVersion,
                CancellationDeadlineMinutes = request.CancellationDeadlineMinutes!.Value,
                RefundMode = request.RefundMode!.Value,
                RefundPercent = request.RefundPercent!.Value,
                RefundCompletionHours = request.RefundCompletionHours!.Value,
                CreatedAt = clock.GetCurrentInstant(),
                CreatedByUserId = currentUser.Id!.Value,
                IsCurrent = true
            };
            db.BookingRuleSets.Add(created);
            await unitOfWork.CommitAsync(token);
            return MapRules(created);
        }
        catch
        {
            await unitOfWork.RollbackAsync(CancellationToken.None);
            throw;
        }
    }

    public async Task<Page<AdminBookDto>> BooksAsync(
        int? libraryId, int skip, int take, CancellationToken token)
    {
        QueryValidation.Paging(skip, take);
        if (libraryId is <= 0) QueryValidation.Fail("libraryId", "out_of_range");
        var query = db.Books.AsNoTracking();
        if (libraryId is { } id) query = query.Where(item => item.LibraryId == id);
        var total = await query.CountAsync(token);
        var rows = await query.OrderBy(item => item.Title).ThenBy(item => item.Id)
            .Skip(skip).Take(take).ToArrayAsync(token);
        var bookIds = rows.Select(item => item.Id).ToArray();
        var libraryIds = rows.Select(item => item.LibraryId).Distinct().ToArray();
        var libraries = await db.Libraries.AsNoTracking()
            .Where(item => libraryIds.Contains(item.Id)).ToDictionaryAsync(item => item.Id, token);
        var genreIds = await db.BookGenres.AsNoTracking().Where(item => bookIds.Contains(item.BookId))
            .OrderBy(item => item.GenreTagId).ToArrayAsync(token);
        var genresByBook = genreIds.ToLookup(item => item.BookId, item => item.GenreTagId);
        var items = rows.Select(row => new AdminBookDto(
            row.Id, row.Title, row.AuthorName, row.Version,
            row.LibraryId, libraries[row.LibraryId].Name, libraries[row.LibraryId].TimeZoneId,
            row.HourlyPrice, genresByBook[row.Id].ToArray())).ToArray();
        return MakePage(items, total, skip, take);
    }

    public async Task<AdminBookDto> UpdateBookAsync(
        int id, AdminBookUpdateRequest request, CancellationToken token)
    {
        if (id <= 0) QueryValidation.Fail("id", "out_of_range");
        if (request.HourlyPrice is null || request.HourlyPrice < 0 ||
            request.HourlyPrice > 9_999_999_999.99m ||
            decimal.Round(request.HourlyPrice.Value, 2) != request.HourlyPrice.Value)
            throw new BookingValidationException(
                [new("out_of_range", "hourlyPrice", "Price must be a non-negative amount with at most two decimals.")]);

        await unitOfWork.BeginTransactionAsync(token);
        try
        {
            var locked = await bookLocks.LockBooksAsync([id], cancellationToken: token);
            if (locked.Count == 0) throw new AdminNotFoundException();
            var book = locked[0];
            book.HourlyPrice = request.HourlyPrice.Value;
            book.ModifiedAt = clock.GetCurrentInstant();
            await unitOfWork.CommitAsync(token);
            var library = await db.Libraries.AsNoTracking()
                .SingleAsync(item => item.Id == book.LibraryId, token);
            var genres = await db.BookGenres.AsNoTracking().Where(item => item.BookId == id)
                .OrderBy(item => item.GenreTagId).Select(item => item.GenreTagId).ToArrayAsync(token);
            return new AdminBookDto(book.Id, book.Title, book.AuthorName, book.Version,
                book.LibraryId, library.Name, library.TimeZoneId, book.HourlyPrice, genres);
        }
        catch
        {
            await unitOfWork.RollbackAsync(CancellationToken.None);
            throw;
        }
    }

    public async Task<Page<AdminAccountDto>> AccountsAsync(
        string? search, int skip, int take, CancellationToken token)
    {
        QueryValidation.Paging(skip, take);
        if (search?.Length > 100) QueryValidation.Fail("search", "length");
        var term = search?.Trim();
        var query = db.Users.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(term))
            query = query.Where(item => EF.Functions.ILike(item.Email!, $"%{term}%") ||
                                        EF.Functions.ILike(item.Name, $"%{term}%"));
        var total = await query.CountAsync(token);
        var rows = await query.OrderBy(item => item.Name).ThenBy(item => item.Id)
            .Skip(skip).Take(take).ToArrayAsync(token);
        var userIds = rows.Select(item => item.Id).ToArray();
        var memberships = await (from membership in db.UserRoles.AsNoTracking()
                                 join role in db.Roles.AsNoTracking() on membership.RoleId equals role.Id
                                 where userIds.Contains(membership.UserId)
                                 select new { membership.UserId, role.Name }).ToArrayAsync(token);
        var rolesByUser = memberships.ToDictionary(item => item.UserId, item => item.Name!);
        return MakePage(rows.Select(item => new AdminAccountDto(
            item.Id, item.Email!, item.Name, rolesByUser[item.Id])).ToArray(), total, skip, take);
    }

    public async Task<AdminAccountDto> UpdateAccountRoleAsync(
        Guid userId, AccountRoleUpdateRequest request, CancellationToken token)
    {
        if (request.Role is not (ApplicationRoles.Admin or ApplicationRoles.Community))
            throw new BookingValidationException(
                [new("invalid_role", "role", "Role must be Admin or Community.")]);
        await unitOfWork.BeginTransactionAsync(token);
        try
        {
            await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(917003012)", token);
            var account = await users.FindByIdAsync(userId.ToString());
            if (account is null) throw new AdminNotFoundException();
            var currentRoles = await users.GetRolesAsync(account);
            if (currentRoles.Count > 1)
                throw new InvalidOperationException("An account has more than one exclusive role.");
            var currentRole = currentRoles.SingleOrDefault();
            if (currentRole != request.Role)
            {
                if (currentRole == ApplicationRoles.Admin && request.Role == ApplicationRoles.Community)
                {
                    var adminRoleId = await db.Roles.Where(role => role.Name == ApplicationRoles.Admin)
                        .Select(role => role.Id).SingleAsync(token);
                    if (await db.UserRoles.CountAsync(role => role.RoleId == adminRoleId, token) <= 1)
                        throw new LastAdminException();
                }

                if (currentRole is not null)
                {
                    var removed = await users.RemoveFromRoleAsync(account, currentRole);
                    if (!removed.Succeeded) throw new InvalidOperationException("Role removal failed.");
                }
                var added = await users.AddToRoleAsync(account, request.Role);
                if (!added.Succeeded) throw new InvalidOperationException("Role assignment failed.");
                var stamped = await users.UpdateSecurityStampAsync(account);
                if (!stamped.Succeeded) throw new InvalidOperationException("Session revocation failed.");
            }
            await unitOfWork.CommitAsync(token);
            return new AdminAccountDto(account.Id, account.Email!, account.Name, request.Role);
        }
        catch
        {
            await unitOfWork.RollbackAsync(CancellationToken.None);
            throw;
        }
    }

    private async Task<BookingRuleSet?> LockCurrentRulesAsync(CancellationToken token)
    {
        while (true)
        {
            var current = await db.BookingRuleSets.FromSqlRaw(
                    "SELECT * FROM booking_rule_sets WHERE is_current FOR UPDATE")
                .AsNoTracking().SingleOrDefaultAsync(token);
            if (current is not null)
            {
                var tracked = db.ChangeTracker.Entries<BookingRuleSet>()
                    .SingleOrDefault(entry => entry.Entity.Id == current.Id);
                if (tracked is null)
                {
                    db.Attach(current);
                    return current;
                }
                tracked.CurrentValues.SetValues(current);
                tracked.OriginalValues.SetValues(current);
                return tracked.Entity;
            }
            if (!await db.BookingRuleSets.AnyAsync(item => item.IsCurrent, token)) return null;
        }
    }

    private static RuleSetDto MapRules(BookingRuleSet rules) => new(
        rules.Id, rules.CancellationDeadlineMinutes, rules.RefundMode,
        rules.RefundPercent, rules.RefundCompletionHours, Currency, rules.CreatedAt);

    private static Page<T> MakePage<T>(T[] items, int total, int skip, int take)
    {
        var hasMore = (long)skip + items.Length < total;
        return new Page<T>(items, total, skip, take, hasMore, hasMore ? skip + items.Length : null);
    }

}

public sealed class AdminNotFoundException() : Exception("The requested resource was not found.");
public sealed class LastAdminException() : Exception("The last administrator cannot be demoted.");
