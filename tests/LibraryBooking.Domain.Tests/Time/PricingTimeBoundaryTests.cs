using System.Globalization;
using LibraryBooking.Domain.Contracts;
using LibraryBooking.Domain.Pricing;
using LibraryBooking.Domain.References;
using LibraryBooking.Domain.Scheduling;
using LibraryBooking.Domain.Time;
using NodaTime;
using NodaTime.Text;

namespace LibraryBooking.Domain.Tests.Time;

public sealed class PricingTimeBoundaryTests
{
    private static readonly LocalDate Date = new(2026, 11, 17);
    private static readonly AppointmentTime Time = new(new LocalTime(14, 0), new LocalTime(15, 0));
    private static readonly ScheduleRule Schedule = new(ScheduleType.SingleDate, Date, Date, null, null, null, null);
    private static readonly DateTimeZone Zone = OccurrenceClock.ResolveZone("Asia/Ho_Chi_Minh").Value;
    private static readonly Instant Start = Instant.FromUtc(2026, 11, 17, 7, 0);

    [Fact]
    public void Snapshot_zone_and_terms_remain_authoritative_after_library_and_rule_changes()
    {
        var state = new BookingState(
            1, 23, "BK2026110100001", null, BookingStatus.Active, Zone, Time, Schedule, new HashSet<LocalDate>(),
            [], null, null, new BookingTermsSnapshot(3.33m, "USD", new RuleSetSnapshot(1, 1440, RefundMode.NoRefund, 0, 0)), null);
        var currentLibraryZone = OccurrenceClock.ResolveZone("America/New_York").Value;
        var currentRules = state.Terms.Rules with { Version = 2, CancellationDeadlineMinutes = 0 };
        var now = Start - Duration.FromHours(23);
        var occurrences = Expander.Occurrences(state).Value;

        Assert.Equal(Start, Assert.Single(occurrences).StartUtc);
        Assert.NotEqual(Start, OccurrenceClock.Start(Date, Time.Start!.Value, currentLibraryZone));
        var snapshotResult = TemporalValidator.ValidateNewlyReserved(
            state.BookId, occurrences, state.Terms.Rules.CancellationDeadlineMinutes, now);
        Assert.Contains(snapshotResult.Errors, error => error.Code == "inside_cancellation_deadline");
        Assert.True(TemporalValidator.ValidateNewlyReserved(
            state.BookId, occurrences, currentRules.CancellationDeadlineMinutes, now).IsSuccess);
        Assert.Equal(3.33m, PriceCalculator.OccurrencePrice(state.Terms.HourlyPrice, state.Time).Value);
        Assert.Empty(state.Outcomes);
        Assert.Equal(1, state.Terms.Rules.Version);
    }

    [Fact]
    public void Edit_validation_checks_only_the_supplied_new_reservations_not_unchanged_charged_dates()
    {
        var unchanged = OccurrenceClock.Resolve(Date, Time, Zone).Value;
        var added = OccurrenceClock.Resolve(Date.PlusDays(7), Time, Zone).Value;
        var now = Start - Duration.FromHours(23);

        Assert.True(TemporalValidator.ValidateNewlyReserved(23, [added], 1440, now).IsSuccess);
        Assert.True(TemporalValidator.ValidateNewlyReserved(23, [], 1440, now).IsSuccess);
        var failed = TemporalValidator.ValidateNewlyReserved(23, [unchanged, added], 1440, now);
        var error = Assert.Single(failed.Errors);
        Assert.Equal("inside_cancellation_deadline", error.Code);
        Assert.Equal(Date, Assert.Single(
            Assert.IsAssignableFrom<IReadOnlyList<DeadlineViolation>>(error.Meta!["dates"])).Date);
    }

    [Fact]
    public void Newly_added_same_date_with_changed_times_is_checked()
    {
        var changed = OccurrenceClock.Resolve(Date, new AppointmentTime(new LocalTime(16, 0), new LocalTime(17, 0)), Zone).Value;
        var now = changed.StartUtc - Duration.FromHours(24);
        Assert.Contains(TemporalValidator.ValidateNewlyReserved(23, [changed], 1440, now).Errors,
            error => error.Code == "inside_cancellation_deadline");
    }

