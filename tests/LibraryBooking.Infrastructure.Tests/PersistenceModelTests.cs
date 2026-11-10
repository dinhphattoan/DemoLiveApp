using LibraryBooking.Domain.Contracts;
using LibraryBooking.Domain.Policies;
using LibraryBooking.Infrastructure.Entities;
using LibraryBooking.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using NodaTime;
using Xunit;

namespace LibraryBooking.Infrastructure.Tests;

public sealed class PersistenceModelTests
{
    private static AppDbContext Context() => new(AppDbContext.Configure(
        new DbContextOptionsBuilder<AppDbContext>(),
        "Host=localhost;Database=model_only;Username=model_only").Options, new FixedClock());

    [Fact]
    public void Facilities_use_deep_snapshots_for_in_place_changes()
    {
        using var context = Context();
        var branch = new Branch { Id = 1, Name = "Branch", Facilities = ["WiFi"] };
        context.Attach(branch);
        branch.Facilities.Add("Printing");
        context.ChangeTracker.DetectChanges();
        Assert.True(context.Entry(branch).Property(value => value.Facilities).IsModified);
        Assert.Equal(["WiFi"], context.Entry(branch).Property(value => value.Facilities).OriginalValue);
    }

    [Fact]
    public void Removed_dates_are_distinct_sorted_iso_dates_and_track_mutations()
    {
        using var context = Context();
        var property = context.Model.FindEntityType(typeof(Booking))!.FindProperty(nameof(Booking.RemovedDates))!;
        var converter = property.GetValueConverter()!;
        var early = new LocalDate(2026, 11, 10);
        var late = early.PlusDays(1);
        var dates = new List<LocalDate> { late, early, late };
        var json = Assert.IsType<string>(converter.ConvertToProvider(dates));
        Assert.Equal("[\"2026-11-10\",\"2026-11-11\"]", json);
        Assert.Equal([early, late], Assert.IsType<List<LocalDate>>(converter.ConvertFromProvider(json)));
        var snapshot = property.GetValueComparer()!.Snapshot(dates);
        dates.Add(late.PlusDays(1));
        Assert.False(property.GetValueComparer()!.Equals(dates, snapshot));
    }

    [Fact]
    public void Charged_outcomes_and_materialized_moved_stubs_roundtrip_domain_types()
    {
        using var context = Context();
        var date = new LocalDate(2026, 11, 10);
        var now = Instant.FromUtc(2026, 11, 10, 0, 0);
        var charged = new OccurrenceOutcome(
            date, false, new LocalTime(10, 0), new LocalTime(11, 0),
            now.Plus(Duration.FromHours(10)), now.Plus(Duration.FromHours(11)),
            now, 12.34m, 91, now, CancellationKind.Late, 6.17m, null, null, null);
        var moved = new PendingMovedOutcome(new SplitRowKey(5, date), charged, now).MaterializeStub(6);
        var values = new List<OccurrenceOutcome> { charged, moved };
        var property = context.Model.FindEntityType(typeof(Booking))!.FindProperty(nameof(Booking.OccurrenceOutcomes))!;
        var converter = property.GetValueConverter()!;
        var json = Assert.IsType<string>(converter.ConvertToProvider(values));
        Assert.Contains("\"cancellation\":\"Late\"", json);
        Assert.Contains("\"chargeLedgerEntryId\":91", json);
        Assert.Contains("\"movedToBookingId\":6", json);
        Assert.Contains("\"chargedAt\":null", json);
        Assert.Contains("\"startUtc\":\"2026-11-10T10:00:00Z\"", json);
        Assert.Equal(values, Assert.IsType<List<OccurrenceOutcome>>(converter.ConvertFromProvider(json)));
        var snapshot = property.GetValueComparer()!.Snapshot(values);
        values[0] = charged with { ReturnedAt = now };
        Assert.False(property.GetValueComparer()!.Equals(values, snapshot));
    }

    [Fact]
    public void Temporal_money_and_concurrency_mappings_are_explicit()
    {
        using var context = Context();
        var booking = context.Model.FindEntityType(typeof(Booking))!;
        Assert.Equal("timestamp with time zone", booking.FindProperty(nameof(Booking.CreatedAt))!.GetColumnType());
        Assert.Equal("date", booking.FindProperty(nameof(Booking.PeriodStart))!.GetColumnType());
        Assert.Equal("time", booking.FindProperty(nameof(Booking.StartTime))!.GetColumnType());
        Assert.Equal("jsonb", booking.FindProperty(nameof(Booking.OccurrenceOutcomes))!.GetColumnType());
        Assert.Equal(12, booking.FindProperty(nameof(Booking.HourlyPrice))!.GetPrecision());
        Assert.Equal(2, booking.FindProperty(nameof(Booking.HourlyPrice))!.GetScale());
        var xmin = booking.FindProperty(nameof(Booking.Xmin))!;
        Assert.True(xmin.IsConcurrencyToken);
        Assert.Equal(ValueGenerated.OnAddOrUpdate, xmin.ValueGenerated);
        Assert.Equal("xmin", xmin.GetColumnName());
        Assert.False(booking.FindProperty(nameof(Booking.ReferenceNumber))!.IsNullable);
    }

    [Fact]
    public void Historical_foreign_keys_never_cascade_and_join_keys_are_composite()
    {
        using var context = Context();
        foreach (var type in new[] { typeof(Booking), typeof(LedgerEntry), typeof(Refund), typeof(BookingRuleSet), typeof(UserLoginEvent) })
        {
            Assert.All(context.Model.FindEntityType(type)!.GetForeignKeys(),
                foreignKey => Assert.Equal(DeleteBehavior.Restrict, foreignKey.DeleteBehavior));
        }

        foreach (var type in new[] { typeof(BranchLibrary), typeof(BookGenre), typeof(UserFavoriteGenre), typeof(Refund) })
        {
            Assert.Equal(2, context.Model.FindEntityType(type)!.FindPrimaryKey()!.Properties.Count);
        }
    }

    [Fact]
    public void Age_is_derived_before_save_and_ledger_changes_are_rejected_without_database_access()
    {
        using var context = Context();
        var user = new ApplicationUser
        {
            Id = Guid.NewGuid(), Name = "Member", DateOfBirth = new LocalDate(2000, 1, 1)
        };
        context.Attach(user);
        user.Name = "Updated";
        var entry = new LedgerEntry { Id = 1, UserId = user.Id, Description = "Grant" };
        context.Attach(entry);
        entry.Amount = 1m;
        var exception = Assert.Throws<InvalidOperationException>(() => context.SaveChanges());
        Assert.Equal("Ledger entries are immutable.", exception.Message);
        Assert.Equal(26, user.Age);
    }

    private sealed class FixedClock : IClock
    {
        public Instant GetCurrentInstant() => Instant.FromUtc(2026, 11, 10, 0, 0);
    }
}
