using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Toolshed.Api.Data;

public static class DbErrors
{
    public static bool IsUniqueViolation(DbUpdateException exception, string constraintName) =>
        exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } postgres
        && postgres.ConstraintName == constraintName;
}