    [Theory]
    [InlineData(-1, true)]
    [InlineData(0, false)]
    [InlineData(1, false)]
    public void Deadline_boundary_is_exact_to_nanoseconds(int offsetNanoseconds, bool accepted)
    {
        var deadline = DeadlineCalculator.Deadline(Start, 1440).Value;
        var result = TemporalValidator.ValidateCreate(
            23, Time, Schedule, Zone, 1440, deadline + Duration.FromNanoseconds(offsetNanoseconds));
        Assert.Equal(accepted, result.IsSuccess);
    }

    [Theory]
    [InlineData(-1, true)]
    [InlineData(0, false)]
    [InlineData(1, false)]
    public void Start_boundary_is_exact_to_nanoseconds(int offsetNanoseconds, bool accepted)
    {
        var errors = TemporalValidator.ValidateNotPast(Time, Schedule, Zone, Start + Duration.FromNanoseconds(offsetNanoseconds));
        Assert.Equal(accepted, errors.Count == 0);
    }

    [Fact]
    public void Validation_preserves_all_structural_errors_and_empty_expansion()
    {
        var invalidTime = new AppointmentTime(new LocalTime(15, 0), new LocalTime(14, 0));
        var invalidSchedule = Schedule with { Type = ScheduleType.Recurrence, Interval = RecurrenceInterval.Daily, Every = 0 };
        var expected = RuleValidator.Validate(invalidTime, invalidSchedule);
        var actual = TemporalValidator.ValidateCreate(23, invalidTime, invalidSchedule, Zone, 1440, Start);
        Assert.Equal(expected.Select(error => (error.Field, error.Code, error.Message)),
            actual.Errors.Select(error => (error.Field, error.Code, error.Message)));
        Assert.Equal(1, actual.Errors.Single(error => error.Code == "every_min_1").Meta!["minimum"]);

        var emptySchedule = Schedule with
        {
            Type = ScheduleType.Recurrence, Interval = RecurrenceInterval.Weekly, Every = 1,
            Weekdays = new HashSet<IsoDayOfWeek> { IsoDayOfWeek.Wednesday }
        };
        Assert.Contains(TemporalValidator.ValidateCreate(23, Time, emptySchedule, Zone, 0, Start).Errors,
            error => error.Code == "expands_to_nothing");
    }

    [Fact]
    public void Missing_inputs_are_structured_not_silent_fallbacks()
    {
        var result = TemporalValidator.ValidateCreate(23, null, null, null, 0, Start);
        Assert.Equal(
            ["time.start:required", "time.end:required", "schedule:required", "zone:required"],
            result.Errors.Select(error => $"{error.Field}:{error.Code}"));
        Assert.Equal(2, OccurrenceClock.Resolve(Date, new AppointmentTime(null, new LocalTime(15, 0)), null).Errors.Count);
        Assert.Contains(TemporalValidator.ValidateNewlyReserved(23, null, 0, Start).Errors,
            error => error.Field == "occurrences" && error.Code == "required");
        Assert.Contains(TemporalValidator.ValidateNewlyReserved(23, [null!], 0, Start).Errors,
            error => error.Field == "occurrences" && error.Code == "required");
        Assert.Equal("required", Assert.Single(ReferenceNumberFormat.Format(Start, null, 1).Errors).Code);
        Assert.Throws<ArgumentNullException>(() => OwnerCalendar.Today(Start, null!));
        Assert.Throws<ArgumentNullException>(() => OccurrenceClock.Start(Date, new LocalTime(14, 0), null!));
    }

    [Fact]
    public void Negative_deadlines_are_invalid_even_for_empty_reservations()
    {
        Assert.Equal("deadline_negative", Assert.Single(DeadlineCalculator.Deadline(Start, -1).Errors).Code);
        Assert.Equal("deadline_negative", Assert.Single(TemporalValidator.ValidateNewlyReserved(23, [], -1, Start).Errors).Code);
        Assert.Contains(TemporalValidator.ValidateCreate(23, Time, Schedule, Zone, -1, Start).Errors,
            error => error.Code == "deadline_negative");
    }

