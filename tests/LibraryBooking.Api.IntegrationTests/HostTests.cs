using System.Net;
using System.Text.Json;
using LibraryBooking.Api.Infrastructure;
using LibraryBooking.Infrastructure.Persistence;
using LibraryBooking.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using Npgsql;

namespace LibraryBooking.Api.IntegrationTests;

public sealed class HostTests(DatabaseFixture fixture) : DatabaseTest(fixture)
{
    [Fact]
    public async Task Health_checks_real_postgres_and_production_exposes_no_test_or_identity_endpoints()
    {
        await using var production = new ApiFactory(
            Fixture.ConnectionString, probes: false, environment: "Production");
        using var client = production.CreateClient();
        using var response = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", JsonDocument.Parse(await response.Content.ReadAsStringAsync())
            .RootElement.GetProperty("status").GetString());
        await using var scope = Fixture.Factory.Services.CreateAsyncScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IRepository<LibraryBooking.Infrastructure.Entities.Book>>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IUnitOfWork>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IBookLockRepository>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IRuleSetLockRepository>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IReferenceNumberRepository>());
        Assert.False(await scope.ServiceProvider.GetRequiredService<AppDbContext>().Users.AnyAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/auth/login")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/testing/clock")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/_probe/clock")).StatusCode);
        var routes = production.Services.GetRequiredService<Microsoft.AspNetCore.Routing.EndpointDataSource>()
            .Endpoints.OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>()
            .Select(endpoint => endpoint.RoutePattern.RawText).ToArray();
        Assert.DoesNotContain(routes, route => route?.StartsWith("_probe", StringComparison.Ordinal) == true);
    }

    [Fact]
    public async Task Down_database_returns_explicit_unhealthy_problem_without_credentials()
    {
        var builder = new NpgsqlConnectionStringBuilder(Fixture.ConnectionString)
        {
            Host = "127.0.0.1", Port = 1, Timeout = 1, Pooling = false
        };
        await using var factory = new ApiFactory(builder.ConnectionString, seedRoles: false);
        using var client = factory.CreateClient();
        var response = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        var json = JsonDocument.Parse(body).RootElement;
        Assert.Equal("database_unavailable", json.GetProperty("code").GetString());
        Assert.Equal("Unhealthy", json.GetProperty("databaseStatus").GetString());
        Assert.Equal(503, json.GetProperty("status").GetInt32());
        Assert.DoesNotContain("Password", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task NodaTime_json_uses_injected_fake_clock()
    {
        using var client = Fixture.Factory.CreateClient();
        var json = JsonDocument.Parse(await client.GetStringAsync("/_probe/clock")).RootElement;
        Assert.Equal("2026-11-10T12:00:00Z", json.GetProperty("now").GetString());
        Assert.Equal("2026-11-10", json.GetProperty("date").GetString());
        Assert.Equal(Instant.FromUtc(2026, 11, 10, 12, 0), Fixture.Factory.Clock.GetCurrentInstant());
    }

    [Theory]
    [InlineData("https://allowed.example", true)]
    [InlineData("https://untrusted.example", false)]
    public async Task Cors_only_allows_explicit_configured_origin(string origin, bool allowed)
    {
        using var client = Fixture.Factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Options, "/health");
        request.Headers.Add("Origin", origin);
        request.Headers.Add("Access-Control-Request-Method", "GET");
        var response = await client.SendAsync(request);
        Assert.Equal(allowed, response.Headers.Contains("Access-Control-Allow-Origin"));
        if (allowed)
            Assert.Equal(origin, Assert.Single(response.Headers.GetValues("Access-Control-Allow-Origin")));
    }

    [Theory]
    [InlineData("55P03", "lock_timeout", 409)]
    [InlineData("40P01", "deadlock", 409)]
    [InlineData("40001", "deadlock", 409)]
    [InlineData("23505", "concurrent_update", 409)]
    [InlineData("concurrency", "concurrent_update", 409)]
    [InlineData("unknown", "internal_error", 500)]
    public async Task Error_handler_maps_conflicts_and_never_exposes_database_details(string state, string code, int status)
    {
        using var client = Fixture.Factory.CreateClient();
        var response = await client.GetAsync("/_probe/error/" + state);
        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal(code, JsonDocument.Parse(body).RootElement.GetProperty("code").GetString());
        Assert.DoesNotContain("sensitive", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SQL", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Real_database_error_is_sanitized_and_sequence_overflow_is_conflict()
    {
        using var client = Fixture.Factory.CreateClient();
        var response = await client.GetAsync("/_probe/database-error");
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.DoesNotContain("deliberately_missing", await response.Content.ReadAsStringAsync());
        Assert.Equal("sequence_exhausted", DbExceptionMapper.Map(new SequenceExhaustedException()).Code);
    }

    [Fact]
    public async Task Startup_migration_is_opt_in_and_idempotent()
    {
        await using var context = Fixture.CreateContext();
        // This fixture owns the entire database; no application/shared schema is touched.
        await context.Database.ExecuteSqlRawAsync("DROP SCHEMA public CASCADE; CREATE SCHEMA public");
        await using (var disabled = new ApiFactory(Fixture.ConnectionString, migrate: false, seedRoles: false))
        {
            using var healthOnly = disabled.CreateClient();
            Assert.Equal(HttpStatusCode.OK, (await healthOnly.GetAsync("/health")).StatusCode);
            Assert.NotEmpty(await context.Database.GetPendingMigrationsAsync());
        }
        await using var factory = new ApiFactory(Fixture.ConnectionString, migrate: true);
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
        Assert.Empty(await context.Database.GetPendingMigrationsAsync());
        await using var rerun = new ApiFactory(Fixture.ConnectionString, migrate: true);
        using var rerunClient = rerun.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await rerunClient.GetAsync("/health")).StatusCode);
    }
}
