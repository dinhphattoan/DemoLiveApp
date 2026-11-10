using LibraryBooking.Api.Contracts;
using LibraryBooking.Api.Infrastructure;
using LibraryBooking.Domain.Contracts;
using LibraryBooking.Infrastructure.Entities;
using LibraryBooking.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using NodaTime;

namespace LibraryBooking.Api.Services;

public sealed class BalanceService(
    AppDbContext db,
    ICurrentUser user,
    SettlementCatchUp settlementCatchUp)
{
    public async Task<BalanceDto> ReadAsync(CancellationToken token)
    {
        var ownerId = RequireOwner();
        await settlementCatchUp.ForOwnerAsync(ownerId, token);
        var balance = await db.LedgerEntries.AsNoTracking()
            .Where(item => item.UserId == ownerId)
            .SumAsync(item => item.Amount, token);
        var chargeCount = await db.LedgerEntries.AsNoTracking()
            .CountAsync(item => item.UserId == ownerId && item.Kind == LedgerKind.Charge, token);
        var inProgressCount = await db.Refunds.AsNoTracking()
            .CountAsync(item => item.UserId == ownerId && item.Status == RefundStatus.InProgress, token);
        var recentCharges = await ChargesQuery(ownerId)
            .OrderByDescending(item => item.CreatedAt).ThenByDescending(item => item.Id)
            .Take(5).ToArrayAsync(token);
        var refunds = await RefundsQuery(ownerId)
            .Where(item => item.Status == RefundStatus.InProgress)
            .OrderBy(item => item.CompletesAt).ThenBy(item => item.BookingId)
            .ThenBy(item => item.OccurrenceDate).Take(5).ToArrayAsync(token);
        return new BalanceDto(balance, "USD", await MapChargesAsync(recentCharges, token),
            await MapRefundsAsync(refunds, token), chargeCount, inProgressCount);
    }

    public async Task<Page<ChargeDto>> ChargesAsync(
        int skip, int take, CancellationToken token)
    {
        QueryValidation.Paging(skip, take);
        var ownerId = RequireOwner();
        await settlementCatchUp.ForOwnerAsync(ownerId, token);
        var query = ChargesQuery(ownerId);
        var total = await query.CountAsync(token);
        var rows = await query.OrderByDescending(item => item.CreatedAt)
            .ThenByDescending(item => item.Id).Skip(skip).Take(take).ToArrayAsync(token);
        return MakePage(await MapChargesAsync(rows, token), total, skip, take);
    }

    public async Task<Page<RefundDto>> RefundsAsync(
        string? status, string? order, int skip, int take, CancellationToken token)
    {
        QueryValidation.Paging(skip, take);
        var ownerId = RequireOwner();
        await settlementCatchUp.ForOwnerAsync(ownerId, token);
        var query = RefundsQuery(ownerId);
        query = status switch
        {
            null or "All" => query,
            "InProgress" => query.Where(item => item.Status == RefundStatus.InProgress),
            "Completed" => query.Where(item => item.Status == RefundStatus.Completed),
            _ => InvalidStatus()
        };
        var total = await query.CountAsync(token);
        query = order switch
        {
            null or "completesAsc" => query.OrderBy(item => item.CompletesAt)
                .ThenBy(item => item.BookingId).ThenBy(item => item.OccurrenceDate),
            "completesDesc" => query.OrderByDescending(item => item.CompletesAt)
                .ThenByDescending(item => item.BookingId).ThenByDescending(item => item.OccurrenceDate),
            "requestedDesc" => query.OrderByDescending(item => item.RequestedAt)
                .ThenByDescending(item => item.BookingId).ThenByDescending(item => item.OccurrenceDate),
            _ => InvalidOrder()
        };
        var rows = await query.Skip(skip).Take(take).ToArrayAsync(token);
        return MakePage(await MapRefundsAsync(rows, token), total, skip, take);
    }

    public async Task<RefundDetailDto?> RefundDetailAsync(
        long bookingId, LocalDate date, CancellationToken token)
    {
        var row = await db.Refunds.AsNoTracking()
            .Where(item => item.BookingId == bookingId && item.OccurrenceDate == date)
            .Join(db.Bookings.AsNoTracking(), refund => refund.BookingId, booking => booking.Id,
                (refund, booking) => new { Refund = refund, Booking = booking })
            .SingleOrDefaultAsync(token);
        if (row is null) return null;
        if (row.Booking.CreatedByUserId != user.Id) throw new BookingForbiddenException();
        return new RefundDetailDto(row.Refund.Amount, row.Refund.Percent, row.Refund.ChargeAmount,
            row.Refund.RequestedAt, row.Refund.CompletesAt, row.Refund.CompletedAt,
            row.Refund.Status, new BookingLinkDto(row.Booking.Id, row.Booking.ReferenceNumber));
    }

    private IQueryable<LedgerEntry> ChargesQuery(Guid ownerId) =>
        db.LedgerEntries.AsNoTracking()
            .Where(item => item.UserId == ownerId && item.Kind == LedgerKind.Charge);

    private IQueryable<Refund> RefundsQuery(Guid ownerId) =>
        db.Refunds.AsNoTracking().Where(item => item.UserId == ownerId);

    private async Task<ChargeDto[]> MapChargesAsync(
        LedgerEntry[] entries, CancellationToken token)
    {
        if (entries.Length == 0) return [];
        var bookingIds = entries.Select(entry => entry.BookingId!.Value).Distinct().ToArray();
        var bookings = await db.Bookings.AsNoTracking()
            .Where(item => bookingIds.Contains(item.Id)).ToDictionaryAsync(item => item.Id, token);
        return entries.Select(entry =>
        {
            var booking = bookings[entry.BookingId!.Value];
            var date = entry.OccurrenceDate!.Value;
            var movedTo = booking.OccurrenceOutcomes
            .SingleOrDefault(item => item.Date == date)?.MovedToBookingId;
            return new ChargeDto(entry.Id, booking.Id, movedTo ?? booking.Id,
                booking.ReferenceNumber, date, decimal.Abs(entry.Amount), entry.CreatedAt);
        }).ToArray();
    }

    private async Task<RefundDto[]> MapRefundsAsync(
        Refund[] refunds, CancellationToken token)
    {
        if (refunds.Length == 0) return [];
        var bookingIds = refunds.Select(refund => refund.BookingId).Distinct().ToArray();
        var bookings = await db.Bookings.AsNoTracking()
            .Where(item => bookingIds.Contains(item.Id)).ToDictionaryAsync(item => item.Id, token);
        return refunds.Select(refund => new RefundDto(
            refund.BookingId, bookings[refund.BookingId].ReferenceNumber, refund.OccurrenceDate,
            refund.Amount, refund.ChargeAmount, refund.Percent, refund.RequestedAt,
            refund.CompletesAt, refund.CompletedAt, refund.Status)).ToArray();
    }

    private Guid RequireOwner() => user.Id ??
        throw new BookingForbiddenException();

    private static Page<T> MakePage<T>(T[] items, int total, int skip, int take)
    {
        var hasMore = (long)skip + items.Length < total;
        return new Page<T>(items, total, skip, take, hasMore, hasMore ? skip + items.Length : null);
    }

    private static IQueryable<Refund> InvalidStatus()
    {
        QueryValidation.Fail("status", "invalid_status");
        return null!;
    }

    private static IOrderedQueryable<Refund> InvalidOrder()
    {
        QueryValidation.Fail("order", "invalid_order");
        return null!;
    }

}
