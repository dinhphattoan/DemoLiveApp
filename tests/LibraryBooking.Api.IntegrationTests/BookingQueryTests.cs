using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LibraryBooking.Domain.Contracts;
using LibraryBooking.Domain.Time;
using LibraryBooking.Infrastructure.Entities;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;

namespace LibraryBooking.Api.IntegrationTests;

public sealed class BookingQueryTests(DatabaseFixture fixture) : DatabaseTest(fixture)
{
    private const string Password = "Valid-test-Password1!";
    private static readonly Instant Now = Instant.FromUtc(2026, 11, 10, 12, 0);
    private static readonly LocalDate Today = new(2026, 11, 10);
    private int _reference;

    private HttpClient Client() => Fixture.Factory.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false
    });

    private async Task<(HttpClient Client, Guid Id)> Login(string name = "Owner", string role = "Community")
    {
        var id = Guid.NewGuid();
        await using (var scope = Fixture.Factory.Services.CreateAsyncScope())
        {
            var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var account = new ApplicationUser
            {
                Id = id, Name = name, UserName = $"{id:N}@example.test",
                Email = $"{id:N}@example.test", DateOfBirth = new LocalDate(1990, 1, 1)
            };
            Assert.True((await manager.CreateAsync(account, Password)).Succeeded);
            Assert.True((await manager.AddToRoleAsync(account, role)).Succeeded);
        }
        var client = Client();
        var csrf = await client.GetFromJsonAsync<JsonElement>("/api/auth/antiforgery");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", csrf.GetProperty("requestToken").GetString());
        var result = await client.PostAsJsonAsync("/api/auth/login",
            new { email = $"{id:N}@example.test", password = Password });
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        return (client, id);
    }

    private async Task Seed(int books = 35)
    {
        Fixture.Factory.Clock.Reset(Now);
        await using var db = Fixture.CreateContext();
        await TestData.SeedAsync(db, books);
        db.Libraries.AddRange(
            new Library { Id = 2, Name = "Second", TimeZoneId = "Asia/Ho_Chi_Minh" },
            new Library { Id = 3, Name = "Empty", TimeZoneId = "Europe/London" });
        db.Books.AddRange(Enumerable.Range(101, 2).Select(id => new Book
        {
            Id = id, LibraryId = 2, Title = id == 101 ? "Book 1" : "Second book",
            AuthorName = "Other author", Version = "2", HourlyPrice = 20
        }));
        db.Branches.AddRange(new Branch { Id = 1, Name = "First branch" },
            new Branch { Id = 2, Name = "Shared branch" });
        db.BranchLibraries.AddRange(
            new BranchLibrary { BranchId = 1, LibraryId = 1 },
            new BranchLibrary { BranchId = 1, LibraryId = 2 },
            new BranchLibrary { BranchId = 2, LibraryId = 1 },
            new BranchLibrary { BranchId = 2, LibraryId = 3 });
        db.GenreTags.AddRange(Enumerable.Range(1, 3).Select(id => new GenreTag
        {
            Id = id, Name = $"Genre {id}", Category = "Test", Code = id
        }));
        db.BookGenres.AddRange(
            new BookGenre { BookId = 1, GenreTagId = 1 },
            new BookGenre { BookId = 1, GenreTagId = 2 },
            new BookGenre { BookId = 101, GenreTagId = 1 });
        if (books >= 2) db.BookGenres.Add(new BookGenre { BookId = 2, GenreTagId = 2 });
        await db.SaveChangesAsync();
    }

    private async Task<Booking> Add(Guid owner, int bookId = 1, LocalDate? date = null,
        Action<Booking>? configure = null)
    {
        var b = TestData.Booking($"BK20261110{++_reference:D5}");
        b.CreatedByUserId = owner;
        b.BookId = bookId;
        b.LibraryId = bookId >= 101 ? 2 : 1;
        b.LibraryNameSnapshot = "Original library";
        b.TimeZoneId = bookId >= 101 ? "Asia/Ho_Chi_Minh" : "UTC";
        b.PeriodStart = b.PeriodEnd = date ?? Today;
        b.StartTime = new LocalTime(14, 0);
        b.EndTime = new LocalTime(15, 0);
        b.Status = BookingStatus.Active;
        b.ScheduleType = ScheduleType.SingleDate;
        b.CreatedAt = b.UpdatedAt = Now;
        b.CancellationDeadlineMinutes = 60;
        b.RefundMode = RefundMode.RefundOnCancellation;
        b.RefundPercent = 50;
        b.RefundCompletionHours = 48;
        b.Remark = "Rule remark";
        configure?.Invoke(b);
        await using var db = Fixture.CreateContext();
        db.Bookings.Add(b);
        await db.SaveChangesAsync();
        return b;
    }

    private async Task<OccurrenceOutcome> Charge(Booking b, LocalDate date,
        LocalTime start, LocalTime end, bool frozen = false, bool returned = false)
    {
        var zone = DateTimeZoneProviders.Tzdb[b.TimeZoneId];
        var startUtc = OccurrenceClock.Start(date, start, zone);
        var endUtc = OccurrenceClock.End(date, end, zone);
        var chargedAt = startUtc - Duration.FromMinutes(b.CancellationDeadlineMinutes);
        await using var db = Fixture.CreateContext();
        var ledger = new LedgerEntry
        {
            UserId = b.CreatedByUserId, Kind = LedgerKind.Charge, Amount = -10,
            BookingId = b.Id, OccurrenceDate = date, CreatedAt = chargedAt, Description = "Historical charge"
        };
        db.LedgerEntries.Add(ledger);
        await db.SaveChangesAsync();
        return new OccurrenceOutcome(date, frozen, start, end, startUtc, endUtc,
            chargedAt, 10, ledger.Id, null, null, null, returned ? endUtc : null, null, null);
    }

    private async Task SaveOutcomes(long id, params OccurrenceOutcome[] outcomes)
    {
        await using var db = Fixture.CreateContext();
        var b = await db.Bookings.SingleAsync(x => x.Id == id);
        b.OccurrenceOutcomes = outcomes.ToList();
        await db.SaveChangesAsync();
    }

    private static async Task<JsonElement> Read(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
    }

    private static JsonElement[] Array(JsonElement value, string name) =>
        value.GetProperty(name).EnumerateArray().ToArray();

    private static JsonElement[] Books(JsonElement roster) =>
        Array(roster, "sections").SelectMany(section => Array(section, "books")).ToArray();

    private static JsonElement[] Entries(JsonElement roster) =>
        Books(roster).SelectMany(book => Array(book, "entries")).ToArray();

    [Fact]
    public async Task Book_calendar_filter_finds_books_beyond_first_page_and_validates_library_ownership()
    {
        await Seed();
        var (client, id) = await Login();
        using (client)
        {
            var booking = await Add(id, bookId: 35);
            await Add(id, bookId: 1);
            var calendar = await Read(client,
                "/api/roster/libraries/1?bookId=35&from=2026-11-01&to=2026-11-30");
            Assert.Equal(1, calendar.GetProperty("totalBooks").GetInt32());
            Assert.False(calendar.GetProperty("hasMore").GetBoolean());
            var book = Assert.Single(Array(calendar, "books"));
            Assert.Equal(35, book.GetProperty("bookId").GetInt32());
            Assert.Equal(booking.Id, Assert.Single(Array(book, "entries")).GetProperty("bookingId").GetInt64());
            foreach (var bookId in new[] { 0, -1, 9999, 101 })
            {
                using var invalid = await client.GetAsync($"/api/roster/libraries/1?bookId={bookId}");
                Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            }
        }
    }

    [Fact]
    public async Task Roster_groups_books_not_bookings_includes_empty_libraries_and_pages_each_section_by_30()
    {
        await Seed();
        var (client, id) = await Login();
        using (client)
        {
            await Add(id);
            await Add(id, date: Today.PlusDays(1));
            await Add(id, bookId: 101);
            var roster = await Read(client, "/api/roster");
            var sections = Array(roster, "sections");
            Assert.Equal([1, 2, 3], sections.Select(s => s.GetProperty("libraryId").GetInt32()));
            Assert.Equal(["libraryId", "libraryName", "timeZoneId", "totalBooks", "hasMore", "books"],
                sections[0].EnumerateObject().Select(p => p.Name));
            Assert.Equal(35, sections[0].GetProperty("totalBooks").GetInt32());
            Assert.True(sections[0].GetProperty("hasMore").GetBoolean());
            var first = Array(sections[0], "books");
            Assert.Equal(30, first.Length);
            Assert.Equal(Enumerable.Range(1, 30), first.Select(b => b.GetProperty("bookId").GetInt32()));
            Assert.Equal(2, Array(first[0], "entries").Length);
            Assert.Empty(Array(first[1], "entries"));
            Assert.Equal([1, 2], Array(first[0], "genreIds").Select(g => g.GetInt32()));
            Assert.Equal(2, Array(sections[1], "books").Length);
            Assert.Equal(0, sections[2].GetProperty("totalBooks").GetInt32());
            Assert.Empty(Array(sections[2], "books"));
            Assert.False(sections[2].GetProperty("hasMore").GetBoolean());
            Assert.Equal("Book 1", first[0].GetProperty("title").GetString());
            Assert.Equal("Book 1", Array(sections[1], "books")[0].GetProperty("title").GetString());

            var more = await Read(client, "/api/roster/libraries/1?skip=30");
            Assert.Equal(Enumerable.Range(31, 5), Array(more, "books").Select(b => b.GetProperty("bookId").GetInt32()));
            Assert.False(more.GetProperty("hasMore").GetBoolean());
            var again = await Read(client, "/api/roster/libraries/1?skip=30");
            Assert.Equal(more.GetRawText(), again.GetRawText());
            var beyond = await Read(client, "/api/roster/libraries/1?skip=100");
            Assert.Equal(35, beyond.GetProperty("totalBooks").GetInt32());
            Assert.Empty(Array(beyond, "books"));
        }
    }

    [Theory]
    [InlineData("branchIds=1", "1,2", "1,2,3,101,102")]
    [InlineData("branchIds=2", "1,3", "1,2,3")]
    [InlineData("branchIds=1&branchIds=2", "1,2,3", "1,2,3,101,102")]
    [InlineData("libraryIds=1&libraryIds=2", "1,2", "1,2,3,101,102")]
    [InlineData("branchIds=2&libraryIds=2", "", "")]
    [InlineData("genreIds=1&genreIds=2", "1,2,3", "1,2,101")]
    [InlineData("branchIds=2&libraryIds=1&genreIds=1&genreIds=2", "1", "1,2")]
    [InlineData("genreIds=3", "1,2,3", "")]
    [InlineData("branchIds=1&branchIds=1&genreIds=1&genreIds=2&genreIds=2", "1,2", "1,2,101")]
    public async Task Roster_filters_are_OR_within_AND_between_and_never_duplicate_M2M_rows(
        string filters, string expectedSections, string expectedBooks)
    {
        await Seed(3);
        var (client, _) = await Login();
        using (client)
        {
            var roster = await Read(client, "/api/roster?" + filters);
            Assert.Equal(expectedSections, string.Join(",", Array(roster, "sections")
                .Select(s => s.GetProperty("libraryId").GetInt32())));
            Assert.Equal(expectedBooks, string.Join(",", Books(roster).Select(b => b.GetProperty("bookId").GetInt32())));
        }
    }

    [Fact]
    public async Task Reference_prefix_is_case_insensitive_literal_ANDed_with_filters_and_keeps_empty_sections()
    {
        await Seed(3);
        var (client, id) = await Login();
        using (client)
        {
            var a = await Add(id);
            await Add(id, date: Today.PlusDays(1));
            var refValue = a.ReferenceNumber.ToLowerInvariant();
            var roster = await Read(client, $"/api/roster?ref={refValue}&genreIds=1");
            Assert.Equal(1, Assert.Single(Books(roster)).GetProperty("bookId").GetInt32());
            Assert.Equal(a.Id, Assert.Single(Entries(roster)).GetProperty("bookingId").GetInt64());
            Assert.Equal(3, Array(roster, "sections").Length);
            Assert.Empty(Books(await Read(client, $"/api/roster?ref={refValue}&libraryIds=2")));
            Assert.Empty(Books(await Read(client, "/api/roster?ref=%25")));
            Assert.Empty(Books(await Read(client, "/api/roster?ref=_")));
            Assert.Equal(2, Entries(await Read(client, "/api/roster?ref=bk20261110")).Length);
            var outside = await Read(client, $"/api/roster?ref={refValue}&from=2026-12-01&to=2026-12-02");
            Assert.Single(Books(outside));
            Assert.Empty(Entries(outside));
        }
    }

    [Fact]
    public async Task Roster_names_and_detail_money_outcomes_are_owner_only_admin_and_other_are_readonly()
    {
        await Seed(3);
        var (owner, ownerId) = await Login("Visible owner");
        var (other, _) = await Login("Other person");
        var (admin, _) = await Login("Administrator", "Admin");
        using (owner)
        using (other)
        using (admin)
        {
            var b = await Add(ownerId, configure: row =>
            {
                row.StartTime = new LocalTime(13, 0); row.EndTime = new LocalTime(14, 0);
            });
            var charge = await Charge(b, Today, b.StartTime, b.EndTime);
            await SaveOutcomes(b.Id, charge);
            var mine = Assert.Single(Entries(await Read(owner, "/api/roster")));
            Assert.True(mine.GetProperty("isMine").GetBoolean());
            Assert.Equal(JsonValueKind.Null, mine.GetProperty("ownerName").ValueKind);
            Assert.Equal(["bookingId", "referenceNumber", "date", "startTime", "endTime", "isMine", "ownerName", "state"],
                mine.EnumerateObject().Select(p => p.Name));
            var own = await Read(owner, $"/api/bookings/{b.Id}");
            Assert.True(own.GetProperty("isEditable").GetBoolean());
            Assert.Equal(10, own.GetProperty("occurrencePrice").GetDecimal());
            Assert.True(Assert.Single(Array(own, "nextOccurrences")).GetProperty("charged").GetBoolean());
            Assert.Single(Array(own, "outcomes"));
            foreach (var reader in new[] { other, admin })
            {
                var entry = Assert.Single(Entries(await Read(reader, "/api/roster")));
                Assert.False(entry.GetProperty("isMine").GetBoolean());
                Assert.Equal("Visible owner", entry.GetProperty("ownerName").GetString());
                var detail = await Read(reader, $"/api/bookings/{b.Id}");
                Assert.Equal(b.Id, detail.GetProperty("id").GetInt64());
                Assert.Equal(b.ReferenceNumber, detail.GetProperty("referenceNumber").GetString());
                Assert.False(detail.GetProperty("isEditable").GetBoolean());
                Assert.False(detail.GetProperty("isMine").GetBoolean());
                foreach (var field in new[] { "terms", "occurrencePrice", "outcomes", "hourlyPrice", "email" })
                    Assert.False(detail.TryGetProperty(field, out _));
                Assert.False(Assert.Single(Array(detail, "nextOccurrences")).TryGetProperty("charged", out _));
                Assert.Equal(["id", "name"], detail.GetProperty("owner").EnumerateObject().Select(p => p.Name));
                Assert.DoesNotContain("@example.test", detail.GetRawText());
                Assert.DoesNotContain("chargeAmount", detail.GetRawText());
            }
        }
    }

    [Theory]
    [InlineData(-1, "Upcoming")]
    [InlineData(0, "InProgress")]
    [InlineData(3599, "InProgress")]
    [InlineData(3600, "Returned")]
    [InlineData(3601, "Returned")]
    public async Task Occurrence_status_is_half_open_and_return_is_automatic_readonly_projection(int seconds, string state)
    {
        await Seed(1);
        var (client, id) = await Login();
        using (client)
        {
            var b = await Add(id);
            Fixture.Factory.Clock.Reset(Instant.FromUtc(2026, 11, 10, 14, 0) + Duration.FromSeconds(seconds));
            var roster = await Read(client, "/api/roster?from=2026-11-10&to=2026-11-10");
            Assert.Equal(state, Assert.Single(Entries(roster)).GetProperty("state").GetString());
            var detail = await Read(client, $"/api/bookings/{b.Id}");
            if (state == "Returned") Assert.Empty(Array(detail, "nextOccurrences"));
            else Assert.Equal(state,
                Assert.Single(Array(detail, "nextOccurrences")).GetProperty("state").GetString());
            await Read(client, "/api/bookings/mine");
            await using var db = Fixture.CreateContext();
            var stored = await db.Bookings.SingleAsync();
            Assert.Equal(BookingStatus.Active, stored.Status);
            Assert.Empty(stored.OccurrenceOutcomes);
            Assert.Null(stored.NextDueAt);
            Assert.Equal(b.Xmin, stored.Xmin);
            Assert.Empty(await db.LedgerEntries.ToArrayAsync());
            Assert.Empty(await db.Refunds.ToArrayAsync());
        }
        Fixture.Factory.Clock.Reset(Now);
    }

    [Fact]
    public async Task Removed_cancelled_and_returned_rows_remain_in_history_but_do_not_reserve_dates()
    {
        await Seed(3);
        var (client, id) = await Login();
        using (client)
        {
            var removed = await Add(id, configure: b =>
            {
                b.ScheduleType = ScheduleType.Recurrence; b.RecurrenceInterval = RecurrenceInterval.Daily;
                b.RecurrenceEvery = 1; b.PeriodEnd = Today.PlusDays(2);
                b.RemovedDates = [Today, Today.PlusDays(1)];
            });
            var cancelled = await Add(id, 2, configure: b =>
            {
                b.Status = BookingStatus.Cancelled; b.CancelledAt = Now;
                b.RemovedDates = [Today];
            });
            var returned = await Add(id, 3, Today.PlusDays(-1), b => b.Status = BookingStatus.Returned);
            var outcome = await Charge(returned, returned.PeriodStart, returned.StartTime, returned.EndTime, returned: true);
            await SaveOutcomes(returned.Id, outcome);
            var roster = await Read(client, "/api/roster?from=2026-11-09&to=2026-11-12");
            var entries = Entries(roster);
            Assert.Equal(2, entries.Length);
            Assert.DoesNotContain(entries, e => e.GetProperty("bookingId").GetInt64() == cancelled.Id);
            Assert.Equal("2026-11-12", Assert.Single(entries, e =>
                e.GetProperty("bookingId").GetInt64() == removed.Id).GetProperty("date").GetString());
            Assert.Equal("Returned", Assert.Single(entries, e =>
                e.GetProperty("bookingId").GetInt64() == returned.Id).GetProperty("state").GetString());
            Assert.Equal(3, Array(await Read(client, "/api/bookings/mine?status=All"), "items").Length);
            var active = await Read(client, "/api/bookings/active-rules?bookIds=1&bookIds=2&bookIds=3");
            Assert.Equal(removed.Id, Assert.Single(active.EnumerateArray()).GetProperty("bookingId").GetInt64());
        }
    }

    [Fact]
    public async Task Weekly_and_monthly_expansion_is_inclusive_anchored_and_skips_missing_days()
    {
        await Seed(1);
        var (client, id) = await Login();
        using (client)
        {
            var weekly = await Add(id, date: new LocalDate(2026, 11, 4), configure: b =>
            {
                b.ScheduleType = ScheduleType.Recurrence; b.RecurrenceInterval = RecurrenceInterval.Weekly;
                b.RecurrenceEvery = 2; b.RecurrenceWeekdays = [1, 3]; b.PeriodEnd = new LocalDate(2026, 12, 4);
            });
            await Add(id, date: new LocalDate(2026, 1, 1), configure: b =>
            {
                b.ScheduleType = ScheduleType.Recurrence; b.RecurrenceInterval = RecurrenceInterval.Monthly;
                b.RecurrenceEvery = 1; b.RecurrenceDayOfMonth = 31; b.PeriodEnd = new LocalDate(2026, 12, 31);
            });
            var roster = await Read(client, "/api/roster?from=2026-11-04&to=2026-12-04");
            Assert.Equal(["2026-11-04", "2026-11-16", "2026-11-18", "2026-11-30", "2026-12-02"],
                Entries(roster).Where(e => e.GetProperty("bookingId").GetInt64() == weekly.Id)
                    .Select(e => e.GetProperty("date").GetString()));
            Assert.DoesNotContain(Entries(roster), e => e.GetProperty("bookingId").GetInt64() != weekly.Id);
            var january = await Read(client, "/api/roster?from=2026-01-01&to=2026-01-31");
            Assert.Equal("2026-01-31", Assert.Single(Entries(january)).GetProperty("date").GetString());
            var february = await Read(client, "/api/roster?from=2026-02-01&to=2026-02-28");
            Assert.Empty(Entries(february));
        }
    }

    [Fact]
    public async Task Frozen_dates_outside_edited_period_use_old_times_and_effective_cutoff_suppresses_regeneration()
    {
        await Seed(1);
        var (client, id) = await Login();
        using (client)
        {
            var b = await Add(id, date: Today.PlusDays(1), configure: row =>
            {
                row.ScheduleType = ScheduleType.Recurrence; row.RecurrenceInterval = RecurrenceInterval.Daily;
                row.RecurrenceEvery = 1; row.PeriodEnd = Today.PlusDays(3);
                row.StartTime = new LocalTime(16, 0); row.EndTime = new LocalTime(17, 0);
                row.EffectiveFrom = Instant.FromUtc(2026, 11, 12, 12, 0);
            });
            var frozen = await Charge(b, Today, new LocalTime(9, 0), new LocalTime(10, 0), true, true);
            await SaveOutcomes(b.Id, frozen);
            Fixture.Factory.Clock.Reset(Instant.FromUtc(2026, 11, 12, 12, 0));
            var past = await Read(client, "/api/roster?from=2026-11-10&to=2026-11-10");
            var old = Assert.Single(Entries(past));
            Assert.Equal("09:00:00", old.GetProperty("startTime").GetString());
            Assert.Equal("10:00:00", old.GetProperty("endTime").GetString());
            Assert.Equal("Returned", old.GetProperty("state").GetString());
            var all = await Read(client, "/api/roster?from=2026-11-10&to=2026-11-13");
            Assert.Equal(["2026-11-10", "2026-11-12", "2026-11-13"],
                Entries(all).Select(e => e.GetProperty("date").GetString()));
            Assert.Equal(["09:00:00", "16:00:00", "16:00:00"],
                Entries(all).Select(e => e.GetProperty("startTime").GetString()));
            var detail = await Read(client, $"/api/bookings/{b.Id}");
            Assert.Equal("2026-11-11", detail.GetProperty("schedule").GetProperty("periodStart").GetString());
            Assert.Single(Array(detail, "outcomes"));
        }
        Fixture.Factory.Clock.Reset(Now);
    }

    [Fact]
    public async Task Frozen_same_date_is_once_and_uses_its_instants_not_new_rule_times()
    {
        await Seed(1);
        var (client, id) = await Login();
        using (client)
        {
            var b = await Add(id, configure: row =>
            {
                row.StartTime = new LocalTime(16, 0); row.EndTime = new LocalTime(17, 0);
                row.EffectiveFrom = Instant.FromUtc(2026, 11, 10, 9, 30);
            });
            var frozen = await Charge(b, Today, new LocalTime(9, 0), new LocalTime(10, 0), true);
            await SaveOutcomes(b.Id, frozen);
            Fixture.Factory.Clock.Reset(Instant.FromUtc(2026, 11, 10, 9, 30));
            var entry = Assert.Single(Entries(await Read(client, "/api/roster")));
            Assert.Equal("09:00:00", entry.GetProperty("startTime").GetString());
            Assert.Equal("InProgress", entry.GetProperty("state").GetString());
            var next = Assert.Single(Array(await Read(client, $"/api/bookings/{b.Id}"), "nextOccurrences"));
            Assert.Equal("2026-11-10T09:00:00Z", next.GetProperty("startUtc").GetString());
        }
        Fixture.Factory.Clock.Reset(Now);
    }

    [Fact]
    public async Task Moved_dates_show_only_on_real_fixed_split_rows_with_safe_bidirectional_links()
    {
        await Seed(1);
        var (owner, ownerId) = await Login();
        var (other, _) = await Login("Other");
        using (owner)
        using (other)
        {
            var original = await Add(ownerId, configure: b =>
            {
                b.StartTime = new LocalTime(13, 0); b.EndTime = new LocalTime(14, 0);
            });
            var charged = await Charge(original, Today, original.StartTime, original.EndTime);
            var split = await Add(ownerId, configure: b =>
            {
                b.SplitFromBookingId = original.Id;
                b.StartTime = original.StartTime; b.EndTime = original.EndTime;
            });
            await SaveOutcomes(split.Id, charged);
            await SaveOutcomes(original.Id, charged with { MovedToBookingId = split.Id, MovedAt = Now });
            var entries = Entries(await Read(owner, "/api/roster"));
            Assert.Equal(split.Id, Assert.Single(entries).GetProperty("bookingId").GetInt64());
            foreach (var reader in new[] { owner, other })
            {
                var parent = await Read(reader, $"/api/bookings/{original.Id}");
                var child = Assert.Single(Array(parent, "splitInto"));
                Assert.Equal(split.Id, child.GetProperty("id").GetInt64());
                Assert.Equal(split.ReferenceNumber, child.GetProperty("referenceNumber").GetString());
                var fixedDetail = await Read(reader, $"/api/bookings/{split.Id}");
                Assert.False(fixedDetail.GetProperty("isEditable").GetBoolean());
                Assert.Equal(original.Id, fixedDetail.GetProperty("splitFrom").GetProperty("id").GetInt64());
                Assert.Equal(original.ReferenceNumber,
                    fixedDetail.GetProperty("splitFrom").GetProperty("referenceNumber").GetString());
                Assert.Empty(Array(fixedDetail, "splitInto"));
            }
            var history = await Read(owner, "/api/bookings/mine");
            Assert.Equal(original.Id, Array(history, "items")[0].GetProperty("splitFrom").GetProperty("id").GetInt64());
            await using var db = Fixture.CreateContext();
            Assert.Single(await db.LedgerEntries.ToArrayAsync());
        }
    }

    [Fact]
    public async Task Snapshot_zone_controls_default_owner_dates_and_instants_despite_library_and_viewer_changes()
    {
        await Seed(1);
        var (client, id) = await Login();
        using (client)
        {
            var b = await Add(id, date: Today, configure: row => row.TimeZoneId = "America/Los_Angeles");
            var next = await Add(id, date: Today.PlusDays(6), configure: row => row.TimeZoneId = "America/Los_Angeles");
            await Add(id, date: Today.PlusDays(7), configure: row => row.TimeZoneId = "America/Los_Angeles");
            await using (var db = Fixture.CreateContext())
            {
                var library = await db.Libraries.SingleAsync(x => x.Id == 1);
                library.TimeZoneId = "Pacific/Kiritimati"; library.Name = "Renamed";
                await db.SaveChangesAsync();
            }
            client.DefaultRequestHeaders.Add("Time-Zone", "Asia/Tokyo");
            var roster = await Read(client, "/api/roster");
            Assert.Equal([b.Id, next.Id], Entries(roster).Select(e => e.GetProperty("bookingId").GetInt64()));
            Assert.Equal("Pacific/Kiritimati", Array(roster, "sections")[0].GetProperty("timeZoneId").GetString());
            var detail = await Read(client, $"/api/bookings/{b.Id}");
            Assert.Equal("Original library", detail.GetProperty("libraryName").GetString());
            Assert.Equal("America/Los_Angeles", detail.GetProperty("timeZoneId").GetString());
            var occurrence = Assert.Single(Array(detail, "nextOccurrences"));
            Assert.Equal("2026-11-10T22:00:00Z", occurrence.GetProperty("startUtc").GetString());
            Assert.Equal("2026-11-10T21:00:00Z", occurrence.GetProperty("deadlineUtc").GetString());
            var explicitWindow = await Read(client, "/api/roster?from=2026-11-17&to=2026-11-17");
            Assert.Single(Entries(explicitWindow));
        }
    }

    [Fact]
    public async Task Default_window_uses_each_booking_owner_calendar_across_the_date_line()
    {
        await Seed(1);
        var (client, id) = await Login();
        using (client)
        {
            await Add(id, configure: b => b.TimeZoneId = "Pacific/Kiritimati");
            var east = await Add(id, date: Today.PlusDays(1), configure: b => b.TimeZoneId = "Pacific/Kiritimati");
            var west = await Add(id, configure: b => b.TimeZoneId = "America/Los_Angeles");
            var entries = Entries(await Read(client, "/api/roster"));
            Assert.Equal([west.Id, east.Id], entries.Select(e => e.GetProperty("bookingId").GetInt64()));
            var explicitDates = await Read(client, "/api/roster?from=2026-11-10&to=2026-11-10");
            Assert.Equal(2, Entries(explicitDates).Length);
        }
    }

    [Theory]
    [InlineData("All", 35)]
    [InlineData("Active", 32)]
    [InlineData("Cancelled", 2)]
    [InlineData("Returned", 1)]
    public async Task History_is_current_owner_only_filters_status_and_pages_stably(string status, int count)
    {
        await Seed(35);
        var (client, id) = await Login();
        var (other, otherId) = await Login("Other");
        using (client)
        using (other)
        {
            for (var i = 0; i < 35; i++)
            {
                var b = await Add(id, bookId: i + 1, configure: b =>
                {
                    if (i < 2)
                    {
                        b.Status = BookingStatus.Cancelled; b.CancelledAt = Now; b.RemovedDates = [Today];
                    }
                    else if (i == 2)
                    {
                        b.Status = BookingStatus.Returned; b.PeriodStart = b.PeriodEnd = Today.PlusDays(-1);
                    }
                });
                if (b.Status == BookingStatus.Returned)
                {
                    var outcome = await Charge(b, b.PeriodStart, b.StartTime, b.EndTime, returned: true);
                    await SaveOutcomes(b.Id, outcome);
                }
            }
            var otherBooking = await Add(otherId);
            var first = await Read(client, $"/api/bookings/mine?status={status}&userId={otherId}&ownerId={otherId}");
            Assert.Equal(count, first.GetProperty("total").GetInt32());
            var rows = Array(first, "items");
            Assert.Equal(Math.Min(count, 30), rows.Length);
            Assert.DoesNotContain(rows, x => x.GetProperty("id").GetInt64() == otherBooking.Id);
            Assert.Equal(rows.Select(x => x.GetProperty("id").GetInt64()).OrderDescending(),
                rows.Select(x => x.GetProperty("id").GetInt64()));
            var again = await Read(client, $"/api/bookings/mine?status={status}");
            Assert.Equal(first.GetRawText(), again.GetRawText());
            var more = await Read(client, $"/api/bookings/mine?status={status}&skip=30");
            Assert.Equal(Math.Max(0, count - 30), Array(more, "items").Length);
            Assert.False(more.GetProperty("hasMore").GetBoolean());
            Assert.Empty(rows.Select(x => x.GetProperty("id").GetInt64())
                .Intersect(Array(more, "items").Select(x => x.GetProperty("id").GetInt64())));
            Assert.Equal(count > 30, first.GetProperty("hasMore").GetBoolean());
            if (count > 30) Assert.Equal(30, first.GetProperty("nextSkip").GetInt32());
            var theirs = await Read(other, $"/api/bookings/mine?userId={id}");
            Assert.Equal(otherBooking.Id, Assert.Single(Array(theirs, "items")).GetProperty("id").GetInt64());
        }
    }

    [Fact]
    public async Task Empty_history_detail_notfound_and_admin_owned_booking_is_readonly()
    {
        await Seed(1);
        var (admin, adminId) = await Login("Admin", "Admin");
        using (admin)
        {
            var empty = await Read(admin, "/api/bookings/mine");
            Assert.Empty(Array(empty, "items"));
            Assert.Equal(0, empty.GetProperty("total").GetInt32());
            Assert.False(empty.GetProperty("hasMore").GetBoolean());
            Assert.Equal(JsonValueKind.Null, empty.GetProperty("nextSkip").ValueKind);
            using var missing = await admin.GetAsync("/api/bookings/999999");
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
            var b = await Add(adminId);
            var detail = await Read(admin, $"/api/bookings/{b.Id}");
            Assert.True(detail.GetProperty("isMine").GetBoolean());
            Assert.False(detail.GetProperty("isEditable").GetBoolean());
            using var create = await admin.PostAsJsonAsync("/api/bookings", new { });
            Assert.Equal(HttpStatusCode.Forbidden, create.StatusCode);
        }
    }

    [Fact]
    public async Task Detail_opens_whole_rule_with_removed_dates_and_at_most_ten_next_occurrences()
    {
        await Seed(1);
        var (client, id) = await Login();
        using (client)
        {
            var b = await Add(id, configure: row =>
            {
                row.ScheduleType = ScheduleType.Recurrence; row.RecurrenceInterval = RecurrenceInterval.Daily;
                row.RecurrenceEvery = 1; row.PeriodEnd = Today.PlusDays(365);
                row.RemovedDates = [Today.PlusDays(1), Today.PlusDays(2)];
            });
            var detail = await Read(client, $"/api/bookings/{b.Id}?date=2026-11-13");
            Assert.Equal(b.Id, detail.GetProperty("id").GetInt64());
            Assert.Equal(b.ReferenceNumber, detail.GetProperty("referenceNumber").GetString());
            Assert.Equal("2027-11-10", detail.GetProperty("schedule").GetProperty("periodEnd").GetString());
            Assert.Equal(["2026-11-11", "2026-11-12"], Array(detail, "removedDates").Select(x => x.GetString()));
            Assert.Equal(10, Array(detail, "nextOccurrences").Length);
            Assert.Equal("Rule remark", detail.GetProperty("remark").GetString());
            Assert.Equal("Active", detail.GetProperty("status").GetString());
        }
    }

    [Fact]
    public async Task Whole_cancel_keeps_only_the_started_frozen_occurrence_until_its_automatic_return()
    {
        await Seed(1);
        var (client, id) = await Login();
        using (client)
        {
            var b = await Add(id, date: Today.PlusDays(1), configure: row =>
            {
                row.RemovedDates = [Today.PlusDays(1)];
                row.CancelledAt = Now;
            });
            var held = await Charge(b, Today, new LocalTime(11, 0), new LocalTime(13, 0), frozen: true);
            await SaveOutcomes(b.Id, held);
            var active = Assert.Single(Entries(await Read(client, "/api/roster")));
            Assert.Equal("InProgress", active.GetProperty("state").GetString());
            Fixture.Factory.Clock.Reset(held.EndUtc);
            var returned = Assert.Single(Entries(await Read(client, "/api/roster")));
            Assert.Equal("Returned", returned.GetProperty("state").GetString());
            Assert.Equal(b.Id, returned.GetProperty("bookingId").GetInt64());
            Assert.Single(Array(await Read(client, "/api/bookings/mine"), "items"));
            Assert.Empty(Array(await Read(client, $"/api/bookings/{b.Id}"), "nextOccurrences"));
        }
        Fixture.Factory.Clock.Reset(Now);
    }

    [Theory]
    [InlineData("/api/roster?branchIds=bad")]
    [InlineData("/api/roster?libraryIds=2147483648")]
    [InlineData("/api/roster?take=bad")]
    [InlineData("/api/bookings/mine?take=2147483648")]
    [InlineData("/api/bookings/mine?skip=bad")]
    public async Task Malformed_numeric_binding_is_structured_400(string path)
    {
        await Seed(1);
        var (client, _) = await Login();
        using (client)
        using (var response = await client.GetAsync(path))
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("validation", problem.GetProperty("code").GetString());
            Assert.NotEmpty(problem.GetProperty("errors").EnumerateObject());
        }
    }

    [Theory]
    [InlineData("/api/roster?from=2026-11-10&to=2026-12-11", "to")]
    [InlineData("/api/roster?from=2026-11-11&to=2026-11-10", "to")]
    [InlineData("/api/roster?from=2026-11-10", "to")]
    [InlineData("/api/roster?to=2026-11-10", "from")]
    [InlineData("/api/roster?from=nonsense&to=2026-11-10", "from")]
    [InlineData("/api/roster?from=2026-02-30&to=2026-03-01", "from")]
    [InlineData("/api/roster?from=2026-11-10&to=", "to")]
    [InlineData("/api/roster?branchIds=-1", "branchIds")]
    [InlineData("/api/roster?libraryIds=999", "libraryIds")]
    [InlineData("/api/roster?genreIds=999", "genreIds")]
    [InlineData("/api/roster?take=0", "take")]
    [InlineData("/api/roster?take=101", "take")]
    [InlineData("/api/roster?skip=-1", "skip")]
    [InlineData("/api/roster/libraries/1?skip=-1", "skip")]
    [InlineData("/api/roster?ref=123456789012345678901", "ref")]
    [InlineData("/api/bookings/mine?status=Completed", "status")]
    [InlineData("/api/bookings/mine?status=active", "status")]
    [InlineData("/api/bookings/mine?status=4", "status")]
    [InlineData("/api/bookings/mine?skip=-1", "skip")]
    [InlineData("/api/bookings/mine?take=101", "take")]
    [InlineData("/api/bookings/0", "id")]
    public async Task Invalid_query_values_are_structured_400(string path, string field)
    {
        await Seed(1);
        var (client, _) = await Login();
        using (client)
        using (var response = await client.GetAsync(path))
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("validation", problem.GetProperty("code").GetString());
            Assert.True(problem.GetProperty("errors").TryGetProperty(field, out _));
        }
    }

    [Theory]
    [InlineData("/api/roster")]
    [InlineData("/api/roster/libraries/1")]
    [InlineData("/api/bookings/mine")]
    [InlineData("/api/bookings/1")]
    public async Task Query_routes_require_login_not_CSRF(string path)
    {
        using var client = Client();
        using var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("unauthenticated", problem.GetProperty("code").GetString());
    }
}
