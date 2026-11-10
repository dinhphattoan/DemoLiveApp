using LibraryBooking.Api.Contracts;
using LibraryBooking.Api.Infrastructure;
using LibraryBooking.Domain.Contracts;
using LibraryBooking.Domain.Pricing;
using LibraryBooking.Domain.Scheduling;
using LibraryBooking.Domain.Time;
using LibraryBooking.Infrastructure.Entities;
using LibraryBooking.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using NodaTime;

namespace LibraryBooking.Api.Services;

public sealed class BookingQueryService(
    AppDbContext db, ICurrentUser user, IClock clock, SettlementCatchUp settlementCatchUp)
{
    public async Task<Page<BookingSummaryDto>> MineAsync(
        string? status, int skip, int take, CancellationToken token)
    {
        QueryValidation.Paging(skip, take);
        BookingStatus? selected = status switch
        {
            null or "All" => null,
            "Active" => BookingStatus.Active,
            "Cancelled" => BookingStatus.Cancelled,
            "Returned" => BookingStatus.Returned,
            _ => InvalidStatus()
        };
        if (user.Id is { } ownerId)
            await settlementCatchUp.ForOwnerAsync(ownerId, token);
        var query = db.Bookings.AsNoTracking().Where(x => x.CreatedByUserId == user.Id);
        if (selected is { } value) query = query.Where(x => x.Status == value);
        var total = await query.CountAsync(token);
        var rows = await query.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id)
            .Skip(skip).Take(take)
            .Join(db.Books, b => b.BookId, book => book.Id, (b, book) => new { Booking = b, book.Title })
            .OrderByDescending(x => x.Booking.CreatedAt).ThenByDescending(x => x.Booking.Id)
            .ToArrayAsync(token);
        var parentIds = rows.Where(x => x.Booking.SplitFromBookingId.HasValue)
            .Select(x => x.Booking.SplitFromBookingId!.Value).Distinct().ToArray();
        var parents = await db.Bookings.AsNoTracking().Where(x => parentIds.Contains(x.Id))
            .Select(x => new BookingLinkDto(x.Id, x.ReferenceNumber)).ToDictionaryAsync(x => x.Id, token);
        var items = rows.Select(row =>
        {
            var b = row.Booking;
            return new BookingSummaryDto(b.Id, b.ReferenceNumber, b.BookId, row.Title,
                b.LibraryId, b.LibraryNameSnapshot, b.TimeZoneId, b.StartTime, b.EndTime,
                BookingMapping.MapSchedule(b), b.Status, b.CreatedAt,
                b.SplitFromBookingId is { } parent ? parents.GetValueOrDefault(parent) : null);
        }).ToArray();
        var hasMore = (long)skip + items.Length < total;
        return new Page<BookingSummaryDto>(items, total, skip, take, hasMore, hasMore ? skip + items.Length : null);
    }

    public async Task<BookingDetailDto?> DetailAsync(long id, CancellationToken token)
    {
        if (id <= 0) QueryValidation.Fail("id", "out_of_range");
        await settlementCatchUp.ForBookingAsync(id, token);
        var row = await db.Bookings.AsNoTracking().Where(x => x.Id == id)
            .Join(db.Books, b => b.BookId, book => book.Id, (b, book) => new { Booking = b, book.Title })
            .Join(db.Users, x => x.Booking.CreatedByUserId, owner => owner.Id,
                (x, owner) => new { x.Booking, x.Title, owner.Name }).SingleOrDefaultAsync(token);
        if (row is null) return null;
        var b = row.Booking;
        var mine = b.CreatedByUserId == user.Id;
        var canEdit = mine && user.IsInRole(ApplicationRoles.Community) &&
            b.Status == BookingStatus.Active && b.SplitFromBookingId is null;
        var splitFrom = b.SplitFromBookingId is { } parent
            ? await db.Bookings.AsNoTracking().Where(x => x.Id == parent)
                .Select(x => new BookingLinkDto(x.Id, x.ReferenceNumber)).SingleOrDefaultAsync(token)
            : null;
        var splitInto = await db.Bookings.AsNoTracking().Where(x => x.SplitFromBookingId == b.Id)
            .OrderBy(x => x.PeriodStart).ThenBy(x => x.Id)
            .Select(x => new SplitBookingLinkDto(x.Id, x.ReferenceNumber, x.PeriodStart)).ToArrayAsync(token);
        var state = BookingMapping.ToState(b, row.Name);
        var now = clock.GetCurrentInstant();
        var next = new List<QueryOccurrenceDto>();
        var start = now.InZone(state.Zone).Date;
        var last = b.OccurrenceOutcomes.Where(o => o.Frozen && o.MovedToBookingId is null)
            .Select(o => o.Date).Append(b.PeriodEnd).Max();
        // Bound each expansion and stop after ten; do not expand old history for a detail read.
        while (start <= last && next.Count < 10)
        {
            var end = Period.Between(start, last, PeriodUnits.Days).Days > 30 ? start.PlusDays(30) : last;
            foreach (var o in Expander.Occurrences(state, new DateInterval(start, end)).Value)
            {
                var outcome = b.OccurrenceOutcomes.SingleOrDefault(x => x.Date == o.Date);
                if (o.EndUtc <= now || b.RemovedDates.Contains(o.Date) || outcome?.CancelledAt is not null ||
                    (b.CancelledAt is { } cancelled && o.StartUtc > cancelled)) continue;
                next.Add(new QueryOccurrenceDto(o.Date, o.Start, o.End, o.StartUtc, o.EndUtc,
                    DeadlineCalculator.Deadline(o.StartUtc, b.CancellationDeadlineMinutes).Value,
                    BookingMapping.State(o, now), mine ? outcome?.ChargedAt is not null : null));
                if (next.Count == 10) break;
            }
            if (end == last) break;
            start = end.PlusDays(1);
        }
        return new BookingDetailDto(b.Id, b.ReferenceNumber, b.BookId, row.Title, b.LibraryId,
            b.LibraryNameSnapshot, b.TimeZoneId, b.StartTime, b.EndTime, BookingMapping.MapSchedule(b),
            b.RemovedDates.Order().ToArray(), b.EffectiveFrom, b.Status, b.CancelledAt, b.Remark,
            b.CreatedAt, new BookingOwnerDto(b.CreatedByUserId, row.Name), mine,
            mine ? new TermsDto(b.RuleSetVersionId, b.CancellationDeadlineMinutes, b.RefundMode,
                b.RefundPercent, b.RefundCompletionHours, b.Currency) : null,
            mine ? PriceCalculator.OccurrencePrice(b.HourlyPrice, state.Time).Value : null,
            next.ToArray(), mine ? b.OccurrenceOutcomes.OrderBy(x => x.Date).ToArray() : null,
            canEdit, splitFrom, splitInto);
    }

    private static BookingStatus? InvalidStatus()
    {
        QueryValidation.Fail("status", "invalid_status");
        return null;
    }
}
