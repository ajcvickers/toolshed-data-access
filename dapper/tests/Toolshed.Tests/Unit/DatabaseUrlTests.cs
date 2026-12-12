using Npgsql;
using Toolshed.Infrastructure.Database;

namespace Toolshed.Tests.Unit;

public class DatabaseUrlTests
{
    [Fact]
    public void Converts_libpq_uri_with_percent_encoded_credentials()
    {
        var builder = new NpgsqlConnectionStringBuilder(
            DatabaseUrl.ToConnectionString("postgresql://u%40x:p%3Aw@db:5432/toolshed"));

        Assert.Equal("db", builder.Host);
        Assert.Equal(5432, builder.Port);
        Assert.Equal("u@x", builder.Username);
        Assert.Equal("p:w", builder.Password);
        Assert.Equal("toolshed", builder.Database);
    }

    [Fact]
    public void Pool_is_large_enough_for_64_concurrent_requests_and_within_the_90_connection_limit()
    {
        var builder = new NpgsqlConnectionStringBuilder(DatabaseUrl.ToConnectionString("postgresql://u:p@db:5432/toolshed"));

        Assert.Equal(80, builder.MaxPoolSize);
    }

    [Fact]
    public void Missing_port_defaults_to_5432()
    {
        var builder = new NpgsqlConnectionStringBuilder(DatabaseUrl.ToConnectionString("postgresql://u:p@db/toolshed"));

        Assert.Equal(5432, builder.Port);
    }

    [Fact]
    public void Accepts_the_postgres_scheme()
    {
        var builder = new NpgsqlConnectionStringBuilder(DatabaseUrl.ToConnectionString("postgres://u:p@db:6543/other"));

        Assert.Equal(6543, builder.Port);
        Assert.Equal("other", builder.Database);
    }
}
