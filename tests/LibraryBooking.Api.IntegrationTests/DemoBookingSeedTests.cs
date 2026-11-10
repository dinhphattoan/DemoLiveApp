using System.Net;
using System.Text.Json;
using LibraryBooking.Api.Infrastructure;
using LibraryBooking.Domain.Clash;
using LibraryBooking.Domain.Contracts;
using LibraryBooking.Domain.Scheduling;
using LibraryBooking.Infrastructure.Entities;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using NodaTime;

namespace LibraryBooking.Api.IntegrationTests;

public sealed class DemoBookingSeedTests(DatabaseFixture fixture) : DatabaseTest(fixture)
{
    private static Dictionary<string, string?> Passwords() =>
        new[] { "admin", "alice", "bob", "carol" }
            .ToDictionary(name => name, _ => (string?)("A1!" + Guid.NewGuid().ToString("N")));

    private static HttpClient Client(ApiFactory factory) => factory.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"),
        AllowAutoRedirect = false
    });

    [Fact]
    public async Task Opt_in_seed_builds_deterministic_lifecycle_and_rerun_is_idempotent()
    {
        Fixture.Factory.Clock.Reset(Instant.FromUtc(2026, 11, 10, 12, 0));
        var passwords = Passwords();
        await using var first = new ApiFactory(Fixture.ConnectionString,
            seedReference: true, seedDemo: true, seedBookings: true, demoPasswords: passwords);
        using (var client = Client(first))
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);

        var before = await SnapshotAsync();
        await AssertInvariantsAsync(first.Clock.GetCurrentInstant());

        await using var second = new ApiFactory(Fixture.ConnectionString,
            seedReference: true, seedDemo: true, seedBookings: true, demoPasswords: passwords);
        using (var client = Client(second))
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
        Assert.Equal(before, await SnapshotAsync());
    }

    [Fact]
    public async Task Booking_seed_is_opt_in_even_when_reference_and_demo_users_are_enabled()
    {
        var passwords = Passwords();
        await using var factory = new ApiFactory(Fixture.ConnectionString,
            seedReference: true, seedDemo: true, demoPasswords: passwords);
        using var client = Client(factory);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
        await using var db = Fixture.CreateContext();
        Assert.Empty(await db.Bookings.ToArrayAsync());
        Assert.Empty(await db.LedgerEntries.Where(item => item.Kind != LedgerKind.InitialGrant)
            .ToArrayAsync());
    }

    private async Task AssertInvariantsAsync(Instant now)
    {
        await using var db = Fixture.CreateContext();
        var bookings = await db.Bookings.AsNoTracking().OrderBy(item => item.Id).ToArrayAsync();
        Assert.Equal(12, bookings.Length);
        Assert.Contains(bookings, item => item.Status == BookingStatus.Active);
        Assert.Contains(bookings, item => item.Status == BookingStatus.Returned);
        Assert.Contains(bookings, item => item.ScheduleType == ScheduleType.Recurrence &&
            item.RecurrenceInterval == RecurrenceInterval.Daily);
        Assert.Contains(bookings, item => item.ScheduleType == ScheduleType.Recurrence &&
            item.RecurrenceInterval == RecurrenceInterval.Weekly);
        Assert.Contains(bookings, item => item.ScheduleType == ScheduleType.Recurrence &&
            item.RecurrenceInterval == RecurrenceInterval.Monthly);
        Assert.Contains(bookings, item => item.RemovedDates.Count > 0);

        var sharedBookIds = await db.Books.AsNoTracking().Where(book => book.Title == "Shared Horizons")
            .Select(book => book.Id).ToArrayAsync();
        var shared = bookings.Where(item => sharedBookIds.Contains(item.BookId)).ToArray();
        Assert.Equal(2, shared.Length);
        Assert.NotEqual(shared[0].LibraryId, shared[1].LibraryId);

        var split = Assert.Single(bookings, item => item.SplitFromBookingId is not null);
        Assert.Equal(ScheduleType.SingleDate, split.ScheduleType);
        var source = bookings.Single(item => item.Id == split.SplitFromBookingId);
        Assert.Contains(source.OccurrenceOutcomes, item => item.MovedToBookingId == split.Id);
        Assert.Contains(split.OccurrenceOutcomes, item => item.ChargeLedgerEntryId is not null);

        var refunds = await db.Refunds.AsNoTracking().ToArrayAsync();
        Assert.Contains(refunds, item => item.Status == RefundStatus.Completed &&
            item.CompletedAt is not null && item.CompletedAt <= now);
        Assert.Contains(refunds, item => item.Status == RefundStatus.InProgress &&
            item.CompletesAt > now);

        var ledger = await db.LedgerEntries.AsNoTracking()
            .Where(item => item.Kind == LedgerKind.Charge).ToArrayAsync();
        foreach (var booking in bookings)
        foreach (var outcome in booking.OccurrenceOutcomes.Where(item => item.ChargeLedgerEntryId is not null))
        {
            var entry = Assert.Single(ledger, item => item.Id == outcome.ChargeLedgerEntryId);
            Assert.Equal(outcome.Date, entry.OccurrenceDate);
            Assert.Equal(-outcome.ChargeAmount, entry.Amount);
            Assert.True(entry.BookingId == booking.Id ||
                (booking.SplitFromBookingId == entry.BookingId &&
                 bookings.Single(sourceBooking => sourceBooking.Id == entry.BookingId)
                     .OccurrenceOutcomes.Any(item => item.MovedToBookingId == booking.Id)));
        }
        Assert.Equal(ledger.Length, bookings.SelectMany(item => item.OccurrenceOutcomes)
            .Count(item => item.ChargeLedgerEntryId is not null));

        var active = bookings.Where(item => item.Status == BookingStatus.Active)
            .Select(ToState).ToArray();
        foreach (var state in active)
        {
            var conflicts = ClashChecker.FindConflicts(state, active, now, excludeId: state.Id);
            Assert.True(conflicts.IsSuccess, string.Join("; ", conflicts.Errors));
            Assert.Empty(conflicts.Value);
        }

        var references = bookings.Select(item => item.ReferenceNumber).ToArray();
        var byDate = references.GroupBy(reference => reference[2..10]);
        var counters = await db.BookingReferenceSequences.AsNoTracking()
            .ToDictionaryAsync(item => item.SeqDate.ToString("yyyyMMdd", null), item => item.LastValue);
        foreach (var group in byDate)
        {
            var values = group.Select(reference => int.Parse(reference[10..]))
                .Order().ToArray();
            Assert.Equal(Enumerable.Range(1, values.Length), values);
            Assert.Equal(values.Length, counters[group.Key]);
        }
        Assert.Equal(byDate.Count(), counters.Count);
    }

    private async Task<string> SnapshotAsync()
    {
        await using var db = Fixture.CreateContext();
        return JsonSerializer.Serialize(new
        {
            bookings = await db.Bookings.AsNoTracking().OrderBy(item => item.Id)
                .Select(item => new
                {
                    item.Id, item.ReferenceNumber, item.BookId, item.CreatedByUserId, item.Status,
                    item.ScheduleType, item.PeriodStart, item.PeriodEnd, item.RemovedDates,
                    item.OccurrenceOutcomes, item.SplitFromBookingId, item.NextDueAt
                }).ToArrayAsync(),
            ledger = await db.LedgerEntries.AsNoTracking().OrderBy(item => item.Id)
                .Select(item => new
                {
                    item.Id, item.UserId, item.Kind, item.Amount, item.BookingId,
                    item.OccurrenceDate, item.CreatedAt
                }).ToArrayAsync(),
            refunds = await db.Refunds.AsNoTracking().OrderBy(item => item.BookingId)
                .ThenBy(item => item.OccurrenceDate).ToArrayAsync(),
            references = await db.BookingReferenceSequences.AsNoTracking()
                .OrderBy(item => item.SeqDate).ToArrayAsync()
        });
    }

    private static BookingState ToState(Booking booking)
    {
        var weekdays = booking.RecurrenceWeekdays?.Select(day => (IsoDayOfWeek)day).ToHashSet();
        return new BookingState(
            booking.Id, booking.BookId, booking.ReferenceNumber, null, booking.Status,
            DateTimeZoneProviders.Tzdb[booking.TimeZoneId],
            new AppointmentTime(booking.StartTime, booking.EndTime),
            new ScheduleRule(booking.ScheduleType, booking.PeriodStart, booking.PeriodEnd,
                booking.RecurrenceInterval, booking.RecurrenceEvery, weekdays, booking.RecurrenceDayOfMonth),
            booking.RemovedDates.ToHashSet(), booking.OccurrenceOutcomes,
            booking.EffectiveFrom, booking.CancelledAt,
            new BookingTermsSnapshot(booking.HourlyPrice, booking.Currency,
                new RuleSetSnapshot(booking.RuleSetVersionId, booking.CancellationDeadlineMinutes,
                    booking.RefundMode, booking.RefundPercent, booking.RefundCompletionHours)),
            booking.SplitFromBookingId);
    }
}
