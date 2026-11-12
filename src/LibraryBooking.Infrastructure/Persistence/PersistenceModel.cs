using LibraryBooking.Infrastructure.Entities;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace LibraryBooking.Infrastructure.Persistence;

internal static class PersistenceModel
{
    internal static void Configure(ModelBuilder model)
    {
        ConfigureIdentity(model);
        ConfigureCatalog(model);
        ConfigureBookings(model);
        ConfigureFinance(model);
    }

    private static void ConfigureIdentity(ModelBuilder model)
    {
        var users = model.Entity<ApplicationUser>();
        users.ToTable("asp_net_users", table => table.HasCheckConstraint("ck_users_age", "age >= 0"));
        users.HasOne<Branch>().WithMany().HasForeignKey(user => user.BranchId)
            .OnDelete(DeleteBehavior.SetNull);
        model.Entity<IdentityRole<Guid>>().ToTable("asp_net_roles");
        var roles = model.Entity<IdentityUserRole<Guid>>();
        roles.ToTable("asp_net_user_roles");
        roles.HasIndex(role => role.UserId).IsUnique();
        model.Entity<IdentityUserClaim<Guid>>().ToTable("asp_net_user_claims");
        model.Entity<IdentityUserLogin<Guid>>().ToTable("asp_net_user_logins");
        model.Entity<IdentityUserToken<Guid>>().ToTable("asp_net_user_tokens");
        model.Entity<IdentityRoleClaim<Guid>>().ToTable("asp_net_role_claims");
        users.HasIndex(user => user.NormalizedUserName).HasDatabaseName("ix_users_normalized_user_name");
        users.HasIndex(user => user.NormalizedEmail).HasDatabaseName("ix_users_normalized_email");
        model.Entity<IdentityRole<Guid>>().HasIndex(role => role.NormalizedName)
            .HasDatabaseName("ix_roles_normalized_name");

        var events = model.Entity<UserLoginEvent>();
        events.ToTable("user_login_events", table => table.HasCheckConstraint(
            "ck_login_events_event", "event IN ('Registered', 'Login', 'Logout', 'LoginFailed')"));
        events.Property(entry => entry.Event).HasConversion<string>();
        events.HasOne<ApplicationUser>().WithMany().HasForeignKey(entry => entry.UserId)
            .OnDelete(DeleteBehavior.Restrict);
        events.HasIndex(entry => new { entry.UserId, entry.OccurredAt });

        var favorites = model.Entity<UserFavoriteGenre>();
        favorites.ToTable("user_favorite_genres");
        favorites.HasKey(favorite => new { favorite.UserId, favorite.GenreTagId });
        favorites.HasOne<ApplicationUser>().WithMany().HasForeignKey(favorite => favorite.UserId);
        favorites.HasOne<GenreTag>().WithMany().HasForeignKey(favorite => favorite.GenreTagId);
    }

    private static void ConfigureCatalog(ModelBuilder model)
    {
        var branches = model.Entity<Branch>();
        branches.ToTable("branches");
        PersistenceJson.Collection(branches.Property(branch => branch.Facilities));
        model.Entity<Library>().ToTable("libraries");
        var genres = model.Entity<GenreTag>();
        genres.ToTable("genre_tags");
        genres.HasIndex(genre => genre.Code).IsUnique();

        var books = model.Entity<Book>();
        books.ToTable("books", table => table.HasCheckConstraint("ck_books_price", "hourly_price >= 0"));
        books.Property(book => book.HourlyPrice).HasPrecision(12, 2);
        books.HasOne<Library>().WithMany().HasForeignKey(book => book.LibraryId)
            .OnDelete(DeleteBehavior.Restrict);
        books.HasOne<ApplicationUser>().WithMany().HasForeignKey(book => book.AuthorUserId)
            .OnDelete(DeleteBehavior.SetNull);

        var branchesLibraries = model.Entity<BranchLibrary>();
        branchesLibraries.ToTable("branch_libraries");
        branchesLibraries.HasKey(link => new { link.BranchId, link.LibraryId });
        branchesLibraries.HasOne<Branch>().WithMany().HasForeignKey(link => link.BranchId);
        branchesLibraries.HasOne<Library>().WithMany().HasForeignKey(link => link.LibraryId);

        var bookGenres = model.Entity<BookGenre>();
        bookGenres.ToTable("book_genres");
        bookGenres.HasKey(link => new { link.BookId, link.GenreTagId });
        bookGenres.HasOne<Book>().WithMany().HasForeignKey(link => link.BookId);
        bookGenres.HasOne<GenreTag>().WithMany().HasForeignKey(link => link.GenreTagId);
    }

