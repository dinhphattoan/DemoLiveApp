using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using LibraryBooking.Api.Infrastructure;
using LibraryBooking.Domain.Contracts;
using LibraryBooking.Domain.References;
using LibraryBooking.Infrastructure.Entities;
using LibraryBooking.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using NodaTime.Text;

namespace LibraryBooking.Api.IntegrationTests;

public sealed class BookingCreateTests(DatabaseFixture fixture) : DatabaseTest(fixture)
{
    private const string Password = "Valid-test-Password1!";
    private static readonly LocalDate FutureDate = new(2026, 11, 12);

    private HttpClient Client() => Fixture.Factory.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"),
        AllowAutoRedirect = false
    });

    private async Task<(HttpClient Client, Guid UserId)> LoginAs(string role = "Community")
    {
        var id = Guid.NewGuid();
        await using (var scope = Fixture.Factory.Services.CreateAsyncScope())
        {
            var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = new ApplicationUser
            {
                Id = id,
                Name = "Booking owner",
                UserName = $"{id:N}@example.test",
                Email = $"{id:N}@example.test",
                DateOfBirth = new LocalDate(1990, 1, 1)
            };
            Assert.True((await manager.CreateAsync(user, Password)).Succeeded);
            Assert.True((await manager.AddToRoleAsync(user, role)).Succeeded);
        }

        var client = Client();
        await Token(client);
        var response = await client.PostAsJsonAsync("/api/auth/login",
            new { email = $"{id:N}@example.test", password = Password });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await Token(client);
        return (client, id);
    }

    private static async Task Token(HttpClient client)
    {
        var token = await client.GetFromJsonAsync<JsonElement>("/api/auth/antiforgery");
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", token.GetProperty("requestToken").GetString());
    }

    private static async Task<JsonElement> Body(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    private async Task SeedCatalog(int books = 1, string zone = "UTC")
    {
        await using var db = Fixture.CreateContext();
        db.Users.Add(new ApplicationUser
        {
            Id = TestData.UserId,
            Name = "Rule author",
            UserName = "rule-author@example.test",
            NormalizedUserName = "RULE-AUTHOR@EXAMPLE.TEST",
            DateOfBirth = new LocalDate(1990, 1, 1)
        });
        db.Libraries.Add(new Library { Id = 1, Name = "Server Library", TimeZoneId = zone });
        db.Books.AddRange(Enumerable.Range(1, books).Select(id => new Book
        {
            Id = id, LibraryId = 1, Title = id == 1 ? "Shared title" : $"Book {id}",
            AuthorName = "Author", Version = "1", HourlyPrice = 10
        }));
        db.BookingRuleSets.Add(new BookingRuleSet
        {
            Id = 1, IsCurrent = true, CreatedByUserId = TestData.UserId,
            CancellationDeadlineMinutes = 60, RefundMode = RefundMode.RefundOnCancellation,
            RefundPercent = 50, RefundCompletionHours = 48
        });
        await db.SaveChangesAsync();
    }

    private static string SingleRequest(
        IEnumerable<int> ids, string date = "2026-11-12", string start = "14:00:00",
        string end = "15:00:00", bool accepted = true, string prices = "\"1\":10") =>
        $$"""
          {
            "bookIds":[{{string.Join(",", ids)}}],
            "startTime":"{{start}}","endTime":"{{end}}",
            "schedule":{"type":"SingleDate","periodStart":"{{date}}","periodEnd":"{{date}}"},
            "acceptedRuleSetVersion":1,"acceptedPrices":{ {{prices}} },
            "acceptedTerms":{{accepted.ToString().ToLowerInvariant()}}
          }
          """;

    private static async Task<HttpResponseMessage> Create(
        HttpClient client, string json, string endpoint = "/api/bookings")
    {
        await Token(client);
        return await client.PostAsync(endpoint, new StringContent(json, Encoding.UTF8, "application/json"));
    }

    private async Task AddExisting(
        Guid ownerId, int bookId = 1, string start = "14:00:00", string end = "15:00:00",
        string reference = "BK2026111000002", LocalDate? date = null, ScheduleType type = ScheduleType.SingleDate,
        RecurrenceInterval? interval = null, int? every = null, int[]? weekdays = null,
        int? dayOfMonth = null, LocalDate[]? removedDates = null)
    {
        var when = date ?? FutureDate;
        await using var db = Fixture.CreateContext();
        db.Bookings.Add(new Booking
        {
            ReferenceNumber = reference, BookId = bookId, LibraryId = 1,
            LibraryNameSnapshot = "Old name", TimeZoneId = "UTC", CreatedByUserId = ownerId,
            StartTime = LocalTimePattern.CreateWithInvariantCulture("HH:mm:ss").Parse(start).Value,
            EndTime = LocalTimePattern.CreateWithInvariantCulture("HH:mm:ss").Parse(end).Value,
            ScheduleType = type, PeriodStart = when,
            PeriodEnd = type == ScheduleType.SingleDate ? when :
                interval == RecurrenceInterval.Weekly ? when.PlusDays(14) : when.PlusDays(2),
            RecurrenceInterval = interval, RecurrenceEvery = every, RecurrenceWeekdays = weekdays,
            RecurrenceDayOfMonth = dayOfMonth, RemovedDates = removedDates?.ToList() ?? [],
            OccurrenceOutcomes = [], HourlyPrice = 10, Currency = "USD",
            CancellationDeadlineMinutes = 60, RefundMode = RefundMode.RefundOnCancellation,
            RefundPercent = 50, RefundCompletionHours = 48, RuleSetVersionId = 1,
            Status = BookingStatus.Active, CreatedAt = Fixture.Factory.Clock.GetCurrentInstant(),
            UpdatedAt = Fixture.Factory.Clock.GetCurrentInstant()
        });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Single_and_recurrence_create_persist_server_snapshots_and_no_charge()
    {
        await SeedCatalog(zone: "Pacific/Kiritimati");
        var (client, _) = await LoginAs();
        using (client)
        {
            var preview = await Create(client, SingleRequest([1], "2026-11-12", prices: "\"1\":10"),
                "/api/bookings/preview");
            Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
            var previewBody = await Body(preview);
            Assert.Equal(1, Assert.Single(previewBody.GetProperty("books").EnumerateArray())
                .GetProperty("dateCount").GetInt32());
            Assert.Equal(1, previewBody.GetProperty("terms").GetProperty("ruleSetVersion").GetInt32());

            var single = await Create(client,
                SingleRequest([1], "2026-11-12", prices: "\"1\":10"));
            Assert.Equal(HttpStatusCode.Created, single.StatusCode);
            var first = await Body(single);
            var saved = Assert.Single(first.GetProperty("bookings").EnumerateArray());
            Assert.Equal("BK2026111100001", saved.GetProperty("referenceNumber").GetString());
            Assert.Equal("Server Library", saved.GetProperty("libraryName").GetString());
            Assert.Equal("Pacific/Kiritimati", saved.GetProperty("timeZoneId").GetString());
            Assert.Equal(10m, saved.GetProperty("hourlyPrice").GetDecimal());
            Assert.Equal("USD", saved.GetProperty("currency").GetString());
            Assert.Empty(saved.GetProperty("removedDates").EnumerateArray());

            var recurrence = $$"""
                {
                  "bookIds":[1],"startTime":"14:00:00","endTime":"15:00:00",
                  "schedule":{"type":"Recurrence","periodStart":"2026-11-13","periodEnd":"2026-11-15",
                    "interval":"Daily","every":1},
                  "acceptedRuleSetVersion":1,"acceptedPrices":{"1":10},"acceptedTerms":true,
                  "hourlyPrice":0,"currency":"EUR","libraryName":"client value"
                }
                """;
            var recurring = await Create(client, recurrence);
            Assert.Equal(HttpStatusCode.Created, recurring.StatusCode);
            await using var db = Fixture.CreateContext();
            Assert.Equal(2, await db.Bookings.CountAsync());
            Assert.All(await db.Bookings.ToArrayAsync(), booking =>
            {
                Assert.Equal("Server Library", booking.LibraryNameSnapshot);
                Assert.Equal("Pacific/Kiritimati", booking.TimeZoneId);
                Assert.Equal(10m, booking.HourlyPrice);
                Assert.Equal("USD", booking.Currency);
                Assert.Empty(booking.RemovedDates);
                Assert.Empty(booking.OccurrenceOutcomes);
                Assert.Equal(BookingStatus.Active, booking.Status);
            });
            Assert.Empty(await db.LedgerEntries.Where(entry => entry.Kind == LedgerKind.Charge).ToArrayAsync());
            Assert.Equal(2, (await db.BookingReferenceSequences.SingleAsync()).LastValue);
        }
    }

    [Fact]
    public async Task Clash_returns_every_conflicting_date_and_rolls_back_rows_and_sequence()
    {
        await SeedCatalog();
        var (owner, ownerId) = await LoginAs();
        using (owner)
        {
            await AddExisting(ownerId, type: ScheduleType.Recurrence, interval: RecurrenceInterval.Daily,
                every: 1, date: FutureDate);
            const string request = """
                {
                  "bookIds":[1],"startTime":"14:00:00","endTime":"15:00:00",
                  "schedule":{"type":"Recurrence","periodStart":"2026-11-12","periodEnd":"2026-11-14",
                    "interval":"Daily","every":1},
                  "acceptedRuleSetVersion":1,"acceptedPrices":{"1":10},"acceptedTerms":true
                }
                """;
            var response = await Create(owner, request);
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            var body = await Body(response);
            Assert.Equal("clash", body.GetProperty("code").GetString());
            Assert.False(body.GetProperty("saved").GetBoolean());
            Assert.Equal(3, body.GetProperty("conflicts").GetArrayLength());
            await using var db = Fixture.CreateContext();
            Assert.Single(await db.Bookings.ToArrayAsync());
            Assert.Empty(await db.BookingReferenceSequences.ToArrayAsync());
        }
    }

    [Fact]
    public async Task A_single_booking_clashes_with_a_recurrence_of_the_same_book()
    {
        await SeedCatalog();
        var (client, ownerId) = await LoginAs();
        using (client)
        {
            await AddExisting(ownerId);
            const string recurrence = """
                {
                  "bookIds":[1],"startTime":"14:00:00","endTime":"15:00:00",
                  "schedule":{"type":"Recurrence","periodStart":"2026-11-12","periodEnd":"2026-11-14",
                    "interval":"Daily","every":1},
                  "acceptedRuleSetVersion":1,"acceptedPrices":{"1":10},"acceptedTerms":true
                }
                """;
            var response = await Create(client, recurrence);
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            var conflicts = (await Body(response)).GetProperty("conflicts").EnumerateArray().ToArray();
            Assert.Single(conflicts);
            Assert.Equal("BK2026111000002", conflicts[0].GetProperty("otherReferenceNumber").GetString());
        }
    }

    [Fact]
    public async Task Multi_book_clash_saves_none_and_duplicate_ids_are_deduplicated()
    {
        await SeedCatalog(books: 2);
        var (client, ownerId) = await LoginAs();
        using (client)
        {
            await AddExisting(ownerId, bookId: 2);
            var response = await Create(client, SingleRequest([1, 2, 1], prices: "\"1\":10,\"2\":10"));
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Contains((await Body(response)).GetProperty("conflicts").EnumerateArray(),
                conflict => conflict.GetProperty("bookId").GetInt32() == 2);
            await using var db = Fixture.CreateContext();
            Assert.Single(await db.Bookings.ToArrayAsync());
            Assert.Empty(await db.BookingReferenceSequences.ToArrayAsync());
        }
    }

    [Fact]
    public async Task Removed_dates_are_free_and_half_open_touching_appointments_are_allowed()
    {
        await SeedCatalog();
        var (client, ownerId) = await LoginAs();
        using (client)
        {
            await AddExisting(ownerId, start: "13:00:00", end: "14:00:00",
                type: ScheduleType.Recurrence, interval: RecurrenceInterval.Daily, every: 1,
                removedDates: [FutureDate]);
            var response = await Create(client, SingleRequest([1]));
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            await using var db = Fixture.CreateContext();
            Assert.Equal(2, await db.Bookings.CountAsync());
        }
    }

    [Fact]
    public async Task Past_and_deadline_dates_are_field_errors_with_all_offending_dates()
    {
        await SeedCatalog();
        var (client, _) = await LoginAs();
        using (client)
        {
            var past = await Create(client, SingleRequest([1], "2026-11-09"));
            Assert.Equal(HttpStatusCode.BadRequest, past.StatusCode);
            Assert.Equal("validation", (await Body(past)).GetProperty("code").GetString());
            var deadline = await Create(client, SingleRequest([1], "2026-11-10", "13:00:00", "14:00:00"));
            Assert.Equal(HttpStatusCode.BadRequest, deadline.StatusCode);
            var body = await Body(deadline);
            Assert.Equal("inside_cancellation_deadline", body.GetProperty("code").GetString());
            Assert.Equal(1, body.GetProperty("dates").GetArrayLength());
            Assert.Equal("dates", body.GetProperty("errors").EnumerateObject().Single().Name);
            await using var db = Fixture.CreateContext();
            Assert.Empty(await db.Bookings.ToArrayAsync());
            Assert.Empty(await db.BookingReferenceSequences.ToArrayAsync());
        }
    }

    [Theory]
    [InlineData("price")]
    [InlineData("rules")]
    public async Task Changed_preview_terms_return_409_after_server_reload(string changed)
    {
        await SeedCatalog();
        if (changed == "price")
        {
            await using var db = Fixture.CreateContext();
            (await db.Books.SingleAsync()).HourlyPrice = 12;
            await db.SaveChangesAsync();
        }
        else
        {
            await using var db = Fixture.CreateContext();
            (await db.BookingRuleSets.SingleAsync()).IsCurrent = false;
            db.BookingRuleSets.Add(new BookingRuleSet
            {
                Id = 2, IsCurrent = true, CreatedByUserId = TestData.UserId,
                CancellationDeadlineMinutes = 120, RefundMode = RefundMode.RefundOnCancellation,
                RefundPercent = 25, RefundCompletionHours = 24
            });
            await db.SaveChangesAsync();
        }

        var (client, _) = await LoginAs();
        using (client)
        {
            var response = await Create(client, SingleRequest([1]));
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            var body = await Body(response);
            Assert.Equal("terms_changed", body.GetProperty("code").GetString());
            Assert.True(body.TryGetProperty("current", out _));
            await using var db = Fixture.CreateContext();
            Assert.Empty(await db.Bookings.ToArrayAsync());
            Assert.Empty(await db.BookingReferenceSequences.ToArrayAsync());
        }
    }

    [Fact]
    public async Task Agreement_is_required_and_admin_is_read_only_for_commands()
    {
        await SeedCatalog();
        var (community, _) = await LoginAs();
        using (community)
        {
            var notAccepted = await Create(community, SingleRequest([1], accepted: false));
            Assert.Equal(HttpStatusCode.BadRequest, notAccepted.StatusCode);
            Assert.Equal("terms_not_accepted", (await Body(notAccepted)).GetProperty("code").GetString());
        }

        var (admin, _) = await LoginAs("Admin");
        using (admin)
        {
            var response = await admin.PostAsync("/api/bookings/preview",
                new StringContent(SingleRequest([1]), Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
    }

    [Fact]
    public async Task Active_rules_is_authenticated_and_does_not_expose_private_outcomes_or_ledger()
    {
        await SeedCatalog();
        var (client, ownerId) = await LoginAs();
        using (client)
        {
            await AddExisting(ownerId);
            var response = await client.GetAsync("/api/bookings/active-rules?bookIds=1");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await Body(response);
            var rule = Assert.Single(body.EnumerateArray());
            Assert.Equal("Booking owner", rule.GetProperty("ownerName").GetString());
            Assert.False(rule.TryGetProperty("ledger", out _));
            Assert.False(rule.TryGetProperty("outcomes", out _));
        }
    }

    [Fact]
    public async Task Multi_book_save_shares_one_reference_across_library_zones_and_search_returns_every_book()
    {
        await using (var db = Fixture.CreateContext())
        {
            db.Users.Add(new ApplicationUser
            {
                Id = TestData.UserId, Name = "Rule author",
                UserName = "rule-author@example.test", NormalizedUserName = "RULE-AUTHOR@EXAMPLE.TEST",
                DateOfBirth = new LocalDate(1990, 1, 1)
            });
            db.Libraries.AddRange(
                new Library { Id = 1, Name = "UTC Library", TimeZoneId = "UTC" },
                new Library { Id = 2, Name = "Island Library", TimeZoneId = "Pacific/Kiritimati" });
            db.Books.AddRange(
                new Book { Id = 1, LibraryId = 1, Title = "Shared title", AuthorName = "Author", Version = "1", HourlyPrice = 10 },
                new Book { Id = 2, LibraryId = 2, Title = "Shared title", AuthorName = "Author", Version = "2", HourlyPrice = 12 });
            db.BookingRuleSets.Add(new BookingRuleSet
            {
                Id = 1, IsCurrent = true, CreatedByUserId = TestData.UserId,
                CancellationDeadlineMinutes = 60, RefundMode = RefundMode.RefundOnCancellation,
                RefundPercent = 50, RefundCompletionHours = 48
            });
            await db.SaveChangesAsync();
        }

        var (client, _) = await LoginAs();
        using (client)
        {
            var response = await Create(client, SingleRequest(
                [2, 1, 2], prices: "\"1\":10,\"2\":12"));
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            var bookings = (await Body(response)).GetProperty("bookings").EnumerateArray().ToArray();
            Assert.Equal(2, bookings.Length);
            Assert.Equal("BK2026111000001", bookings[0].GetProperty("referenceNumber").GetString());
            Assert.Equal("BK2026111000001", bookings[1].GetProperty("referenceNumber").GetString());
            Assert.Equal(1, bookings[0].GetProperty("libraryId").GetInt32());
            Assert.Equal(2, bookings[1].GetProperty("libraryId").GetInt32());
            Assert.All(bookings, booking => Assert.Equal("Shared title", booking.GetProperty("bookTitle").GetString()));
            Assert.Equal("UTC", bookings[0].GetProperty("timeZoneId").GetString());
            Assert.Equal("Pacific/Kiritimati", bookings[1].GetProperty("timeZoneId").GetString());

            var roster = await client.GetFromJsonAsync<JsonElement>(
                "/api/roster?ref=bk2026111000001&from=2026-11-12&to=2026-11-12");
            var matched = roster.GetProperty("sections").EnumerateArray()
                .SelectMany(section => section.GetProperty("books").EnumerateArray()).ToArray();
            Assert.Equal([1, 2], matched.Select(book => book.GetProperty("bookId").GetInt32()));
            Assert.All(matched, book => Assert.Equal("BK2026111000001",
                Assert.Single(book.GetProperty("entries").EnumerateArray()).GetProperty("referenceNumber").GetString()));

            var next = await Create(client, SingleRequest([1], "2026-11-13"));
            Assert.Equal(HttpStatusCode.Created, next.StatusCode);
            Assert.Equal("BK2026111000002",
                Assert.Single((await Body(next)).GetProperty("bookings").EnumerateArray())
                    .GetProperty("referenceNumber").GetString());
            await using var saved = Fixture.CreateContext();
            Assert.Equal(2, (await saved.BookingReferenceSequences.SingleAsync()).LastValue);
        }
    }

    [Fact]
    public async Task Weekly_Tuesday_does_not_clash_on_Thursday_but_monthly_seventeenth_clashes_on_Tuesday()
    {
        await SeedCatalog();
        var (client, ownerId) = await LoginAs();
        using (client)
        {
            await AddExisting(ownerId, date: new LocalDate(2026, 11, 10),
                type: ScheduleType.Recurrence, interval: RecurrenceInterval.Weekly,
                every: 1, weekdays: [2]);
            var thursday = await Create(client, SingleRequest([1], "2026-11-12"));
            Assert.Equal(HttpStatusCode.Created, thursday.StatusCode);

            var monthly = """
                {
                  "bookIds":[1],"startTime":"14:00:00","endTime":"15:00:00",
                  "schedule":{"type":"Recurrence","periodStart":"2026-11-10","periodEnd":"2026-11-30",
                    "interval":"Monthly","every":1,"dayOfMonth":17},
                  "acceptedRuleSetVersion":1,"acceptedPrices":{"1":10},"acceptedTerms":true
                }
                """;
            var tuesday = await Create(client, monthly);
            Assert.Equal(HttpStatusCode.Conflict, tuesday.StatusCode);
            Assert.Equal("2026-11-17", (await Body(tuesday)).GetProperty("conflicts")[0]
                .GetProperty("date").GetString());
        }
    }

    [Fact]
    public async Task Invalid_shape_and_schedule_that_expands_to_no_dates_return_field_errors()
    {
        await SeedCatalog();
        var (client, _) = await LoginAs();
        using (client)
        {
            const string invalidShape = """
                {"bookIds":[1],"startTime":"14:00:00","endTime":"15:00:00",
                 "schedule":{"type":"Recurrence","periodStart":"2026-11-12","periodEnd":"2026-11-12",
                   "interval":"Weekly","every":1,"weekdays":[]},"acceptedRuleSetVersion":1,
                 "acceptedPrices":{"1":10},"acceptedTerms":true}
                """;
            var structural = await Create(client, invalidShape);
            Assert.Equal(HttpStatusCode.BadRequest, structural.StatusCode);
            Assert.Equal("weekday_required", (await Body(structural)).GetProperty("code").GetString());

            const string noDates = """
                {"bookIds":[1],"startTime":"14:00:00","endTime":"15:00:00",
                 "schedule":{"type":"Recurrence","periodStart":"2026-11-01","periodEnd":"2026-11-30",
                   "interval":"Monthly","every":1,"dayOfMonth":31},"acceptedRuleSetVersion":1,
                 "acceptedPrices":{"1":10},"acceptedTerms":true}
                """;
            var empty = await Create(client, noDates);
            Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
            Assert.True((await Body(empty)).GetProperty("errors").TryGetProperty("schedule", out _));
            await using var db = Fixture.CreateContext();
            Assert.Empty(await db.Bookings.ToArrayAsync());
            Assert.Empty(await db.BookingReferenceSequences.ToArrayAsync());
        }
    }

    [Fact]
    public async Task A_save_failure_after_reference_allocation_rolls_back_the_sequence()
    {
        await SeedCatalog();
        var (client, ownerId) = await LoginAs();
        using (client)
        {
            await AddExisting(ownerId, date: new LocalDate(2026, 11, 13),
                reference: "BK2026111000001");
            var response = await Create(client, SingleRequest([1]));
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal("concurrent_update", (await Body(response)).GetProperty("code").GetString());
            await using var db = Fixture.CreateContext();
            Assert.Single(await db.Bookings.ToArrayAsync());
            Assert.Empty(await db.BookingReferenceSequences.ToArrayAsync());
        }
    }

    [Fact]
    public async Task One_thousand_selected_books_are_created_in_the_same_request()
    {
        await SeedCatalog(books: 1000);
        var (client, _) = await LoginAs();
        using (client)
        {
            var ids = Enumerable.Range(1, 1000).ToArray();
            var prices = string.Join(",", ids.Select(id => $"\"{id}\":10"));
            var json = SingleRequest(ids, prices: prices);
            var response = await Create(client, json);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            Assert.Equal(1000, (await Body(response)).GetProperty("bookings").GetArrayLength());
            await using var db = Fixture.CreateContext();
            Assert.Equal(1000, await db.Bookings.CountAsync());
            Assert.Single(await db.Bookings.Select(booking => booking.ReferenceNumber).Distinct().ToArrayAsync());
            Assert.Equal(1, (await db.BookingReferenceSequences.SingleAsync()).LastValue);
        }
    }
}
