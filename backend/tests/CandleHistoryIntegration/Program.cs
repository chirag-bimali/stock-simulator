using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using StockExchange.Application.Contracts;
using StockExchange.Application.Services;
using StockExchange.Domain;
using StockExchange.Domain.Entities;
using StockExchange.Infrastructure;

const string DatabaseName = "stock_playground_candle_history_test";
const string UserName = "candle_history_test";
const string DisposableAck = "I_ACKNOWLEDGE_DISPOSABLE_CANDLE_HISTORY_DATABASE";
const string MarkerPrefix = "stockplayground-candle-history-disposable:";

try
{
    var target = ReadTarget(args);
    await RunIntegrationAsync(target);
    Console.WriteLine("PASS: disposable PostgreSQL candle-history integration suite");
    return 0;
}
catch (RefusalException exception)
{
    Console.Error.WriteLine("REFUSED before schema/test writes: " + exception.Message);
    return 2;
}
catch (Exception exception)
{
    Console.Error.WriteLine("FAIL: " + exception);
    return 1;
}

static Target ReadTarget(string[] args)
{
    if (args.Length != 0)
        throw new RefusalException("pass no arguments; target selection is environment-only.");

    var ack = Required("SP_CANDLE_HISTORY_TEST_DISPOSABLE_ACK");
    if (ack != DisposableAck)
        throw new RefusalException("SP_CANDLE_HISTORY_TEST_DISPOSABLE_ACK must exactly acknowledge the disposable database.");

    var socketDir = Required("SP_CANDLE_HISTORY_TEST_SOCKET_DIR");
    if (!Path.IsPathFullyQualified(socketDir) || socketDir.Contains(',') || socketDir.Contains(';'))
        throw new RefusalException("SP_CANDLE_HISTORY_TEST_SOCKET_DIR must be one absolute Unix-socket directory, not a host list or connection string.");
    socketDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(socketDir));
    if (!Directory.Exists(socketDir) || !OperatingSystem.IsLinux())
        throw new RefusalException("the required Unix-socket directory must exist on Linux.");

    var socketMode = File.GetUnixFileMode(socketDir);
    var ownerBits = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    var groupOrOtherBits = UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
                           UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
    if ((socketMode & ownerBits) != ownerBits || (socketMode & groupOrOtherBits) != 0)
        throw new RefusalException("the Unix-socket directory must be private (owner-accessible, no group/other permissions; normally mode 0700).");

    var portText = Required("SP_CANDLE_HISTORY_TEST_PORT");
    if (!int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535)
        throw new RefusalException("SP_CANDLE_HISTORY_TEST_PORT must be an explicit integer from 1 through 65535.");

    var database = Required("SP_CANDLE_HISTORY_TEST_DATABASE");
    if (!string.Equals(database, DatabaseName, StringComparison.Ordinal))
        throw new RefusalException($"only the dedicated database '{DatabaseName}' is accepted; live/default database names are refused.");
    var username = Required("SP_CANDLE_HISTORY_TEST_USERNAME");
    if (!string.Equals(username, UserName, StringComparison.Ordinal))
        throw new RefusalException($"only the disposable-cluster superuser '{UserName}' is accepted for the system-identity check.");

    var systemIdentifier = Required("SP_CANDLE_HISTORY_TEST_CLUSTER_SYSTEM_ID");
    if (!ulong.TryParse(systemIdentifier, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedSystemIdentifier) || parsedSystemIdentifier == 0)
        throw new RefusalException("SP_CANDLE_HISTORY_TEST_CLUSTER_SYSTEM_ID must be the positive decimal PostgreSQL system identifier from this disposable cluster.");
    systemIdentifier = parsedSystemIdentifier.ToString(CultureInfo.InvariantCulture);

    var dataDir = Required("SP_CANDLE_HISTORY_TEST_DATA_DIR");
    if (!Path.IsPathFullyQualified(dataDir))
        throw new RefusalException("SP_CANDLE_HISTORY_TEST_DATA_DIR must be the disposable cluster's absolute canonical data directory.");
    dataDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataDir));
    if (!Directory.Exists(dataDir))
        throw new RefusalException("SP_CANDLE_HISTORY_TEST_DATA_DIR must name an existing directory.");

    var marker = Required("SP_CANDLE_HISTORY_TEST_DISPOSABLE_MARKER");
    if (!marker.StartsWith(MarkerPrefix, StringComparison.Ordinal) || marker.Length != MarkerPrefix.Length + 32 ||
        marker[MarkerPrefix.Length..].Any(character => !(character is >= '0' and <= '9' or >= 'a' and <= 'f')))
        throw new RefusalException("SP_CANDLE_HISTORY_TEST_DISPOSABLE_MARKER must be the server marker '" + MarkerPrefix + "<32 lowercase hex chars>'.");

    var connection = new NpgsqlConnectionStringBuilder
    {
        Host = socketDir,
        Port = port,
        Database = database,
        Username = username,
        Timeout = 5,
        CommandTimeout = 5,
        Pooling = false,
        ApplicationName = "stock-playground-candle-history-integration"
    };
    return new Target(socketDir, port, database, username, systemIdentifier, dataDir, marker, connection.ConnectionString);
}

