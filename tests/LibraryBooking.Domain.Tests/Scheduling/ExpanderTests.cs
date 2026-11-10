using System.Text.Json;
using LibraryBooking.Domain.Common;
using LibraryBooking.Domain.Contracts;
using LibraryBooking.Domain.Scheduling;
using NodaTime;
using NodaTime.Text;

namespace LibraryBooking.Domain.Tests.Scheduling;

public sealed class ExpanderTests
{
    private static readonly LocalTime StartTime = new(14, 0);
    private static readonly LocalTime EndTime = new(15, 0);
    private static readonly BookingTermsSnapshot Terms = new(
        12.50m,
        "USD",
        new RuleSetSnapshot(1, 60, RefundMode.RefundOnCancellation, 50, 24));

    [Fact]
    public void Expansion_fixtures_match_raw_and_generated_dates()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "fixtures", "engine-cases.json")));

        var generatedByName = new Dictionary<string, IReadOnlyList<LocalDate>>();
        foreach (var item in document.RootElement.GetProperty("expansion").EnumerateArray())
        {
            var name = item.GetProperty("name").GetString()!;
            var schedule = ReadSchedule(item.GetProperty("schedule"));
            var window = ReadWindow(item);

            var raw = Expander.ExpandRaw(schedule, window);
            Assert.True(raw.IsSuccess, $"{name}: {FormatErrors(raw.Errors)}");
            Assert.Equal(ReadDates(item.GetProperty("rawDates")), raw.Value);

            var generated = Expander.Generated(
                CreateState(
                    schedule,
                    removedDates: ReadOptionalDates(item, "removedDates"),
                    outcomes: ReadOutcomes(item)),
                window);
            Assert.True(generated.IsSuccess, $"{name}: {FormatErrors(generated.Errors)}");
            Assert.Equal(ReadDates(item.GetProperty("generatedDates")), generated.Value);
            generatedByName.Add(name, generated.Value);

            var validationErrors = RuleValidator.Validate(new AppointmentTime(StartTime, EndTime), schedule);
            if (item.TryGetProperty("validationError", out var validationError))
            {
                Assert.Contains(validationErrors, error => error.Code == validationError.GetString());
            }
            else
            {
                Assert.DoesNotContain(validationErrors, error => error.Code == "expands_to_nothing");
            }
        }

        foreach (var comparison in document.RootElement.GetProperty("workedComparisons").EnumerateArray())
        {
            var left = generatedByName[comparison.GetProperty("left").GetString()!];
            var right = generatedByName[comparison.GetProperty("right").GetString()!];
            var sharedDates = left.Intersect(right).Order().ToArray();

            Assert.Equal(ReadDates(comparison.GetProperty("sharedDates")), sharedDates);
        }
    }

    [Fact]
    public void Frozen_outcomes_are_returned_but_suppress_generated_dates_and_moved_stubs_are_excluded()
    {
        var schedule = Daily(new LocalDate(2026, 11, 17), new LocalDate(2026, 11, 19));
        var frozenDate = new LocalDate(2026, 11, 18);
        var movedDate = new LocalDate(2026, 11, 19);
        var state = CreateState(
            schedule,
            outcomes:
            [
                CreateOutcome(frozenDate, frozen: true),
                CreateOutcome(movedDate, movedToBookingId: 99)
            ]);

        var generated = Expander.Generated(state);
        var occurrences = Expander.Occurrences(state);

        Assert.True(generated.IsSuccess);
        Assert.Equal([new LocalDate(2026, 11, 17)], generated.Value);
        Assert.True(occurrences.IsSuccess);
        Assert.Equal(
            [new LocalDate(2026, 11, 17), frozenDate],
            occurrences.Value.Select(occurrence => occurrence.Date));
        Assert.False(occurrences.Value[0].Frozen);
        Assert.True(occurrences.Value[1].Frozen);
        Assert.Equal(StartTime, occurrences.Value[1].Start);
    }

    [Fact]
    public void Effective_from_suppresses_only_occurrences_that_started_before_the_cutoff()
    {
        var schedule = Daily(new LocalDate(2026, 11, 17), new LocalDate(2026, 11, 19));
        var cutoff = Instant.FromUtc(2026, 11, 18, 14, 0);
        var state = CreateState(schedule) with { EffectiveFrom = cutoff };

        var generated = Expander.Generated(state);

        Assert.True(generated.IsSuccess);
        Assert.Equal([new LocalDate(2026, 11, 18), new LocalDate(2026, 11, 19)], generated.Value);
    }

    [Fact]
    public void Expansion_handles_minimum_and_maximum_noda_time_dates_without_overflow()
    {
        var minimumRule = new ScheduleRule(
            ScheduleType.Recurrence,
            LocalDate.MinIsoValue,
            LocalDate.MinIsoValue,
            RecurrenceInterval.Weekly,
            1,
            new HashSet<IsoDayOfWeek> { LocalDate.MinIsoValue.DayOfWeek },
            null);
        var maximumRule = Daily(LocalDate.MaxIsoValue, LocalDate.MaxIsoValue);

        var minimumResult = Expander.ExpandRaw(minimumRule);
        var maximumResult = Expander.ExpandRaw(maximumRule);

        Assert.True(minimumResult.IsSuccess, FormatErrors(minimumResult.Errors));
        Assert.Equal([LocalDate.MinIsoValue], minimumResult.Value);
        Assert.True(maximumResult.IsSuccess, FormatErrors(maximumResult.Errors));
        Assert.Equal([LocalDate.MaxIsoValue], maximumResult.Value);
    }

    [Fact]
    public void Invalid_expander_input_returns_structured_validation_errors()
    {
        var invalid = Daily(new LocalDate(2026, 11, 17), new LocalDate(2026, 11, 19)) with { Every = 0 };

        var result = Expander.ExpandRaw(invalid);

        Assert.True(result.IsFailure);
        Assert.Contains(result.Errors, error => error.Code == "every_min_1" && error.Field == "schedule.every");
    }

    private static ScheduleRule ReadSchedule(JsonElement schedule)
    {
        var type = Enum.Parse<ScheduleType>(schedule.GetProperty("type").GetString()!);
        var weekdays = schedule.TryGetProperty("weekdays", out var weekdayValues)
            ? weekdayValues.EnumerateArray()
                .Select(value => Enum.Parse<IsoDayOfWeek>(value.GetString()!))
                .ToHashSet()
            : null;

        return new ScheduleRule(
            type,
            ReadDate(schedule.GetProperty("periodStart").GetString()!),
            ReadDate(schedule.GetProperty("periodEnd").GetString()!),
            schedule.TryGetProperty("interval", out var interval)
                ? Enum.Parse<RecurrenceInterval>(interval.GetString()!)
                : null,
            schedule.TryGetProperty("every", out var every) ? every.GetInt32() : null,
            weekdays,
            schedule.TryGetProperty("dayOfMonth", out var dayOfMonth) ? dayOfMonth.GetInt32() : null);
    }

    private static DateInterval? ReadWindow(JsonElement item)
    {
        if (!item.TryGetProperty("window", out var window))
        {
            return null;
        }

        return new DateInterval(
            ReadDate(window.GetProperty("start").GetString()!),
            ReadDate(window.GetProperty("end").GetString()!));
    }

    private static IReadOnlySet<LocalDate> ReadOptionalDates(JsonElement item, string propertyName) =>
        item.TryGetProperty(propertyName, out var dates)
            ? ReadDates(dates).ToHashSet()
            : new HashSet<LocalDate>();

    private static IReadOnlyList<OccurrenceOutcome> ReadOutcomes(JsonElement item)
    {
        var outcomes = new List<OccurrenceOutcome>();
        foreach (var date in ReadOptionalDates(item, "frozenOutcomeDates"))
        {
            outcomes.Add(CreateOutcome(date, frozen: true));
        }

        foreach (var date in ReadOptionalDates(item, "movedOutcomeDates"))
        {
            outcomes.Add(CreateOutcome(date, movedToBookingId: 99));
        }

        return outcomes;
    }

    private static IReadOnlyList<LocalDate> ReadDates(JsonElement dates) =>
        dates.EnumerateArray()
            .Select(value => ReadDate(value.GetString()!))
            .ToArray();

    private static LocalDate ReadDate(string value) =>
        LocalDatePattern.Iso.Parse(value).GetValueOrThrow();

    private static ScheduleRule Daily(LocalDate start, LocalDate end) =>
        new(ScheduleType.Recurrence, start, end, RecurrenceInterval.Daily, 1, null, null);

    private static BookingState CreateState(
        ScheduleRule schedule,
        IReadOnlySet<LocalDate>? removedDates = null,
        IReadOnlyList<OccurrenceOutcome>? outcomes = null) =>
        new(
            1,
            1,
            "BK2026111700001",
            "Owner",
            BookingStatus.Active,
            DateTimeZone.Utc,
            new AppointmentTime(StartTime, EndTime),
            schedule,
            removedDates ?? new HashSet<LocalDate>(),
            outcomes ?? Array.Empty<OccurrenceOutcome>(),
            null,
            null,
            Terms,
            null);

    private static OccurrenceOutcome CreateOutcome(
        LocalDate date,
        bool frozen = false,
        long? movedToBookingId = null) =>
        new(
            date,
            frozen,
            StartTime,
            EndTime,
            Instant.FromUtc(date.Year, date.Month, date.Day, 14, 0),
            Instant.FromUtc(date.Year, date.Month, date.Day, 15, 0),
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            movedToBookingId,
            null);

    private static string FormatErrors(IReadOnlyList<ValidationError> errors) =>
        string.Join("; ", errors.Select(error => $"{error.Field}:{error.Code}"));
}
