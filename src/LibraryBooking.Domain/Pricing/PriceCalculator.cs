using LibraryBooking.Domain.Common;
using LibraryBooking.Domain.Scheduling;
using NodaTime;

namespace LibraryBooking.Domain.Pricing;

public static class PriceCalculator
{
    public static Result<decimal> OccurrencePrice(decimal hourly, LocalTime start, LocalTime end) =>
        OccurrencePrice(hourly, new AppointmentTime(start, end));

    public static Result<decimal> OccurrencePrice(decimal hourly, AppointmentTime? time)
    {
        var errors = RuleValidator.ValidateTimeStructure(time).ToList();
        if (hourly < 0)
        {
            errors.Add(new ValidationError("negative_price", "hourlyPrice", "The hourly price cannot be negative."));
        }

        if (errors.Count > 0)
        {
            return Result<decimal>.Failure(errors);
        }

        // Booked wall-clock minutes, deliberately independent of DST elapsed duration.
        var minutes = (time!.End!.Value.TickOfDay - time.Start!.Value.TickOfDay) /
            (decimal)NodaConstants.TicksPerMinute;
        return Round(() => hourly * minutes / 60m);
    }

    public static Result<decimal> RefundAmount(decimal charge, int percent)
    {
        var errors = new List<ValidationError>();
        if (charge < 0)
        {
            errors.Add(new ValidationError("negative_price", "chargeAmount", "The charge cannot be negative."));
        }

        if (percent is < 0 or > 100)
        {
            errors.Add(new ValidationError("percent_range", "refundPercent", "The refund percent must be between 0 and 100."));
        }

        return errors.Count > 0
            ? Result<decimal>.Failure(errors)
            : Round(() => charge * percent / 100m);
    }

    private static Result<decimal> Round(Func<decimal> calculate)
    {
        try
        {
            return Result<decimal>.Success(Math.Round(calculate(), 2, MidpointRounding.AwayFromZero));
        }
        catch (OverflowException)
        {
            return Result<decimal>.Failure(
                [new ValidationError("amount_out_of_range", "amount", "The calculated amount exceeds the decimal range.")]);
        }
    }
}