static async Task RunIntegrationAsync(Target target)
{
    // Host is an absolute socket directory; no PGHOST, appsettings, URL or TCP fallback is read.
    await using var connection = new NpgsqlConnection(target.ConnectionString);
    await connection.OpenAsync();
    await VerifyDisposableTargetAsync(connection, target);

    var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connection).Options;
    await using var db = new AppDbContext(options);
    if (!await db.Database.EnsureCreatedAsync())
        throw new RefusalException("the guarded test database was not empty; refusing to reuse or overwrite it.");

    var market = new MarketService(db);
    var before = new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc);
    var now = new DateTime(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);
    var predecessorAt = new DateTime(2026, 9, 18, 6, 21, 12, DateTimeKind.Utc);
    var otherStockLaterPredecessorAt = new DateTime(2026, 9, 19, 6, 21, 12, DateTimeKind.Utc);
    var secondsList = new[] { 30, 60, 300, 900, 1800, 3600, 14400, 86400 };
    var stockByInterval = secondsList.Select((seconds, index) => (seconds, stockId: 100 + index)).ToDictionary(pair => pair.seconds, pair => pair.stockId);
    const int neverStockId = 200;
    const int otherStockId = 201;
    const int legacyStockId = 202;

    db.Stocks.AddRange(
        secondsList.Select((seconds, index) => new Stock { Id = 100 + index, Symbol = $"H{seconds}" })
            .Append(new Stock { Id = neverStockId, Symbol = "NEVER" })
            .Append(new Stock { Id = otherStockId, Symbol = "OTHER" })
            .Append(new Stock { Id = legacyStockId, Symbol = "LEGACY" }));

    var trades = new List<Trade>();
    var tradeId = 10000;
    foreach (var seconds in secondsList)
    {
        var stockId = stockByInterval[seconds];
        var start = before.AddSeconds(-72L * seconds);
        trades.Add(Fill(tradeId++, stockId, predecessorAt, 1, 1));
        // Equal execution timestamps have a stable Id order: lowest Id is open, highest Id is close.
        trades.Add(Fill(tradeId++, stockId, start, 10, 2));
        trades.Add(Fill(tradeId++, stockId, start, 20, 3));
        // Leave slot 1 empty, then place another real bucket at slot 2.
        trades.Add(Fill(tradeId++, stockId, start.AddSeconds(2L * seconds), 15, 1));
        // A trade exactly at endUtc must be excluded from this [startUtc,endUtc) page.
        trades.Add(Fill(tradeId++, stockId, before, 99, 1));
    }
    trades.Add(Fill(tradeId++, otherStockId, otherStockLaterPredecessorAt, 77, 1));
    trades.Add(Fill(tradeId++, legacyStockId, now.AddMinutes(-1).AddSeconds(2), 30, 1));
    trades.Add(Fill(tradeId++, legacyStockId, now, 40, 1));
    db.Trades.AddRange(trades);
    await db.SaveChangesAsync();

    using (BusinessClock.Enter(now))
    {
        foreach (var seconds in secondsList)
        {
            var stockId = stockByInterval[seconds];
            var start = before.AddSeconds(-72L * seconds);
            var end = before;
            var page = await market.GetCandleHistoryAsync(stockId, seconds, 72, new DateTimeOffset(end, TimeSpan.Zero));
            var expectedCandles = new[]
            {
                new CandleView(start, 10, 20, 10, 20, 5),
                new CandleView(start.AddSeconds(2L * seconds), 15, 15, 15, 15, 1)
            };
            Check(page.StartUtc == start && page.EndUtc == end,
                $"{seconds}s history returns the exact fixed UTC range");
            Check(page.Candles.SequenceEqual(expectedCandles),
                $"{seconds}s [start,end), tied-time Id ordering, OHLCV and sparse gap");
            Check(page.PreviousTradeBucketUtc == Bucket(predecessorAt, seconds),
                $"{seconds}s predecessor is the latest actual trade for this stock only");
        }

        var never = await market.GetCandleHistoryAsync(neverStockId, 60, 72, new DateTimeOffset(before, TimeSpan.Zero));
        Check(never.Candles.Count == 0 && never.PreviousTradeBucketUtc is null,
            "never-traded stock stays empty even when other stocks have older executions");

        var legacy = await market.GetCandlesAsync(legacyStockId, 60, 5);
        Check(legacy.SequenceEqual(new[]
        {
            new CandleView(now.AddMinutes(-1), 30, 30, 30, 30, 1),
            new CandleView(now, 40, 40, 40, 40, 1)
        }), "legacy live candles remain sparse and include the current through-boundary");
        Check((await market.GetCandlesAsync(legacyStockId)).SequenceEqual(await market.GetCandlesAsync(legacyStockId, 30, 60)),
            "legacy candle defaults remain 30s/60 and unchanged");
    }
}

