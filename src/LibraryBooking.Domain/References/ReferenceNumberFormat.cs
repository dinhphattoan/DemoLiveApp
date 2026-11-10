using System.Globalization;
using LibraryBooking.Domain.Common;
using LibraryBooking.Domain.Time;
using NodaTime;
using NodaTime.Text;

namespace LibraryBooking.Domain.References;

public static class ReferenceNumberFormat
{
    private static readonly LocalDatePattern DatePattern = LocalDatePattern.CreateWithInvariantCulture("yyyyMMdd");

    public static Result<string> Format(Instant now, DateTimeZone? zone, int counter) =>
        zone is null
            ? Result<string>.Failure(
                [new ValidationError("required", "zone", "The booking owner time zone is required.")])
            : Format(OwnerCalendar.Today(now, zone), counter);

    public static Result<string> Format(LocalDate ownerDate, int counter)
    {
        var errors = new List<ValidationError>();
        if (counter < 1)
        {
            errors.Add(new ValidationError("counter_min_1", "counter", "The daily counter must start at one."));
        }
        else if (counter > 99999)
        {
            errors.Add(new ValidationError("sequence_exhausted", "counter", "The daily reference sequence is exhausted."));
        }

        if (ownerDate.Calendar != CalendarSystem.Iso || ownerDate.Year is < 1 or > 9999)
        {
            errors.Add(new ValidationError("reference_date_range", "date", "A reference requires an ISO date in years 0001 through 9999."));
        }

        return errors.Count > 0
            ? Result<string>.Failure(errors)
            : Result<string>.Success("BK" + DatePattern.Format(ownerDate) + counter.ToString("D5", CultureInfo.InvariantCulture));
    }
}
