using System.Data;
using Dapper;

namespace Toolshed.Infrastructure.Database;

/// <summary>Process-wide Dapper settings, applied once at startup.</summary>
public static class DapperConfiguration
{
    public static void Apply()
    {
        // snake_case columns map to PascalCase properties.
        DefaultTypeMap.MatchNamesWithUnderscores = true;
        // Calendar dates (GEN-4) are DateOnly in C# and `date` in PostgreSQL.
        SqlMapper.AddTypeHandler(new DateOnlyHandler());
    }

    private sealed class DateOnlyHandler : SqlMapper.TypeHandler<DateOnly>
    {
        public override void SetValue(IDbDataParameter parameter, DateOnly value)
        {
            parameter.DbType = DbType.Date;
            parameter.Value = value;
        }

        public override DateOnly Parse(object value) => value switch
        {
            DateOnly date => date,
            DateTime dateTime => DateOnly.FromDateTime(dateTime),
            _ => throw new InvalidCastException($"Cannot read {value.GetType()} as a date."),
        };
    }
}
