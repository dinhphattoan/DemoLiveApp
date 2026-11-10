using System.Text.Json;
using LibraryBooking.Domain.Clash;
using LibraryBooking.Domain.Contracts;
using LibraryBooking.Domain.Scheduling;
using NodaTime;
using NodaTime.Text;

namespace LibraryBooking.Domain.Tests.Clash;

public sealed class ClashCheckerTests
{
    private static readonly Instant Now = Instant.FromUtc(2026, 11, 1, 0, 0);
    private static readonly AppointmentTime Time = new(new LocalTime(14, 0), new LocalTime(15, 0));
    private static readonly LocalDate Date = new(2026, 11, 17);
    private static readonly BookingTermsSnapshot Terms = new(
        10m, "USD", new RuleSetSnapshot(1, 60, RefundMode.NoRefund, 0, 0));

    public static IEnumerable<object[]> FilterCases() => Cases("filters");
    public static IEnumerable<object[]> ClashCases() => Cases("clash");

    [Theory]
    [MemberData(nameof(FilterCases))]
    public void Shared_filter_cases(string name, JsonElement item)
    {
        var actual = item.GetProperty("kind").GetString() == "time"
            ? Filters.TimeOverlap(ReadTime(item.GetProperty("a")), ReadTime(item.GetProperty("b")))
            : Filters.PeriodOverlap(ReadPeriod(item.GetProperty("a")), ReadPeriod(item.GetProperty("b")));
        Assert.True(actual == item.GetProperty("overlap").GetBoolean(), name);
    }

    [Theory]
    [MemberData(nameof(ClashCases))]
    public void Shared_clash_cases(string name, JsonElement item)
    {
        using var document = ReadFixture();
        var expansions = document.RootElement.GetProperty("expansion").EnumerateArray()
            .ToDictionary(e => e.GetProperty("name").GetString()!, e => e);
        var request = ReadBooking(item.GetProperty("request"), expansions);
        var existing = item.GetProperty("existing").EnumerateArray()
            .Select(e => ReadBooking(e, expansions)).ToArray();
        long? excludeId = item.TryGetProperty("excludeId", out var excluded) ? excluded.GetInt64() : null;

        var result = ClashChecker.FindConflicts(request, existing, Now, excludeId);

        if (item.TryGetProperty("validationErrors", out var validationErrors))
        {
            Assert.True(result.IsFailure, name);
            Assert.Equal(
                validationErrors.EnumerateArray().Select(e =>
                    (e.GetProperty("field").GetString(), e.GetProperty("code").GetString())),
                result.Errors.Select(e => ((string?)e.Field, (string?)e.Code)));
            return;
        }

        Assert.True(result.IsSuccess, $"{name}: {string.Join(", ", result.Errors.Select(e => e.Code))}");
        Assert.Equal(
            item.GetProperty("conflicts").EnumerateArray()
                .Select(c => (ReadDate(c.GetProperty("date")), c.GetProperty("otherBookingId").GetInt64())),
            result.Value.Select(c => (c.Date, c.OtherBookingId)));
        foreach (var conflict in result.Value)
        {
            var other = existing.Single(b => b.Id == conflict.OtherBookingId);
            Assert.Equal(other.BookId, conflict.BookId);
            Assert.Equal(other.ReferenceNumber, conflict.OtherReferenceNumber);
            Assert.Equal(other.OwnerName, conflict.OtherOwnerName);
            Assert.Equal(other.Time.Start, conflict.Start);
            Assert.Equal(other.Time.End, conflict.End);
        }

        // The pre-expanded contract and the rule-based path must agree.
        var dates = Expander.Generated(request);
        Assert.True(dates.IsSuccess);
        if (dates.Value.Count > 0)
        {
            var fromDates = ClashChecker.FindConflicts(
                new ClashRequest(request.BookId, request.Time, dates.Value.ToHashSet()),
                existing, Now, excludeId);
            Assert.True(fromDates.IsSuccess);
            Assert.Equal(result.Value, fromDates.Value);
        }
    }

