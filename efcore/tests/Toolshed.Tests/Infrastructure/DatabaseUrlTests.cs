using Npgsql;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Tests.Infrastructure;

public class DatabaseUrlTests
{
    [Fact]
    public void Parses_libpq_uri()
    {
        var cs = new NpgsqlConnectionStringBuilder(
            DatabaseUrl.ToConnectionString("postgresql://u%40x:p%3Ass@db:5433/tool"));

        Assert.Equal("u@x", cs.Username);
        Assert.Equal("p:ss", cs.Password);
        Assert.Equal("db", cs.Host);
        Assert.Equal(5433, cs.Port);
        Assert.Equal("tool", cs.Database);
        Assert.Equal(80, cs.MaxPoolSize);
        Assert.Equal("UTC", cs.Timezone);
    }

    [Fact]
    public void Port_defaults_to_5432()
    {
        var cs = new NpgsqlConnectionStringBuilder(DatabaseUrl.ToConnectionString("postgresql://u:p@db/tool"));
        Assert.Equal(5432, cs.Port);
    }
}