    private static void ConfigureBookings(ModelBuilder model)
    {
        var rules = model.Entity<BookingRuleSet>();
        rules.ToTable("booking_rule_sets", table =>
        {
            table.HasCheckConstraint("ck_rules_deadline", "cancellation_deadline_minutes >= 0");
            table.HasCheckConstraint("ck_rules_refund_percent", "refund_percent BETWEEN 0 AND 100");
            table.HasCheckConstraint("ck_rules_refund_hours", "refund_completion_hours >= 0");
            table.HasCheckConstraint("ck_rules_refund_mode", "refund_mode IN ('NoRefund', 'RefundOnCancellation')");
        });
        rules.Property(rule => rule.RefundMode).HasConversion<string>();
        rules.HasIndex(rule => rule.IsCurrent).IsUnique().HasFilter("is_current");
        rules.HasOne<ApplicationUser>().WithMany().HasForeignKey(rule => rule.CreatedByUserId)
            .OnDelete(DeleteBehavior.Restrict);

        var bookings = model.Entity<Booking>();
        bookings.ToTable("bookings", table =>
        {
            table.HasCheckConstraint("ck_bookings_time", "start_time < end_time");
            table.HasCheckConstraint("ck_bookings_period", "period_start <= period_end");
            table.HasCheckConstraint("ck_bookings_status", "status IN ('Active', 'Cancelled', 'Returned')");
            table.HasCheckConstraint("ck_bookings_schedule_type", "schedule_type IN ('SingleDate', 'Recurrence')");
            table.HasCheckConstraint("ck_bookings_recurrence_interval",
                "recurrence_interval IS NULL OR recurrence_interval IN ('Daily', 'Weekly', 'Monthly')");
            table.HasCheckConstraint("ck_bookings_split",
                "split_from_booking_id IS NULL OR (schedule_type = 'SingleDate' AND period_start = period_end)");
            table.HasCheckConstraint("ck_bookings_price", "hourly_price >= 0");
            table.HasCheckConstraint("ck_bookings_deadline", "cancellation_deadline_minutes >= 0");
            table.HasCheckConstraint("ck_bookings_refund_mode", "refund_mode IN ('NoRefund', 'RefundOnCancellation')");
            table.HasCheckConstraint("ck_bookings_refund_percent", "refund_percent BETWEEN 0 AND 100");
            table.HasCheckConstraint("ck_bookings_refund_hours", "refund_completion_hours >= 0");
        });
        bookings.Property(booking => booking.ReferenceNumber).HasMaxLength(20).IsRequired();
        bookings.HasIndex(booking => new { booking.ReferenceNumber, booking.BookId }).IsUnique();
        bookings.Property(booking => booking.Status).HasConversion<string>();
        bookings.Property(booking => booking.ScheduleType).HasConversion<string>();
        bookings.Property(booking => booking.RecurrenceInterval).HasConversion<string>();
        bookings.Property(booking => booking.RefundMode).HasConversion<string>();
        bookings.Property(booking => booking.HourlyPrice).HasPrecision(12, 2);
        bookings.Property(booking => booking.Currency).HasColumnType("char(3)").HasDefaultValue("USD");
        bookings.Property(booking => booking.Xmin).IsRowVersion();
        PersistenceJson.RemovedDates(bookings.Property(booking => booking.RemovedDates));
        PersistenceJson.Collection(bookings.Property(booking => booking.OccurrenceOutcomes));
        bookings.HasOne<Book>().WithMany().HasForeignKey(booking => booking.BookId)
            .OnDelete(DeleteBehavior.Restrict);
        bookings.HasOne<Library>().WithMany().HasForeignKey(booking => booking.LibraryId)
            .OnDelete(DeleteBehavior.Restrict);
        bookings.HasOne<ApplicationUser>().WithMany().HasForeignKey(booking => booking.CreatedByUserId)
            .OnDelete(DeleteBehavior.Restrict);
        bookings.HasOne<BookingRuleSet>().WithMany().HasForeignKey(booking => booking.RuleSetVersionId)
            .OnDelete(DeleteBehavior.Restrict);
        bookings.HasOne<Booking>().WithMany().HasForeignKey(booking => booking.SplitFromBookingId)
            .OnDelete(DeleteBehavior.Restrict);
        bookings.HasIndex(booking => new { booking.BookId, booking.Status });
        bookings.HasIndex(booking => new { booking.CreatedByUserId, booking.Status });
        bookings.HasIndex(booking => new { booking.Status, booking.NextDueAt });

        var sequences = model.Entity<BookingReferenceSequence>();
        sequences.ToTable("booking_reference_sequences", table =>
            table.HasCheckConstraint("ck_reference_sequences_value", "last_value >= 0"));
        sequences.HasKey(sequence => sequence.SeqDate);
        sequences.Property(sequence => sequence.SeqDate).ValueGeneratedNever();
    }

