using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Toolshed.Api.Infrastructure;

/// <summary>Shared JSON serializer settings for every response body.</summary>
public static class Json
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
}

/// <summary>Wire formats for dates and timestamps (GEN-4).</summary>
public static class Wire
{
    public static string Timestamp(DateTimeOffset value) =>
        value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    public static string Date(DateOnly value) => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
