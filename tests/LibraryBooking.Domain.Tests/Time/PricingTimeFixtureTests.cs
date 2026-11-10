using System.Globalization;
using System.Text.Json;
using LibraryBooking.Domain.Common;
using LibraryBooking.Domain.Contracts;
using LibraryBooking.Domain.Pricing;
using LibraryBooking.Domain.References;
using LibraryBooking.Domain.Scheduling;
using LibraryBooking.Domain.Time;
using NodaTime;
using NodaTime.Text;

namespace LibraryBooking.Domain.Tests.Time;

public sealed class PricingTimeFixtureTests
{
    public static IEnumerable<object[]> Cases(string section)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "fixtures", "engine-cases.json")));
        return document.RootElement.GetProperty(section).EnumerateArray()
            .Select(item => new object[] { item.Clone() }).ToArray();
    }

    [Theory]
    [MemberData(nameof(Cases), "pricing")]
    public void Pricing_matches_shared_cases(JsonElement item) =>
        AssertAmount(item, PriceCalculator.OccurrencePrice(Money(item, "hourly"), Time(item)));

    [Theory]
    [MemberData(nameof(Cases), "refundPricing")]
    public void Refund_pricing_matches_shared_cases(JsonElement item) =>
        AssertAmount(item, PriceCalculator.RefundAmount(Money(item, "charge"), item.GetProperty("percent").GetInt32()));

    [Theory]
    [MemberData(nameof(Cases), "zones")]
    public void Only_explicit_TZDB_ids_are_resolved(JsonElement item)
    {
        var result = OccurrenceClock.ResolveZone(item.GetProperty("id").GetString());
        AssertErrors(item, result.Errors);
        if (result.IsSuccess)
        {
            Assert.Equal(item.GetProperty("expectedId").GetString(), result.Value.Id);
        }
    }

    [Theory]
    [MemberData(nameof(Cases), "occurrenceClock")]
    public void Clock_deadline_and_wall_minute_price_match_shared_cases(JsonElement item)
    {
        var zone = OccurrenceClock.ResolveZone(item.GetProperty("zone").GetString()).Value;
        var date = Date(item.GetProperty("date").GetString()!);
        var result = OccurrenceClock.Resolve(date, Time(item), zone);
        Assert.True(result.IsSuccess);
        var occurrence = result.Value;
        Assert.Equal(InstantValue(item, "startUtc"), occurrence.StartUtc);
        Assert.Equal(InstantValue(item, "endUtc"), occurrence.EndUtc);
        Assert.Equal(occurrence.StartUtc, OccurrenceClock.Start(date, occurrence.Start, zone));
        Assert.Equal(occurrence.EndUtc, OccurrenceClock.End(date, occurrence.End, zone));
        Assert.Equal(item.GetProperty("elapsedMinutes").GetInt32(), (occurrence.EndUtc - occurrence.StartUtc).TotalMinutes);
        Assert.Equal(InstantValue(item, "deadlineUtc"),
            DeadlineCalculator.Deadline(occurrence.StartUtc, item.GetProperty("deadlineMinutes").GetInt32()).Value);
        AssertAmount(item, PriceCalculator.OccurrencePrice(Money(item, "hourly"), Time(item)));
    }

    [Theory]
    [MemberData(nameof(Cases), "temporal")]
    public void Create_and_new_reservations_reject_all_boundary_violations(JsonElement item)
    {
        var zone = OccurrenceClock.ResolveZone(item.GetProperty("zone").GetString()).Value;
        var now = InstantValue(item, "now");
        var from = Date(item.GetProperty("from").GetString()!);
        var to = Date(item.GetProperty("to").GetString()!);
        var time = Time(item);
        var schedule = new ScheduleRule(
            from == to ? ScheduleType.SingleDate : ScheduleType.Recurrence, from, to,
            from == to ? null : RecurrenceInterval.Daily, from == to ? null : 1, null, null);
        var minutes = item.GetProperty("deadlineMinutes").GetInt32();
        var occurrences = Expander.ExpandRaw(schedule).Value
            .Select(date => OccurrenceClock.Resolve(date, time, zone).Value).ToArray();

        var result = TemporalValidator.ValidateCreate(23, time, schedule, zone, minutes, now);
        AssertErrors(item, result.Errors);
        var notPast = TemporalValidator.ValidateNotPast(time, schedule, zone, now);
        Assert.Equal(result.Errors.Where(error => error.Code != "inside_cancellation_deadline").Select(Key),
            notPast.Select(Key));

        var newlyReserved = TemporalValidator.ValidateNewlyReserved(23, occurrences, minutes, now);
        Assert.Equal(result.Errors.Where(error => error.Code != "date_in_past").Select(Key).Order(),
            newlyReserved.Errors.Select(Key).Order());

        var violations = TemporalValidator.FindInsideDeadline(23, occurrences.Reverse().ToArray(), minutes, now).Value;
        var expected = item.GetProperty("violations").EnumerateArray().ToArray();
        Assert.Equal(expected.Length, violations.Count);
        for (var index = 0; index < expected.Length; index++)
        {
            var actual = violations[index];
            Assert.Equal(23, actual.BookId);
            Assert.Equal(Date(expected[index].GetProperty("date").GetString()!), actual.Date);
            Assert.Equal(time.Start, actual.StartTime);
            Assert.Equal(time.End, actual.EndTime);
            Assert.Equal(InstantValue(expected[index], "deadlineUtc"), actual.DeadlineUtc);
        }

        if (violations.Count > 0)
        {
            var error = Assert.Single(result.Errors, error => error.Code == "inside_cancellation_deadline");
            Assert.Equal(violations, Assert.IsAssignableFrom<IReadOnlyList<DeadlineViolation>>(error.Meta!["dates"]));
        }

        var expectedPast = item.GetProperty("pastDates").EnumerateArray().Select(value => Date(value.GetString()!));
        var pastError = result.Errors.SingleOrDefault(error => error.Code == "time_in_past");
        Assert.Equal(expectedPast, pastError is null ? [] :
            Assert.IsAssignableFrom<IReadOnlyList<LocalDate>>(pastError.Meta!["dates"]));
        if (result.IsSuccess)
        {
            Assert.Equal(occurrences, result.Value);
        }
    }

    [Theory]
    [MemberData(nameof(Cases), "references")]
    public void Reference_uses_owner_date_and_guards_counter(JsonElement item)
    {
        var now = InstantValue(item, "now");
        var zone = OccurrenceClock.ResolveZone(item.GetProperty("zone").GetString()).Value;
        var result = ReferenceNumberFormat.Format(now, zone, item.GetProperty("counter").GetInt32());
        AssertErrors(item, result.Errors);
        if (result.IsSuccess)
        {
            Assert.Equal(Date(item.GetProperty("ownerDate").GetString()!), OwnerCalendar.Today(now, zone));
            Assert.Equal(item.GetProperty("reference").GetString(), result.Value);
            Assert.Equal(15, result.Value.Length);
        }
    }

    private static void AssertAmount(JsonElement item, Result<decimal> result)
    {
        AssertErrors(item, result.Errors);
        if (result.IsSuccess)
        {
            Assert.Equal(Money(item, "amount"), result.Value);
        }
    }

    private static void AssertErrors(JsonElement item, IReadOnlyList<ValidationError> errors)
    {
        var expected = item.TryGetProperty("errors", out var values)
            ? values.EnumerateArray().Select(value => value.GetString()!).Order().ToArray()
            : [];
        Assert.Equal(expected, errors.Select(Key).Order());
    }

    private static string Key(ValidationError error) => $"{error.Field}:{error.Code}";
    private static decimal Money(JsonElement item, string name) =>
        decimal.Parse(item.GetProperty(name).GetString()!, CultureInfo.InvariantCulture);
    private static LocalDate Date(string value) => LocalDatePattern.Iso.Parse(value).Value;
    private static Instant InstantValue(JsonElement item, string name) =>
        InstantPattern.ExtendedIso.Parse(item.GetProperty(name).GetString()!).Value;
    private static AppointmentTime Time(JsonElement item) => new(
        item.TryGetProperty("start", out var start) ? LocalTimePattern.HourMinuteIso.Parse(start.GetString()!).Value : null,
        item.TryGetProperty("end", out var end) ? LocalTimePattern.HourMinuteIso.Parse(end.GetString()!).Value : null);
}
