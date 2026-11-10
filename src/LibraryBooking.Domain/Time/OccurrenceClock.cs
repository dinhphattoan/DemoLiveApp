using LibraryBooking.Domain.Common;
using LibraryBooking.Domain.Scheduling;
using NodaTime;
using NodaTime.TimeZones;

namespace LibraryBooking.Domain.Time;

public static class OccurrenceClock
{
    public static Result<DateTimeZone> ResolveZone(string? timeZoneId)
    {
        if (string.IsNullOrWhiteSpace(timeZoneId))
        {
            return Result<DateTimeZone>.Failure(
                [new ValidationError("required", "timeZoneId", "The owner IANA time-zone ID is required.")]);
        }

        var zone = DateTimeZoneProviders.Tzdb.GetZoneOrNull(timeZoneId);
        return zone is null
            ? Result<DateTimeZone>.Failure(
                [new ValidationError("invalid_time_zone", "timeZoneId", "The time-zone ID is not in TZDB.")])
            : Result<DateTimeZone>.Success(zone);
    }

    public static Instant Start(LocalDate date, LocalTime time, DateTimeZone zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        return zone.ResolveLocal(date.At(time), Resolvers.LenientResolver).ToInstant();
    }

    public static Instant End(LocalDate date, LocalTime time, DateTimeZone zone) => Start(date, time, zone);

    public static Result<Occurrence> Resolve(LocalDate date, AppointmentTime? time, DateTimeZone? zone)
    {
        var errors = RuleValidator.ValidateTimeStructure(time).ToList();
        if (zone is null)
        {
            errors.Add(new ValidationError("required", "zone", "The booking owner time zone is required."));
        }

        if (errors.Count > 0)
        {
            return Result<Occurrence>.Failure(errors);
        }

        try
        {
            var start = time!.Start!.Value;
            var end = time.End!.Value;
            return Result<Occurrence>.Success(new Occurrence(
                date, start, end, Start(date, start, zone!), End(date, end, zone!), Frozen: false));
        }
        catch (Exception exception) when (exception is ArgumentOutOfRangeException or OverflowException)
        {
            return Result<Occurrence>.Failure(
                [new ValidationError("date_out_of_range", "date", "The appointment instant is outside the supported range.")]);
        }
    }
}
