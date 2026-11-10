using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;

namespace LibraryBooking.Infrastructure.Persistence;

public sealed class AppDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
    {
        var configuration = new ConfigurationBuilder()
            .AddUserSecrets<AppDbContextFactory>(optional: true)
            .AddEnvironmentVariables()
            .Build();
        var connectionString = configuration.GetConnectionString("Default");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "Missing ConnectionStrings:Default. Set ConnectionStrings__Default in the process environment " +
                "or use dotnet user-secrets for LibraryBooking.Infrastructure. No default connection is provided.");
        }

        return new AppDbContext(AppDbContext.Configure(
            new DbContextOptionsBuilder<AppDbContext>(), connectionString).Options);
    }
}
