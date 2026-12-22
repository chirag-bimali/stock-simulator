using Npgsql;
using NpgsqlTypes;

namespace StockExchange.HgenPromotion;

internal static class Db
{
    public static NpgsqlParameter Add(NpgsqlCommand cmd, string name, NpgsqlDbType type)
    {
        var parameter = new NpgsqlParameter(name, type);
        cmd.Parameters.Add(parameter);
        return parameter;
    }

    public static object Value(object? value) => value ?? DBNull.Value;

    public static async Task ExecuteAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string sql,
        CancellationToken token)
    {
        await using var cmd = new NpgsqlCommand(sql, connection, transaction);
        await cmd.ExecuteNonQueryAsync(token);
    }

    public static async Task<long> LongAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string sql,
        CancellationToken token, Action<NpgsqlCommand>? bind = null)
    {
        await using var cmd = new NpgsqlCommand(sql, connection, transaction);
        bind?.Invoke(cmd);
        var result = await cmd.ExecuteScalarAsync(token);
        if (result is null or DBNull) return 0;
        return Convert.ToInt64(result);
    }

    public static async Task<decimal> DecimalAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string sql,
        CancellationToken token, Action<NpgsqlCommand>? bind = null)
    {
        await using var cmd = new NpgsqlCommand(sql, connection, transaction);
        bind?.Invoke(cmd);
        var result = await cmd.ExecuteScalarAsync(token);
        if (result is null or DBNull) return 0m;
        return Convert.ToDecimal(result);
    }

    public static async Task<string?> StringAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string sql,
        CancellationToken token, Action<NpgsqlCommand>? bind = null)
    {
        await using var cmd = new NpgsqlCommand(sql, connection, transaction);
        bind?.Invoke(cmd);
        var result = await cmd.ExecuteScalarAsync(token);
        return result is null or DBNull ? null : Convert.ToString(result);
    }
}
