using LibraryBooking.Domain.Contracts;
using LibraryBooking.Domain.Scheduling;
using NodaTime;

namespace LibraryBooking.Domain.Tests.Scheduling;

public sealed class RuleValidatorTests
{
    private static readonly LocalDate Date = new(2026, 11, 17);
    private static readonly AppointmentTime ValidTime = new(new LocalTime(14, 0), new LocalTime(15, 0));

    [Fact]
    public void Valid_single_date_schedule_has_no_errors()
    {
        var errors = RuleValidator.Validate(ValidTime, SingleDate(Date, Date));

        Assert.Empty(errors);
    }

    [Theory]
    [InlineData(RecurrenceInterval.Daily)]
    [InlineData(RecurrenceInterval.Weekly)]
    [InlineData(RecurrenceInterval.Monthly)]
    public void Valid_recurrence_schedules_have_no_errors(RecurrenceInterval interval)
    {
        var rule = Recurrence(interval);

        Assert.Empty(RuleValidator.Validate(ValidTime, rule));
    }

    [Fact]
    public void Booking_status_contract_contains_only_resolved_lifecycle_values()
    {
        Assert.Equal(
            new[] { BookingStatus.Active, BookingStatus.Cancelled, BookingStatus.Returned },
            Enum.GetValues<BookingStatus>());
    }

    [Fact]
    public void Missing_time_values_are_reported_individually()
    {
        var errors = RuleValidator.Validate(new AppointmentTime(null, null), SingleDate(Date, Date));

        Assert.Equal(
            new[] { "time.start", "time.end" },
            errors.Select(error => error.Field));
        Assert.All(errors, error => Assert.Equal("required", error.Code));
    }

    [Fact]
    public void Missing_time_and_schedule_are_representable_and_reported()
    {
        var errors = RuleValidator.Validate(null, null);

        Assert.Equal(3, errors.Count);
        Assert.Equal(2, errors.Count(error => error.Field.StartsWith("time.", StringComparison.Ordinal)));
        Assert.Contains(errors, error => error.Field == "schedule" && error.Code == "required");
    }

    [Fact]
    public void Equal_start_and_end_is_rejected()
    {
        var errors = RuleValidator.Validate(
            new AppointmentTime(new LocalTime(14, 0), new LocalTime(14, 0)),
            SingleDate(Date, Date));

        Assert.Contains(errors, error => error.Code == "start_not_before_end" && error.Field == "time.start");
    }

    [Fact]
    public void Overnight_appointment_is_rejected()
    {
        var errors = RuleValidator.Validate(
            new AppointmentTime(new LocalTime(23, 0), new LocalTime(1, 0)),
            SingleDate(Date, Date));

        Assert.Contains(errors, error => error.Code == "crosses_midnight" && error.Field == "time.end");
    }

    [Fact]
    public void Midnight_end_is_rejected()
    {
        var errors = RuleValidator.Validate(
            new AppointmentTime(new LocalTime(23, 0), LocalTime.Midnight),
            SingleDate(Date, Date));

        Assert.Contains(errors, error => error.Code == "end_midnight_not_allowed");
        Assert.Contains(errors, error => error.Code == "crosses_midnight");
    }

    [Fact]
    public void Inverted_period_is_rejected()
    {
        var errors = RuleValidator.Validate(ValidTime, SingleDate(Date.PlusDays(1), Date));

        Assert.Contains(errors, error => error.Code == "period_inverted" && error.Field == "period.start");
    }

