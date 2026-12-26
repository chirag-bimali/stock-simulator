using Npgsql;

namespace StockExchange.Api.ManagedCompose;

public enum ManagedDatabaseMode
{
    InitializeFresh,
    VerifyImport,
    Serve
}

/// <summary>Explicit settings required for the fail-closed managed Compose lifecycle.</summary>
public sealed record ManagedDatabaseSettings(
    ManagedDatabaseMode Mode,
    Guid ExpectedDatabaseId,
    string ExpectedDatabaseName,
    string ConnectionString,
    bool EnableBotTrader,
    bool EnableIpoOpening)
{
    public const string ModeVariable = "STOCK_EXCHANGE_MANAGED_MODE";
    public const string ExpectedDatabaseIdVariable = "STOCK_EXCHANGE_EXPECTED_DATABASE_ID";
    public const string ExpectedDatabaseNameVariable = "STOCK_EXCHANGE_EXPECTED_DATABASE_NAME";
    public const string ConnectionStringVariable = "STOCK_EXCHANGE_DATABASE_CONNECTION_STRING";
    public const string EnableBotTraderVariable = "STOCK_EXCHANGE_ENABLE_BOT_TRADER";
    public const string EnableIpoOpeningVariable = "STOCK_EXCHANGE_ENABLE_IPO_OPENING";

    /// <summary>Returns null only when managed mode is not set; a set but invalid mode fails closed.</summary>
    public static ManagedDatabaseSettings? LoadFromEnvironment(Func<string, string?>? read = null)
    {
        read ??= Environment.GetEnvironmentVariable;
        var modeText = read(ModeVariable);
        if (modeText is null) return null;

        var mode = modeText switch
        {
            "initialize-fresh" => ManagedDatabaseMode.InitializeFresh,
            "verify-import" => ManagedDatabaseMode.VerifyImport,
            "serve" => ManagedDatabaseMode.Serve,
            _ => throw new InvalidOperationException($"{ModeVariable} must be initialize-fresh, verify-import, or serve.")
        };

        var idText = Required(read, ExpectedDatabaseIdVariable);
        if (!Guid.TryParseExact(idText, "D", out var expectedDatabaseId) || expectedDatabaseId == Guid.Empty)
            throw new InvalidOperationException($"{ExpectedDatabaseIdVariable} must be a non-empty UUID in D format.");

        var expectedDatabaseName = Required(read, ExpectedDatabaseNameVariable);
        if (string.IsNullOrWhiteSpace(expectedDatabaseName))
            throw new InvalidOperationException($"{ExpectedDatabaseNameVariable} must not be blank.");

        var connectionString = Required(read, ConnectionStringVariable);
        NpgsqlConnectionStringBuilder parsedConnection;
        try
        {
            parsedConnection = new NpgsqlConnectionStringBuilder(connectionString);
        }
        catch (ArgumentException exception)
        {
            throw new InvalidOperationException($"{ConnectionStringVariable} is invalid.", exception);
        }

        if (!string.Equals(parsedConnection.Database, expectedDatabaseName, StringComparison.Ordinal))
            throw new InvalidOperationException($"The explicit database connection string must target {ExpectedDatabaseNameVariable} exactly.");

        var enableBotTrader = ReadBoolean(read, EnableBotTraderVariable);
        var enableIpoOpening = ReadBoolean(read, EnableIpoOpeningVariable);
        if (mode != ManagedDatabaseMode.Serve && (enableBotTrader || enableIpoOpening))
            throw new InvalidOperationException("Managed background workers can only be enabled in serve mode.");

        return new ManagedDatabaseSettings(mode, expectedDatabaseId, expectedDatabaseName, connectionString,
            enableBotTrader, enableIpoOpening);
    }

    private static string Required(Func<string, string?> read, string variable)
    {
        var value = read(variable);
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException($"{variable} is required when managed mode is set.");
        return value;
    }

    private static bool ReadBoolean(Func<string, string?> read, string variable)
    {
        var value = read(variable);
        if (value is null) return false;
        if (bool.TryParse(value, out var result)) return result;
        throw new InvalidOperationException($"{variable} must be true or false when set.");
    }
}
