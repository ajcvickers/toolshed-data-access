using Npgsql;

namespace Toolshed.Api.Infrastructure;

/// <summary>Converts the libpq URI in DATABASE_URL into an Npgsql connection string.</summary>
public static class DatabaseUrl
{
    /// <summary>The pool limit stays under the 90 connections the run contract guarantees.</summary>
    public const int MaxPoolSize = 80;

    public static string ToConnectionString(string uri)
    {
        var parsed = new Uri(uri);
        var userInfo = parsed.UserInfo.Split(':', 2);
        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = parsed.Host,
            Port = parsed.Port > 0 ? parsed.Port : 5432,
            Username = Uri.UnescapeDataString(userInfo[0]),
            Password = userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : null,
            Database = Uri.UnescapeDataString(parsed.AbsolutePath.TrimStart('/')),
            MaxPoolSize = MaxPoolSize,
            Timezone = "UTC",
        };
        return builder.ConnectionString;
    }
}