    [Fact]
    public void Single_date_with_unequal_period_bounds_is_rejected()
    {
        var errors = RuleValidator.Validate(ValidTime, SingleDate(Date, Date.PlusDays(1)));

        Assert.Contains(errors, error => error.Code == "single_date_period");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Recurrence_every_less_than_one_is_rejected(int every)
    {
        var errors = RuleValidator.Validate(ValidTime, Recurrence(RecurrenceInterval.Daily, every: every));

        Assert.Contains(errors, error =>
            error.Code == "every_min_1" &&
            error.Field == "schedule.every" &&
            Equals(error.Meta?["minimum"], 1));
    }

    [Fact]
    public void Missing_recurrence_fields_are_rejected()
    {
        var rule = new ScheduleRule(
            ScheduleType.Recurrence,
            Date,
            Date.PlusDays(1),
            null,
            null,
            null,
            null);

        var errors = RuleValidator.Validate(ValidTime, rule);

        Assert.Contains(errors, error => error.Field == "schedule.interval" && error.Code == "required");
        Assert.Contains(errors, error => error.Field == "schedule.every" && error.Code == "required");
    }

    [Fact]
    public void Unknown_schedule_discriminator_is_rejected_without_throwing()
    {
        var rule = Recurrence(RecurrenceInterval.Daily) with { Type = (ScheduleType)99 };

        var errors = RuleValidator.Validate(ValidTime, rule);

        Assert.Contains(errors, error => error.Field == "schedule.type" && error.Code == "invalid_schedule_type");
    }

    [Fact]
    public void Unknown_recurrence_discriminator_is_rejected_without_throwing()
    {
        var rule = Recurrence((RecurrenceInterval)99);

        var errors = RuleValidator.Validate(ValidTime, rule);

        Assert.Contains(errors, error =>
            error.Field == "schedule.interval" && error.Code == "invalid_recurrence_interval");
    }

    [Fact]
    public void Weekly_schedule_requires_at_least_one_weekday()
    {
        var errors = RuleValidator.Validate(
            ValidTime,
            Recurrence(RecurrenceInterval.Weekly) with { Weekdays = new HashSet<IsoDayOfWeek>() });

        Assert.Contains(errors, error =>
            error.Field == "schedule.weekdays" && error.Code == "weekday_required");
    }

    [Fact]
    public void Weekly_schedule_rejects_unknown_weekday_values()
    {
        var errors = RuleValidator.Validate(
            ValidTime,
            Recurrence(RecurrenceInterval.Weekly) with
            {
                Weekdays = new HashSet<IsoDayOfWeek> { IsoDayOfWeek.Monday, (IsoDayOfWeek)8 }
            });

        Assert.Contains(errors, error =>
            error.Field == "schedule.weekdays" && error.Code == "weekday_invalid");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(32)]
    public void Monthly_schedule_rejects_day_outside_one_through_thirty_one(int dayOfMonth)
    {
        var errors = RuleValidator.Validate(
            ValidTime,
            Recurrence(RecurrenceInterval.Monthly) with { DayOfMonth = dayOfMonth });

        Assert.Contains(errors, error =>
            error.Field == "schedule.dayOfMonth" &&
            error.Code == "day_of_month_range" &&
            Equals(error.Meta?["minimum"], 1) &&
            Equals(error.Meta?["maximum"], 31));
    }

    [Fact]
    public void Monthly_schedule_requires_day_of_month()
    {
        var errors = RuleValidator.Validate(
            ValidTime,
            Recurrence(RecurrenceInterval.Monthly) with { DayOfMonth = null });

        Assert.Contains(errors, error =>
            error.Field == "schedule.dayOfMonth" && error.Code == "required");
    }

    [Fact]
    public void Validator_aggregates_independent_errors()
    {
        var rule = Recurrence(RecurrenceInterval.Weekly, every: 0) with
        {
            Type = (ScheduleType)99,
            PeriodStart = Date.PlusDays(1),
            PeriodEnd = Date
        };
        var time = new AppointmentTime(new LocalTime(15, 0), new LocalTime(14, 0));

        var errors = RuleValidator.Validate(time, rule);

        Assert.Contains(errors, error => error.Code == "crosses_midnight");
        Assert.Contains(errors, error => error.Code == "period_inverted");
        Assert.Contains(errors, error => error.Code == "invalid_schedule_type");
    }

    [Fact]
    public void Occurrence_outcome_retains_return_and_split_metadata()
    {
        var outcome = new OccurrenceOutcome(
            Date,
            Frozen: false,
            new LocalTime(14, 0),
            new LocalTime(15, 0),
            Instant.FromUtc(2026, 11, 17, 7, 0),
            Instant.FromUtc(2026, 11, 17, 8, 0),
            ChargedAt: Instant.FromUtc(2026, 11, 16, 8, 0),
            ChargeAmount: 12.50m,
            ChargeLedgerEntryId: 31,
            CancelledAt: null,
            Cancellation: null,
            RefundAmount: null,
            ReturnedAt: Instant.FromUtc(2026, 11, 17, 8, 0),
            MovedToBookingId: 42,
            MovedAt: Instant.FromUtc(2026, 11, 16, 9, 0));

        Assert.Equal(Instant.FromUtc(2026, 11, 17, 8, 0), outcome.ReturnedAt);
        Assert.Equal(42, outcome.MovedToBookingId);
        Assert.NotNull(outcome.MovedAt);
    }

    [Fact]
    public void Booking_state_retains_split_parent_id()
    {
        var state = new BookingState(
            42,
            7,
            "BK2026111700001",
            "Owner",
            BookingStatus.Active,
            DateTimeZone.Utc,
            ValidTime,
            SingleDate(Date, Date),
            new HashSet<LocalDate>(),
            Array.Empty<OccurrenceOutcome>(),
            null,
            null,
            new BookingTermsSnapshot(
                12.50m,
                "USD",
                new RuleSetSnapshot(1, 60, RefundMode.RefundOnCancellation, 50, 24)),
            SplitFromBookingId: 12);

        Assert.Equal(12, state.SplitFromBookingId);
        Assert.Equal(1, state.Terms.Rules.Version);
    }

    private static ScheduleRule SingleDate(LocalDate start, LocalDate end) =>
        new(ScheduleType.SingleDate, start, end, null, null, null, null);

    private static ScheduleRule Recurrence(
        RecurrenceInterval interval,
        int? every = 1) =>
        new(
            ScheduleType.Recurrence,
            Date,
            Date.PlusDays(7),
            interval,
            every,
            interval == RecurrenceInterval.Weekly
                ? new HashSet<IsoDayOfWeek> { IsoDayOfWeek.Tuesday }
                : null,
            interval == RecurrenceInterval.Monthly ? 17 : null);
}
