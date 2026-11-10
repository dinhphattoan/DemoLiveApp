using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using LibraryBooking.Api.Infrastructure;
using LibraryBooking.Domain.Contracts;
using LibraryBooking.Infrastructure.Persistence;
using LibraryBooking.Infrastructure.Seeding;
using Microsoft.AspNetCore.Identity;
using LibraryBooking.Infrastructure.Entities;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;

namespace LibraryBooking.Api.IntegrationTests;

public sealed class CatalogProfileTests(DatabaseFixture fixture) : DatabaseTest(fixture)
{
    private static Dictionary<string, string?> Passwords() => new[] { "admin", "alice", "bob", "carol" }
        .ToDictionary(name => name, _ => (string?)("A1!" + Guid.NewGuid().ToString("N")));

    private static HttpClient Client(ApiFactory factory) => factory.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false
    });

    private static async Task Token(HttpClient client)
    {
        var token = await client.GetFromJsonAsync<JsonElement>("/api/auth/antiforgery");
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", token.GetProperty("requestToken").GetString());
    }

    private static async Task Login(HttpClient client, IReadOnlyDictionary<string, string?> passwords, string name = "alice")
    {
        await Token(client);
        var response = await client.PostAsJsonAsync("/api/auth/login",
            new { email = $"{name}@demo.local", password = passwords[name] });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await Token(client);
    }

    private async Task SeedReference()
    {
        await using var scope = Fixture.Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ReferenceDataSeeder>().SeedAsync();
    }

    private static async Task Register(HttpClient client, string email = "profile@example.test")
    {
        await Token(client);
        var response = await client.PostAsJsonAsync("/api/auth/register", new
        {
            email, password = "A1!" + Guid.NewGuid().ToString("N"), name = "Profile",
            dateOfBirth = "2000-11-11"
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        await Token(client);
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    private async Task<string> Snapshot()
    {
        await using var db = Fixture.CreateContext();
        return JsonSerializer.Serialize(new
        {
            branches = await db.Branches.OrderBy(x => x.Id).ToArrayAsync(),
            libraries = await db.Libraries.OrderBy(x => x.Id).ToArrayAsync(),
            genres = await db.GenreTags.OrderBy(x => x.Id).ToArrayAsync(),
            books = await db.Books.OrderBy(x => x.Id).ToArrayAsync(),
            joins = await db.BranchLibraries.OrderBy(x => x.BranchId).ThenBy(x => x.LibraryId).ToArrayAsync(),
            bookGenres = await db.BookGenres.OrderBy(x => x.BookId).ThenBy(x => x.GenreTagId).ToArrayAsync(),
            users = await db.Users.OrderBy(x => x.UserName).ToArrayAsync(),
            roles = await db.UserRoles.OrderBy(x => x.UserId).ToArrayAsync(),
            grants = await db.LedgerEntries.OrderBy(x => x.Id).ToArrayAsync(),
            rules = await db.BookingRuleSets.OrderBy(x => x.Id).ToArrayAsync(),
            events = await db.UserLoginEvents.OrderBy(x => x.Id).ToArrayAsync()
        });
    }

    [Fact]
    public async Task Opt_in_seed_is_persistent_idempotent_and_preserves_every_seeded_row()
    {
        var passwords = Passwords();
        await using var first = new ApiFactory(Fixture.ConnectionString,
            seedReference: true, seedDemo: true, demoPasswords: passwords);
        using (var client = Client(first)) Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
        var before = await Snapshot();
        await using var second = new ApiFactory(Fixture.ConnectionString,
            seedReference: true, seedDemo: true, demoPasswords: passwords);
        using (var client = Client(second)) Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
        Assert.Equal(before, await Snapshot());
        await using var db = Fixture.CreateContext();
        Assert.Equal(3, await db.Branches.CountAsync());
        Assert.All(await db.Branches.ToArrayAsync(), branch => Assert.NotEmpty(branch.Facilities));
        Assert.Equal(4, await db.Libraries.CountAsync());
        Assert.Equal(2, await db.Libraries.CountAsync(x => x.TimeZoneId == "Asia/Ho_Chi_Minh"));
        Assert.Equal(1, await db.Libraries.CountAsync(x => x.TimeZoneId == "America/New_York"));
        Assert.Equal(1, await db.Libraries.CountAsync(x => x.TimeZoneId == "Europe/London"));
        Assert.Equal(5, await db.BranchLibraries.CountAsync());
        Assert.Equal(10, await db.GenreTags.CountAsync());
        Assert.Equal(40, await db.Books.CountAsync());
        Assert.Equal(80, await db.BookGenres.CountAsync());
        Assert.Equal(4, await db.Books.CountAsync(x => x.Title == "Shared Horizons"));
        Assert.True(await db.Books.Select(x => x.HourlyPrice).Distinct().CountAsync() > 5);
        Assert.Equal(4, await db.Users.CountAsync());
        Assert.Equal(4, await db.UserRoles.CountAsync());
        Assert.Equal(2, await db.Roles.CountAsync());
        Assert.Equal(4, await db.LedgerEntries.CountAsync());
        Assert.All(await db.LedgerEntries.ToArrayAsync(), grant =>
        {
            Assert.Equal(LedgerKind.InitialGrant, grant.Kind);
            Assert.Equal(1000m, grant.Amount);
            Assert.Equal("USD", grant.Currency);
        });
        Assert.Equal(4, await db.UserLoginEvents.CountAsync());
        var rules = await db.BookingRuleSets.SingleAsync();
        Assert.Equal(1, rules.Id);
        Assert.Equal(1440, rules.CancellationDeadlineMinutes);
        Assert.Equal(RefundMode.RefundOnCancellation, rules.RefundMode);
        Assert.Equal(50, rules.RefundPercent);
        Assert.Equal(48, rules.RefundCompletionHours);
        Assert.True(rules.IsCurrent);
        Assert.Equal("admin", (await db.Users.SingleAsync(x => x.Id == rules.CreatedByUserId)).UserName);
        Assert.False(await db.Bookings.AnyAsync());
        Assert.False(await db.Refunds.AnyAsync());
        Assert.False(await db.BookingReferenceSequences.AnyAsync());
    }

    [Fact]
    public async Task Reference_only_seed_is_concurrently_idempotent_without_manufacturing_an_admin()
    {
        await Task.WhenAll(SeedReference(), SeedReference());
        var before = await Snapshot();
        await SeedReference();
        Assert.Equal(before, await Snapshot());
        await using var db = Fixture.CreateContext();
        Assert.Equal(40, await db.Books.CountAsync());
        Assert.Equal(80, await db.BookGenres.CountAsync());
        Assert.Equal(5, await db.BranchLibraries.CountAsync());
        Assert.False(await db.Users.AnyAsync());
        Assert.False(await db.LedgerEntries.AnyAsync());
        Assert.False(await db.BookingRuleSets.AnyAsync());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Credentials_require_both_explicit_demo_and_visibility_flags(bool seedDemo, bool showDemo)
    {
        var passwords = Passwords();
        await using var factory = new ApiFactory(Fixture.ConnectionString,
            seedDemo: seedDemo, showDemo: showDemo, demoPasswords: passwords);
        using var client = Client(factory);
        var response = await client.GetAsync("/api/auth/demo-accounts");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("no-store", response.Headers.CacheControl!.ToString());
        var entries = (await Json(response)).EnumerateArray().ToArray();
        Assert.Equal(seedDemo && showDemo ? 4 : 0, entries.Length);
        if (entries.Length != 0)
        {
            Assert.Equal(1, entries.Count(x => x.GetProperty("role").GetString() == "Admin"));
            foreach (var entry in entries)
            {
                var name = entry.GetProperty("email").GetString()!.Split('@')[0];
                Assert.Equal(passwords[name], entry.GetProperty("password").GetString());
                await Login(client, passwords, name);
            }
        }
        await using var db = Fixture.CreateContext();
        Assert.Equal(seedDemo ? 4 : 0, await db.Users.CountAsync());
        Assert.False(await db.Branches.AnyAsync());
    }

    [Theory]
    [InlineData("admin")]
    [InlineData("alice")]
    [InlineData("bob")]
    [InlineData("carol")]
    public async Task Enabled_incomplete_demo_configuration_fails_before_catalog_or_users(string missing)
    {
        var passwords = Passwords();
        passwords.Remove(missing);
        await using var factory = new ApiFactory(Fixture.ConnectionString,
            seedReference: true, seedDemo: true, demoPasswords: passwords);
        var exception = Assert.Throws<InvalidOperationException>(() => Client(factory));
        Assert.Contains($"Demo:Passwords:{missing}", exception.Message);
        Assert.DoesNotContain(passwords.Values.First()!, exception.ToString());
        await using var db = Fixture.CreateContext();
        Assert.False(await db.Branches.AnyAsync());
        Assert.False(await db.Users.AnyAsync());
        Assert.False(await db.LedgerEntries.AnyAsync());
        Assert.False(await db.BookingRuleSets.AnyAsync());
    }

    [Fact]
    public async Task Weak_demo_password_fails_with_identity_codes_and_rolls_back_all_demo_accounts()
    {
        var passwords = Passwords();
        passwords["carol"] = "weak";
        await using var factory = new ApiFactory(Fixture.ConnectionString, seedDemo: true, demoPasswords: passwords);
        var exception = Assert.Throws<InvalidOperationException>(() => Client(factory));
        Assert.Contains("Password", exception.Message);
        Assert.DoesNotContain("weak", exception.Message);
        await using var db = Fixture.CreateContext();
        Assert.False(await db.Users.AnyAsync());
        Assert.False(await db.UserRoles.AnyAsync());
        Assert.False(await db.LedgerEntries.AnyAsync());
        Assert.False(await db.UserLoginEvents.AnyAsync());
    }

    [Fact]
    public async Task Existing_account_is_not_taken_over_and_failed_seed_is_atomic()
    {
        using (var client = Client(Fixture.Factory)) await Register(client, "alice@demo.local");
        var before = await Snapshot();
        await using var factory = new ApiFactory(Fixture.ConnectionString, seedDemo: true, demoPasswords: Passwords());
        Assert.Throws<InvalidOperationException>(() => Client(factory));
        Assert.Equal(before, await Snapshot());
    }

    [Fact]
    public async Task Credentials_do_not_advertise_changed_passwords_or_roles()
    {
        var passwords = Passwords();
        await using var factory = new ApiFactory(Fixture.ConnectionString,
            seedDemo: true, showDemo: true, demoPasswords: passwords);
        using var client = Client(factory);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = (await users.FindByNameAsync("alice"))!;
            Assert.True((await users.RemovePasswordAsync(user)).Succeeded);
            Assert.True((await users.AddPasswordAsync(user, "A1!" + Guid.NewGuid().ToString("N"))).Succeeded);
            var bob = (await users.FindByNameAsync("bob"))!;
            Assert.True((await users.RemoveFromRoleAsync(bob, ApplicationRoles.Community)).Succeeded);
            Assert.True((await users.AddToRoleAsync(bob, ApplicationRoles.Admin)).Succeeded);
        }
        var entries = await client.GetFromJsonAsync<JsonElement[]>("/api/auth/demo-accounts");
        Assert.Equal(new[] { "admin@demo.local", "carol@demo.local" },
            entries!.Select(x => x.GetProperty("email").GetString()).ToArray());
    }

    [Fact]
    public async Task Reference_filters_are_or_within_groups_and_between_groups_without_join_duplicates()
    {
        await SeedReference();
        using var client = Client(Fixture.Factory);
        await Register(client);
        await using var db = Fixture.CreateContext();
        var central = await db.Branches.SingleAsync(x => x.Name == "Central");
        var riverside = await db.Branches.SingleAsync(x => x.Name == "Riverside");
        var international = await db.Branches.SingleAsync(x => x.Name == "International");
        var local = await db.Libraries.SingleAsync(x => x.Name == "Saigon Central");
        var ny = await db.Libraries.SingleAsync(x => x.TimeZoneId == "America/New_York");
        var genres = await db.GenreTags.OrderBy(x => x.Id).Take(2).Select(x => x.Id).ToArrayAsync();
        var branches = await client.GetFromJsonAsync<JsonElement[]>("/api/branches");
        Assert.Equal(3, branches!.Length);
        Assert.All(branches, x => Assert.NotEmpty(x.GetProperty("facilities").EnumerateArray()));
        Assert.Equal(10, (await client.GetFromJsonAsync<JsonElement[]>("/api/genres"))!.Length);
        var libraries = await client.GetFromJsonAsync<JsonElement[]>($"/api/libraries?branchIds={central.Id}&branchIds={riverside.Id}");
        Assert.Equal(2, libraries!.Length);
        var shared = libraries.Single(x => x.GetProperty("id").GetInt32() == local.Id);
        Assert.Equal(2, shared.GetProperty("branchIds").GetArrayLength());
        Assert.Equal("2026-11-10T19:00:00", shared.GetProperty("nowLocal").GetString());
        var branchFilter = $"branchIds={central.Id}&branchIds={riverside.Id}";
        var all = await client.GetFromJsonAsync<int[]>($"/api/books/ids?{branchFilter}");
        Assert.Equal(20, all!.Length);
        Assert.Equal(all.Length, all.Distinct().Count());
        var libraryFilter = $"libraryIds={local.Id}&libraryIds={ny.Id}";
        Assert.Equal(20, (await client.GetFromJsonAsync<int[]>($"/api/books/ids?{libraryFilter}"))!.Length);
        var filter = $"{branchFilter}&{libraryFilter}&genreIds={genres[0]}&genreIds={genres[1]}";
        var ids = await client.GetFromJsonAsync<int[]>($"/api/books/ids?{filter}");
        var expected = await db.Books.Where(book => book.LibraryId == local.Id &&
            db.BookGenres.Any(g => g.BookId == book.Id && genres.Contains(g.GenreTagId)))
            .OrderBy(x => x.Id).Select(x => x.Id).ToArrayAsync();
        Assert.Equal(3, ids!.Length);
        Assert.Equal(expected, ids);
        var page = await client.GetFromJsonAsync<JsonElement>($"/api/books?{filter}");
        Assert.Equal(ids, page.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("id").GetInt32()));
        Assert.All(page.GetProperty("items").EnumerateArray(), x =>
        {
            Assert.Equal(local.Id, x.GetProperty("libraryId").GetInt32());
            Assert.Equal("Asia/Ho_Chi_Minh", x.GetProperty("timeZoneId").GetString());
            Assert.Equal(2, x.GetProperty("genres").GetArrayLength());
            Assert.True(x.GetProperty("genres")[0].GetProperty("color").GetInt32() > 0);
            Assert.False(x.TryGetProperty("email", out _));
        });
        Assert.Empty((await client.GetFromJsonAsync<int[]>(
            $"/api/books/ids?branchIds={international.Id}&libraryIds={local.Id}"))!);
        Assert.Equal(4, (await client.GetFromJsonAsync<int[]>("/api/books/ids?q=SHARED%20horizons"))!.Length);
        Assert.Empty((await client.GetFromJsonAsync<int[]>("/api/books/ids?q=%25"))!);
    }

    [Fact]
    public async Task Books_default_to_30_with_stable_10_remaining_and_uncapped_ids()
    {
        await SeedReference();
        using var client = Client(Fixture.Factory);
        await Register(client);
        var first = await client.GetFromJsonAsync<JsonElement>("/api/books");
        var again = await client.GetFromJsonAsync<JsonElement>("/api/books");
        Assert.Equal(first.ToString(), again.ToString());
        Assert.Equal(40, first.GetProperty("total").GetInt32());
        Assert.Equal(30, first.GetProperty("take").GetInt32());
        Assert.Equal(30, first.GetProperty("items").GetArrayLength());
        Assert.True(first.GetProperty("hasMore").GetBoolean());
        Assert.Equal(30, first.GetProperty("nextSkip").GetInt32());
        var next = await client.GetFromJsonAsync<JsonElement>("/api/books?skip=30");
        Assert.Equal(10, next.GetProperty("items").GetArrayLength());
        Assert.False(next.GetProperty("hasMore").GetBoolean());
        Assert.Equal(JsonValueKind.Null, next.GetProperty("nextSkip").ValueKind);
        var ids = await client.GetFromJsonAsync<int[]>("/api/books/ids");
        Assert.Equal(ids, first.GetProperty("items").EnumerateArray().Concat(next.GetProperty("items").EnumerateArray())
            .Select(x => x.GetProperty("id").GetInt32()));
        var empty = await client.GetFromJsonAsync<JsonElement>("/api/books?skip=2147483647");
        Assert.Empty(empty.GetProperty("items").EnumerateArray());
        Assert.False(empty.GetProperty("hasMore").GetBoolean());
    }

    [Fact]
    public async Task Select_all_ids_is_not_limited_by_the_page_size_or_a_total_book_cap()
    {
        await SeedReference();
        await using (var db = Fixture.CreateContext())
        {
            var library = await db.Libraries.FirstAsync();
            db.Books.AddRange(Enumerable.Range(1, 150).Select(index => new Book
            {
                LibraryId = library.Id, Title = $"Extra {index}", AuthorName = "Test", Version = "1"
            }));
            await db.SaveChangesAsync();
        }
        using var client = Client(Fixture.Factory);
        await Register(client);
        var ids = await client.GetFromJsonAsync<int[]>("/api/books/ids");
        Assert.Equal(190, ids!.Length);
        Assert.Equal(ids.Order(), ids);
        var page = await client.GetFromJsonAsync<JsonElement>("/api/books?take=100");
        Assert.Equal(190, page.GetProperty("total").GetInt32());
        Assert.Equal(100, page.GetProperty("items").GetArrayLength());
        Assert.True(page.GetProperty("hasMore").GetBoolean());
    }

    [Theory]
    [InlineData("/api/books?skip=-1")]
    [InlineData("/api/books?take=0")]
    [InlineData("/api/books?take=101")]
    [InlineData("/api/books?skip=2147483648")]
    [InlineData("/api/books?take=x")]
    [InlineData("/api/books?branchIds=-1")]
    [InlineData("/api/books?libraryIds=999")]
    [InlineData("/api/books?genreIds=999")]
    [InlineData("/api/books/ids?branchIds=999")]
    [InlineData("/api/books/ids?genreIds=no")]
    [InlineData("/api/libraries?branchIds=999")]
    [InlineData("/api/libraries?branchIds=")]
    public async Task Invalid_reference_inputs_return_consistent_validation_problems(string route)
    {
        using var client = Client(Fixture.Factory);
        await Register(client);
        var response = await client.GetAsync(route);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("validation", (await Json(response)).GetProperty("code").GetString());
    }

    [Theory]
    [InlineData("/api/branches")]
    [InlineData("/api/libraries")]
    [InlineData("/api/genres")]
    [InlineData("/api/books")]
    [InlineData("/api/books/ids")]
    [InlineData("/api/profile")]
    public async Task References_and_profile_require_authentication(string route)
    {
        using var client = Client(Fixture.Factory);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(route)).StatusCode);
    }

    [Fact]
    public async Task Profile_save_replaces_favorites_branch_and_editable_fields_only_and_persists_timestamp()
    {
        await SeedReference();
        await using var factory = new ApiFactory(Fixture.ConnectionString);
        using var client = Client(factory);
        await Register(client);
        ApplicationUser original;
        int[] genres;
        int[] branches;
        await using (var db = Fixture.CreateContext())
        {
            original = await db.Users.AsNoTracking().SingleAsync();
            genres = await db.GenreTags.OrderBy(x => x.Id).Select(x => x.Id).ToArrayAsync();
            branches = await db.Branches.OrderBy(x => x.Id).Select(x => x.Id).ToArrayAsync();
        }
        factory.Clock.Advance(Duration.FromHours(2));
        var response = await client.PutAsJsonAsync("/api/profile", new
        {
            name = "Updated Name", dateOfBirth = "1990-05-01", bio = "New bio", branchId = branches[0],
            favoriteGenreIds = new[] { genres[0], genres[1], genres[0] }
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("no-store", response.Headers.CacheControl!.ToString());
        var body = await Json(response);
        Assert.Equal(2, body.GetProperty("favoriteGenres").GetArrayLength());
        Assert.Equal(36, body.GetProperty("age").GetInt32());
        factory.Clock.Advance(Duration.FromHours(1));
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync("/api/profile", new
        {
            name = "Updated Again", dateOfBirth = "1990-05-01", bio = "Replacement", branchId = branches[1],
            favoriteGenreIds = new[] { genres[1], genres[2], genres[2] }
        })).StatusCode);
        await using (var db = Fixture.CreateContext())
        {
            var persisted = await db.Users.SingleAsync();
            Assert.Equal("Updated Again", persisted.Name);
            Assert.Equal("Replacement", persisted.Bio);
            Assert.Equal(branches[1], persisted.BranchId);
            Assert.Equal(original.CreatedAt, persisted.CreatedAt);
            Assert.Equal(factory.Clock.GetCurrentInstant(), persisted.UpdatedAt);
            Assert.Equal(original.Id, persisted.Id);
            Assert.Equal(original.Email, persisted.Email);
            Assert.Equal(original.UserName, persisted.UserName);
            Assert.Equal(original.PasswordHash, persisted.PasswordHash);
            Assert.Equal(original.SecurityStamp, persisted.SecurityStamp);
            Assert.Equal(original.ConcurrencyStamp, persisted.ConcurrencyStamp);
            Assert.Equal(1000m, await db.LedgerEntries.SumAsync(x => x.Amount));
            Assert.Single(await db.UserRoles.ToArrayAsync());
            Assert.Equal(new[] { genres[1], genres[2] },
                await db.UserFavoriteGenres.OrderBy(x => x.GenreTagId).Select(x => x.GenreTagId).ToArrayAsync());
        }
        var get = await client.GetFromJsonAsync<JsonElement>("/api/profile");
        Assert.Equal("Updated Again", get.GetProperty("name").GetString());
        Assert.Equal(2, get.GetProperty("favoriteGenreIds").GetArrayLength());
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync("/api/profile", new
        {
            name = "Cleared", dateOfBirth = "1990-05-01", branchId = (int?)null, favoriteGenreIds = Array.Empty<int>()
        })).StatusCode);
        await using var check = Fixture.CreateContext();
        Assert.False(await check.UserFavoriteGenres.AnyAsync());
        Assert.Null((await check.Users.SingleAsync()).BranchId);
    }

    [Theory]
    [InlineData("\"email\":\"other@example.test\"")]
    [InlineData("\"age\":999")]
    [InlineData("\"id\":\"12345678-1234-1234-1234-123456789012\"")]
    [InlineData("\"userId\":\"12345678-1234-1234-1234-123456789012\"")]
    [InlineData("\"roles\":[\"Admin\"]")]
    [InlineData("\"balance\":999999")]
    [InlineData("\"passwordHash\":\"injected\"")]
    [InlineData("\"securityStamp\":\"injected\"")]
    [InlineData("\"createdAt\":\"2000-01-01T00:00:00Z\"")]
    [InlineData("\"updatedAt\":\"2000-01-01T00:00:00Z\"")]
    public async Task Readonly_profile_and_ownership_fields_are_rejected_without_mutation(string field)
    {
        using var client = Client(Fixture.Factory);
        await Register(client);
        var before = await Snapshot();
        var json = """{"name":"Changed","dateOfBirth":"1990-01-01",""" + field + "}";
        var response = await client.PutAsync("/api/profile", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("validation", (await Json(response)).GetProperty("code").GetString());
        Assert.Equal(before, await Snapshot());
    }

    [Theory]
    [InlineData("""{"name":"Changed","dateOfBirth":"2030-01-01"}""")]
    [InlineData("""{"name":"Changed","dateOfBirth":"2000-02-30"}""")]
    [InlineData("""{"name":"Changed","dateOfBirth":"0000-01-01"}""")]
    [InlineData("""{"name":"Changed","dateOfBirth":null}""")]
    [InlineData("""{"name":" ","dateOfBirth":"2000-01-01"}""")]
    [InlineData("""{"name":"Changed","dateOfBirth":"2000-01-01","branchId":999}""")]
    [InlineData("""{"name":"Changed","dateOfBirth":"2000-01-01","favoriteGenreIds":[999]}""")]
    public async Task Invalid_profile_edits_roll_back_every_field_and_timestamp(string json)
    {
        using var client = Client(Fixture.Factory);
        await Register(client);
        var before = await Snapshot();
        var response = await client.PutAsync("/api/profile", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("validation", (await Json(response)).GetProperty("code").GetString());
        Assert.Equal(before, await Snapshot());
    }

    [Fact]
    public async Task Profile_age_is_derived_on_read_and_save_using_utc_clock_birthday_boundaries()
    {
        await using var factory = new ApiFactory(Fixture.ConnectionString);
        using var client = Client(factory);
        await Register(client);
        var beforeBirthday = await client.GetFromJsonAsync<JsonElement>("/api/profile");
        Assert.Equal(25, beforeBirthday.GetProperty("age").GetInt32());
        factory.Clock.Reset(Instant.FromUtc(2026, 11, 10, 23, 59, 59));
        Assert.Equal(25, (await client.GetFromJsonAsync<JsonElement>("/api/profile")).GetProperty("age").GetInt32());
        factory.Clock.Advance(Duration.FromSeconds(1));
        Assert.Equal(26, (await client.GetFromJsonAsync<JsonElement>("/api/profile")).GetProperty("age").GetInt32());
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync("/api/profile", new
        {
            name = "Birthday", dateOfBirth = "2000-11-11"
        })).StatusCode);
        await using var db = Fixture.CreateContext();
        Assert.Equal(26, (await db.Users.SingleAsync()).Age);
    }

    [Theory]
    [InlineData("2000-02-29", 2026, 2, 27, 25)]
    [InlineData("2000-02-29", 2026, 2, 28, 26)]
    [InlineData("2000-02-29", 2026, 3, 1, 26)]
    [InlineData("2026-11-10", 2026, 11, 10, 0)]
    public async Task Profile_dob_uses_nodatime_years_including_leap_day(
        string dob, int year, int month, int day, int expectedAge)
    {
        await using var factory = new ApiFactory(Fixture.ConnectionString);
        using var client = Client(factory);
        await Register(client);
        factory.Clock.Reset(Instant.FromUtc(year, month, day, 0, 0));
        var response = await client.PutAsJsonAsync("/api/profile", new { name = "DOB test", dateOfBirth = dob });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(expectedAge, (await Json(response)).GetProperty("age").GetInt32());
        await using var db = Fixture.CreateContext();
        Assert.Equal(expectedAge, (await db.Users.SingleAsync()).Age);
    }

    [Fact]
    public async Task Profile_database_failure_rolls_back_changes_favorites_and_timestamp()
    {
        await SeedReference();
        using var client = Client(Fixture.Factory);
        await Register(client);
        await using var db = Fixture.CreateContext();
        var genreId = await db.GenreTags.Select(x => x.Id).FirstAsync();
        var before = await Snapshot();
        await db.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION reject_test_favorite() RETURNS trigger LANGUAGE plpgsql AS
            $$ BEGIN RAISE EXCEPTION 'test favorite failure'; END; $$;
            CREATE TRIGGER reject_test_favorite BEFORE INSERT ON user_favorite_genres
            FOR EACH ROW EXECUTE FUNCTION reject_test_favorite();
            """);
        try
        {
            var response = await client.PutAsJsonAsync("/api/profile", new
            {
                name = "Not committed", dateOfBirth = "1990-01-01", favoriteGenreIds = new[] { genreId }
            });
            Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
            Assert.Equal(before, await Snapshot());
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync(
                "DROP TRIGGER reject_test_favorite ON user_favorite_genres; DROP FUNCTION reject_test_favorite()");
        }
    }

    [Fact]
    public async Task Profile_is_self_only_for_both_roles_and_unsafe_edits_require_csrf()
    {
        var passwords = Passwords();
        await using var factory = new ApiFactory(Fixture.ConnectionString, seedDemo: true, demoPasswords: passwords);
        using var alice = Client(factory);
        using var bob = Client(factory);
        using var admin = Client(factory);
        await Login(alice, passwords);
        await Login(bob, passwords, "bob");
        await Login(admin, passwords, "admin");
        await using var db = Fixture.CreateContext();
        var bobId = (await db.Users.SingleAsync(x => x.UserName == "bob")).Id;
        var response = await alice.PutAsJsonAsync($"/api/profile?userId={bobId}", new
        {
            name = "Only Alice", dateOfBirth = "1995-06-15"
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Only Alice", (await alice.GetFromJsonAsync<JsonElement>("/api/profile")).GetProperty("name").GetString());
        Assert.Equal("bob", (await bob.GetFromJsonAsync<JsonElement>("/api/profile")).GetProperty("name").GetString());
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/profile", new
        {
            name = "Administrator", dateOfBirth = "1995-06-15"
        })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync("/_probe/community")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await alice.GetAsync("/_probe/admin")).StatusCode);
        alice.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        var before = await Snapshot();
        var invalid = await alice.PutAsJsonAsync("/api/profile", new { name = "Not saved", dateOfBirth = "1995-06-15" });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal("csrf_invalid", (await Json(invalid)).GetProperty("code").GetString());
        Assert.Equal(before, await Snapshot());
        using var anonymous = Client(factory);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PutAsJsonAsync("/api/profile",
            new { name = "No", dateOfBirth = "1995-06-15" })).StatusCode);
    }
}