    [Fact]
    public void Frozen_times_are_checked_even_outside_rule_period_and_when_rule_time_does_not_overlap()
    {
        var frozen = Outcome(Date, new LocalTime(9, 0), new LocalTime(10, 0));
        var other = State() with
        {
            Schedule = Single(Date.PlusDays(1)),
            Outcomes = [frozen],
            OwnerName = null
        };
        var request = new ClashRequest(1, new AppointmentTime(new LocalTime(9, 30), new LocalTime(10, 30)), new HashSet<LocalDate> { Date });

        var result = ClashChecker.FindConflicts(request, [other], frozen.StartUtc);

        var conflict = Assert.Single(result.Value);
        Assert.Equal(frozen.StartTime, conflict.Start);
        Assert.Equal(frozen.EndTime, conflict.End);
        Assert.Null(conflict.OtherOwnerName);
        Assert.Equal(other.ReferenceNumber, conflict.OtherReferenceNumber);
        Assert.Empty(ClashChecker.FindConflicts(request, [other], frozen.EndUtc).Value);
        Assert.Empty(ClashChecker.FindConflicts(
            request, [other with { Outcomes = [frozen with { MovedToBookingId = 99 }] }], Now).Value);
    }

    [Fact]
    public void Frozen_date_is_not_regenerated_at_new_time_and_cutoff_is_inclusive()
    {
        var frozen = Outcome(Date, new LocalTime(9, 0), new LocalTime(10, 0));
        var request = new ClashRequest(1, Time, new HashSet<LocalDate> { Date });
        var other = State() with { Outcomes = [frozen] };
        Assert.Empty(ClashChecker.FindConflicts(request, [other], Now).Value);

        var start = Instant.FromUtc(2026, 11, 17, 14, 0);
        Assert.Single(ClashChecker.FindConflicts(
            request, [State() with { EffectiveFrom = start }], Now).Value);
        Assert.Empty(ClashChecker.FindConflicts(
            request, [State() with { EffectiveFrom = start + Duration.FromTicks(1) }], Now).Value);
    }

    [Fact]
    public void Rule_request_uses_same_suppression_and_effective_cutoff_as_existing_rules()
    {
        var other = State();
        var moved = Outcome(Date, new LocalTime(14, 0), new LocalTime(15, 0)) with
        {
            Frozen = false, MovedToBookingId = 99
        };
        Assert.Empty(ClashChecker.FindConflicts(
            State() with { Outcomes = [moved] }, [other], Now).Value);
        Assert.Empty(ClashChecker.FindConflicts(
            State() with { EffectiveFrom = Instant.FromUtc(2026, 11, 17, 14, 1) }, [other], Now).Value);
    }

    [Fact]
    public void Rule_request_frozen_dates_outside_edited_period_are_expanded_and_not_duplicated()
    {
        var outcome = Outcome(Date, new LocalTime(14, 0), new LocalTime(15, 0));
        var request = State() with { Schedule = Single(Date.PlusDays(1)), Outcomes = [outcome] };
        var other = State() with { Outcomes = [outcome] };
        var result = ClashChecker.FindConflicts(request, [other], Now);
        Assert.Single(result.Value);
        Assert.Equal(Date, result.Value[0].Date);
    }

