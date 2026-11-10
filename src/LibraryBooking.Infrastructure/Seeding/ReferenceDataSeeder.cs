using LibraryBooking.Infrastructure.Entities;
using LibraryBooking.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using NodaTime;

namespace LibraryBooking.Infrastructure.Seeding;

public sealed class ReferenceDataSeeder(AppDbContext db, IClock clock)
{
    public async Task SeedAsync(CancellationToken cancellationToken = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(917003010)", cancellationToken);
        var now = clock.GetCurrentInstant();
        var branchNames = new[] { "Central", "Riverside", "International" };
        var branches = new List<Branch>();
        foreach (var name in branchNames)
        {
            var branch = await db.Branches.SingleOrDefaultAsync(x => x.Name == name, cancellationToken);
            if (branch is null)
            {
                branch = new Branch
                {
                    Name = name, Facilities = ["Wi-Fi", "Reading room", "Accessible entrance"],
                    CreatedAt = now, ModifiedAt = now
                };
                db.Branches.Add(branch);
            }
            branches.Add(branch);
        }
        var libraries = new List<Library>();
        foreach (var (name, zone) in new[]
                 {
                     ("Saigon Central", "Asia/Ho_Chi_Minh"), ("Saigon Riverside", "Asia/Ho_Chi_Minh"),
                     ("New York Collection", "America/New_York"), ("London Collection", "Europe/London")
                 })
        {
            var library = await db.Libraries.SingleOrDefaultAsync(x => x.Name == name, cancellationToken);
            if (library is null)
            {
                library = new Library { Name = name, TimeZoneId = zone, CreatedAt = now, ModifiedAt = now };
                db.Libraries.Add(library);
            }
            libraries.Add(library);
        }
        var genres = new List<GenreTag>();
        var genreNames = new[]
        {
            "Fiction", "History", "Science", "Technology", "Art",
            "Travel", "Biography", "Poetry", "Business", "Children"
        };
        int[] colors = [0x1976D2, 0x388E3C, 0x7B1FA2, 0x0097A7, 0xC2185B,
            0xF57C00, 0x5D4037, 0x512DA8, 0x455A64, 0xD32F2F];
        for (var index = 0; index < genreNames.Length; index++)
        {
            var code = 1001 + index;
            var genre = await db.GenreTags.SingleOrDefaultAsync(x => x.Code == code, cancellationToken);
            if (genre is null)
            {
                genre = new GenreTag
                {
                    Name = genreNames[index], Category = index < 5 ? "General" : "Lifestyle",
                    Code = code, Color = colors[index]
                };
                db.GenreTags.Add(genre);
            }
            genres.Add(genre);
        }
        await db.SaveChangesAsync(cancellationToken);
        foreach (var (branchIndex, libraryIndex) in new[] { (0, 0), (1, 0), (1, 1), (2, 2), (2, 3) })
        {
            var branchId = branches[branchIndex].Id;
            var libraryId = libraries[libraryIndex].Id;
            if (!await db.BranchLibraries.AnyAsync(
                    x => x.BranchId == branchId && x.LibraryId == libraryId, cancellationToken))
                db.BranchLibraries.Add(new BranchLibrary { BranchId = branchId, LibraryId = libraryId });
        }
        foreach (var library in libraries)
        {
            for (var index = 0; index < 10; index++)
            {
                var title = index == 0 ? "Shared Horizons" : $"{genreNames[index]} Handbook";
                var book = await db.Books.SingleOrDefaultAsync(
                    x => x.LibraryId == library.Id && x.Title == title && x.Version == "1", cancellationToken);
                if (book is null)
                {
                    book = new Book
                    {
                        LibraryId = library.Id, Title = title, Version = "1",
                        AuthorName = $"Demo Author {index + 1}", Summary = $"An introduction to {genreNames[index]}.",
                        HourlyPrice = index == 0 ? 0m : 2.50m + index * 1.25m,
                        CreatedAt = now, ModifiedAt = now
                    };
                    db.Books.Add(book);
                    await db.SaveChangesAsync(cancellationToken);
                }
                foreach (var genreId in new[] { genres[index].Id, genres[(index + 1) % 10].Id })
                    if (!await db.BookGenres.AnyAsync(
                            x => x.BookId == book.Id && x.GenreTagId == genreId, cancellationToken))
                        db.BookGenres.Add(new BookGenre { BookId = book.Id, GenreTagId = genreId });
            }
        }
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }
}
