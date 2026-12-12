using Npgsql;

namespace Toolshed.Api.Infrastructure;

/// <summary>Converts the run contract's libpq URI (<c>postgresql://user:pass@host:port/db</c>) for Npgsql.</summary>
public static class DatabaseUrl
{
    public static string ToConnectionString(string url, int maxPoolSize)
    {
        var uri = new Uri(url);
        var userInfo = uri.UserInfo.Split(':', 2);

        return new NpgsqlConnectionStringBuilder
        {
            Host = uri.Host,
            Port = uri.IsDefaultPort || uri.Port <= 0 ? 5432 : uri.Port,
            Database = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/')),
            Username = Uri.UnescapeDataString(userInfo[0]),
            Password = userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : null,
            SslMode = SslMode.Disable,
            MaxPoolSize = maxPoolSize,
        }.ConnectionString;
    }
}