    [Fact]
    public void Malformed_requests_return_structured_errors_before_existing_bookings_are_enumerated()
    {
        var malformed = State() with
        {
            Time = new AppointmentTime(null, null),
            Schedule = Single(Date) with { PeriodEnd = Date.PlusDays(-1) }
        };
        var result = ClashChecker.FindConflicts(malformed, MustNotEnumerate(), Now);
        Assert.True(result.IsFailure);
        Assert.Contains(result.Errors, e => e.Field == "time.start" && e.Code == "required");
        Assert.Contains(result.Errors, e => e.Field == "time.end" && e.Code == "required");
        Assert.Contains(result.Errors, e => e.Field == "period.start" && e.Code == "period_inverted");

        var emptyRaw = State() with
        {
            Schedule = new ScheduleRule(ScheduleType.Recurrence, Date, Date,
                RecurrenceInterval.Weekly, 1, new HashSet<IsoDayOfWeek> { IsoDayOfWeek.Thursday }, null)
        };
        Assert.Contains(ClashChecker.FindConflicts(emptyRaw, [], Now).Errors, e => e.Code == "expands_to_nothing");
        Assert.Contains(ClashChecker.FindConflicts(
            new ClashRequest(1, Time, new HashSet<LocalDate>()), [], Now).Errors,
            e => e.Field == "requestedDates" && e.Code == "required");
        Assert.True(ClashChecker.FindConflicts((ClashRequest?)null, [], Now).IsFailure);
        Assert.True(ClashChecker.FindConflicts((BookingState?)null, [], Now).IsFailure);
        Assert.True(ClashChecker.FindConflicts(new ClashRequest(1, null!, null!), [], Now).IsFailure);
    }

    [Fact]
    public void Malformed_relevant_existing_rule_does_not_appear_clash_free()
    {
        Assert.True(ClashChecker.FindConflicts(State(), [State() with { Schedule = null! }], Now).IsFailure);
        Assert.True(ClashChecker.FindConflicts(State(), [State() with { Outcomes = null! }], Now).IsFailure);
        Assert.True(ClashChecker.FindConflicts(State(), null, Now).IsFailure);
    }

    [Fact]
    public void Ordering_is_ordinal_then_booking_id_independent_of_input_order()
    {
        var a = State() with { Id = 3, ReferenceNumber = "a" };
        var b = State() with { Id = 2, ReferenceNumber = "B" };
        var c = State() with { Id = 1, ReferenceNumber = "B" };
        var result = ClashChecker.FindConflicts(State(), [a, b, c], Now);
        Assert.Equal([1L, 2L, 3L], result.Value.Select(x => x.OtherBookingId));
        Assert.Equal(result.Value, ClashChecker.FindConflicts(State(), [c, b, a], Now).Value);
    }

    [Theory]
    [InlineData(RecurrenceInterval.Daily, "2026-11-01", "2026-11-04", "2026-11-10", 2, null,
        "2026-11-05,2026-11-07,2026-11-09")]
    [InlineData(RecurrenceInterval.Weekly, "2026-11-18", "2026-11-23", "2026-12-16", 2, null,
        "2026-12-01,2026-12-15")]
    [InlineData(RecurrenceInterval.Monthly, "2026-01-15", "2026-03-01", "2026-06-30", 2, 15,
        "2026-03-15,2026-05-15")]
    public void Clipping_preserves_original_phase(
        RecurrenceInterval interval, string anchor, string windowStart, string windowEnd,
        int every, int? dayOfMonth, string expected)
    {
        static LocalDate Parse(string text) => LocalDatePattern.Iso.Parse(text).GetValueOrThrow();
        var start = Parse(windowStart);
        var end = Parse(windowEnd);
        var request = State() with
        {
            Schedule = new ScheduleRule(ScheduleType.Recurrence, start, end,
                RecurrenceInterval.Daily, 1, null, null)
        };
        var other = State() with
        {
            Schedule = new ScheduleRule(ScheduleType.Recurrence, Parse(anchor), end,
                interval, every, new HashSet<IsoDayOfWeek> { IsoDayOfWeek.Tuesday }, dayOfMonth)
        };
        var result = ClashChecker.FindConflicts(request, [other], Now);
        Assert.True(result.IsSuccess);
        Assert.Equal(expected.Split(',').Select(Parse), result.Value.Select(c => c.Date));
    }

    [Fact]
    public void Inclusive_period_bounds_keep_first_and_last_dates_but_not_adjacent_dates()
    {
        var start = Date.PlusDays(-1);
        var end = Date.PlusDays(1);
        var other = State() with
        {
            Schedule = new ScheduleRule(ScheduleType.Recurrence, start, end,
                RecurrenceInterval.Daily, 1, null, null)
        };
        var request = new ClashRequest(1, Time,
            new HashSet<LocalDate> { start.PlusDays(-1), start, end, end.PlusDays(1) });
        var result = ClashChecker.FindConflicts(request, [other], Now);
        Assert.Equal([start, end], result.Value.Select(c => c.Date));
    }

