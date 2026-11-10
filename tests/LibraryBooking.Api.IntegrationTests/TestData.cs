using LibraryBooking.Infrastructure.Entities;
using LibraryBooking.Infrastructure.Persistence;
using LibraryBooking.Infrastructure.Repositories;
using Microsoft.Extensions.Options;
using NodaTime;

namespace LibraryBooking.Api.IntegrationTests;

internal static class TestData
{
    internal static readonly LocalDate Date = new(2026, 11, 10);
    internal static readonly Guid UserId = Guid.Parse("171ad873-9633-49aa-bdb4-24303082f067");

    internal static UnitOfWork Work(AppDbContext context, int timeoutMs = 300) =>
        new(context, Options.Create(new BookingPersistenceOptions { LockTimeoutMs = timeoutMs }));

    internal static BookLockRepository Books(AppDbContext context) =>
        new(context, Options.Create(new BookingPersistenceOptions()));

    internal static async Task SeedAsync(AppDbContext context, int books = 1)
    {
        context.Users.Add(new ApplicationUser
        {
            Id = UserId, Name = "Fixture User", UserName = "fixture",
            DateOfBirth = new LocalDate(1990, 1, 1)
        });
        context.Libraries.Add(new Library { Id = 1, Name = "Fixture Library", TimeZoneId = "UTC" });
        context.Books.AddRange(Enumerable.Range(1, books).Select(id => new Book
        {
            Id = id, LibraryId = 1, Title = $"Book {id}", AuthorName = "Fixture Author",
            Version = "1", HourlyPrice = 10
        }));
        context.BookingRuleSets.Add(new BookingRuleSet
        {
            Id = 1, IsCurrent = true, CreatedByUserId = UserId, CancellationDeadlineMinutes = 60
        });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
    }

    internal static Booking Booking(string reference) => new()
    {
        ReferenceNumber = reference, BookId = 1, LibraryId = 1,
        LibraryNameSnapshot = "Fixture Library", TimeZoneId = "UTC", CreatedByUserId = UserId,
        StartTime = new LocalTime(12, 0), EndTime = new LocalTime(13, 0),
        PeriodStart = Date, PeriodEnd = Date, RuleSetVersionId = 1,
        HourlyPrice = 10
    };
}
