using LibraryBooking.Api.Contracts;
using LibraryBooking.Api.Infrastructure;
using LibraryBooking.Domain.Clash;
using LibraryBooking.Domain.Contracts;
using LibraryBooking.Domain.Pricing;
using LibraryBooking.Domain.Scheduling;
using LibraryBooking.Domain.Time;
using LibraryBooking.Infrastructure.Entities;
using LibraryBooking.Infrastructure.Persistence;
using LibraryBooking.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NodaTime;

namespace LibraryBooking.Api.Services;

public sealed class BookingCommandService(
    AppDbContext db,
    IUnitOfWork unitOfWork,
    IBookLockRepository bookLocks,
    IRuleSetLockRepository ruleLocks,
    ReferenceNumberService references,
    ICurrentUser currentUser,
    IClock clock,
    IOptions<BookingPersistenceOptions> options)
{
    private const string Currency = "USD";

    public async Task<BookingPreviewDto> PreviewAsync(
        CreateBookingRequest request, CancellationToken cancellationToken)
    {
        var (ids, time, schedule) = ValidateRequest(request);
        var books = await LoadBooksAsync(ids, cancellationToken);
        var now = clock.GetCurrentInstant();
        var errors = new List<LibraryBooking.Domain.Common.ValidationError>();
        foreach (var book in books)
        {
            var zone = ResolveZone(book.Library.TimeZoneId);
            errors.AddRange(TemporalValidator.ValidateNotPast(time, schedule, zone, now));
        }
        if (errors.Count != 0) throw new BookingValidationException(errors);

        var rules = await db.BookingRuleSets.AsNoTracking()
            .SingleOrDefaultAsync(item => item.IsCurrent, cancellationToken)
            ?? throw new InvalidOperationException("No current booking rule set is configured.");
        var terms = MapTerms(rules);
        var rawDates = Expander.ExpandRaw(schedule).Value;
        var previewBooks = new List<PreviewBookDto>(books.Count);
        var violations = new List<object>();
        foreach (var book in books)
        {
            var price = PriceCalculator.OccurrencePrice(book.Book.HourlyPrice, time);
            if (price.IsFailure) throw new BookingValidationException(price.Errors);
            var zone = ResolveZone(book.Library.TimeZoneId);
            var occurrences = ResolveOccurrences(rawDates, time, zone);
            var deadlines = TemporalValidator.FindInsideDeadline(
                book.Book.Id, occurrences, rules.CancellationDeadlineMinutes, now);
            if (deadlines.IsFailure) throw new BookingValidationException(deadlines.Errors);
            violations.AddRange(deadlines.Value.Select(item => new DeadlineViolationDto(
                book.Book.Id, book.Book.Title, item.Date, item.StartTime, item.EndTime, item.DeadlineUtc)));
            var first = occurrences.FirstOrDefault();
            Instant? firstDeadline = first is null
                ? null
                : DeadlineCalculator.Deadline(first.StartUtc, rules.CancellationDeadlineMinutes).Value;
            previewBooks.Add(new PreviewBookDto(book.Book.Id, book.Book.Title, book.Book.LibraryId,
                book.Library.Name, book.Library.TimeZoneId, book.Book.HourlyPrice, price.Value,
                rawDates.Count, rawDates.Take(10).ToArray(), firstDeadline));
        }

        return new BookingPreviewDto(terms, previewBooks.ToArray(), violations.ToArray());
    }

    public async Task<IReadOnlyList<ExistingRuleDto>> ActiveRulesAsync(
        IEnumerable<int> requestedBookIds, CancellationToken cancellationToken)
    {
        var ids = NormalizeBookIds(requestedBookIds);
        if (ids.Length == 0) throw new BookingValidationException(
            [new("required", "bookIds", "At least one book ID is required.")]);
        var now = clock.GetCurrentInstant();
        var result = new List<ExistingRuleDto>();
        foreach (var batch in ids.Chunk(1000))
        {
            var rows = await db.Bookings.AsNoTracking()
                .Where(item => item.Status == BookingStatus.Active && batch.Contains(item.BookId))
                .Join(db.Users.AsNoTracking(), booking => booking.CreatedByUserId, user => user.Id,
                    (booking, user) => new { Booking = booking, user.Name })
                .OrderBy(item => item.Booking.BookId).ThenBy(item => item.Booking.Id)
                .ToArrayAsync(cancellationToken);
            result.AddRange(rows.Select(item => new ExistingRuleDto(
                item.Booking.Id,
                item.Booking.BookId,
                item.Booking.ReferenceNumber,
                item.Name,
                item.Booking.TimeZoneId,
                item.Booking.StartTime,
                item.Booking.EndTime,
                MapSchedule(item.Booking),
                item.Booking.RemovedDates.Order().ToArray(),
                item.Booking.EffectiveFrom,
                item.Booking.OccurrenceOutcomes
                    .Where(outcome => outcome.Frozen && outcome.MovedToBookingId is null && outcome.EndUtc > now)
                    .OrderBy(outcome => outcome.Date)
                    .Select(outcome => new FrozenOccurrenceDto(
                        outcome.Date, outcome.StartTime, outcome.EndTime, outcome.EndUtc)).ToArray())));
        }
        return result;
    }

    public async Task<CreateBookingsDto> CreateAsync(
        CreateBookingRequest request, CancellationToken cancellationToken)
    {
        if (!request.AcceptedTerms)
            throw new BookingValidationException(
                [new("terms_not_accepted", "acceptedTerms", "You must agree to the displayed booking terms.")]);

        var (ids, time, schedule) = ValidateRequest(request);
        var initialBooks = await LoadBooksAsync(ids, cancellationToken);
        var now = clock.GetCurrentInstant();
        ValidateNotPast(initialBooks, time, schedule, now);

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var lockedBooks = await bookLocks.LockBooksAsync(ids, cancellationToken: cancellationToken);
            if (lockedBooks.Count != ids.Length)
                throw new BookingNotFoundException();

            var lockedBookIds = lockedBooks.Select(item => item.Id).ToArray();
            var libraryIds = lockedBooks.Select(item => item.LibraryId).Distinct().ToArray();
            var libraries = await db.Libraries.AsNoTracking()
                .Where(item => libraryIds.Contains(item.Id)).ToDictionaryAsync(item => item.Id, cancellationToken);
            if (lockedBooks.Any(item => !libraries.ContainsKey(item.LibraryId)))
                throw new BookingNotFoundException();

            var rules = await ruleLocks.LockCurrentForShareAsync(cancellationToken)
                ?? throw new InvalidOperationException("No current booking rule set is configured.");
            var currentTerms = new TermsDto(rules.Id, rules.CancellationDeadlineMinutes,
                rules.RefundMode, rules.RefundPercent, rules.RefundCompletionHours, Currency);
            var priceByBook = lockedBooks.ToDictionary(item => item.Id, item => item.HourlyPrice);
            var termsChanged = request.AcceptedRuleSetVersion != rules.Id ||
                               request.AcceptedPrices is null ||
                               ids.Any(id => !request.AcceptedPrices.TryGetValue(id, out var accepted) ||
                                             accepted != priceByBook[id]);
            if (termsChanged)
            {
                throw new TermsChangedException(new
                {
                    terms = currentTerms,
                    books = lockedBooks.OrderBy(item => item.Id).Select(item => new
                    {
                        bookId = item.Id,
                        hourlyPrice = item.HourlyPrice,
                        occurrencePrice = PriceCalculator.OccurrencePrice(item.HourlyPrice, time).Value
                    })
                });
            }

            var freshBooks = lockedBooks.Select(book =>
                new BookForRequest(book, libraries[book.LibraryId])).ToArray();
            now = clock.GetCurrentInstant();
            ValidateNotPast(freshBooks, time, schedule, now);
            var rawDates = Expander.ExpandRaw(schedule).Value;
            var violations = new List<DeadlineViolationDto>();
            var requestedStates = new List<BookingState>();
            foreach (var item in freshBooks)
            {
                var zone = ResolveZone(item.Library.TimeZoneId);
                var occurrences = ResolveOccurrences(rawDates, time, zone);
                var inside = TemporalValidator.FindInsideDeadline(
                    item.Book.Id, occurrences, rules.CancellationDeadlineMinutes, now);
                if (inside.IsFailure) throw new BookingValidationException(inside.Errors);
                violations.AddRange(inside.Value.Select(value => new DeadlineViolationDto(
                    item.Book.Id, item.Book.Title, value.Date, value.StartTime, value.EndTime, value.DeadlineUtc)));
                requestedStates.Add(new BookingState(0, item.Book.Id, string.Empty, null, BookingStatus.Active,
                    zone, time, schedule, new HashSet<LocalDate>(), Array.Empty<OccurrenceOutcome>(),
                    null, null, new BookingTermsSnapshot(item.Book.HourlyPrice, Currency,
                        new RuleSetSnapshot(rules.Id, rules.CancellationDeadlineMinutes,
                            rules.RefundMode, rules.RefundPercent, rules.RefundCompletionHours)), null));
            }
            if (violations.Count != 0)
                throw new BookingValidationException(
                    [new("inside_cancellation_deadline", "dates",
                        "One or more requested dates are inside the cancellation deadline.",
                        new Dictionary<string, object?> { ["dates"] = violations })]);

            var existing = await LoadActiveStatesAsync(ids, now, cancellationToken);
            var bookTitles = freshBooks.ToDictionary(item => item.Book.Id, item => item.Book.Title);
            var conflicts = new List<ConflictDto>();
            foreach (var state in requestedStates)
            {
                var found = ClashChecker.FindConflicts(state, existing, now);
                if (found.IsFailure) throw new BookingValidationException(found.Errors);
                conflicts.AddRange(found.Value.Select(conflict => new ConflictDto(
                    conflict.BookId, bookTitles[conflict.BookId], conflict.Date, conflict.Start,
                    conflict.End, conflict.OtherReferenceNumber, conflict.OtherOwnerName)));
            }
            if (conflicts.Count != 0)
                throw new BookingClashException(conflicts
                    .OrderBy(item => item.Date).ThenBy(item => item.BookId)
                    .ThenBy(item => item.OtherReferenceNumber, StringComparer.Ordinal).ToArray());

            var allocatedReferences = await references.AllocateAsync(
                freshBooks.Select(item => ResolveZone(item.Library.TimeZoneId)).ToArray(), now, cancellationToken);
            var bookingRows = new List<(Booking Booking, BookForRequest Source, decimal OccurrencePrice)>(freshBooks.Length);
            for (var index = 0; index < freshBooks.Length; index++)
            {
                var source = freshBooks[index];
                var reference = allocatedReferences[index];
                var price = PriceCalculator.OccurrencePrice(source.Book.HourlyPrice, time);
                if (price.IsFailure) throw new BookingValidationException(price.Errors);
                var start = ResolveOccurrences(rawDates, time, ResolveZone(source.Library.TimeZoneId));
                var nextDue = start.Min(item => DeadlineCalculator.Deadline(
                    item.StartUtc, rules.CancellationDeadlineMinutes).Value);
                bookingRows.Add((new Booking
                {
                    ReferenceNumber = reference,
                    BookId = source.Book.Id,
                    LibraryId = source.Book.LibraryId,
                    LibraryNameSnapshot = source.Library.Name,
                    TimeZoneId = source.Library.TimeZoneId,
                    CreatedByUserId = currentUser.Id!.Value,
                    StartTime = time.Start!.Value,
                    EndTime = time.End!.Value,
                    ScheduleType = schedule.Type,
                    PeriodStart = schedule.PeriodStart,
                    PeriodEnd = schedule.PeriodEnd,
                    RecurrenceInterval = schedule.Interval,
                    RecurrenceEvery = schedule.Every,
                    RecurrenceWeekdays = schedule.Weekdays?.Select(day => (int)day).Order().ToArray(),
                    RecurrenceDayOfMonth = schedule.DayOfMonth,
                    RemovedDates = [],
                    OccurrenceOutcomes = [],
                    HourlyPrice = source.Book.HourlyPrice,
                    Currency = Currency,
                    CancellationDeadlineMinutes = rules.CancellationDeadlineMinutes,
                    RefundMode = rules.RefundMode,
                    RefundPercent = rules.RefundPercent,
                    RefundCompletionHours = rules.RefundCompletionHours,
                    RuleSetVersionId = rules.Id,
                    Status = BookingStatus.Active,
                    Remark = request.Remark,
                    CreatedAt = now,
                    UpdatedAt = now,
                    NextDueAt = nextDue
                }, source, price.Value));
            }

            db.Bookings.AddRange(bookingRows.Select(item => item.Booking));
            await unitOfWork.CommitAsync(cancellationToken);
            return new CreateBookingsDto(bookingRows.Select(item => new CreatedBookingDto(
                item.Booking.Id, item.Booking.ReferenceNumber, item.Booking.BookId, item.Source.Book.Title,
                item.Booking.LibraryId, item.Booking.LibraryNameSnapshot, item.Booking.TimeZoneId,
                item.Booking.StartTime, item.Booking.EndTime, MapSchedule(item.Booking), [],
                item.Booking.Status, item.Booking.HourlyPrice, item.Booking.Currency,
                item.OccurrencePrice, currentTerms, item.Booking.CreatedAt)).ToArray());
        }
        catch
        {
            await unitOfWork.RollbackAsync(CancellationToken.None);
            throw;
        }
    }

    private async Task<List<BookingState>> LoadActiveStatesAsync(
        int[] ids, Instant now, CancellationToken cancellationToken)
    {
        var states = new List<BookingState>();
        foreach (var batch in ids.Chunk(1000))
        {
            var rows = await db.Bookings.AsNoTracking()
                .Where(item => item.Status == BookingStatus.Active && batch.Contains(item.BookId))
                .Join(db.Users.AsNoTracking(), booking => booking.CreatedByUserId, user => user.Id,
                    (booking, user) => new { Booking = booking, user.Name })
                .OrderBy(item => item.Booking.BookId).ThenBy(item => item.Booking.Id)
                .ToArrayAsync(cancellationToken);
            states.AddRange(rows.Select(row => ToState(row.Booking, row.Name)));
        }
        return states;
    }

    private async Task<List<BookForRequest>> LoadBooksAsync(int[] ids, CancellationToken cancellationToken)
    {
        var rows = await db.Books.AsNoTracking().Where(item => ids.Contains(item.Id))
            .Join(db.Libraries.AsNoTracking(), book => book.LibraryId, library => library.Id,
                (book, library) => new BookForRequest(book, library))
            .ToListAsync(cancellationToken);
        if (rows.Count != ids.Length) throw new BookingNotFoundException();
        return rows.OrderBy(item => item.Book.Id).ToList();
    }

    private static BookingState ToState(Booking booking, string ownerName) => new(
        booking.Id,
        booking.BookId,
        booking.ReferenceNumber,
        ownerName,
        booking.Status,
        ResolveZone(booking.TimeZoneId),
        new AppointmentTime(booking.StartTime, booking.EndTime),
        RuleFrom(booking),
        booking.RemovedDates.ToHashSet(),
        booking.OccurrenceOutcomes.ToArray(),
        booking.EffectiveFrom,
        booking.CancelledAt,
        new BookingTermsSnapshot(booking.HourlyPrice, booking.Currency,
            new RuleSetSnapshot(booking.RuleSetVersionId, booking.CancellationDeadlineMinutes,
                booking.RefundMode, booking.RefundPercent, booking.RefundCompletionHours)),
        booking.SplitFromBookingId);

    private static ScheduleRule RuleFrom(Booking booking) => new(
        booking.ScheduleType, booking.PeriodStart, booking.PeriodEnd, booking.RecurrenceInterval,
        booking.RecurrenceEvery,
        booking.RecurrenceWeekdays?.Select(value => (IsoDayOfWeek)value).ToHashSet(),
        booking.RecurrenceDayOfMonth);

    private static ScheduleDto MapSchedule(Booking booking) => new()
    {
        Type = booking.ScheduleType,
        PeriodStart = booking.PeriodStart,
        PeriodEnd = booking.PeriodEnd,
        Interval = booking.RecurrenceInterval,
        Every = booking.RecurrenceEvery,
        Weekdays = booking.RecurrenceWeekdays,
        DayOfMonth = booking.RecurrenceDayOfMonth
    };

    private static TermsDto MapTerms(BookingRuleSet rules) => new(
        rules.Id, rules.CancellationDeadlineMinutes, rules.RefundMode,
        rules.RefundPercent, rules.RefundCompletionHours, Currency);

    private static DateTimeZone ResolveZone(string zoneId) =>
        OccurrenceClock.ResolveZone(zoneId).Value!;

    private static IReadOnlyList<Occurrence> ResolveOccurrences(
        IReadOnlyList<LocalDate> dates, AppointmentTime time, DateTimeZone zone) =>
        dates.Select(date => OccurrenceClock.Resolve(date, time, zone).Value!).ToArray();

    private static int[] NormalizeBookIds(IEnumerable<int>? values)
    {
        if (values is null) return [];
        var ids = values.Distinct().Order().ToArray();
        if (ids.Any(id => id <= 0))
            throw new BookingValidationException(
                [new("out_of_range", "bookIds", "Book IDs must be positive.")]);
        return ids;
    }

    private (int[] Ids, AppointmentTime Time, ScheduleRule Schedule) ValidateRequest(
        CreateBookingRequest request)
    {
        var ids = NormalizeBookIds(request.BookIds);
        if (ids.Length == 0)
            throw new BookingValidationException(
                [new("required", "bookIds", "At least one book ID is required.")]);
        var time = new AppointmentTime(request.StartTime, request.EndTime);
        var schedule = ToRule(request.Schedule);
        var errors = new List<LibraryBooking.Domain.Common.ValidationError>();
        if (schedule is not null &&
            Period.Between(schedule.PeriodStart, schedule.PeriodEnd, PeriodUnits.Days).Days + 1 >
            options.Value.MaxPeriodDays)
        {
            errors.Add(new("period_too_long", "period.end",
                $"The booking period cannot exceed {options.Value.MaxPeriodDays} days."));
        }
        else
        {
            errors.AddRange(RuleValidator.Validate(time, schedule));
        }
        if (request.Remark?.Length > 500)
            errors.Add(new("length", "remark", "Remark must be 500 characters or fewer."));
        if (errors.Count != 0) throw new BookingValidationException(errors);
        return (ids, time, schedule!);
    }

    private static ScheduleRule? ToRule(ScheduleDto? dto)
    {
        if (dto is null || dto.Type is null || dto.PeriodStart is null || dto.PeriodEnd is null)
            return null;
        return new ScheduleRule(dto.Type.Value, dto.PeriodStart.Value, dto.PeriodEnd.Value,
            dto.Interval, dto.Every, dto.Weekdays?.Select(day => (IsoDayOfWeek)day).ToHashSet(),
            dto.DayOfMonth);
    }

    private static void ValidateNotPast(
        IEnumerable<BookForRequest> books, AppointmentTime time, ScheduleRule schedule, Instant now)
    {
        var errors = books.SelectMany(item =>
            TemporalValidator.ValidateNotPast(time, schedule, ResolveZone(item.Library.TimeZoneId), now))
            .Distinct().ToArray();
        if (errors.Length != 0) throw new BookingValidationException(errors);
    }

    private sealed record BookForRequest(Book Book, Library Library);
}

public sealed class BookingValidationException(
    IReadOnlyList<LibraryBooking.Domain.Common.ValidationError> errors) : Exception("Booking validation failed.")
{
    public IReadOnlyList<LibraryBooking.Domain.Common.ValidationError> Errors { get; } = errors;
}

public sealed class BookingNotFoundException() : Exception("One or more books were not found.");
public sealed class BookingClashException(IReadOnlyList<ConflictDto> conflicts) : Exception("The requested dates conflict.")
{
    public IReadOnlyList<ConflictDto> Conflicts { get; } = conflicts;
}

public sealed class TermsChangedException(object current) : Exception("Booking terms have changed.")
{
    public object Current { get; } = current;
}
