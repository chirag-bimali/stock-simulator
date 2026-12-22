using System.Text;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

namespace StockExchange.HgenPromotion;

internal static class SourceValidator
{
    public static async Task<SourceSnapshot> ValidateAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        ExportManifest manifest, PromotionOptions options, CancellationToken token)
    {
        var schemaDigest = await SchemaValidator.ValidateAsync(connection, transaction, "source", includeLifecycle: true, token);

        var checkpoint = await Db.StringAsync(connection, transaction, """
            SELECT plan_version || '|' || plan_hash || '|' || stage
            FROM hgen_lifecycle_checkpoint WHERE name = @name
            """, token, cmd => Db.Add(cmd, "name", NpgsqlDbType.Text).Value = PromotionConstants.CheckpointName);
        if (checkpoint != $"{PromotionConstants.PlanVersion}|{PromotionConstants.PlanHash}|complete")
            throw new PromotionGateException("source-mismatch",
                $"Source lifecycle checkpoint is not complete for the pinned plan: {checkpoint ?? "<missing>"}.");

        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        var maxIds = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var table in PromotionConstants.AppTableNames)
        {
            var (count, max) = await CountMaxAsync(connection, transaction, table, "Id", token);
            counts[table] = count;
            maxIds[table] = max;
        }
        var (actionCount, actionMax) = await CountMaxAsync(connection, transaction, "hgen_lifecycle_actions", "id", token);
        counts["hgen_lifecycle_actions"] = actionCount;
        maxIds["hgen_lifecycle_actions"] = actionMax;

        var totals = manifest.Totals;
        var users = counts["Users"];
        var investors = manifest.TotalLong("investors");
        Require(users == manifest.TotalLong("users"), "source-mismatch", $"Source Users {users} != summary users {manifest.TotalLong("users")}.");
        Require(investors == manifest.TotalLong("investors"), "source-mismatch", "Summary investor count is inconsistent.");
        Require(users - investors == 2, "source-mismatch", "Source must contain exactly 1000 investors plus 2 inert non-investor identities.");

        var roleCounts = await RoleCountsAsync(connection, transaction, token);
        Require(roleCounts.GetValueOrDefault(2) == investors, "source-mismatch", "Source investor role count mismatch.");
        Require(roleCounts.GetValueOrDefault(3) == 1, "source-mismatch", "Source must contain exactly one Company issuer identity.");
        Require(roleCounts.GetValueOrDefault(1) == 1, "source-mismatch", "Source must contain exactly one Officer identity.");
        Require(roleCounts.GetValueOrDefault(0) == 0, "source-mismatch", "Source must not contain Admin identities.");
        Require(roleCounts.Values.Sum() == users, "source-mismatch", "Source contains an unexpected role value.");
        Require(await Db.LongAsync(connection, transaction, "SELECT COUNT(*)::bigint FROM \"Users\" WHERE \"IsBot\"", token) == 0,
            "source-mismatch", "Source must not contain bot identities.");
        Require(await Db.LongAsync(connection, transaction, "SELECT COUNT(DISTINCT \"Email\")::bigint FROM \"Users\"", token) == users,
            "source-mismatch", "Source user emails must be unique.");
        Require(await Db.LongAsync(connection, transaction,
                "SELECT COUNT(*)::bigint FROM (SELECT lower(btrim(\"Email\")) FROM \"Users\" GROUP BY 1 HAVING COUNT(*) > 1) x",
                token) == 0,
            "source-mismatch", "Source user emails must be unique after trim/case normalization.");
        Require(await Db.LongAsync(connection, transaction,
                "SELECT COUNT(*)::bigint FROM \"Users\" WHERE \"Role\" = 2 AND right(\"Email\", length(@suffix)) = @suffix",
                token, cmd => { Db.Add(cmd, "suffix", NpgsqlDbType.Text).Value = PromotionConstants.InvestorEmailSuffix; }) == investors,
            "source-mismatch", "Source investor emails must end with @hgen.pilot.invalid.");
        Require(await EmailCountAsync(connection, transaction, PromotionConstants.CompanyEmail, token) == 1,
            "source-mismatch", "Source company issuer email is missing.");
        Require(await EmailCountAsync(connection, transaction, PromotionConstants.OfficerEmail, token) == 1,
            "source-mismatch", "Source officer email is missing.");

        // Stock and IPO.
        Require(counts["Stocks"] == 1, "source-mismatch", "Source must contain exactly one stock.");
        Require(await Db.LongAsync(connection, transaction,
                "SELECT COUNT(*)::bigint FROM \"Stocks\" WHERE \"Symbol\" = @s", token,
                cmd => Db.Add(cmd, "s", NpgsqlDbType.Text).Value = PromotionConstants.Symbol) == 1,
            "source-mismatch", "Source stock must be HGEN.");
        var stockId = await Db.LongAsync(connection, transaction,
            "SELECT \"Id\"::bigint FROM \"Stocks\" WHERE \"Symbol\" = @s", token,
            cmd => Db.Add(cmd, "s", NpgsqlDbType.Text).Value = PromotionConstants.Symbol);
        var stockTotalShares = await Db.LongAsync(connection, transaction,
            "SELECT \"TotalShares\"::bigint FROM \"Stocks\" WHERE \"Id\" = @id", token,
            cmd => Db.Add(cmd, "id", NpgsqlDbType.Integer).Value = checked((int)stockId));
        var stockPrice = await Db.DecimalAsync(connection, transaction,
            "SELECT \"CurrentPrice\" FROM \"Stocks\" WHERE \"Id\" = @id", token,
            cmd => Db.Add(cmd, "id", NpgsqlDbType.Integer).Value = checked((int)stockId));
        var stockActive = await Db.LongAsync(connection, transaction,
            "SELECT (CASE WHEN \"IsActive\" THEN 1 ELSE 0 END)::bigint FROM \"Stocks\" WHERE \"Id\" = @id", token,
            cmd => Db.Add(cmd, "id", NpgsqlDbType.Integer).Value = checked((int)stockId));
        Require(stockTotalShares == manifest.Company.TotalShares, "source-mismatch", "Stock total shares disagree with summary.");
        Require(stockActive == 1, "source-mismatch", "HGEN stock must be active.");
        Require(manifest.Candles.Count > 0, "source-mismatch", "daily-candles export contains no candles.");
        Require(stockPrice == manifest.Candles[^1].Close, "source-mismatch", "Stock CurrentPrice must equal the final export close.");

        Require(counts["Ipos"] == 1, "source-mismatch", "Source must contain exactly one IPO.");
        Require(await Db.LongAsync(connection, transaction,
                "SELECT COUNT(*)::bigint FROM \"Ipos\" WHERE \"Symbol\" = @s", token,
                cmd => Db.Add(cmd, "s", NpgsqlDbType.Text).Value = PromotionConstants.Symbol) == 1,
            "source-mismatch", "Source IPO must be HGEN.");
        var ipoId = await Db.LongAsync(connection, transaction,
            "SELECT \"Id\"::bigint FROM \"Ipos\" WHERE \"Symbol\" = @s", token,
            cmd => Db.Add(cmd, "s", NpgsqlDbType.Text).Value = PromotionConstants.Symbol);
        var ipoFields = await ReadIpoFieldsAsync(connection, transaction, ipoId, token);
        Require(ipoFields.Status == 4, "source-mismatch", "Source IPO status must be Allotted.");
        Require(ipoFields.TotalShares == manifest.Company.TotalShares, "source-mismatch", "IPO total shares disagree with summary.");
        Require(ipoFields.SharesApplied == manifest.Company.SharesRequested, "source-mismatch", "IPO shares applied disagree with summary.");
        Require(ipoFields.PricePerShare == manifest.Company.PricePerShare, "source-mismatch", "IPO price disagrees with summary.");
        Require(await Db.LongAsync(connection, transaction,
                "SELECT COUNT(*)::bigint FROM \"Users\" WHERE \"Id\" = @id AND \"Role\" = 3", token,
                cmd => Db.Add(cmd, "id", NpgsqlDbType.Integer).Value = checked((int)ipoFields.CompanyUserId)) == 1,
            "source-mismatch", "IPO company user must be the source Company identity.");

        var appCount = counts["IpoApplications"];
        Require(appCount == manifest.TotalLong("ipoApplications"), "source-mismatch", "Source IPO application count mismatch.");
        Require(await Db.LongAsync(connection, transaction, "SELECT COALESCE(SUM(\"SharesRequested\"),0)::bigint FROM \"IpoApplications\"", token)
                == manifest.TotalLong("ipoSharesRequested"), "source-mismatch", "IPO shares requested mismatch.");
        Require(await Db.LongAsync(connection, transaction, "SELECT COALESCE(SUM(\"SharesAllotted\"),0)::bigint FROM \"IpoApplications\"", token)
                == manifest.TotalLong("ipoSharesAllotted"), "source-mismatch", "IPO shares allotted mismatch.");
        Require(await Db.DecimalAsync(connection, transaction, "SELECT COALESCE(SUM(\"AmountPaid\"),0) FROM \"IpoApplications\"", token)
                == manifest.TotalDecimal("ipoProceedsNpr") + manifest.TotalDecimal("ipoRefundsNpr"),
            "source-mismatch", "IPO amount paid mismatch.");
        Require(await Db.DecimalAsync(connection, transaction,
                "SELECT COALESCE(SUM(\"AmountPaid\" - \"SharesAllotted\" * @price),0) FROM \"IpoApplications\"", token,
                cmd => Db.Add(cmd, "price", NpgsqlDbType.Numeric).Value = ipoFields.PricePerShare)
                == manifest.TotalDecimal("ipoRefundsNpr"), "source-mismatch", "IPO refunds mismatch.");
        Require(await Db.LongAsync(connection, transaction,
                "SELECT COUNT(*)::bigint FROM \"IpoApplications\" WHERE \"Status\" <> 1 OR \"IpoId\" <> @ipo", token,
                cmd => Db.Add(cmd, "ipo", NpgsqlDbType.Integer).Value = checked((int)ipoId)) == 0,
            "source-mismatch", "IPO applications must all be Allotted for HGEN.");
        Require(await Db.LongAsync(connection, transaction, """
            SELECT COUNT(*)::bigint FROM "IpoApplications" a
            WHERE NOT EXISTS (SELECT 1 FROM "Users" u WHERE u."Id" = a."UserId" AND u."Role" = 2)
            """, token) == 0, "source-mismatch", "IPO applications must belong to source investors.");

        // Deposits and ledger.
        Require(counts["Deposits"] == manifest.TotalLong("deposits"), "source-mismatch", "Source deposit count mismatch.");
        Require(await Db.DecimalAsync(connection, transaction, "SELECT COALESCE(SUM(\"Amount\"),0) FROM \"Deposits\"", token)
                == manifest.TotalDecimal("depositsNpr"), "source-mismatch", "Source deposit total mismatch.");
        Require(await Db.LongAsync(connection, transaction,
                "SELECT COUNT(*)::bigint FROM \"Deposits\" WHERE \"Method\" <> 1 OR \"Status\" <> 1 OR \"ReferenceId\" = ''", token) == 0,
            "source-mismatch", "Source deposits must be completed bank transfers with references.");
        Require(await Db.LongAsync(connection, transaction, "SELECT COUNT(DISTINCT \"ReferenceId\")::bigint FROM \"Deposits\"", token)
                == counts["Deposits"], "source-mismatch", "Source deposit references must be unique.");
        Require(await Db.LongAsync(connection, transaction, """
            SELECT COUNT(*)::bigint FROM "Deposits" d
            WHERE NOT EXISTS (SELECT 1 FROM "Users" u WHERE u."Id" = d."UserId")
            """, token) == 0, "source-mismatch", "Deposit references a missing source user.");
        Require(await Db.LongAsync(connection, transaction, """
            SELECT COUNT(*)::bigint FROM "Deposits" d
            WHERE NOT EXISTS (
                SELECT 1 FROM "LedgerEntries" l
                WHERE l."UserId" = d."UserId" AND l."ReferenceId" = d."ReferenceId"
                  AND l."Type" = 'Deposit' AND l."Amount" = d."Amount" AND l."HappenedAt" = d."MadeAt")
            """, token) == 0, "source-mismatch", "Deposits must have matching ledger rows.");

        Require(counts["LedgerEntries"] == manifest.TotalLong("ledgerEntries"), "source-mismatch", "Source ledger count mismatch.");
        Require(await Db.DecimalAsync(connection, transaction, "SELECT COALESCE(SUM(\"Amount\"),0) FROM \"LedgerEntries\"", token)
                == manifest.TotalDecimal("investorCashNpr"), "source-mismatch", "Source ledger sum mismatch.");
        Require(await Db.LongAsync(connection, transaction,
                "SELECT COUNT(*)::bigint FROM \"LedgerEntries\" WHERE \"Type\" = 'WelcomeBonus'", token) == 0,
            "source-mismatch", "Source ledger must not contain welcome grants.");
        Require(await Db.LongAsync(connection, transaction, """
            SELECT COUNT(*)::bigint FROM "LedgerEntries" l
            WHERE NOT EXISTS (SELECT 1 FROM "Users" u WHERE u."Id" = l."UserId")
            """, token) == 0, "source-mismatch", "Ledger row references a missing source user.");
        Require(await Db.LongAsync(connection, transaction, """
            SELECT COUNT(*)::bigint FROM "Users" u
            LEFT JOIN (SELECT "UserId", SUM("Amount") AS total FROM "LedgerEntries" GROUP BY "UserId") l
              ON l."UserId" = u."Id"
            WHERE u."WalletBalance" <> COALESCE(l.total, 0)
            """, token) == 0, "source-mismatch", "Source ledger does not replay to wallet balances.");
        Require(await Db.DecimalAsync(connection, transaction, "SELECT COALESCE(SUM(\"WalletBalance\"),0) FROM \"Users\"", token)
                == manifest.TotalDecimal("investorCashNpr"), "source-mismatch", "Source ending cash mismatch.");

        // Orders.
        Require(await Db.LongAsync(connection, transaction,
                "SELECT COUNT(*)::bigint FROM \"Orders\" WHERE \"Status\" = 0", token) == 0,
            "source-mismatch", "Source must not contain open orders.");
        Require(await Db.DecimalAsync(connection, transaction, "SELECT COALESCE(SUM(\"ReservedCash\"),0) FROM \"Orders\"", token)
                == manifest.TotalDecimal("openBuyReserveNpr"), "source-mismatch", "Source order reserves mismatch.");
        Require(await Db.LongAsync(connection, transaction, """
            SELECT COUNT(*)::bigint FROM "Orders" o
            WHERE NOT EXISTS (SELECT 1 FROM "Users" u WHERE u."Id" = o."UserId")
               OR NOT EXISTS (SELECT 1 FROM "Stocks" s WHERE s."Id" = o."StockId")
            """, token) == 0, "source-mismatch", "Order references a missing source user or stock.");

        // Trades, price points, holdings.
        Require(counts["Trades"] == manifest.TotalLong("trades"), "source-mismatch", "Source trade count mismatch.");
        Require(await Db.LongAsync(connection, transaction, "SELECT COALESCE(SUM(\"Quantity\"),0)::bigint FROM \"Trades\"", token)
                == manifest.TotalLong("tradeVolume"), "source-mismatch", "Source trade volume mismatch.");
        Require(await Db.DecimalAsync(connection, transaction, "SELECT COALESCE(SUM(\"TotalValue\"),0) FROM \"Trades\"", token)
                == manifest.TotalDecimal("tradeNotionalNpr"), "source-mismatch", "Source trade notional mismatch.");
        Require(await Db.LongAsync(connection, transaction,
                "SELECT COUNT(*)::bigint FROM \"Trades\" WHERE \"StockId\" <> @stock", token,
                cmd => Db.Add(cmd, "stock", NpgsqlDbType.Integer).Value = checked((int)stockId)) == 0,
            "source-mismatch", "Source trades must all belong to HGEN.");
        Require(await Db.LongAsync(connection, transaction, """
            SELECT COUNT(*)::bigint FROM "Trades" t
            WHERE NOT EXISTS (SELECT 1 FROM "Orders" o WHERE o."Id" = t."BuyOrderId")
               OR NOT EXISTS (SELECT 1 FROM "Orders" o WHERE o."Id" = t."SellOrderId")
               OR NOT EXISTS (SELECT 1 FROM "Users" u WHERE u."Id" = t."BuyerId")
               OR NOT EXISTS (SELECT 1 FROM "Users" u WHERE u."Id" = t."SellerId")
            """, token) == 0, "source-mismatch", "Trade references a missing source row.");
        Require(await Db.LongAsync(connection, transaction, """
            SELECT COUNT(*)::bigint FROM "Trades" t
            JOIN "Orders" bo ON bo."Id" = t."BuyOrderId"
            JOIN "Orders" so ON so."Id" = t."SellOrderId"
            WHERE bo."Side" <> 0 OR so."Side" <> 1 OR bo."UserId" <> t."BuyerId"
               OR so."UserId" <> t."SellerId" OR bo."StockId" <> t."StockId" OR so."StockId" <> t."StockId"
            """, token) == 0, "source-mismatch", "Trade order sides/users/stock are inconsistent.");

        var lastTrade = await ReadLastTradeAsync(connection, transaction, stockId, token);
        Require(lastTrade.Price == stockPrice, "source-mismatch", "Stock CurrentPrice must equal the last trade price.");

        Require(counts["PricePoints"] == manifest.TotalLong("pricePoints"), "source-mismatch", "Source price point count mismatch.");
        Require(counts["PricePoints"] == counts["Trades"], "source-mismatch", "Source price point count must equal trade count.");
        Require(await Db.LongAsync(connection, transaction,
                "SELECT COUNT(*)::bigint FROM \"PricePoints\" WHERE \"StockId\" <> @stock", token,
                cmd => Db.Add(cmd, "stock", NpgsqlDbType.Integer).Value = checked((int)stockId)) == 0,
            "source-mismatch", "Source price points must all belong to HGEN.");
        var lastPoint = await ReadLastPricePointAsync(connection, transaction, stockId, token);
        Require(lastPoint.Price == lastTrade.Price && lastPoint.RecordedAtUtc == lastTrade.TradedAtUtc,
            "source-mismatch", "Last price point must match the last trade.");

        Require(counts["Holdings"] == manifest.TotalLong("holdingsRows"), "source-mismatch", "Source holdings row count mismatch.");
        Require(await Db.LongAsync(connection, transaction, "SELECT COALESCE(SUM(\"Quantity\"),0)::bigint FROM \"Holdings\"", token)
                == manifest.TotalLong("holdingsShares"), "source-mismatch", "Source holdings share total mismatch.");
        Require(await Db.LongAsync(connection, transaction, """
            SELECT COUNT(*)::bigint FROM "Holdings" h
            WHERE NOT EXISTS (SELECT 1 FROM "Users" u WHERE u."Id" = h."UserId")
               OR NOT EXISTS (SELECT 1 FROM "Stocks" s WHERE s."Id" = h."StockId")
               OR h."Quantity" <= 0
            """, token) == 0, "source-mismatch", "Source holdings reference missing rows or non-positive quantities.");
        Require(await Db.LongAsync(connection, transaction,
                "SELECT COUNT(*)::bigint FROM (SELECT DISTINCT \"UserId\", \"StockId\" FROM \"Holdings\") x", token)
                == counts["Holdings"], "source-mismatch", "Source holdings must be unique per user/stock.");
        Require(await Db.LongAsync(connection, transaction, """
            SELECT COUNT(*)::bigint FROM "Holdings" h
            JOIN "Users" u ON u."Id" = h."UserId" WHERE u."IsBot"
            """, token) == 0, "source-mismatch", "Source holdings must not belong to bots.");

        Require(counts["NewsItems"] == manifest.TotalLong("newsItems"), "source-mismatch", "Source news count mismatch.");
        Require(counts["hgen_lifecycle_actions"] == manifest.TotalLong("actions"), "source-mismatch", "Source action count mismatch.");
        Require(await Db.LongAsync(connection, transaction,
                "SELECT COUNT(DISTINCT action_key)::bigint FROM hgen_lifecycle_actions", token) == counts["hgen_lifecycle_actions"],
            "source-mismatch", "Source action keys must be unique.");
        Require(await Db.LongAsync(connection, transaction,
                "SELECT COUNT(*)::bigint FROM hgen_lifecycle_actions WHERE action_key = 'finalize:complete' AND kind = 'finalize'", token) == 1,
            "source-mismatch", "Source must contain durable finalize:complete action.");
        Require(await Db.LongAsync(connection, transaction, """
            SELECT COUNT(*)::bigint FROM "WatchlistItems" w
            WHERE NOT EXISTS (SELECT 1 FROM "Users" u WHERE u."Id" = w."UserId")
               OR NOT EXISTS (SELECT 1 FROM "Stocks" s WHERE s."Id" = w."StockId")
            """, token) == 0, "source-mismatch", "Watchlist row references a missing source row.");

        await VerifyOhlcvAsync(connection, transaction, stockId, manifest.Candles, "source", token);

        var fingerprint = ComputeFingerprint(manifest, schemaDigest, counts, maxIds, totals);
        return new SourceSnapshot
        {
            SchemaDigest = schemaDigest,
            SourceFingerprint = fingerprint,
            Counts = counts,
            MaxIds = maxIds,
            Totals = new Dictionary<string, decimal>(totals, StringComparer.Ordinal),
            SourceStockId = stockId,
            SourceIpoId = ipoId
        };
    }

    public static async Task VerifyOhlcvAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, long stockId,
        List<CandleExpectation> expected, string label, CancellationToken token)
    {
        var actual = new List<CandleExpectation>();
        await using var cmd = new NpgsqlCommand("""
            WITH bucketed AS (
                SELECT date_bin(interval '86400 seconds', "TradedAt", timestamptz 'epoch') AS bucket,
                       "Price", "Quantity", "TradedAt", "Id"
                FROM "Trades"
                WHERE "StockId" = @stock
            ), ranked AS (
                SELECT *, row_number() OVER (PARTITION BY bucket ORDER BY "TradedAt", "Id") AS first_rank,
                          row_number() OVER (PARTITION BY bucket ORDER BY "TradedAt" DESC, "Id" DESC) AS last_rank
                FROM bucketed
            )
            SELECT bucket AS started_at,
                   max("Price") FILTER (WHERE first_rank = 1) AS open,
                   max("Price") AS high,
                   min("Price") AS low,
                   max("Price") FILTER (WHERE last_rank = 1) AS close,
                   sum("Quantity")::bigint AS volume
            FROM ranked GROUP BY bucket ORDER BY bucket
            """, connection, transaction);
        Db.Add(cmd, "stock", NpgsqlDbType.Integer).Value = checked((int)stockId);
        await using var reader = await cmd.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
        {
            actual.Add(new CandleExpectation(
                RowHashing.Utc(reader.GetDateTime(0)),
                reader.GetDecimal(1),
                reader.GetDecimal(2),
                reader.GetDecimal(3),
                reader.GetDecimal(4),
                reader.GetInt64(5)));
        }

        if (actual.Count != expected.Count)
            throw new PromotionGateException("export-mismatch",
                $"{label} daily OHLCV candle count {actual.Count} != export {expected.Count}.");
        for (var i = 0; i < expected.Count; i++)
        {
            var a = actual[i];
            var e = expected[i];
            if (a.StartedAtUtc != e.StartedAtUtc || a.Open != e.Open || a.High != e.High ||
                a.Low != e.Low || a.Close != e.Close || a.Volume != e.Volume)
                throw new PromotionGateException("export-mismatch",
                    $"{label} daily OHLCV mismatch at candle {i} ({e.StartedAtUtc:O}): " +
                    $"expected O={e.Open} H={e.High} L={e.Low} C={e.Close} V={e.Volume}, " +
                    $"got O={a.Open} H={a.High} L={a.Low} C={a.Close} V={a.Volume}.");
        }
    }

    private static async Task<(long Count, long Max)> CountMaxAsync(NpgsqlConnection connection,
        NpgsqlTransaction transaction, string table, string idColumn, CancellationToken token)
    {
        await using var cmd = new NpgsqlCommand(
            $"SELECT COUNT(*)::bigint, COALESCE(MAX(\"{idColumn}\"),0)::bigint FROM \"{table}\"", connection, transaction);
        await using var reader = await cmd.ExecuteReaderAsync(token);
        await reader.ReadAsync(token);
        return (reader.GetInt64(0), reader.GetInt64(1));
    }

    private static async Task<Dictionary<int, int>> RoleCountsAsync(NpgsqlConnection connection,
        NpgsqlTransaction transaction, CancellationToken token)
    {
        var result = new Dictionary<int, int>();
        await using var cmd = new NpgsqlCommand("SELECT \"Role\", COUNT(*)::int FROM \"Users\" GROUP BY \"Role\"", connection, transaction);
        await using var reader = await cmd.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
            result[reader.GetInt32(0)] = reader.GetInt32(1);
        return result;
    }

    private static Task<long> EmailCountAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        string email, CancellationToken token) =>
        Db.LongAsync(connection, transaction, "SELECT COUNT(*)::bigint FROM \"Users\" WHERE \"Email\" = @e", token,
            cmd => Db.Add(cmd, "e", NpgsqlDbType.Text).Value = email);

    private sealed record IpoFields(int CompanyUserId, long TotalShares, long SharesApplied, decimal PricePerShare, int Status);

    private static async Task<IpoFields> ReadIpoFieldsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        long ipoId, CancellationToken token)
    {
        await using var cmd = new NpgsqlCommand("""
            SELECT "CompanyUserId", "TotalShares", "SharesApplied", "PricePerShare", "Status"
            FROM "Ipos" WHERE "Id" = @id
            """, connection, transaction);
        Db.Add(cmd, "id", NpgsqlDbType.Integer).Value = checked((int)ipoId);
        await using var reader = await cmd.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token))
            throw new PromotionGateException("source-mismatch", "Source IPO row disappeared.");
        return new IpoFields(reader.GetInt32(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetDecimal(3), reader.GetInt32(4));
    }

    internal sealed record LastTrade(decimal Price, DateTime TradedAtUtc);

    internal static async Task<LastTrade> ReadLastTradeAsync(NpgsqlConnection connection,
        NpgsqlTransaction? transaction, long stockId, CancellationToken token)
    {
        await using var cmd = new NpgsqlCommand("""
            SELECT "Price", "TradedAt" FROM "Trades"
            WHERE "StockId" = @stock ORDER BY "TradedAt" DESC, "Id" DESC LIMIT 1
            """, connection, transaction);
        Db.Add(cmd, "stock", NpgsqlDbType.Integer).Value = checked((int)stockId);
        await using var reader = await cmd.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token))
            throw new PromotionGateException("source-mismatch", "No trades exist for HGEN.");
        return new LastTrade(reader.GetDecimal(0), RowHashing.Utc(reader.GetDateTime(1)));
    }

    internal sealed record LastPricePoint(decimal Price, DateTime RecordedAtUtc);

    internal static async Task<LastPricePoint> ReadLastPricePointAsync(NpgsqlConnection connection,
        NpgsqlTransaction? transaction, long stockId, CancellationToken token)
    {
        await using var cmd = new NpgsqlCommand("""
            SELECT "Price", "RecordedAt" FROM "PricePoints"
            WHERE "StockId" = @stock ORDER BY "RecordedAt" DESC, "Id" DESC LIMIT 1
            """, connection, transaction);
        Db.Add(cmd, "stock", NpgsqlDbType.Integer).Value = checked((int)stockId);
        await using var reader = await cmd.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token))
            throw new PromotionGateException("source-mismatch", "No price points exist for HGEN.");
        return new LastPricePoint(reader.GetDecimal(0), RowHashing.Utc(reader.GetDateTime(1)));
    }

    public static string ComputeFingerprint(ExportManifest manifest, string schemaDigest,
        Dictionary<string, long> counts, Dictionary<string, long> maxIds, Dictionary<string, decimal> totals)
    {
        var sb = new StringBuilder();
        sb.Append("importer=").Append(PromotionConstants.ImporterVersion).Append('\n');
        sb.Append("planVersion=").Append(manifest.PlanVersion).Append('\n');
        sb.Append("planHash=").Append(manifest.PlanHash).Append('\n');
        sb.Append("summarySha256=").Append(manifest.SummarySha256).Append('\n');
        sb.Append("schemaDigest=").Append(schemaDigest).Append('\n');
        foreach (var (key, value) in counts.OrderBy(k => k.Key, StringComparer.Ordinal))
            sb.Append("count.").Append(key).Append('=').Append(value).Append('\n');
        foreach (var (key, value) in maxIds.OrderBy(k => k.Key, StringComparer.Ordinal))
            sb.Append("max.").Append(key).Append('=').Append(value).Append('\n');
        foreach (var (key, value) in totals.OrderBy(k => k.Key, StringComparer.Ordinal))
            sb.Append("total.").Append(key).Append('=').Append(PromotionConstants.FormatDecimal(value)).Append('\n');
        return RowHashing.Sha256Hex(Encoding.UTF8.GetBytes(sb.ToString()));
    }

    internal static void Require(bool condition, string gate, string message)
    {
        if (!condition) throw new PromotionGateException(gate, message);
    }
}