    private static IEnumerable<BookingState> MustNotEnumerate() =>
        Enumerable.Repeat(0, 1).Select<int, BookingState>(_ =>
            throw new InvalidOperationException("Request validation must happen first."));

    private static IEnumerable<object[]> Cases(string property)
    {
        using var document = ReadFixture();
        return document.RootElement.GetProperty(property).EnumerateArray()
            .Select(e => new object[] { e.GetProperty("name").GetString()!, e.Clone() }).ToArray();
    }

    private static JsonDocument ReadFixture() => JsonDocument.Parse(File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "fixtures", "engine-cases.json")));

    private static BookingState ReadBooking(JsonElement item, Dictionary<string, JsonElement> expansions)
    {
        var expansion = expansions[item.GetProperty("expansion").GetString()!];
        var s = expansion.GetProperty("schedule");
        var type = Enum.Parse<ScheduleType>(s.GetProperty("type").GetString()!);
        var schedule = new ScheduleRule(
            type, ReadDate(s.GetProperty("periodStart")), ReadDate(s.GetProperty("periodEnd")),
            s.TryGetProperty("interval", out var interval) ? Enum.Parse<RecurrenceInterval>(interval.GetString()!) : null,
            s.TryGetProperty("every", out var every) ? every.GetInt32() : null,
            s.TryGetProperty("weekdays", out var days)
                ? days.EnumerateArray().Select(d => Enum.Parse<IsoDayOfWeek>(d.GetString()!)).ToHashSet() : null,
            s.TryGetProperty("dayOfMonth", out var day) ? day.GetInt32() : null);
        return State() with
        {
            Id = item.GetProperty("id").GetInt64(),
            BookId = item.GetProperty("bookId").GetInt32(),
            ReferenceNumber = item.GetProperty("referenceNumber").GetString()!,
            OwnerName = item.GetProperty("ownerName").GetString(),
            Status = Enum.Parse<BookingStatus>(item.GetProperty("status").GetString()!),
            Schedule = schedule,
            Time = ReadTime(item.GetProperty("time")),
            RemovedDates = expansion.TryGetProperty("removedDates", out var removed)
                ? removed.EnumerateArray().Select(ReadDate).ToHashSet() : new HashSet<LocalDate>()
        };
    }

    private static AppointmentTime ReadTime(JsonElement item) => new(
        ReadLocalTime(item.GetProperty("start")), ReadLocalTime(item.GetProperty("end")));

    private static LocalTime? ReadLocalTime(JsonElement item) => item.ValueKind == JsonValueKind.Null
        ? null : LocalTimePattern.CreateWithInvariantCulture("HH:mm").Parse(item.GetString()!).GetValueOrThrow();

    private static DateInterval ReadPeriod(JsonElement item) =>
        new(ReadDate(item.GetProperty("start")), ReadDate(item.GetProperty("end")));

    private static LocalDate ReadDate(JsonElement item) =>
        LocalDatePattern.Iso.Parse(item.GetString()!).GetValueOrThrow();

    private static ScheduleRule Single(LocalDate date) =>
        new(ScheduleType.SingleDate, date, date, null, null, null, null);

    private static BookingState State() => new(
        1, 1, "BK2026111700001", "Visible name", BookingStatus.Active,
        DateTimeZone.Utc, Time, Single(Date), new HashSet<LocalDate>(), [], null, null, Terms, null);

    private static OccurrenceOutcome Outcome(LocalDate date, LocalTime start, LocalTime end) => new(
        date, true, start, end,
        date.At(start).InUtc().ToInstant(), date.At(end).InUtc().ToInstant(),
        null, null, null, null, null, null, null, null, null);
}
