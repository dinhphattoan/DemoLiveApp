using LibraryBooking.Api.Contracts;
using LibraryBooking.Api.Infrastructure;
using LibraryBooking.Domain.Scheduling;
using LibraryBooking.Infrastructure.Entities;
using LibraryBooking.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using NodaTime;

namespace LibraryBooking.Api.Services;

public sealed class RosterService(
    AppDbContext db, ICurrentUser user, IClock clock, SettlementCatchUp settlementCatchUp)
{
    public async Task<RosterDto> ReadAsync(
        RosterFilter filter, int? libraryId, CancellationToken token)
    {
        QueryValidation.Paging(filter.Skip, filter.Take);
        await QueryValidation.Ids(filter.BranchIds, db.Branches.Select(x => x.Id), "branchIds", token);
        await QueryValidation.Ids(filter.LibraryIds, db.Libraries.Select(x => x.Id), "libraryIds", token);
        await QueryValidation.Ids(filter.GenreIds, db.GenreTags.Select(x => x.Id), "genreIds", token);
        var from = QueryValidation.Date(filter.From, "from");
        var to = QueryValidation.Date(filter.To, "to");
        if (from.HasValue != to.HasValue)
            QueryValidation.Fail(from.HasValue ? "to" : "from", "date_pair_required");
        if (from is { } start && to is { } end &&
            (end < start || Period.Between(start, end, PeriodUnits.Days).Days >= 31))
            QueryValidation.Fail("to", "window_out_of_range");
        var prefix = filter.Ref?.Trim().ToUpperInvariant() ?? string.Empty;
        if (prefix.Length > 20) QueryValidation.Fail("ref", "length");
        if (filter.BookId is { } bookId &&
            (bookId <= 0 || !await db.Books.AnyAsync(book => book.Id == bookId &&
                (libraryId == null || book.LibraryId == libraryId), token)))
            QueryValidation.Fail("bookId", "not_found");

        var libraries = db.Libraries.AsNoTracking();
        if (libraryId is { } requested) libraries = libraries.Where(x => x.Id == requested);
        if (filter.LibraryIds.Length != 0)
            libraries = libraries.Where(x => filter.LibraryIds.Contains(x.Id));
        if (filter.BranchIds.Length != 0)
            libraries = libraries.Where(x => db.BranchLibraries.Any(link =>
                link.LibraryId == x.Id && filter.BranchIds.Contains(link.BranchId)));
        var sections = await libraries.OrderBy(x => x.Id).ToArrayAsync(token);
        var selectedIds = sections.Select(x => x.Id).ToArray();
        var books = db.Books.AsNoTracking().Where(x => selectedIds.Contains(x.LibraryId));
        if (filter.BookId is { } selectedBookId)
            books = books.Where(x => x.Id == selectedBookId);
        if (filter.GenreIds.Length != 0)
            books = books.Where(x => db.BookGenres.Any(link =>
                link.BookId == x.Id && filter.GenreIds.Contains(link.GenreTagId)));
        if (!string.IsNullOrEmpty(prefix))
            books = books.Where(x => db.Bookings.Any(booking =>
                booking.BookId == x.Id && booking.ReferenceNumber.ToUpper().StartsWith(prefix)));

        var totals = await books.GroupBy(x => x.LibraryId)
            .Select(group => new { LibraryId = group.Key, Count = group.Count() })
            .ToDictionaryAsync(x => x.LibraryId, x => x.Count, token);
        // Rank once per library in SQL, rather than counting preceding rows for every candidate book.
        var page = await db.Books.FromSqlInterpolated($"""
                SELECT ranked.* FROM (
                  SELECT b.*, row_number() OVER (PARTITION BY b.library_id ORDER BY b.id) AS position
                  FROM books b
                  WHERE b.library_id = ANY({selectedIds})
                    AND ({filter.BookId == null} OR b.id = {filter.BookId ?? 0})
                    AND ({filter.GenreIds.Length == 0} OR EXISTS (
                      SELECT 1 FROM book_genres g
                      WHERE g.book_id = b.id AND g.genre_tag_id = ANY({filter.GenreIds})))
                    AND ({prefix.Length == 0} OR EXISTS (
                      SELECT 1 FROM bookings r WHERE r.book_id = b.id
                        AND left(upper(r.reference_number), length({prefix})) = {prefix}))
                ) ranked
                WHERE ranked.position > {filter.Skip}
                  AND ranked.position <= {(long)filter.Skip + filter.Take}
                """).AsNoTracking()
            .OrderBy(x => x.LibraryId).ThenBy(x => x.Id)
            .Select(x => new { x.Id, x.LibraryId, x.Title }).ToArrayAsync(token);
        var ids = page.Select(x => x.Id).ToArray();
        var genres = (await db.BookGenres.AsNoTracking().Where(x => ids.Contains(x.BookId))
            .OrderBy(x => x.GenreTagId).ToArrayAsync(token)).ToLookup(x => x.BookId, x => x.GenreTagId);

        await settlementCatchUp.ForBooksAsync(ids, token);
        var now = clock.GetCurrentInstant();
        var min = from ?? now.InUtc().Date.PlusDays(-1);
        var max = to ?? now.InUtc().Date.PlusDays(7);
        var entries = new List<(int BookId, RosterEntryDto Entry)>();
        if (ids.Length != 0)
        {
            // Frozen history may lie outside the edited rule's period. Converted JSONB needs SQL here.
            var candidates = db.Bookings.FromSqlInterpolated($"""
                SELECT b.*, b.xmin FROM bookings b
                WHERE b.book_id = ANY({ids}) AND
                  ((b.period_start <= {max} AND b.period_end >= {min}) OR EXISTS (
                    SELECT 1 FROM jsonb_array_elements(b.occurrence_outcomes) o
                    WHERE o->>'frozen' = 'true' AND o->>'movedToBookingId' IS NULL
                      AND (o->>'date')::date BETWEEN {min} AND {max}))
                """).AsNoTracking();
            if (!string.IsNullOrEmpty(prefix))
                candidates = candidates.Where(x => x.ReferenceNumber.ToUpper().StartsWith(prefix));
            var rows = await candidates.Join(db.Users.AsNoTracking(), b => b.CreatedByUserId, u => u.Id,
                (b, u) => new { Booking = b, u.Name }).ToArrayAsync(token);
            foreach (var row in rows)
            {
                var b = row.Booking;
                var state = BookingMapping.ToState(b, row.Name);
                var windowStart = from ?? now.InZone(state.Zone).Date;
                var window = new DateInterval(windowStart, to ?? windowStart.PlusDays(6));
                var mine = b.CreatedByUserId == user.Id;
                foreach (var occurrence in Expander.Occurrences(state, window).Value)
                {
                    if (b.RemovedDates.Contains(occurrence.Date) ||
                        b.OccurrenceOutcomes.Any(o => o.Date == occurrence.Date && o.CancelledAt is not null) ||
                        (b.CancelledAt is { } cancelled && occurrence.StartUtc > cancelled)) continue;
                    entries.Add((b.BookId, new RosterEntryDto(b.Id, b.ReferenceNumber, occurrence.Date,
                        occurrence.Start, occurrence.End, mine, mine ? null : row.Name,
                        BookingMapping.State(occurrence, now))));
                }
            }
        }
        var byBook = entries.ToLookup(x => x.BookId, x => x.Entry);
        var byLibrary = page.ToLookup(x => x.LibraryId);
        return new RosterDto(sections.Select(section => new LibrarySectionDto(
            section.Id, section.Name, section.TimeZoneId, totals.GetValueOrDefault(section.Id),
            (long)filter.Skip + byLibrary[section.Id].Count() < totals.GetValueOrDefault(section.Id),
            byLibrary[section.Id].Select(book => new RosterBookDto(book.Id, book.Title, genres[book.Id].ToArray(),
                byBook[book.Id].OrderBy(x => x.Date).ThenBy(x => x.StartTime).ThenBy(x => x.BookingId)
                    .ToArray())).ToArray())).ToArray());
    }
}
