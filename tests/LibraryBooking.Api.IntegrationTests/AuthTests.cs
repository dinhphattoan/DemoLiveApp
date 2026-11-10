using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using LibraryBooking.Api.Infrastructure;
using LibraryBooking.Domain.Contracts;
using LibraryBooking.Infrastructure.Entities;
using LibraryBooking.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;

namespace LibraryBooking.Api.IntegrationTests;

public sealed class AuthTests(DatabaseFixture fixture) : DatabaseTest(fixture)
{
    private const string Password = "Valid-test-Password1!";

    private HttpClient Client(ApiFactory? factory = null) =>
        (factory ?? Fixture.Factory).CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false
        });

    private static object Registration(string email = "member@example.test", string password = Password) =>
        new { email, password, name = "Member", dateOfBirth = "1995-02-03", favoriteGenreIds = Array.Empty<int>() };

    private static async Task Token(HttpClient client)
    {
        var json = await client.GetFromJsonAsync<JsonElement>("/api/auth/antiforgery");
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", json.GetProperty("requestToken").GetString());
    }

    private static async Task<HttpResponseMessage> Register(HttpClient client)
    {
        await Token(client);
        return await client.PostAsJsonAsync("/api/auth/register", Registration());
    }

    private static async Task<JsonElement> Body(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    private async Task AssertNoAccounts()
    {
        await using var db = Fixture.CreateContext();
        Assert.False(await db.Users.AnyAsync());
        Assert.False(await db.UserRoles.AnyAsync());
        Assert.False(await db.LedgerEntries.AnyAsync());
        Assert.False(await db.UserLoginEvents.AnyAsync());
        Assert.False(await db.UserFavoriteGenres.AnyAsync());
    }

    [Fact]
    public async Task Registration_atomically_grants_exactly_1000_usd_and_exclusive_community_membership()
    {
        await using (var setup = Fixture.CreateContext())
        {
            setup.Branches.Add(new Branch { Id = 71, Name = "Registration fixture branch" });
            setup.GenreTags.Add(new GenreTag { Id = 72, Name = "Fixture genre", Category = "Test", Code = 72 });
            await setup.SaveChangesAsync();
        }
        using var client = Client();
        await Token(client);
        var response = await client.PostAsJsonAsync("/api/auth/register", new
        {
            email = "member@example.test", password = Password, name = "Member",
            dateOfBirth = "1995-02-03", bio = "Registration bio", branchId = 71,
            favoriteGenreIds = new[] { 72, 72 }
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("/api/auth/me", response.Headers.Location?.OriginalString);
        var me = await Body(response);
        Assert.Equal("Community", Assert.Single(me.GetProperty("roles").EnumerateArray()).GetString());
        Assert.Equal("member@example.test", me.GetProperty("email").GetString());
        var id = me.GetProperty("id").GetGuid();
        await using var db = Fixture.CreateContext();
        var user = await db.Users.SingleAsync();
        Assert.Equal(id, user.Id);
        Assert.Equal("MEMBER@EXAMPLE.TEST", user.NormalizedEmail);
        Assert.Equal(71, user.BranchId);
        Assert.Equal("Registration bio", user.Bio);
        var favorite = await db.UserFavoriteGenres.SingleAsync();
        Assert.Equal(id, favorite.UserId);
        Assert.Equal(72, favorite.GenreTagId);
        Assert.Equal(Fixture.Factory.Clock.GetCurrentInstant(), user.CreatedAt);
        Assert.NotEqual(Password, user.PasswordHash);
        var membership = await db.UserRoles.SingleAsync();
        Assert.Equal("Community", (await db.Roles.SingleAsync(role => role.Id == membership.RoleId)).Name);
        var grant = await db.LedgerEntries.SingleAsync();
        Assert.Equal(id, grant.UserId);
        Assert.Equal(LedgerKind.InitialGrant, grant.Kind);
        Assert.Equal(1000m, grant.Amount);
        Assert.Equal("USD", grant.Currency);
        Assert.Null(grant.BookingId);
        Assert.Equal(Fixture.Factory.Clock.GetCurrentInstant(), grant.CreatedAt);
        var history = await db.UserLoginEvents.SingleAsync();
        Assert.Equal(LoginEventKind.Registered, history.Event);
        Assert.Equal(id, history.UserId);
        Assert.Equal(Fixture.Factory.Clock.GetCurrentInstant(), history.OccurredAt);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/auth/me")).StatusCode);
        var current = await client.GetFromJsonAsync<JsonElement>("/_probe/current-user");
        Assert.Equal(id, current.GetProperty("id").GetGuid());
        Assert.True(current.GetProperty("community").GetBoolean());
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{")]
    [InlineData("""{"email":"not-email","password":"Valid-test-Password1!","name":"Member","dateOfBirth":"1995-02-03"}""")]
    [InlineData("""{"email":"member@example.test","password":"weak","name":"Member","dateOfBirth":"1995-02-03"}""")]
    [InlineData("""{"email":"member@example.test","password":"Valid-test-Password1!","name":" ","dateOfBirth":"1995-02-03"}""")]
    [InlineData("""{"email":"member@example.test","password":"Valid-test-Password1!","name":"Member"}""")]
    [InlineData("""{"email":"member@example.test","password":"Valid-test-Password1!","name":"Member","dateOfBirth":"2030-01-01"}""")]
    [InlineData("""{"email":"member@example.test","password":"Valid-test-Password1!","name":"Member","dateOfBirth":"1995-02-03","branchId":999}""")]
    [InlineData("""{"email":"member@example.test","password":"Valid-test-Password1!","name":"Member","dateOfBirth":"1995-02-03","favoriteGenreIds":[999]}""")]
    public async Task Invalid_registration_has_validation_problem_and_no_partial_rows(string json)
    {
        using var client = Client();
        await Token(client);
        var response = await client.PostAsync("/api/auth/register", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("validation", (await Body(response)).GetProperty("code").GetString());
        await AssertNoAccounts();
    }

    [Theory]
    [InlineData("role", "\"Admin\"")]
    [InlineData("roles", "[\"Admin\"]")]
    [InlineData("balance", "999999")]
    [InlineData("securityStamp", "\"chosen\"")]
    [InlineData("passwordHash", "\"chosen\"")]
    [InlineData("id", "\"12345678-1234-1234-1234-123456789012\"")]
    public async Task Client_cannot_assign_roles_balance_or_identity_fields(string field, string value)
    {
        using var client = Client();
        await Token(client);
        var json = JsonSerializer.Serialize(Registration());
        json = json[..^1] + ",\"" + field + "\":" + value + "}";
        var response = await client.PostAsync("/api/auth/register", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await AssertNoAccounts();
    }

    [Fact]
    public async Task Duplicate_email_is_normalized_and_never_grants_twice()
    {
        using var client = Client();
        Assert.Equal(HttpStatusCode.Created, (await Register(client)).StatusCode);
        await Token(client);
        var response = await client.PostAsJsonAsync("/api/auth/register", Registration("MEMBER@EXAMPLE.TEST"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("validation", (await Body(response)).GetProperty("code").GetString());
        await using var db = Fixture.CreateContext();
        Assert.Single(await db.Users.ToListAsync());
        Assert.Single(await db.UserRoles.ToListAsync());
        Assert.Single(await db.LedgerEntries.ToListAsync());
        Assert.Single(await db.UserLoginEvents.ToListAsync());
    }

    [Fact]
    public async Task Concurrent_duplicate_registration_commits_only_one_account_and_grant()
    {
        using var first = Client();
        using var second = Client();
        await Token(first);
        await Token(second);
        var responses = await Task.WhenAll(
            first.PostAsJsonAsync("/api/auth/register", Registration()),
            second.PostAsJsonAsync("/api/auth/register", Registration("MEMBER@EXAMPLE.TEST")));
        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Created);
        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.BadRequest);
        await using var db = Fixture.CreateContext();
        Assert.Single(await db.Users.ToListAsync());
        Assert.Single(await db.UserRoles.ToListAsync());
        Assert.Single(await db.LedgerEntries.ToListAsync());
    }

    [Fact]
    public async Task Ledger_failure_rolls_back_user_membership_and_registration_event()
    {
        await using var db = Fixture.CreateContext();
        await db.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION reject_test_grant() RETURNS trigger LANGUAGE plpgsql AS
            $$ BEGIN RAISE EXCEPTION 'test grant failure'; END; $$;
            CREATE TRIGGER reject_test_grant BEFORE INSERT ON ledger_entries
            FOR EACH ROW EXECUTE FUNCTION reject_test_grant();
            """);
        try
        {
            using var client = Client();
            var response = await Register(client);
            Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
            await AssertNoAccounts();
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync(
                "DROP TRIGGER reject_test_grant ON ledger_entries; DROP FUNCTION reject_test_grant()");
        }
    }

    [Fact]
    public async Task Missing_server_role_rolls_back_identity_creation()
    {
        await using (var db = Fixture.CreateContext())
            await db.Roles.Where(role => role.Name == ApplicationRoles.Community).ExecuteDeleteAsync();
        using var client = Client();
        Assert.Equal(HttpStatusCode.InternalServerError, (await Register(client)).StatusCode);
        await AssertNoAccounts();
    }

    [Fact]
    public async Task Identity_failure_during_membership_update_rolls_back_previously_created_user()
    {
        await using var factory = Fixture.Factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.AddScoped<IUserValidator<ApplicationUser>, RejectMembershipUpdate>()));
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost")
        });
        var response = await Register(client);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("validation", (await Body(response)).GetProperty("code").GetString());
        await AssertNoAccounts();
    }

    private sealed class RejectMembershipUpdate : IUserValidator<ApplicationUser>
    {
        private int _validations;
        public Task<IdentityResult> ValidateAsync(UserManager<ApplicationUser> manager, ApplicationUser user) =>
            Task.FromResult(++_validations == 1 ? IdentityResult.Success :
                IdentityResult.Failed(new IdentityError { Code = "TestMembershipFailure" }));
    }

    [Fact]
    public async Task Login_me_logout_and_history_use_clock_and_revoke_copied_sessions()
    {
        using var client = Client();
        client.DefaultRequestHeaders.UserAgent.ParseAdd("LibraryBooking-Test/1.0");
        var registration = await Register(client);
        var id = (await Body(registration)).GetProperty("id").GetGuid();
        await Token(client);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/api/auth/logout", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/auth/me")).StatusCode);
        await Token(client);
        var login = await client.PostAsJsonAsync("/api/auth/login",
            new { email = "MEMBER@example.test", password = Password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var cookie = login.Headers.GetValues("Set-Cookie").Single(value => value.StartsWith("LibraryBooking.Auth=", StringComparison.Ordinal))
            .Split(';')[0];
        using var replay = Client();
        replay.DefaultRequestHeaders.Add("Cookie", cookie);
        Assert.Equal(HttpStatusCode.OK, (await replay.GetAsync("/api/auth/me")).StatusCode);
        await Token(client);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/api/auth/logout", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await replay.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/auth/me")).StatusCode);
        await using var db = Fixture.CreateContext();
        var events = await db.UserLoginEvents.OrderBy(entry => entry.Id).ToListAsync();
        Assert.Equal(new[] { LoginEventKind.Registered, LoginEventKind.Logout, LoginEventKind.Login, LoginEventKind.Logout },
            events.Select(entry => entry.Event));
        Assert.All(events, entry =>
        {
            Assert.Equal(id, entry.UserId);
            Assert.Equal(Fixture.Factory.Clock.GetCurrentInstant(), entry.OccurredAt);
            Assert.Equal("LibraryBooking-Test/1.0", entry.UserAgent);
        });
    }

    [Fact]
    public async Task Wrong_and_unknown_credentials_return_identical_401_and_persist_safe_failure_events()
    {
        using (var member = Client()) Assert.Equal(HttpStatusCode.Created, (await Register(member)).StatusCode);
        using var client = Client();
        await Token(client);
        var known = await client.PostAsJsonAsync("/api/auth/login", new { email = "member@example.test", password = "wrong" });
        var unknown = await client.PostAsJsonAsync("/api/auth/login", new { email = "unknown@example.test", password = "wrong" });
        Assert.Equal(HttpStatusCode.Unauthorized, known.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);
        Assert.Null(known.Headers.Location);
        Assert.False(known.Headers.Contains("Set-Cookie"));
        var knownBody = await Body(known);
        var unknownBody = await Body(unknown);
        Assert.Equal("invalid_credentials", knownBody.GetProperty("code").GetString());
        Assert.Equal(knownBody.GetProperty("title").GetString(), unknownBody.GetProperty("title").GetString());
        Assert.DoesNotContain("wrong", await known.Content.ReadAsStringAsync());
        await using var db = Fixture.CreateContext();
        var failures = await db.UserLoginEvents.Where(entry => entry.Event == LoginEventKind.LoginFailed)
            .OrderBy(entry => entry.Id).ToListAsync();
        Assert.Equal(2, failures.Count);
        Assert.NotNull(failures[0].UserId);
        Assert.Null(failures[1].UserId);
        Assert.All(failures, entry => Assert.Equal(Fixture.Factory.Clock.GetCurrentInstant(), entry.OccurredAt));
    }

    [Fact]
    public async Task Protected_routes_return_401_and_exclusive_roles_return_403_without_redirects()
    {
        using var anonymous = Client();
        foreach (var route in new[] { "/api/auth/me", "/_probe/admin", "/_probe/community", "/_probe/current-user" })
        {
            var response = await anonymous.GetAsync(route);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Null(response.Headers.Location);
            Assert.Equal("unauthenticated", (await Body(response)).GetProperty("code").GetString());
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync("/api/auth/logout", null)).StatusCode);
        using var community = Client();
        Assert.Equal(HttpStatusCode.Created, (await Register(community)).StatusCode);
        var denied = await community.GetAsync("/_probe/admin");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal("forbidden_role", (await Body(denied)).GetProperty("code").GetString());
        Assert.Null(denied.Headers.Location);
        Assert.Equal(HttpStatusCode.OK, (await community.GetAsync("/_probe/community")).StatusCode);
        await using (var scope = Fixture.Factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = (await users.FindByEmailAsync("member@example.test"))!;
            Assert.True((await users.RemoveFromRoleAsync(user, ApplicationRoles.Community)).Succeeded);
            Assert.True((await users.AddToRoleAsync(user, ApplicationRoles.Admin)).Succeeded);
        }
        // Every request revalidates the principal, so server role changes cannot retain stale privileges.
        Assert.Equal(HttpStatusCode.OK, (await community.GetAsync("/_probe/admin")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await community.GetAsync("/_probe/community")).StatusCode);
        var me = await community.GetFromJsonAsync<JsonElement>("/api/auth/me");
        Assert.Equal("Admin", Assert.Single(me.GetProperty("roles").EnumerateArray()).GetString());
    }

    [Fact]
    public async Task Database_refuses_multiple_roles_and_role_seeding_is_idempotent()
    {
        using var client = Client();
        Assert.Equal(HttpStatusCode.Created, (await Register(client)).StatusCode);
        var seeder = new RoleSeeder(Fixture.Factory.Services.GetRequiredService<IServiceScopeFactory>());
        await Task.WhenAll(seeder.SeedAsync(), seeder.SeedAsync());
        await using var db = Fixture.CreateContext();
        Assert.Equal(2, await db.Roles.CountAsync());
        var user = await db.Users.SingleAsync();
        var admin = await db.Roles.SingleAsync(role => role.Name == ApplicationRoles.Admin);
        db.UserRoles.Add(new IdentityUserRole<Guid> { UserId = user.Id, RoleId = admin.Id });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task Unsafe_requests_need_cookie_and_matching_header_even_with_same_origin()
    {
        using var client = Client();
        client.DefaultRequestHeaders.Add("Origin", "https://localhost");
        var missing = await client.PostAsJsonAsync("/api/auth/register", Registration());
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Equal("csrf_invalid", (await Body(missing)).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/auth/login",
            new { email = "member@example.test", password = Password })).StatusCode);
        await AssertNoAccounts();
        await Token(client);
        using var other = Client();
        var stolen = client.DefaultRequestHeaders.GetValues("X-CSRF-TOKEN").Single();
        other.DefaultRequestHeaders.Add("X-CSRF-TOKEN", stolen);
        Assert.Equal(HttpStatusCode.BadRequest, (await other.PostAsJsonAsync("/api/auth/login",
            new { email = "member@example.test", password = Password })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync("/api/auth/register", Registration())).StatusCode);
        // The anonymous token cannot be reused after authentication changes.
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/api/auth/logout", null)).StatusCode);
        await Token(client);
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/api/auth/logout", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/auth/me")).StatusCode);
        await using var db = Fixture.CreateContext();
        Assert.Single(await db.UserLoginEvents.ToListAsync());
    }

    [Fact]
    public async Task Auth_and_antiforgery_cookies_are_httponly_secure_and_not_cacheable()
    {
        using var client = Client();
        var token = await client.GetAsync("/api/auth/antiforgery");
        Assert.Contains("no-store", token.Headers.CacheControl!.ToString());
        var csrfCookie = token.Headers.GetValues("Set-Cookie").Single();
        Assert.Contains("httponly", csrfCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", csrfCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", csrfCookie, StringComparison.OrdinalIgnoreCase);
        var registration = await Register(client);
        var authCookie = registration.Headers.GetValues("Set-Cookie").Single(value =>
            value.StartsWith("LibraryBooking.Auth=", StringComparison.Ordinal));
        Assert.Contains("httponly", authCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", authCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", authCookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("expires=", authCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("no-store", registration.Headers.CacheControl!.ToString());
    }

    [Fact]
    public async Task Cross_site_secure_cookie_configuration_preserves_credentialed_cors_token_flow()
    {
        await using var factory = new ApiFactory(Fixture.ConnectionString, sameSite: "None");
        using var client = Client(factory);
        client.DefaultRequestHeaders.Add("Origin", "https://allowed.example");
        var token = await client.GetAsync("/api/auth/antiforgery");
        Assert.Contains("samesite=none", token.Headers.GetValues("Set-Cookie").Single(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal("https://allowed.example", token.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.Equal("true", token.Headers.GetValues("Access-Control-Allow-Credentials").Single());
        var register = await Register(client);
        Assert.Equal(HttpStatusCode.Created, register.StatusCode);
        Assert.Contains("samesite=none", register.Headers.GetValues("Set-Cookie").Single(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Development_can_explicitly_configure_http_cookies()
    {
        await using var factory = new ApiFactory(Fixture.ConnectionString, secure: "None");
        using var client = factory.CreateClient();
        var response = await Register(client);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var cookie = response.Headers.GetValues("Set-Cookie").Single();
        Assert.DoesNotContain("; secure", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("None", "None")]
    [InlineData("None", "SameAsRequest")]
    [InlineData("Unspecified", "Always")]
    [InlineData("99", "Always")]
    [InlineData("Lax", "99")]
    public async Task Invalid_or_insecure_cross_site_cookie_configuration_fails_startup(string sameSite, string secure)
    {
        await using var factory = new ApiFactory(Fixture.ConnectionString, sameSite: sameSite, secure: secure);
        Assert.Throws<Microsoft.Extensions.Options.OptionsValidationException>(() => factory.CreateClient());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task No_demo_credentials_or_accounts_are_seeded_in_m9(bool show)
    {
        await using var factory = new ApiFactory(Fixture.ConnectionString, showDemo: show);
        using var client = Client(factory);
        var response = await client.GetAsync("/api/auth/demo-accounts");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty((await Body(response)).EnumerateArray());
        await using var db = Fixture.CreateContext();
        Assert.False(await db.Users.AnyAsync());
        Assert.False(await db.LedgerEntries.AnyAsync());
    }
}
