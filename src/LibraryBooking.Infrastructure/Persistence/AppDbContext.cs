using LibraryBooking.Infrastructure.Entities;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using NodaTime;

namespace LibraryBooking.Infrastructure.Persistence;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options, IClock? clock = null)
    : IdentityDbContext<ApplicationUser, IdentityRole<Guid>, Guid>(options)
{
    private readonly IClock _clock = clock ?? SystemClock.Instance;

    public DbSet<UserLoginEvent> UserLoginEvents => Set<UserLoginEvent>();
    public DbSet<Branch> Branches => Set<Branch>();
    public DbSet<Library> Libraries => Set<Library>();
    public DbSet<GenreTag> GenreTags => Set<GenreTag>();
    public DbSet<Book> Books => Set<Book>();
    public DbSet<BranchLibrary> BranchLibraries => Set<BranchLibrary>();
    public DbSet<BookGenre> BookGenres => Set<BookGenre>();
    public DbSet<UserFavoriteGenre> UserFavoriteGenres => Set<UserFavoriteGenre>();
    public DbSet<BookingRuleSet> BookingRuleSets => Set<BookingRuleSet>();
    public DbSet<Booking> Bookings => Set<Booking>();
    public DbSet<BookingReferenceSequence> BookingReferenceSequences => Set<BookingReferenceSequence>();
    public DbSet<LedgerEntry> LedgerEntries => Set<LedgerEntry>();
    public DbSet<Refund> Refunds => Set<Refund>();

    public static DbContextOptionsBuilder<AppDbContext> Configure(
        DbContextOptionsBuilder<AppDbContext> builder, string connectionString) =>
        builder.UseNpgsql(connectionString, postgres =>
                postgres.UseNodaTime().MaxBatchSize(1000).SetPostgresVersion(17, 0))
            .UseSnakeCaseNamingConvention();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        PersistenceModel.Configure(builder);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        PrepareChanges();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(
        bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        PrepareChanges();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void PrepareChanges()
    {
        ChangeTracker.DetectChanges();
        var today = _clock.GetCurrentInstant().InUtc().Date;
        foreach (var entry in ChangeTracker.Entries<ApplicationUser>()
                     .Where(entry => entry.State is EntityState.Added or EntityState.Modified))
        {
            entry.Entity.UpdateAge(today);
        }

        foreach (var entry in ChangeTracker.Entries<Library>()
                     .Where(entry => entry.State is EntityState.Added or EntityState.Modified))
        {
            RequireZone(entry.Entity.TimeZoneId);
        }

        foreach (var entry in ChangeTracker.Entries<Booking>()
                     .Where(entry => entry.State is EntityState.Added or EntityState.Modified))
        {
            RequireZone(entry.Entity.TimeZoneId);
        }

        if (ChangeTracker.Entries<LedgerEntry>()
            .Any(entry => entry.State is EntityState.Modified or EntityState.Deleted))
        {
            throw new InvalidOperationException("Ledger entries are immutable.");
        }

        if (ChangeTracker.Entries<BookingRuleSet>().Any(entry =>
                entry.State == EntityState.Deleted ||
                (entry.State == EntityState.Modified &&
                 entry.Properties.Any(property =>
                     property.IsModified && property.Metadata.Name != nameof(BookingRuleSet.IsCurrent)))))
        {
            throw new InvalidOperationException("Published rule-set terms are immutable; only IsCurrent may change.");
        }
    }

    private static void RequireZone(string zoneId)
    {
        if (DateTimeZoneProviders.Tzdb.GetZoneOrNull(zoneId) is null)
        {
            throw new InvalidOperationException($"Unknown TZDB time zone '{zoneId}'.");
        }
    }
}
