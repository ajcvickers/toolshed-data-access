using Npgsql;

namespace Toolshed.Infrastructure.Database;

/// <summary>Converts the run contract's libpq URI (<c>postgresql://user:password@host:5432/database</c>) for Npgsql.</summary>
public static class DatabaseUrl
{
    /// <summary>
    /// Room for the 64 concurrent requests of run contract §7 plus startup and background work, within the 90 connections
    /// available to the role (§4).
    /// </summary>
    private const int MaxPoolSize = 80;

    public static string ToConnectionString(string url)
    {
        var uri = new Uri(url);
        if (uri.Scheme is not ("postgresql" or "postgres"))
        {
            throw new FormatException($"DATABASE_URL must be a postgresql:// URI, not '{uri.Scheme}://'.");
        }

        var userInfo = uri.UserInfo.Split(':', 2);
        return new NpgsqlConnectionStringBuilder
        {
            Host = uri.Host,
            Port = uri.Port > 0 ? uri.Port : 5432,
            Username = Uri.UnescapeDataString(userInfo[0]),
            Password = userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : null,
            Database = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/')),
            MaxPoolSize = MaxPoolSize,
        }.ConnectionString;
    }
}
