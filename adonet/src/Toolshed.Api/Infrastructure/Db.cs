using Npgsql;

namespace Toolshed.Api.Infrastructure;

/// <summary>Small conveniences over raw Npgsql commands. SQL stays hand-written at the call site.</summary>
public static class Db
{
    /// <summary>Creates a command with named parameters (<c>@name</c>); null values become SQL NULL.</summary>
    public static NpgsqlCommand Sql(
        this NpgsqlConnection connection, string sql, NpgsqlTransaction? tx = null, params (string Name, object? Value)[] args)
    {
        var command = new NpgsqlCommand(sql, connection, tx);
        foreach (var (name, value) in args)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }

    public static async Task<int> ExecAsync(
        this NpgsqlConnection connection, string sql, NpgsqlTransaction? tx = null, params (string Name, object? Value)[] args)
    {
        await using var command = connection.Sql(sql, tx, args);
        return await command.ExecuteNonQueryAsync();
    }

    public static async Task<T?> ScalarAsync<T>(
        this NpgsqlConnection connection, string sql, NpgsqlTransaction? tx = null, params (string Name, object? Value)[] args)
    {
        await using var command = connection.Sql(sql, tx, args);
        var value = await command.ExecuteScalarAsync();
        return value is null or DBNull ? default : (T)value;
    }

    /// <summary>
    /// Begins a read-only <c>REPEATABLE READ</c> transaction, so that every query of a response that needs several
    /// sees the same snapshot (for example a statement's opening balance and its entries).
    /// </summary>
    public static async Task<NpgsqlTransaction> BeginSnapshotAsync(this NpgsqlConnection connection)
    {
        var tx = await connection.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead);
        await connection.ExecAsync("SET TRANSACTION READ ONLY", tx);
        return tx;
    }

    public static bool IsUniqueViolation(Exception exception, string? constraint = null) =>
        exception is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } pg
        && (constraint is null || pg.ConstraintName == constraint);

    public static bool IsDeadlock(Exception exception) =>
        exception is PostgresException { SqlState: PostgresErrorCodes.DeadlockDetected };

    /// <summary>Reads a nullable column.</summary>
    public static T? Get<T>(this NpgsqlDataReader reader, string column)
    {
        var ordinal = reader.GetOrdinal(column);
        return reader.IsDBNull(ordinal) ? default : reader.GetFieldValue<T>(ordinal);
    }
}
