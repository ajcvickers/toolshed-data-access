using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Toolshed.Api.Infrastructure;

/// <summary>Response serialization settings (GEN-2, GEN-4, GEN-15).</summary>
public static class Json
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Converters = { new TimestampConverter() },
    };

    /// <summary>Writes timestamps as <c>yyyy-MM-ddTHH:mm:ssZ</c>, in UTC, without fractions.</summary>
    private sealed class TimestampConverter : JsonConverter<DateTimeOffset>
    {
        public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            DateTimeOffset.Parse(reader.GetString()!, CultureInfo.InvariantCulture);

        public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
    }
}
