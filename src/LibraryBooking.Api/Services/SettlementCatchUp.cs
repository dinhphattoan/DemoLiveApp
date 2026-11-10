using LibraryBooking.Domain.Contracts;
using LibraryBooking.Infrastructure.Entities;
using LibraryBooking.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using NodaTime;

namespace LibraryBooking.Api.Services;

public sealed class SettlementOptions
{
    public int IntervalSeconds { get; set; } = 30;
    public int BatchSize { get; set; } = 100;
}

public sealed class SettlementCatchUp(
    AppDbContext db,
    SettlementService settlement,
    IClock clock,
    Microsoft.Extensions.Options.IOptions<SettlementOptions> options)
{
    public Task ForBooksAsync(IEnumerable<int> bookIds, CancellationToken token)
    {
        var ids = bookIds.Where(id => id > 0).Distinct().ToArray();
        if (ids.Length == 0) return Task.CompletedTask;
        var bookings = db.Bookings.AsNoTracking().Where(item => ids.Contains(item.BookId));
        var refunds = db.Refunds.AsNoTracking().Where(item =>
            db.Bookings.Any(booking => booking.Id == item.BookingId && ids.Contains(booking.BookId)));
        return CatchUpAsync(bookings, refunds, token);
    }

    public Task ForOwnerAsync(Guid ownerId, CancellationToken token)
    {
        var bookings = db.Bookings.AsNoTracking().Where(item => item.CreatedByUserId == ownerId);
        var refunds = db.Refunds.AsNoTracking().Where(item =>
            db.Bookings.Any(booking => booking.Id == item.BookingId && booking.CreatedByUserId == ownerId));
        return CatchUpAsync(bookings, refunds, token);
    }

    public Task ForBookingAsync(long bookingId, CancellationToken token)
    {
        var bookings = db.Bookings.AsNoTracking().Where(item => item.Id == bookingId);
        var refunds = db.Refunds.AsNoTracking().Where(item => item.BookingId == bookingId);
        return CatchUpAsync(bookings, refunds, token);
    }

    public Task ForAllAsync(CancellationToken token) =>
        CatchUpAsync(db.Bookings.AsNoTracking(), db.Refunds.AsNoTracking(), token);

    private async Task CatchUpAsync(
        IQueryable<Booking> bookings, IQueryable<Refund> refunds, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var now = clock.GetCurrentInstant();
            var batchSize = options.Value.BatchSize;
            var bookingIds = await bookings
                .Where(item => item.Status == BookingStatus.Active &&
                    item.NextDueAt <= now)
                .OrderBy(item => item.NextDueAt).ThenBy(item => item.Id)
                .Select(item => item.Id).Take(batchSize).ToArrayAsync(token);
            var refundBookingIds = await refunds
                .Where(item => item.Status == RefundStatus.InProgress && item.CompletesAt <= now)
                .OrderBy(item => item.CompletesAt).ThenBy(item => item.BookingId)
                .Select(item => item.BookingId).Distinct().Take(batchSize).ToArrayAsync(token);
            var ids = bookingIds.Concat(refundBookingIds).Distinct().Order().ToArray();
            if (ids.Length == 0) return;

            var settled = await settlement.SettleAsync(ids, SettlementRunMode.ReadCatchUp, token);
            if (settled == 0) return;
        }
    }
}
