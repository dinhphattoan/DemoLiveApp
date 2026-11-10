using LibraryBooking.Infrastructure.Seeding;
using LibraryBooking.Api.Infrastructure.Seeding;

namespace LibraryBooking.Api.Infrastructure;

public sealed class DemoConfiguration(IConfiguration configuration)
{
    public bool Enabled => configuration.GetValue<bool>("Seed:Demo");
    public bool ShowCredentials => Enabled && configuration.GetValue<bool>("Demo:ShowCredentials");

    public IReadOnlyList<DemoAccount> Accounts()
    {
        if (!Enabled) return [];
        return new[] { "admin", "alice", "bob", "carol" }.Select(name =>
        {
            var password = configuration[$"Demo:Passwords:{name}"];
            if (string.IsNullOrWhiteSpace(password))
                throw new InvalidOperationException($"Enabled demo seeding requires Demo:Passwords:{name}.");
            return new DemoAccount(name, $"{name}@demo.local", password,
                name == "admin" ? ApplicationRoles.Admin : ApplicationRoles.Community);
        }).ToArray();
    }
}

public sealed class DataSeedHostedService(IServiceScopeFactory scopes, IConfiguration configuration) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var demo = scope.ServiceProvider.GetRequiredService<DemoConfiguration>();
        var seedBookings = configuration.GetValue<bool>("Seed:Bookings");
        if (seedBookings &&
            (!demo.Enabled || !configuration.GetValue<bool>("Seed:Reference")))
            throw new InvalidOperationException(
                "Seed:Bookings requires both Seed:Reference=true and Seed:Demo=true.");
        // Validate the complete enabled credential configuration before writing any seed data.
        var accounts = demo.Accounts();
        if (configuration.GetValue<bool>("Seed:Reference"))
            await scope.ServiceProvider.GetRequiredService<ReferenceDataSeeder>().SeedAsync(cancellationToken);
        if (demo.Enabled)
            await scope.ServiceProvider.GetRequiredService<DemoUserSeeder>().SeedAsync(accounts, cancellationToken);
        if (seedBookings)
            await scope.ServiceProvider.GetRequiredService<DemoBookingSeeder>().SeedAsync(cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
