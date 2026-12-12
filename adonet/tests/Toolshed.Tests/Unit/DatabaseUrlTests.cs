using Npgsql;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Tests.Unit;

public class DatabaseUrlTests
{
    [Fact]
    public void OPS2_parses_libpq_uri_with_encoded_password()
    {
        var cs = new NpgsqlConnectionStringBuilder(
            DatabaseUrl.ToConnectionString("postgresql://u%40x:p%3Aw%2F@db.host:5432/toolshed", 80));

        Assert.Equal(("u@x", "p:w/", "db.host", 5432, "toolshed", 80),
            (cs.Username, cs.Password, cs.Host, cs.Port, cs.Database, cs.MaxPoolSize));
    }

    [Fact]
    public void OPS2_defaults_port_5432_when_absent()
    {
        var cs = new NpgsqlConnectionStringBuilder(DatabaseUrl.ToConnectionString("postgresql://u:p@h/d", 10));

        Assert.Equal(5432, cs.Port);
    }
}
