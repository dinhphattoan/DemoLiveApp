using System.Data.Common;
using LibraryBooking.Api.Contracts;
using LibraryBooking.Api.Services;
using LibraryBooking.Domain.Contracts;
using LibraryBooking.Infrastructure.Entities;
using LibraryBooking.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;

namespace LibraryBooking.Api.Infrastructure.Seeding;

public sealed class DemoBookingSeeder(
    AppDbContext db,
    IServiceScopeFactory scopes,
    IClock realClock,
    ILogger<DemoBookingSeeder> logger)
{
    private const long SeedLockId = 917003013;

    public async Task SeedAsync(CancellationToken cancellationToken = default)
    {
        await db.Database.OpenConnectionAsync(cancellationToken);
        var connection = db.Database.GetDbConnection();
        try
        {
            await ExecuteLockCommandAsync(connection, $"SELECT pg_advisory_lock({SeedLockId})", cancellationToken);
            if (await db.Bookings.AnyAsync(cancellationToken))
            {
                logger.LogInformation("Demo booking seed skipped because bookings already exist.");
                return;
            }

            var now = realClock.GetCurrentInstant();
            var t0 = (now - Duration.FromDays(28)).InUtc().Date
                .AtStartOfDayInZone(DateTimeZone.Utc).ToInstant();
            var seedClock = new SeedClock(t0);
            var users = await db.Users.AsNoTracking()
                .Where(user => user.UserName == "alice" || user.UserName == "bob")
                .ToDictionaryAsync(user => user.UserName!, user => user.Id, cancellationToken);
            if (!users.TryGetValue("alice", out var aliceId) ||
                !users.TryGetValue("bob", out var bobId))
                throw new InvalidOperationException("Demo booking seed requires the configured alice and bob users.");

            var books = await LoadBooksAsync(cancellationToken);
            if (books.Length == 0)
                throw new InvalidOperationException("Demo booking seed requires seeded reference books.");
            DemoBook Book(string library, string title) =>
                books.Single(item => item.LibraryName == library && item.Title == title);

            var currentRuleVersion = await db.BookingRuleSets.AsNoTracking()
                .Where(rules => rules.IsCurrent).Select(rules => rules.Id).SingleOrDefaultAsync(cancellationToken);
            if (currentRuleVersion == 0)
                throw new InvalidOperationException("Demo booking seed requires a current booking rule set.");

            var baseDate = t0.InUtc().Date.PlusDays(3);
            var bookingIds = new List<long>();

            var single = await CreateAsync(aliceId, Book("Saigon Central", "History Handbook"),
                Single(baseDate.PlusDays(1)), new LocalTime(14, 0), new LocalTime(15, 0),
                currentRuleVersion, seedClock, cancellationToken);
            bookingIds.Add(single);

            var dailyStart = baseDate.PlusDays(2);
            bookingIds.Add(await CreateAsync(bobId, Book("Saigon Riverside", "History Handbook"),
                Recurrence(dailyStart, dailyStart.PlusDays(7), RecurrenceInterval.Daily),
                new LocalTime(15, 0), new LocalTime(16, 0), currentRuleVersion, seedClock, cancellationToken));

            var aliceWeeklyStart = baseDate.PlusDays(3);
            bookingIds.Add(await CreateAsync(aliceId, Book("Saigon Central", "Science Handbook"),
                Weekly(aliceWeeklyStart, aliceWeeklyStart.PlusDays(32)),
                new LocalTime(16, 0), new LocalTime(17, 0), currentRuleVersion, seedClock, cancellationToken));

            var bobWeeklyStart = baseDate.PlusDays(4);
            bookingIds.Add(await CreateAsync(bobId, Book("London Collection", "Technology Handbook"),
                Weekly(bobWeeklyStart, bobWeeklyStart.PlusDays(32)),
                new LocalTime(16, 0), new LocalTime(17, 0), currentRuleVersion, seedClock, cancellationToken));

            var monthlyStart = baseDate.PlusDays(3);
            bookingIds.Add(await CreateAsync(aliceId, Book("New York Collection", "Art Handbook"),
                new ScheduleDto
                {
                    Type = ScheduleType.Recurrence,
                    PeriodStart = monthlyStart,
                    PeriodEnd = monthlyStart.PlusDays(35),
                    Interval = RecurrenceInterval.Monthly,
                    Every = 1,
                    DayOfMonth = monthlyStart.Day
                }, new LocalTime(13, 0), new LocalTime(14, 0),
                currentRuleVersion, seedClock, cancellationToken));

            var cancelledRecurrenceStart = baseDate.PlusDays(3);
            var cancelledRecurrence = await CreateAsync(bobId, Book("London Collection", "Travel Handbook"),
                Weekly(cancelledRecurrenceStart, cancelledRecurrenceStart.PlusDays(21)),
                new LocalTime(14, 0), new LocalTime(15, 0), currentRuleVersion, seedClock, cancellationToken);
            bookingIds.Add(cancelledRecurrence);
            await CancelDateAsync(bobId, cancelledRecurrence,
                cancelledRecurrenceStart.PlusDays(7), seedClock, cancellationToken);

            bookingIds.Add(await CreateAsync(aliceId, Book("Saigon Central", "Shared Horizons"),
                Single(baseDate.PlusDays(2)), new LocalTime(10, 0), new LocalTime(11, 0),
                currentRuleVersion, seedClock, cancellationToken));
            bookingIds.Add(await CreateAsync(bobId, Book("New York Collection", "Shared Horizons"),
                Single(baseDate.PlusDays(2)), new LocalTime(10, 0), new LocalTime(11, 0),
                currentRuleVersion, seedClock, cancellationToken));

            var completedRefundDate = baseDate.PlusDays(18);
            var completedRefundBooking = await CreateAsync(bobId,
                Book("Saigon Riverside", "Biography Handbook"), Single(completedRefundDate),
                new LocalTime(15, 0), new LocalTime(16, 0), currentRuleVersion,
                seedClock, cancellationToken);
            bookingIds.Add(completedRefundBooking);

            var incompleteRefundBook = Book("New York Collection", "Business Handbook");
            var refundAt = now - Duration.FromHours(12);
            var refundStart = (now + Duration.FromHours(6))
                .InZone(DateTimeZoneProviders.Tzdb[incompleteRefundBook.TimeZoneId]).LocalDateTime;
            var refundStartTime = new LocalTime(refundStart.Hour, refundStart.Minute);
            var refundEndTime = refundStartTime.PlusMinutes(30);
            if (refundStartTime.Hour == 23 && refundEndTime <= refundStartTime)
            {
                refundStartTime = new LocalTime(23, 58);
                refundEndTime = new LocalTime(23, 59);
            }
            var incompleteRefundBooking = await CreateAsync(aliceId, incompleteRefundBook,
                Single(refundStart.Date), refundStartTime, refundEndTime,
                currentRuleVersion, seedClock, cancellationToken);
            bookingIds.Add(incompleteRefundBooking);

            var splitBook = Book("New York Collection", "Children Handbook");
            var editAt = now - Duration.FromHours(6);
            var splitZone = DateTimeZoneProviders.Tzdb[splitBook.TimeZoneId];
            var splitOccurrence = (editAt + Duration.FromHours(6)).InZone(splitZone).LocalDateTime;
            var splitStart = new LocalTime(splitOccurrence.Hour, splitOccurrence.Minute);
            if (splitStart.Hour == 23) splitStart = new LocalTime(22, 0);
            var splitBooking = await CreateAsync(aliceId, splitBook,
                Weekly(splitOccurrence.Date, splitOccurrence.Date.PlusDays(14)),
                splitStart, splitStart.PlusHours(1), currentRuleVersion, seedClock, cancellationToken);
            bookingIds.Add(splitBooking);

            seedClock.SetInstant(t0 + Duration.FromDays(20) + Duration.FromHours(16));
            await SettleAllAsync(bookingIds, seedClock, cancellationToken);
            await CancelDateAsync(bobId, completedRefundBooking, completedRefundDate,
                seedClock, cancellationToken);

            seedClock.SetInstant(refundAt);
            await SettleAllAsync(bookingIds, seedClock, cancellationToken);
            await CancelDateAsync(aliceId, incompleteRefundBooking, refundStart.Date,
                seedClock, cancellationToken);

            seedClock.SetInstant(editAt);
            await SettleAllAsync(bookingIds, seedClock, cancellationToken);
            await EditTimeAsync(aliceId, splitBooking,
                new LocalTime(16, 0), new LocalTime(17, 0), seedClock, cancellationToken);

            seedClock.SetInstant(now);
            await SettleAllAsync(bookingIds, seedClock, cancellationToken);
            logger.LogInformation(
                "Seeded {BookingCount} demo bookings at simulated T0 {SeedInstant}; lifecycle clock ended at {Now}.",
                bookingIds.Count, t0, now);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Demo booking lifecycle seeding failed; startup will abort.");
            throw;
        }
        finally
        {
            try
            {
                await ExecuteLockCommandAsync(connection,
                    $"SELECT pg_advisory_unlock({SeedLockId})", CancellationToken.None);
            }
            finally
            {
                await db.Database.CloseConnectionAsync();
            }
        }
    }

    private async Task<DemoBook[]> LoadBooksAsync(CancellationToken token)
    {
        var books = await db.Books.AsNoTracking().OrderBy(item => item.Id).ToArrayAsync(token);
        var libraries = await db.Libraries.AsNoTracking().ToDictionaryAsync(item => item.Id, token);
        return books.Select(book =>
        {
            if (!libraries.TryGetValue(book.LibraryId, out var library))
                throw new InvalidOperationException($"Book {book.Id} has no library.");
            return new DemoBook(book.Id, book.LibraryId, book.Title, book.HourlyPrice,
                library.Name, library.TimeZoneId);
        }).ToArray();
    }

    private async Task<long> CreateAsync(
        Guid ownerId, DemoBook book, ScheduleDto schedule, LocalTime start, LocalTime end,
        int ruleVersion, SeedClock clock, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        var seedUser = new SeedCurrentUser(ownerId);
        var settlement = ActivatorUtilities.CreateInstance<SettlementService>(
            scope.ServiceProvider, clock);
        var command = ActivatorUtilities.CreateInstance<BookingCommandService>(
            scope.ServiceProvider, clock, seedUser, settlement);
        var result = await command.CreateAsync(new CreateBookingRequest
        {
            BookIds = [book.Id],
            StartTime = start,
            EndTime = end,
            Schedule = schedule,
            AcceptedRuleSetVersion = ruleVersion,
            AcceptedPrices = new Dictionary<int, decimal> { [book.Id] = book.HourlyPrice },
            AcceptedTerms = true,
            Remark = "Deterministic demo lifecycle"
        }, token);
        return result.Bookings.Single().Id;
    }

    private async Task CancelDateAsync(
        Guid ownerId, long bookingId, LocalDate date, SeedClock clock, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        var seedUser = new SeedCurrentUser(ownerId);
        var settlement = ActivatorUtilities.CreateInstance<SettlementService>(scope.ServiceProvider, clock);
        var command = ActivatorUtilities.CreateInstance<BookingCommandService>(
            scope.ServiceProvider, clock, seedUser, settlement);
        await command.CancelDateAsync(bookingId, date, token);
    }

    private async Task EditTimeAsync(
        Guid ownerId, long bookingId, LocalTime start, LocalTime end,
        SeedClock clock, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        var seedUser = new SeedCurrentUser(ownerId);
        var settlement = ActivatorUtilities.CreateInstance<SettlementService>(scope.ServiceProvider, clock);
        var command = ActivatorUtilities.CreateInstance<BookingCommandService>(
            scope.ServiceProvider, clock, seedUser, settlement);
        await command.EditTimeAsync(bookingId, new TimeEditRequest { StartTime = start, EndTime = end }, token);
    }

    private async Task SettleAllAsync(
        IReadOnlyCollection<long> bookingIds, SeedClock clock, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        var settlement = ActivatorUtilities.CreateInstance<SettlementService>(scope.ServiceProvider, clock);
        await settlement.SettleAsync(bookingIds, SettlementRunMode.ReadCatchUp, token);
    }

    private static ScheduleDto Single(LocalDate date) => new()
    {
        Type = ScheduleType.SingleDate, PeriodStart = date, PeriodEnd = date
    };

    private static ScheduleDto Recurrence(
        LocalDate start, LocalDate end, RecurrenceInterval interval) => new()
    {
        Type = ScheduleType.Recurrence, PeriodStart = start, PeriodEnd = end,
        Interval = interval, Every = 1
    };

    private static ScheduleDto Weekly(LocalDate start, LocalDate end) => new()
    {
        Type = ScheduleType.Recurrence, PeriodStart = start, PeriodEnd = end,
        Interval = RecurrenceInterval.Weekly, Every = 1,
        Weekdays = [(int)start.DayOfWeek]
    };

    private static async Task ExecuteLockCommandAsync(
        DbConnection connection, string sql, CancellationToken token)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(token);
    }

    private sealed record DemoBook(
        int Id, int LibraryId, string Title, decimal HourlyPrice, string LibraryName, string TimeZoneId);

    private sealed class SeedCurrentUser(Guid id) : ICurrentUser
    {
        public Guid? Id => id;
        public bool IsInRole(string role) => role == ApplicationRoles.Community;
    }
}