    private static void ConfigureFinance(ModelBuilder model)
    {
        var ledger = model.Entity<LedgerEntry>();
        ledger.ToTable("ledger_entries", table =>
        {
            table.HasCheckConstraint("ck_ledger_kind", "kind IN ('InitialGrant', 'Charge', 'RefundCompleted')");
            table.HasCheckConstraint("ck_ledger_occurrence",
                "(kind = 'InitialGrant' AND booking_id IS NULL AND occurrence_date IS NULL) OR " +
                "(kind <> 'InitialGrant' AND booking_id IS NOT NULL AND occurrence_date IS NOT NULL)");
            table.HasCheckConstraint("ck_ledger_sign",
                "(kind = 'Charge' AND amount <= 0) OR (kind <> 'Charge' AND amount >= 0)");
        });
        ledger.Property(entry => entry.Kind).HasConversion<string>();
        ledger.Property(entry => entry.Amount).HasPrecision(12, 2);
        ledger.Property(entry => entry.Currency).HasColumnType("char(3)").HasDefaultValue("USD");
        ledger.HasOne<ApplicationUser>().WithMany().HasForeignKey(entry => entry.UserId)
            .OnDelete(DeleteBehavior.Restrict);
        ledger.HasOne<Booking>().WithMany().HasForeignKey(entry => entry.BookingId)
            .OnDelete(DeleteBehavior.Restrict);
        ledger.HasIndex(entry => new { entry.BookingId, entry.OccurrenceDate, entry.Kind })
            .IsUnique().HasFilter("booking_id IS NOT NULL");
        ledger.HasIndex(entry => entry.UserId).IsUnique().HasFilter("kind = 'InitialGrant'")
            .HasDatabaseName("ix_ledger_entries_initial_grant_user_id");
        ledger.HasIndex(entry => new { entry.UserId, entry.CreatedAt });

        var refunds = model.Entity<Refund>();
        refunds.ToTable("refunds", table =>
        {
            table.HasCheckConstraint("ck_refunds_charge", "charge_amount >= 0");
            table.HasCheckConstraint("ck_refunds_percent", "percent BETWEEN 0 AND 100");
            table.HasCheckConstraint("ck_refunds_amount", "amount >= 0");
            table.HasCheckConstraint("ck_refunds_status", "status IN ('InProgress', 'Completed')");
        });
        refunds.HasKey(refund => new { refund.BookingId, refund.OccurrenceDate });
        refunds.Property(refund => refund.Status).HasConversion<string>();
        refunds.Property(refund => refund.ChargeAmount).HasPrecision(12, 2);
        refunds.Property(refund => refund.Amount).HasPrecision(12, 2);
        refunds.HasOne<Booking>().WithMany().HasForeignKey(refund => refund.BookingId)
            .OnDelete(DeleteBehavior.Restrict);
        refunds.HasOne<ApplicationUser>().WithMany().HasForeignKey(refund => refund.UserId)
            .OnDelete(DeleteBehavior.Restrict);
        refunds.HasOne<LedgerEntry>().WithMany().HasForeignKey(refund => refund.CompletionLedgerEntryId)
            .OnDelete(DeleteBehavior.Restrict);
        refunds.HasIndex(refund => refund.CompletionLedgerEntryId).IsUnique();
        refunds.HasIndex(refund => new { refund.Status, refund.CompletesAt });
    }
}
