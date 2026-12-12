using System.Text.RegularExpressions;
using Toolshed.Api.Features.Ledger;
using Toolshed.Api.Features.Loans;
using Toolshed.Api.Features.Reservations;
using Toolshed.Api.Features.Tools;
using Toolshed.Api.Infrastructure;
using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Ops;

/// <summary>The CHECK constraints in the schema list exactly the values the code uses, so neither can drift.</summary>
public class SchemaConstantsTests(ApiFixture fixture) : ApiTestBase(fixture)
{
    public static TheoryData<string, string, string[]> Columns => new()
    {
        { "members", "role", Roles.All },
        { "members", "status", MemberStatuses.All },
        { "tools", "category", Categories.All },
        { "tools", "condition", Conditions.All },
        { "reservations", "status", ReservationStatuses.All },
        { "loans", "status", LoanStatuses.All },
        { "loans", "deposit_status", DepositStatuses.All },
        { "loans", "return_condition", Conditions.All },
        { "ledger_entries", "type", LedgerTypes.All },
    };

    [Theory]
    [MemberData(nameof(Columns))]
    public async Task Check_constraint_values_match_the_code(string table, string column, string[] values)
    {
        var definition = (string)(await Fixture.ScalarAsync("""
            SELECT pg_get_constraintdef(c.oid)
            FROM pg_constraint c
            JOIN pg_attribute a ON a.attrelid = c.conrelid AND a.attnum = ANY (c.conkey)
            WHERE c.contype = 'c' AND c.conrelid = @table::regclass AND a.attname = @column
            """, ("table", table), ("column", column)))!;

        var allowed = Regex.Matches(definition, @"'([^']*)'::text").Select(m => m.Groups[1].Value);

        Assert.Equal(values.Order(StringComparer.Ordinal), allowed.Order(StringComparer.Ordinal));
    }
}