    [Fact]
    public void Malformed_new_reservation_times_are_not_accepted()
    {
        var invalid = new Occurrence(Date, new LocalTime(15, 0), new LocalTime(14, 0),
            Start, Start + Duration.FromHours(1), false);
        Assert.Contains(TemporalValidator.ValidateNewlyReserved(23, [invalid], 0, Start - Duration.FromHours(1)).Errors,
            error => error.Field == "time.end" && error.Code == "crosses_midnight");
    }

    [Fact]
    public void Out_of_range_local_resolution_returns_a_structured_error()
    {
        var result = OccurrenceClock.Resolve(LocalDate.MinIsoValue,
            new AppointmentTime(new LocalTime(0, 0), new LocalTime(1, 0)),
            OccurrenceClock.ResolveZone("Asia/Ho_Chi_Minh").Value);
        Assert.Equal("date_out_of_range", Assert.Single(result.Errors).Code);
    }

    [Fact]
    public void Deadline_underflow_is_a_structured_error()
    {
        Assert.Equal("deadline_out_of_range",
            Assert.Single(DeadlineCalculator.Deadline(Instant.MinValue, 1).Errors).Code);
        var occurrence = new Occurrence(Date, Time.Start!.Value, Time.End!.Value, Instant.MinValue, Start, false);
        Assert.Contains(TemporalValidator.ValidateNewlyReserved(23, [occurrence], 1, Start).Errors,
            error => error.Code == "deadline_out_of_range");
    }

    [Fact]
    public void Decimal_overflow_is_a_structured_error()
    {
        Assert.Equal("amount_out_of_range", Assert.Single(
            PriceCalculator.OccurrencePrice(decimal.MaxValue, new LocalTime(1, 0), new LocalTime(23, 0)).Errors).Code);
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("ar-SA")]
    public void Reference_format_is_invariant_and_stateless(string cultureName)
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(cultureName);
            Assert.Equal("BK2026111700001", ReferenceNumberFormat.Format(Date, 1).Value);
            Assert.Equal("BK2026111700002", ReferenceNumberFormat.Format(Date, 2).Value);
            Assert.Equal("BK2026111700001", ReferenceNumberFormat.Format(Date, 1).Value);
            Assert.Equal("BK0001010100001", ReferenceNumberFormat.Format(new LocalDate(1, 1, 1), 1).Value);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Fact]
    public void Reference_date_must_fit_the_fixed_ISO_format()
    {
        Assert.Equal("reference_date_range", Assert.Single(
            ReferenceNumberFormat.Format(new LocalDate(0, 1, 1), 1).Errors).Code);
        Assert.Equal("reference_date_range", Assert.Single(
            ReferenceNumberFormat.Format(new LocalDate(1448, 1, 1, CalendarSystem.IslamicBcl), 1).Errors).Code);
    }

    [Fact]
    public void Independent_DST_resolution_is_shared_with_expansion_and_effective_cutoff()
    {
        var zone = OccurrenceClock.ResolveZone("America/New_York").Value;
        var date = new LocalDate(2027, 3, 14);
        var time = new AppointmentTime(new LocalTime(2, 30), new LocalTime(4, 0));
        var resolved = OccurrenceClock.Resolve(date, time, zone).Value;
        var state = new BookingState(
            1, 23, "BK2027030100001", null, BookingStatus.Active, zone, time,
            Schedule with { PeriodStart = date, PeriodEnd = date }, new HashSet<LocalDate>(), [],
            resolved.StartUtc, null, new BookingTermsSnapshot(10m, "USD",
                new RuleSetSnapshot(1, 1440, RefundMode.NoRefund, 0, 0)), null);
        Assert.Equal(InstantPattern.ExtendedIso.Parse("2027-03-14T07:30:00Z").Value, resolved.StartUtc);
        Assert.Equal(resolved, Assert.Single(Expander.Occurrences(state).Value));
        Assert.Empty(Expander.Generated(state with { EffectiveFrom = resolved.StartUtc + Duration.FromNanoseconds(1) }).Value);
    }
}
