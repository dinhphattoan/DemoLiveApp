using LibraryBooking.Domain.Common;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using NodaTime.Text;

namespace LibraryBooking.Api.Services;

internal static class QueryValidation
{
    internal static void Fail(string field, string code) =>
        throw new BookingValidationException([new ValidationError(code, field, code)]);

    internal static void Paging(int skip, int take)
    {
        if (skip < 0) Fail("skip", "out_of_range");
        if (take is < 1 or > 100) Fail("take", "out_of_range");
    }

    internal static async Task Ids(int[] values, IQueryable<int> known, string field, CancellationToken token)
    {
        var ids = values.Distinct().ToArray();
        if (ids.Any(id => id <= 0)) Fail(field, "out_of_range");
        if (ids.Length != 0 && await known.CountAsync(id => ids.Contains(id), token) != ids.Length)
            Fail(field, "not_found");
    }

    internal static LocalDate? Date(string? text, string field)
    {
        if (text is null) return null;
        var parsed = LocalDatePattern.Iso.Parse(text);
        if (!parsed.Success) Fail(field, "invalid_date");
        return parsed.Value;
    }
}