static async Task VerifyDisposableTargetAsync(NpgsqlConnection connection, Target target)
{
    const string sql = """
        SELECT current_database(),
               inet_server_addr() IS NULL,
               current_setting('data_directory'),
               current_setting('port')::integer,
               current_setting('listen_addresses'),
               current_setting('stock_playground.disposable_marker', true),
               (SELECT system_identifier::text FROM pg_control_system()),
               (SELECT rolsuper FROM pg_roles WHERE rolname = current_user),
               (SELECT count(*)
                  FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
                 WHERE n.nspname NOT IN ('pg_catalog', 'information_schema')
                   AND n.nspname NOT LIKE 'pg_toast%'
                   AND c.relkind IN ('r', 'p', 'v', 'm', 'S', 'f', 'c'))
        """;
    await using var command = new NpgsqlCommand(sql, connection);
    await using var reader = await command.ExecuteReaderAsync();
    if (!await reader.ReadAsync())
        throw new RefusalException("PostgreSQL returned no cluster identity row.");

    var database = reader.GetString(0);
    var isUnixSocket = reader.GetBoolean(1);
    var dataDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(reader.GetString(2)));
    var port = reader.GetInt32(3);
    var listenAddresses = reader.GetString(4);
    var serverMarker = reader.IsDBNull(5) ? null : reader.GetString(5);
    var systemIdentifier = reader.GetString(6);
    var isSuperuser = reader.GetBoolean(7);
    var userRelationCount = reader.GetInt64(8);

    if (!string.Equals(database, target.Database, StringComparison.Ordinal) || !isUnixSocket ||
        !string.Equals(dataDir, target.DataDirectory, StringComparison.Ordinal) || port != target.Port ||
        listenAddresses.Length != 0 || !string.Equals(serverMarker, target.DisposableMarker, StringComparison.Ordinal) ||
        !string.Equals(systemIdentifier, target.SystemIdentifier, StringComparison.Ordinal) || !isSuperuser)
        throw new RefusalException("live server identity did not match the explicit private-socket, disposable marker, data-directory, port, database and cluster-id expectations.");
    if (userRelationCount != 0)
        throw new RefusalException("the dedicated database already contains user relations; use a fresh disposable database.");

    Console.WriteLine($"PASS: pre-write guard confirmed Unix socket, DB {database}, cluster {systemIdentifier}, marker and empty schema");
}

static Trade Fill(int id, int stockId, DateTime at, decimal price, int quantity) => new()
{
    Id = id,
    StockId = stockId,
    TradedAt = at,
    Price = price,
    Quantity = quantity
};

static DateTime Bucket(DateTime at, int seconds)
{
    var unixSeconds = new DateTimeOffset(at).ToUnixTimeSeconds();
    var remainder = unixSeconds % seconds;
    if (remainder < 0) remainder += seconds;
    return DateTimeOffset.FromUnixTimeSeconds(unixSeconds - remainder).UtcDateTime;
}

static void Check(bool success, string scenario)
{
    if (!success) throw new Exception("FAIL: " + scenario);
    Console.WriteLine("PASS: " + scenario);
}

static string Required(string name)
{
    var value = Environment.GetEnvironmentVariable(name);
    if (string.IsNullOrWhiteSpace(value))
        throw new RefusalException($"required environment variable {name} is missing; no defaults or application connection settings are used.");
    return value;
}

sealed record Target(string SocketDirectory, int Port, string Database, string Username,
    string SystemIdentifier, string DataDirectory, string DisposableMarker, string ConnectionString);

sealed class RefusalException : Exception
{
    public RefusalException(string message) : base(message) { }
}
