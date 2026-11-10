using LibraryBooking.Infrastructure.Persistence;
using LibraryBooking.Api.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NodaTime;
using Npgsql;
using Respawn;

namespace LibraryBooking.Api.IntegrationTests;

public sealed class ApiFactory(
    string connectionString, bool migrate = false, bool probes = true, bool seedRoles = true,
    string sameSite = "Lax", string secure = "Always", bool showDemo = false,
    bool seedReference = false, bool seedDemo = false, bool seedBookings = false,
    IReadOnlyDictionary<string, string?>? demoPasswords = null, string environment = "Testing") : WebApplicationFactory<Program>
{
    public AdjustableClock Clock { get; } = new(Instant.FromUtc(2026, 11, 10, 12, 0));

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(environment);
        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            var settings = new Dictionary<string, string?>
            {
                ["ConnectionStrings:Default"] = connectionString,
                ["Database:MigrateOnStartup"] = migrate.ToString(),
                ["Cors:AllowedOrigins:0"] = "https://allowed.example",
                ["Booking:LockTimeoutMs"] = "300",
                ["Booking:LockBatchSize"] = "1000",
                ["Auth:CookieSameSite"] = sameSite,
                ["Auth:CookieSecure"] = secure,
                ["Demo:ShowCredentials"] = showDemo.ToString(),
                ["Seed:Reference"] = seedReference.ToString(),
                ["Seed:Demo"] = seedDemo.ToString(),
                ["Seed:Bookings"] = seedBookings.ToString(),
                ["Demo:Passwords:admin"] = null,
                ["Demo:Passwords:alice"] = null,
                ["Demo:Passwords:bob"] = null,
                ["Demo:Passwords:carol"] = null,
                ["Logging:LogLevel:Default"] = "Critical"
            };
            foreach (var (name, value) in demoPasswords ?? new Dictionary<string, string?>())
                settings[$"Demo:Passwords:{name}"] = value;
            configuration.AddInMemoryCollection(settings);
        });
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<IClock>();
            services.RemoveAll<IAdjustableClock>();
            services.AddSingleton<IClock>(Clock);
            services.AddSingleton<IAdjustableClock>(Clock);
            if (!seedRoles)
            {
                var seeder = services.Single(service => service.ImplementationType == typeof(RoleSeeder));
                services.Remove(seeder);
            }
            if (probes) services.AddControllers().AddApplicationPart(typeof(ProbeController).Assembly);
        });
    }
}

[CollectionDefinition(Name)]
public sealed class DatabaseCollection : ICollectionFixture<DatabaseFixture>
{
    public const string Name = "Isolated PostgreSQL";
}

public sealed class DatabaseFixture : IAsyncLifetime
{
    private string? _admin;
    private bool _created;
    private Respawner? _respawner;
    public string DatabaseName { get; } = "lb_test_" + Guid.NewGuid().ToString("N");
    public string ConnectionString { get; private set; } = null!;
    public ApiFactory Factory { get; private set; } = null!;
    public DbContextOptions<AppDbContext> Options { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        var configuration = new ConfigurationBuilder()
            .AddUserSecrets<DatabaseFixture>(optional: true).AddEnvironmentVariables().Build();
        _admin = configuration.GetConnectionString("TestAdmin");
        if (string.IsNullOrWhiteSpace(_admin))
            throw new InvalidOperationException(
                "Integration tests require ConnectionStrings__TestAdmin or integration-project user-secrets. No tests were skipped.");
        try
        {
            await using (var admin = new NpgsqlConnection(_admin))
            {
                await admin.OpenAsync();
                await using var create = new NpgsqlCommand($"CREATE DATABASE \"{DatabaseName}\"", admin);
                await create.ExecuteNonQueryAsync();
                _created = true;
            }
            var builder = new NpgsqlConnectionStringBuilder(_admin) { Database = DatabaseName };
            ConnectionString = builder.ConnectionString;
            Options = AppDbContext.Configure(new DbContextOptionsBuilder<AppDbContext>(), ConnectionString).Options;
            await using (var context = CreateContext()) await context.Database.MigrateAsync();
            await using (var connection = new NpgsqlConnection(ConnectionString))
            {
                await connection.OpenAsync();
                _respawner = await Respawner.CreateAsync(connection, new RespawnerOptions
                {
                    DbAdapter = DbAdapter.Postgres,
                    SchemasToInclude = ["public"],
                    TablesToIgnore = ["__EFMigrationsHistory"]
                });
            }
            Factory = new ApiFactory(ConnectionString);
            using var client = Factory.CreateClient();
            var health = await client.GetAsync("/health");
            health.EnsureSuccessStatusCode();
        }
        catch
        {
            await DisposeAsync();
            throw new InvalidOperationException(
                "Real PostgreSQL fixture initialization failed. Check TestAdmin connectivity, CREATE DATABASE permission and migrations. No tests were skipped.");
        }
    }

    public AppDbContext CreateContext() => new(Options, new AdjustableClock(Instant.FromUtc(2026, 11, 10, 12, 0)));

    public async Task ResetAsync()
    {
        Factory.Clock.Reset(Instant.FromUtc(2026, 11, 10, 12, 0));
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await _respawner!.ResetAsync(connection);
        await new RoleSeeder(Factory.Services.GetRequiredService<IServiceScopeFactory>()).SeedAsync();
    }

    public async Task DisposeAsync()
    {
        if (Factory is not null) await Factory.DisposeAsync();
        ClearOwnedPool();
        if (!_created) return;
        await using var admin = new NpgsqlConnection(_admin);
        await admin.OpenAsync();
        // Only this fixture's generated name can reach this statement.
        await using var drop = new NpgsqlCommand($"DROP DATABASE \"{DatabaseName}\" WITH (FORCE)", admin);
        await drop.ExecuteNonQueryAsync();
        _created = false;
        ClearOwnedPool();
    }

    private void ClearOwnedPool()
    {
        if (ConnectionString is null) return;
        using var connection = new NpgsqlConnection(ConnectionString);
        NpgsqlConnection.ClearPool(connection);
    }
}

[Collection(DatabaseCollection.Name)]
public abstract class DatabaseTest(DatabaseFixture fixture) : IAsyncLifetime
{
    protected DatabaseFixture Fixture { get; } = fixture;
    public Task InitializeAsync() => Fixture.ResetAsync();
    public Task DisposeAsync() => Task.CompletedTask;
}
