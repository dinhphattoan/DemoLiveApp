using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using NodaTime;
using NodaTime.Serialization.SystemTextJson;

namespace LibraryBooking.Infrastructure.Persistence;

internal static class PersistenceJson
{
    private static readonly JsonSerializerOptions Options = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.ConfigureForNodaTime(DateTimeZoneProviders.Tzdb);
        options.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false));
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }

    private static string Write<T>(List<T> value) => JsonSerializer.Serialize(value, Options);
    private static List<T> Read<T>(string value) =>
        JsonSerializer.Deserialize<List<T>>(value, Options)
        ?? throw new JsonException("A persisted JSON collection cannot be null.");

    internal static void Collection<T>(PropertyBuilder<List<T>> property)
    {
        property.HasColumnType("jsonb").HasConversion(
            new ValueConverter<List<T>, string>(value => Write(value), value => Read<T>(value)));
        // A deep snapshot detects in-place Add/Remove and replacement of outcome records.
        property.Metadata.SetValueComparer(new ValueComparer<List<T>>(
            (left, right) => Write(left!) == Write(right!),
            value => Write(value).GetHashCode(),
            value => Read<T>(Write(value))));
    }

    private static string WriteDates(List<LocalDate> dates) =>
        Write(dates.Distinct().Order().ToList());

    internal static void RemovedDates(PropertyBuilder<List<LocalDate>> property)
    {
        property.HasColumnType("jsonb").HasConversion(
            new ValueConverter<List<LocalDate>, string>(
                value => WriteDates(value), value => Read<LocalDate>(value)));
        property.Metadata.SetValueComparer(new ValueComparer<List<LocalDate>>(
            (left, right) => WriteDates(left!) == WriteDates(right!),
            value => WriteDates(value).GetHashCode(),
            value => Read<LocalDate>(WriteDates(value))));
    }
}
