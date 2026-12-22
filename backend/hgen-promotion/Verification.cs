using Npgsql;
using NpgsqlTypes;

namespace StockExchange.HgenPromotion;

internal static class Verification
{
    public static async Task<List<string>> VerifyFreshAsync(
        NpgsqlConnection source, NpgsqlTransaction sourceTx,
        NpgsqlConnection target, NpgsqlTransaction targetTx,
        ExportManifest manifest, SourceSnapshot snapshot, long runId,
        Dictionary<string, long> beforeCounts, Dictionary<string, long> offsets,
        CancellationToken token)
    {
        var checks = new List<string>();
        var failures = new List<string>();
        void Check(string name, bool condition, string? detail = null)
        {
            if (condition) checks.Add(name);
            else failures.Add(detail == null ? name : name + ": " + detail);
        }

        var afterCounts = await CaptureCountsAsync(target, targetTx, token);
        var expectedInsert = new Dictionary<string, long>(StringComparer.Ordinal)
        {
            ["Users"] = snapshot.Counts["Users"],
            ["Stocks"] = snapshot.Counts["Stocks"],
            ["Ipos"] = snapshot.Counts["Ipos"],
            ["IpoApplications"] = snapshot.Counts["IpoApplications"],
            ["Deposits"] = snapshot.Counts["Deposits"],
            ["Orders"] = snapshot.Counts["Orders"],
            ["Trades"] = snapshot.Counts["Trades"],
            ["Holdings"] = snapshot.Counts["Holdings"],
            ["LedgerEntries"] = snapshot.Counts["LedgerEntries"],
            ["PricePoints"] = snapshot.Counts["PricePoints"],
            ["WatchlistItems"] = snapshot.Counts["WatchlistItems"],
            ["NewsItems"] = 0,
            ["Settings"] = 0
        };
        foreach (var table in expectedInsert.Keys)
        {
            var before = beforeCounts.GetValueOrDefault(table);
            var after = afterCounts.GetValueOrDefault(table);
            if (after != before + expectedInsert[table])
                failures.Add($"target-existing-data-preserved: table {table} before={before} inserted={expectedInsert[table]} after={after}");
        }
        if (!failures.Any(f => f.StartsWith("target-existing-data-preserved", StringComparison.Ordinal)))
            checks.Add("target-existing-data-preserved");

        var expectedMapCounts = new Dictionary<string, long>(StringComparer.Ordinal)
        {
            [PromotionConstants.EntityUser] = snapshot.Counts["Users"],
            [PromotionConstants.EntityStock] = snapshot.Counts["Stocks"],
            [PromotionConstants.EntityIpo] = snapshot.Counts["Ipos"],
            [PromotionConstants.EntityIpoApplication] = snapshot.Counts["IpoApplications"],
            [PromotionConstants.EntityDeposit] = snapshot.Counts["Deposits"],
            [PromotionConstants.EntityOrder] = snapshot.Counts["Orders"],
            [PromotionConstants.EntityTrade] = snapshot.Counts["Trades"],
            [PromotionConstants.EntityHolding] = snapshot.Counts["Holdings"],
            [PromotionConstants.EntityLedgerEntry] = snapshot.Counts["LedgerEntries"],
            [PromotionConstants.EntityPricePoint] = snapshot.Counts["PricePoints"],
            [PromotionConstants.EntityWatchlistItem] = snapshot.Counts["WatchlistItems"]
        };
        var mapOk = true;
        foreach (var (entity, expected) in expectedMapCounts)
        {
            var count = await Db.LongAsync(target, targetTx,
                "SELECT COUNT(*)::bigint FROM hgen_promotion_id_map WHERE entity = @e", token,
                cmd => Db.Add(cmd, "e", NpgsqlDbType.Text).Value = entity);
            if (count != expected)
            {
                mapOk = false;
                failures.Add($"provenance-map-counts: {entity} expected {expected}, got {count}");
            }
        }
        Check("provenance-map-counts", mapOk);

        var newsCount = await Db.LongAsync(target, targetTx, "SELECT COUNT(*)::bigint FROM hgen_promotion_news", token);
        var actionCount = await Db.LongAsync(target, targetTx, "SELECT COUNT(*)::bigint FROM hgen_promotion_actions", token);
        var evidenceCount = await Db.LongAsync(target, targetTx, "SELECT COUNT(*)::bigint FROM hgen_promotion_evidence WHERE run_id = @r", token,
            cmd => Db.Add(cmd, "r", NpgsqlDbType.Bigint).Value = runId);
        var runStatus = await Db.StringAsync(target, targetTx, "SELECT status FROM hgen_promotion_runs WHERE run_id = @r", token,
            cmd => Db.Add(cmd, "r", NpgsqlDbType.Bigint).Value = runId);
        Check("private-news-actions-evidence",
            newsCount == manifest.TotalLong("newsItems") && actionCount == manifest.TotalLong("actions") &&
            evidenceCount == PromotionConstants.ExportFileNames.Length && runStatus == "pending" &&
            await CountSqlAsync(target, targetTx, "SELECT COUNT(*)::bigint FROM hgen_promotion_actions WHERE action_key = 'finalize:complete' AND kind = 'finalize'", token) == 1 &&
            await CountSqlAsync(target, targetTx, "SELECT (COUNT(*) - COUNT(DISTINCT action_key))::bigint FROM hgen_promotion_actions", token) == 0,
            $"news={newsCount} actions={actionCount} evidence={evidenceCount} run={runStatus}");
        Check("provenance-row-hashes-stored",
            await CountSqlAsync(target, targetTx, "SELECT COUNT(*)::bigint FROM hgen_promotion_id_map WHERE length(row_sha256) <> 64", token) == 0 &&
            await CountSqlAsync(target, targetTx, "SELECT COUNT(*)::bigint FROM hgen_promotion_news WHERE length(row_sha256) <> 64", token) == 0 &&
            await CountSqlAsync(target, targetTx, "SELECT COUNT(*)::bigint FROM hgen_promotion_actions WHERE length(row_sha256) <> 64", token) == 0);

        // Imported identity invariants.
        await using (var cmd = new NpgsqlCommand("""
            SELECT COUNT(*)::bigint,
                   COUNT(*) FILTER (WHERE u."Role" <> 2 OR u."IsBot" OR u."PasswordHash" <> @sentinel)::bigint,
                   COUNT(DISTINCT u."Email")::bigint,
                   COUNT(*) FILTER (WHERE right(u."Email", length(@suffix)) = @suffix)::bigint,
                   COUNT(*) FILTER (WHERE u."Email" = @company)::bigint,
                   COUNT(*) FILTER (WHERE u."Email" = @officer)::bigint
            FROM "Users" u
            JOIN hgen_promotion_id_map m ON m.entity = 'User' AND m.target_id = u."Id"
            """, target, targetTx))
        {
            Db.Add(cmd, "sentinel", NpgsqlDbType.Text).Value = PromotionConstants.NonfunctionalPasswordSentinel;
            Db.Add(cmd, "suffix", NpgsqlDbType.Text).Value = PromotionConstants.InvestorEmailSuffix;
            Db.Add(cmd, "company", NpgsqlDbType.Text).Value = PromotionConstants.CompanyEmail;
            Db.Add(cmd, "officer", NpgsqlDbType.Text).Value = PromotionConstants.OfficerEmail;
            await using var reader = await cmd.ExecuteReaderAsync(token);
            await reader.ReadAsync(token);
            var importedUsers = reader.GetInt64(0);
            var badUsers = reader.GetInt64(1);
            var distinctEmails = reader.GetInt64(2);
            var investorSuffix = reader.GetInt64(3);
            var company = reader.GetInt64(4);
            var officer = reader.GetInt64(5);
            Check("imported-users-investor-role-no-hash-no-bot-original-emails",
                importedUsers == manifest.TotalLong("users") && badUsers == 0 &&
                distinctEmails == importedUsers && investorSuffix == manifest.TotalLong("investors") &&
                company == 1 && officer == 1,
                $"users={importedUsers} bad={badUsers} distinct={distinctEmails} suffix={investorSuffix} company={company} officer={officer}");
        }

        var stockTargetId = await MappedIdAsync(target, targetTx, PromotionConstants.EntityStock, snapshot.SourceStockId, token);
        var ipoTargetId = await MappedIdAsync(target, targetTx, PromotionConstants.EntityIpo, snapshot.SourceIpoId, token);

        await using (var cmd = new NpgsqlCommand("""
            SELECT s."Symbol", s."TotalShares", s."CurrentPrice"
            FROM "Stocks" s WHERE s."Id" = @id
            """, target, targetTx))
        {
            Db.Add(cmd, "id", NpgsqlDbType.Integer).Value = checked((int)stockTargetId);
            await using var reader = await cmd.ExecuteReaderAsync(token);
            await reader.ReadAsync(token);
            var symbol = reader.GetString(0);
            var total = reader.GetInt64(1);
            var price = reader.GetDecimal(2);
            Check("imported-stock",
                symbol == PromotionConstants.Symbol && total == manifest.Company.TotalShares &&
                price == manifest.Candles[^1].Close,
                $"symbol={symbol} total={total} price={price}");
        }

        await using (var cmd = new NpgsqlCommand("""
            SELECT i."Symbol", i."TotalShares", i."SharesApplied", i."PricePerShare", i."Status",
                   EXISTS (SELECT 1 FROM hgen_promotion_id_map um WHERE um.entity = 'User' AND um.target_id = i."CompanyUserId")
            FROM "Ipos" i WHERE i."Id" = @id
            """, target, targetTx))
        {
            Db.Add(cmd, "id", NpgsqlDbType.Integer).Value = checked((int)ipoTargetId);
            await using var reader = await cmd.ExecuteReaderAsync(token);
            await reader.ReadAsync(token);
            Check("imported-ipo",
                reader.GetString(0) == PromotionConstants.Symbol &&
                reader.GetInt64(1) == manifest.Company.TotalShares &&
                reader.GetInt64(2) == manifest.Company.SharesRequested &&
                reader.GetDecimal(3) == manifest.Company.PricePerShare &&
                reader.GetInt32(4) == 4 && reader.GetBoolean(5));
        }

        // Applications.
        await using (var cmd = new NpgsqlCommand("""
            SELECT COUNT(*)::bigint,
                   COALESCE(SUM(a."SharesRequested"),0)::bigint,
                   COALESCE(SUM(a."SharesAllotted"),0)::bigint,
                   COALESCE(SUM(a."AmountPaid"),0),
                   COALESCE(SUM(a."AmountPaid" - a."SharesAllotted" * i."PricePerShare"),0),
                   COUNT(*) FILTER (WHERE a."Status" <> 1 OR a."IpoId" <> i."Id")::bigint,
                   COUNT(*) FILTER (WHERE NOT EXISTS (SELECT 1 FROM hgen_promotion_id_map um WHERE um.entity = 'User' AND um.target_id = a."UserId"))::bigint
            FROM "IpoApplications" a JOIN "Ipos" i ON i."Id" = @ipo
            WHERE a."IpoId" = @ipo
            """, target, targetTx))
        {
            Db.Add(cmd, "ipo", NpgsqlDbType.Integer).Value = checked((int)ipoTargetId);
            await using var reader = await cmd.ExecuteReaderAsync(token);
            await reader.ReadAsync(token);
            Check("imported-ipo-applications",
                reader.GetInt64(0) == manifest.TotalLong("ipoApplications") &&
                reader.GetInt64(1) == manifest.TotalLong("ipoSharesRequested") &&
                reader.GetInt64(2) == manifest.TotalLong("ipoSharesAllotted") &&
                reader.GetDecimal(3) == manifest.TotalDecimal("ipoProceedsNpr") + manifest.TotalDecimal("ipoRefundsNpr") &&
                reader.GetDecimal(4) == manifest.TotalDecimal("ipoRefundsNpr") &&
                reader.GetInt64(5) == 0 && reader.GetInt64(6) == 0,
                $"rows={reader.GetInt64(0)}");
        }

        // Deposits.
        await using (var cmd = new NpgsqlCommand("""
            SELECT COUNT(*)::bigint,
                   COALESCE(SUM(d."Amount"),0),
                   COUNT(*) FILTER (WHERE d."Method" <> 1 OR d."Status" <> 1 OR d."ReferenceId" = '')::bigint,
                   COUNT(DISTINCT d."ReferenceId")::bigint,
                   COUNT(*) FILTER (WHERE NOT EXISTS (SELECT 1 FROM hgen_promotion_id_map um WHERE um.entity = 'User' AND um.target_id = d."UserId"))::bigint,
                   COUNT(*) FILTER (WHERE NOT EXISTS (
                       SELECT 1 FROM "LedgerEntries" l
                       WHERE l."UserId" = d."UserId" AND l."ReferenceId" = d."ReferenceId"
                         AND l."Type" = 'Deposit' AND l."Amount" = d."Amount" AND l."HappenedAt" = d."MadeAt"))::bigint
            FROM "Deposits" d
            JOIN hgen_promotion_id_map m ON m.entity = 'Deposit' AND m.target_id = d."Id"
            """, target, targetTx))
        {
            await using var reader = await cmd.ExecuteReaderAsync(token);
            await reader.ReadAsync(token);
            Check("imported-deposits",
                reader.GetInt64(0) == manifest.TotalLong("deposits") &&
                reader.GetDecimal(1) == manifest.TotalDecimal("depositsNpr") &&
                reader.GetInt64(2) == 0 && reader.GetInt64(3) == reader.GetInt64(0) &&
                reader.GetInt64(4) == 0 && reader.GetInt64(5) == 0,
                $"rows={reader.GetInt64(0)} sum={reader.GetDecimal(1)}");
        }

        // Ledger replay and ending cash.
        var ledgerCount = await Db.LongAsync(target, targetTx, """
            SELECT COUNT(*)::bigint FROM "LedgerEntries" l
            JOIN hgen_promotion_id_map m ON m.entity = 'LedgerEntry' AND m.target_id = l."Id"
            """, token);
        var ledgerSum = await Db.DecimalAsync(target, targetTx, """
            SELECT COALESCE(SUM(l."Amount"),0) FROM "LedgerEntries" l
            JOIN hgen_promotion_id_map m ON m.entity = 'LedgerEntry' AND m.target_id = l."Id"
            """, token);
        var welcomeCount = await Db.LongAsync(target, targetTx, """
            SELECT COUNT(*)::bigint FROM "LedgerEntries" l
            JOIN hgen_promotion_id_map m ON m.entity = 'LedgerEntry' AND m.target_id = l."Id"
            WHERE l."Type" = 'WelcomeBonus'
            """, token);
        var orphanLedger = await Db.LongAsync(target, targetTx, """
            SELECT COUNT(*)::bigint FROM "LedgerEntries" l
            JOIN hgen_promotion_id_map m ON m.entity = 'LedgerEntry' AND m.target_id = l."Id"
            WHERE NOT EXISTS (SELECT 1 FROM hgen_promotion_id_map um WHERE um.entity = 'User' AND um.target_id = l."UserId")
            """, token);
        var replayMismatch = await Db.LongAsync(target, targetTx, """
            SELECT COUNT(*)::bigint FROM "Users" u
            JOIN hgen_promotion_id_map um ON um.entity = 'User' AND um.target_id = u."Id"
            LEFT JOIN (SELECT "UserId", SUM("Amount") AS total FROM "LedgerEntries" GROUP BY "UserId") l
              ON l."UserId" = u."Id"
            WHERE u."WalletBalance" <> COALESCE(l.total, 0)
            """, token);
        var importedCash = await Db.DecimalAsync(target, targetTx, """
            SELECT COALESCE(SUM(u."WalletBalance"),0) FROM "Users" u
            JOIN hgen_promotion_id_map um ON um.entity = 'User' AND um.target_id = u."Id"
            """, token);
        Check("imported-ledger-replay-and-ending-cash",
            ledgerCount == manifest.TotalLong("ledgerEntries") &&
            ledgerSum == manifest.TotalDecimal("investorCashNpr") &&
            welcomeCount == 0 && orphanLedger == 0 && replayMismatch == 0 &&
            importedCash == manifest.TotalDecimal("investorCashNpr"),
            $"rows={ledgerCount} sum={ledgerSum} welcome={welcomeCount} orphan={orphanLedger} replayMismatch={replayMismatch} cash={importedCash}");

        // Orders: no open orders, no reserves, valid references.
        await using (var cmd = new NpgsqlCommand("""
            SELECT COUNT(*)::bigint,
                   COUNT(*) FILTER (WHERE o."Status" = 0)::bigint,
                   COALESCE(SUM(o."ReservedCash"),0),
                   COUNT(*) FILTER (WHERE NOT EXISTS (SELECT 1 FROM hgen_promotion_id_map um WHERE um.entity = 'User' AND um.target_id = o."UserId"))::bigint,
                   COUNT(*) FILTER (WHERE NOT EXISTS (SELECT 1 FROM hgen_promotion_id_map sm WHERE sm.entity = 'Stock' AND sm.target_id = o."StockId"))::bigint
            FROM "Orders" o
            JOIN hgen_promotion_id_map m ON m.entity = 'Order' AND m.target_id = o."Id"
            """, target, targetTx))
        {
            await using var reader = await cmd.ExecuteReaderAsync(token);
            await reader.ReadAsync(token);
            Check("imported-orders-no-open-and-references",
                reader.GetInt64(0) == snapshot.Counts["Orders"] && reader.GetInt64(1) == 0 &&
                reader.GetDecimal(2) == manifest.TotalDecimal("openBuyReserveNpr") &&
                reader.GetInt64(3) == 0 && reader.GetInt64(4) == 0,
                $"orders={reader.GetInt64(0)} open={reader.GetInt64(1)} reserved={reader.GetDecimal(2)}");
        }

        // Trades.
        await using (var cmd = new NpgsqlCommand("""
            SELECT COUNT(*)::bigint,
                   COALESCE(SUM(t."Quantity"),0)::bigint,
                   COALESCE(SUM(t."TotalValue"),0),
                   COUNT(*) FILTER (WHERE t."StockId" <> @stock)::bigint,
                   COUNT(*) FILTER (WHERE NOT EXISTS (SELECT 1 FROM hgen_promotion_id_map om WHERE om.entity = 'Order' AND om.target_id = t."BuyOrderId")
                                       OR NOT EXISTS (SELECT 1 FROM hgen_promotion_id_map om WHERE om.entity = 'Order' AND om.target_id = t."SellOrderId")
                                       OR NOT EXISTS (SELECT 1 FROM hgen_promotion_id_map um WHERE um.entity = 'User' AND um.target_id = t."BuyerId")
                                       OR NOT EXISTS (SELECT 1 FROM hgen_promotion_id_map um WHERE um.entity = 'User' AND um.target_id = t."SellerId"))::bigint,
                   COUNT(*) FILTER (WHERE bo."Side" <> 0 OR so."Side" <> 1 OR bo."UserId" <> t."BuyerId"
                                       OR so."UserId" <> t."SellerId" OR bo."StockId" <> t."StockId" OR so."StockId" <> t."StockId")::bigint
            FROM "Trades" t
            JOIN hgen_promotion_id_map m ON m.entity = 'Trade' AND m.target_id = t."Id"
            LEFT JOIN "Orders" bo ON bo."Id" = t."BuyOrderId"
            LEFT JOIN "Orders" so ON so."Id" = t."SellOrderId"
            """, target, targetTx))
        {
            Db.Add(cmd, "stock", NpgsqlDbType.Integer).Value = checked((int)stockTargetId);
            await using var reader = await cmd.ExecuteReaderAsync(token);
            await reader.ReadAsync(token);
            Check("imported-trades-fills-references",
                reader.GetInt64(0) == manifest.TotalLong("trades") &&
                reader.GetInt64(1) == manifest.TotalLong("tradeVolume") &&
                reader.GetDecimal(2) == manifest.TotalDecimal("tradeNotionalNpr") &&
                reader.GetInt64(3) == 0 && reader.GetInt64(4) == 0 && reader.GetInt64(5) == 0,
                $"trades={reader.GetInt64(0)} volume={reader.GetInt64(1)} notional={reader.GetDecimal(2)}");
        }

        // Price points and final close.
        var pointCount = await Db.LongAsync(target, targetTx, """
            SELECT COUNT(*)::bigint FROM "PricePoints" p
            JOIN hgen_promotion_id_map m ON m.entity = 'PricePoint' AND m.target_id = p."Id"
            WHERE p."StockId" = @stock
            """, token, cmd => Db.Add(cmd, "stock", NpgsqlDbType.Integer).Value = checked((int)stockTargetId));
        var pointTotal = await Db.LongAsync(target, targetTx, """
            SELECT COUNT(*)::bigint FROM "PricePoints" p
            JOIN hgen_promotion_id_map m ON m.entity = 'PricePoint' AND m.target_id = p."Id"
            """, token);
        var lastTrade = await SourceValidator.ReadLastTradeAsync(target, targetTx, stockTargetId, token);
        var lastPoint = await SourceValidator.ReadLastPricePointAsync(target, targetTx, stockTargetId, token);
        var targetStockPrice = await Db.DecimalAsync(target, targetTx,
            "SELECT \"CurrentPrice\" FROM \"Stocks\" WHERE \"Id\" = @id", token,
            cmd => Db.Add(cmd, "id", NpgsqlDbType.Integer).Value = checked((int)stockTargetId));
        Check("imported-pricepoints-and-final-close",
            pointCount == manifest.TotalLong("pricePoints") && pointTotal == pointCount &&
            pointCount == manifest.TotalLong("trades") &&
            lastPoint.Price == lastTrade.Price && lastPoint.RecordedAtUtc == lastTrade.TradedAtUtc &&
            lastTrade.Price == targetStockPrice && targetStockPrice == manifest.Candles[^1].Close,
            $"points={pointCount}/{pointTotal} lastTrade={lastTrade.Price} lastPoint={lastPoint.Price} stock={targetStockPrice}");

        // Holdings.
        await using (var cmd = new NpgsqlCommand("""
            SELECT COUNT(*)::bigint,
                   COALESCE(SUM(h."Quantity"),0)::bigint,
                   COUNT(*) FILTER (WHERE NOT EXISTS (SELECT 1 FROM hgen_promotion_id_map um WHERE um.entity = 'User' AND um.target_id = h."UserId")
                                       OR NOT EXISTS (SELECT 1 FROM hgen_promotion_id_map sm WHERE sm.entity = 'Stock' AND sm.target_id = h."StockId")
                                       OR h."Quantity" <= 0)::bigint,
                   COUNT(*) FILTER (WHERE u."IsBot")::bigint
            FROM "Holdings" h
            JOIN hgen_promotion_id_map m ON m.entity = 'Holding' AND m.target_id = h."Id"
            LEFT JOIN "Users" u ON u."Id" = h."UserId"
            """, target, targetTx))
        {
            await using var reader = await cmd.ExecuteReaderAsync(token);
            await reader.ReadAsync(token);
            Check("imported-holdings",
                reader.GetInt64(0) == manifest.TotalLong("holdingsRows") &&
                reader.GetInt64(1) == manifest.TotalLong("holdingsShares") &&
                reader.GetInt64(2) == 0 && reader.GetInt64(3) == 0,
                $"rows={reader.GetInt64(0)} shares={reader.GetInt64(1)}");
        }
        var uniqueHoldings = await Db.LongAsync(target, targetTx, """
            SELECT COUNT(*)::bigint FROM (
                SELECT DISTINCT h."UserId", h."StockId" FROM "Holdings" h
                JOIN hgen_promotion_id_map m ON m.entity = 'Holding' AND m.target_id = h."Id") x
            """, token);
        Check("imported-holdings-unique", uniqueHoldings == manifest.TotalLong("holdingsRows"));

        var watchlistOrphans = await Db.LongAsync(target, targetTx, """
            SELECT COUNT(*)::bigint FROM "WatchlistItems" w
            JOIN hgen_promotion_id_map m ON m.entity = 'WatchlistItem' AND m.target_id = w."Id"
            WHERE NOT EXISTS (SELECT 1 FROM hgen_promotion_id_map um WHERE um.entity = 'User' AND um.target_id = w."UserId")
               OR NOT EXISTS (SELECT 1 FROM hgen_promotion_id_map sm WHERE sm.entity = 'Stock' AND sm.target_id = w."StockId")
            """, token);
        Check("imported-watchlist-references", watchlistOrphans == 0);

        Check("global-news-settings-untouched",
            afterCounts.GetValueOrDefault("NewsItems") == beforeCounts.GetValueOrDefault("NewsItems") &&
            afterCounts.GetValueOrDefault("Settings") == beforeCounts.GetValueOrDefault("Settings"));

        try
        {
            await SourceValidator.VerifyOhlcvAsync(target, targetTx, stockTargetId, manifest.Candles, "target", token);
            checks.Add("imported-daily-ohlcv-exact-vs-exports");
        }
        catch (PromotionGateException ex)
        {
            failures.Add("imported-daily-ohlcv-exact-vs-exports: " + ex.Message);
        }

        var sequenceOk = true;
        foreach (var table in PromotionConstants.IdTableNames)
        {
            var sequence = await Db.StringAsync(target, targetTx, "SELECT pg_get_serial_sequence(@t, 'Id')", token,
                cmd => Db.Add(cmd, "t", NpgsqlDbType.Text).Value = "public.\"" + table + "\"");
            if (string.IsNullOrWhiteSpace(sequence))
            {
                sequenceOk = false;
                failures.Add($"sequences-advanced: missing sequence for {table}");
                continue;
            }
            var maxId = await Db.LongAsync(target, targetTx, $"SELECT COALESCE(MAX(\"Id\"),0)::bigint FROM \"{table}\"", token);
            var last = await Db.LongAsync(target, targetTx, $"SELECT last_value::bigint FROM {sequence}", token);
            if (last < maxId)
            {
                sequenceOk = false;
                failures.Add($"sequences-advanced: {table} sequence last_value={last} < maxId={maxId}");
            }
        }
        if (sequenceOk) checks.Add("sequences-advanced");

        Check("offsets-recorded", PromotionConstants.IdTableNames.All(t => offsets.ContainsKey(t)));

        if (failures.Count > 0)
            throw new PromotionGateException("verification", "Post-import verification failed: " + string.Join("; ", failures));
        return checks;
    }

    public static async Task<List<string>> VerifyRerunAsync(
        NpgsqlConnection source, NpgsqlTransaction sourceTx,
        NpgsqlConnection target, NpgsqlTransaction targetTx,
        SourceSnapshot snapshot, ExportManifest manifest, long runId,
        CancellationToken token)
    {
        var checks = new List<string>();
        var sourceFailures = new List<string>();
        var targetFailures = new List<string>();

        var loaded = await ProvenanceStore.LoadMapsAsync(target, targetTx, token);
        var maps = loaded.Maps;
        var newsHashes = loaded.NewsHashes;
        var actionHashes = loaded.ActionHashes;

        var expectedEntityRows = new Dictionary<string, long>(StringComparer.Ordinal)
        {
            [PromotionConstants.EntityUser] = snapshot.Counts["Users"],
            [PromotionConstants.EntityStock] = snapshot.Counts["Stocks"],
            [PromotionConstants.EntityIpo] = snapshot.Counts["Ipos"],
            [PromotionConstants.EntityIpoApplication] = snapshot.Counts["IpoApplications"],
            [PromotionConstants.EntityDeposit] = snapshot.Counts["Deposits"],
            [PromotionConstants.EntityOrder] = snapshot.Counts["Orders"],
            [PromotionConstants.EntityTrade] = snapshot.Counts["Trades"],
            [PromotionConstants.EntityHolding] = snapshot.Counts["Holdings"],
            [PromotionConstants.EntityLedgerEntry] = snapshot.Counts["LedgerEntries"],
            [PromotionConstants.EntityPricePoint] = snapshot.Counts["PricePoints"],
            [PromotionConstants.EntityWatchlistItem] = snapshot.Counts["WatchlistItems"]
        };
        foreach (var (entity, expected) in expectedEntityRows)
        {
            var actual = maps.Keys.Count(k => k.Entity == entity);
            if (actual != expected)
                targetFailures.Add($"rerun-map-count: {entity} expected {expected}, got {actual}");
        }
        if (newsHashes.Count != manifest.TotalLong("newsItems"))
            targetFailures.Add($"rerun-news-count: expected {manifest.TotalLong("newsItems")}, got {newsHashes.Count}");
        if (actionHashes.Count != manifest.TotalLong("actions"))
            targetFailures.Add($"rerun-action-count: expected {manifest.TotalLong("actions")}, got {actionHashes.Count}");

        var seen = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var entity in expectedEntityRows.Keys) seen[entity] = 0;

        await VerifySourceUsersAsync(source, sourceTx, maps, seen, token, sourceFailures);
        await VerifySourceStocksAsync(source, sourceTx, maps, seen, token, sourceFailures);
        await VerifySourceIposAsync(source, sourceTx, maps, seen, token, sourceFailures);
        await VerifySourceIpoApplicationsAsync(source, sourceTx, maps, seen, token, sourceFailures);
        await VerifySourceDepositsAsync(source, sourceTx, maps, seen, token, sourceFailures);
        await VerifySourceOrdersAsync(source, sourceTx, maps, seen, token, sourceFailures);
        await VerifySourceTradesAsync(source, sourceTx, maps, seen, token, sourceFailures);
        await VerifySourceHoldingsAsync(source, sourceTx, maps, seen, token, sourceFailures);
        await VerifySourceLedgerAsync(source, sourceTx, maps, seen, token, sourceFailures);
        await VerifySourcePricePointsAsync(source, sourceTx, maps, seen, token, sourceFailures);
        await VerifySourceWatchlistAsync(source, sourceTx, maps, seen, token, sourceFailures);
        await VerifySourceNewsAsync(source, sourceTx, newsHashes, token, sourceFailures);
        await VerifySourceActionsAsync(source, sourceTx, actionHashes, token, sourceFailures);

        foreach (var (entity, expected) in expectedEntityRows)
        {
            if (seen[entity] != expected)
                sourceFailures.Add($"rerun-source-row-count: {entity} expected {expected}, streamed {seen[entity]}");
        }
        if (sourceFailures.Count == 0)
            checks.Add("rerun-provenance-source-row-hashes-verified");

        // Target mapped rows must still exist; immutable imported rows must equal the
        // source rows after remapping, while mutable rows (wallet, holdings, stock
        // price) and unmapped later activity are left untouched.
        var targetTables = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [PromotionConstants.EntityUser] = "Users",
            [PromotionConstants.EntityStock] = "Stocks",
            [PromotionConstants.EntityIpo] = "Ipos",
            [PromotionConstants.EntityIpoApplication] = "IpoApplications",
            [PromotionConstants.EntityDeposit] = "Deposits",
            [PromotionConstants.EntityOrder] = "Orders",
            [PromotionConstants.EntityTrade] = "Trades",
            [PromotionConstants.EntityHolding] = "Holdings",
            [PromotionConstants.EntityLedgerEntry] = "LedgerEntries",
            [PromotionConstants.EntityPricePoint] = "PricePoints",
            [PromotionConstants.EntityWatchlistItem] = "WatchlistItems"
        };
        var existenceOk = true;
        foreach (var (entity, table) in targetTables)
        {
            var expected = maps.Keys.Count(k => k.Entity == entity);
            var count = await Db.LongAsync(target, targetTx, $"""
                SELECT COUNT(*)::bigint FROM "{table}" t
                JOIN hgen_promotion_id_map m ON m.entity = @e AND m.target_id = t."Id"
                """, token, cmd => Db.Add(cmd, "e", NpgsqlDbType.Text).Value = entity);
            if (count != expected)
            {
                existenceOk = false;
                targetFailures.Add($"rerun-target-exists: {entity} expected {expected}, found {count}");
            }
        }
        if (existenceOk) checks.Add("rerun-target-mapped-rows-exist");

        var targetNews = await Db.LongAsync(target, targetTx, "SELECT COUNT(*)::bigint FROM hgen_promotion_news WHERE run_id = @r", token,
            cmd => Db.Add(cmd, "r", NpgsqlDbType.Bigint).Value = runId);
        var targetActions = await Db.LongAsync(target, targetTx, "SELECT COUNT(*)::bigint FROM hgen_promotion_actions WHERE run_id = @r", token,
            cmd => Db.Add(cmd, "r", NpgsqlDbType.Bigint).Value = runId);
        if (targetNews != newsHashes.Count || targetActions != actionHashes.Count)
            targetFailures.Add($"rerun-private-tables: news={targetNews}/{newsHashes.Count} actions={targetActions}/{actionHashes.Count}");

        await using (var cmd = new NpgsqlCommand("""
            SELECT COUNT(*)::bigint,
                   COUNT(*) FILTER (WHERE u."Role" <> 2 OR u."IsBot" OR u."PasswordHash" <> @sentinel)::bigint,
                   COUNT(DISTINCT u."Email")::bigint,
                   COUNT(*) FILTER (WHERE right(u."Email", length(@suffix)) = @suffix)::bigint,
                   COUNT(*) FILTER (WHERE u."Email" = @company)::bigint,
                   COUNT(*) FILTER (WHERE u."Email" = @officer)::bigint
            FROM "Users" u
            JOIN hgen_promotion_id_map m ON m.entity = 'User' AND m.target_id = u."Id"
            """, target, targetTx))
        {
            Db.Add(cmd, "sentinel", NpgsqlDbType.Text).Value = PromotionConstants.NonfunctionalPasswordSentinel;
            Db.Add(cmd, "suffix", NpgsqlDbType.Text).Value = PromotionConstants.InvestorEmailSuffix;
            Db.Add(cmd, "company", NpgsqlDbType.Text).Value = PromotionConstants.CompanyEmail;
            Db.Add(cmd, "officer", NpgsqlDbType.Text).Value = PromotionConstants.OfficerEmail;
            await using var reader = await cmd.ExecuteReaderAsync(token);
            await reader.ReadAsync(token);
            if (reader.GetInt64(0) != manifest.TotalLong("users") || reader.GetInt64(1) != 0 ||
                reader.GetInt64(2) != manifest.TotalLong("users") ||
                reader.GetInt64(3) != manifest.TotalLong("investors") ||
                reader.GetInt64(4) != 1 || reader.GetInt64(5) != 1)
                targetFailures.Add("rerun-user-invariants: imported identity invariants no longer hold.");
        }

        await VerifyTargetUsersAsync(source, sourceTx, target, targetTx, maps, token, targetFailures);
        await VerifyTargetStocksAsync(source, sourceTx, target, targetTx, maps, token, targetFailures);
        await VerifyTargetIposAsync(source, sourceTx, target, targetTx, maps, token, targetFailures);
        await VerifyTargetIpoApplicationsAsync(source, sourceTx, target, targetTx, maps, token, targetFailures);
        await VerifyTargetDepositsAsync(source, sourceTx, target, targetTx, maps, token, targetFailures);
        await VerifyTargetOrdersAsync(source, sourceTx, target, targetTx, maps, token, targetFailures);
        await VerifyTargetTradesAsync(source, sourceTx, target, targetTx, maps, token, targetFailures);
        await VerifyTargetHoldingsAsync(source, sourceTx, target, targetTx, maps, token, targetFailures);
        await VerifyTargetLedgerAsync(source, sourceTx, target, targetTx, maps, token, targetFailures);
        await VerifyTargetPricePointsAsync(source, sourceTx, target, targetTx, maps, token, targetFailures);
        await VerifyTargetWatchlistAsync(source, sourceTx, target, targetTx, maps, token, targetFailures);
        await VerifyTargetNewsAsync(source, sourceTx, target, targetTx, token, targetFailures);
        await VerifyTargetActionsAsync(source, sourceTx, target, targetTx, token, targetFailures);

        if (sourceFailures.Count > 0)
            throw new PromotionGateException("source-mismatch",
                "Verified rerun source check failed: " + string.Join("; ", sourceFailures));
        if (targetFailures.Count > 0)
            throw new PromotionGateException("verification",
                "Verified rerun target check failed: " + string.Join("; ", targetFailures));
        checks.Add("rerun-target-immutable-rows-match-source-remap");
        checks.Add("rerun-target-identity-invariants");
        checks.Add("rerun-read-only-no-activity-reset");
        return checks;
    }

    private static async Task CompareMappedRowsAsync(
        NpgsqlConnection source, NpgsqlTransaction sourceTx, string sourceSql,
        NpgsqlConnection target, NpgsqlTransaction targetTx, string targetSql, string entity,
        Dictionary<(string Entity, long SourceId), MapEntry> maps, CancellationToken token,
        List<string> failures,
        Action<NpgsqlDataReader, NpgsqlDataReader, long, long, Dictionary<(string Entity, long SourceId), MapEntry>, List<string>> compare)
    {
        await using var sCmd = new NpgsqlCommand(sourceSql, source, sourceTx);
        await using var tCmd = new NpgsqlCommand(targetSql, target, targetTx);
        await using var sReader = await sCmd.ExecuteReaderAsync(token);
        await using var tReader = await tCmd.ExecuteReaderAsync(token);
        while (true)
        {
            var hasSource = await sReader.ReadAsync(token);
            var hasTarget = await tReader.ReadAsync(token);
            if (!hasSource && !hasTarget) break;
            if (hasSource != hasTarget)
            {
                failures.Add($"rerun-target-row-count: {entity} source/target mapped row count differs.");
                break;
            }
            var sourceId = sReader.GetInt32(0);
            var targetSourceId = tReader.GetInt64(0);
            var targetId = Convert.ToInt64(tReader.GetValue(1));
            if (targetSourceId != sourceId)
            {
                failures.Add($"rerun-target-map-order: {entity} source id {sourceId} mapped to {targetSourceId}.");
                break;
            }
            if (!maps.TryGetValue((entity, sourceId), out var entry) || entry.TargetId != targetId)
                failures.Add($"rerun-target-map: {entity} source id {sourceId} target id {targetId} disagrees with provenance map.");
            compare(sReader, tReader, sourceId, targetId, maps, failures);
        }
    }

    private static int MappedInt(Dictionary<(string Entity, long SourceId), MapEntry> maps, string entity,
        long sourceId, List<string> failures)
    {
        if (maps.TryGetValue((entity, sourceId), out var entry) && entry.TargetId is > 0 and <= int.MaxValue)
            return (int)entry.TargetId;
        failures.Add($"rerun-target-map: missing/invalid {entity} mapping for source id {sourceId}.");
        return -1;
    }

    private static bool SameDateTime(NpgsqlDataReader source, int sourceIndex, NpgsqlDataReader target, int targetIndex)
    {
        var sourceNull = source.IsDBNull(sourceIndex);
        var targetNull = target.IsDBNull(targetIndex);
        if (sourceNull || targetNull) return sourceNull == targetNull;
        return RowHashing.Utc(source.GetDateTime(sourceIndex)) == RowHashing.Utc(target.GetDateTime(targetIndex));
    }

    private static void CheckTargetEqual<T>(NpgsqlDataReader source, int sourceIndex, NpgsqlDataReader target,
        int targetIndex, string entity, long sourceId, string column, List<string> failures)
    {
        var equal = source.IsDBNull(sourceIndex) || target.IsDBNull(targetIndex)
            ? source.IsDBNull(sourceIndex) && target.IsDBNull(targetIndex)
            : EqualityComparer<T>.Default.Equals(source.GetFieldValue<T>(sourceIndex), target.GetFieldValue<T>(targetIndex));
        if (!equal)
            failures.Add($"rerun-target-mismatch: {entity} source id {sourceId} column {column} differs from source/remap.");
    }

    private static void CheckTargetIntEqual(NpgsqlDataReader source, int sourceIndex, NpgsqlDataReader target,
        int targetIndex, string entity, long sourceId, string column, List<string> failures)
    {
        if (source.GetInt32(sourceIndex) != target.GetInt32(targetIndex))
            failures.Add($"rerun-target-mismatch: {entity} source id {sourceId} column {column} differs from source/remap.");
    }

    private static void CheckTargetMappedInt(NpgsqlDataReader source, int sourceIndex, NpgsqlDataReader target,
        int targetIndex, string entity, long sourceId, string column, string mapEntity,
        Dictionary<(string Entity, long SourceId), MapEntry> maps, List<string> failures)
    {
        var expected = MappedInt(maps, mapEntity, source.GetInt32(sourceIndex), failures);
        if (expected != target.GetInt32(targetIndex))
            failures.Add($"rerun-target-mismatch: {entity} source id {sourceId} column {column} differs from source/remap.");
    }

    private static void CheckTargetDateTime(NpgsqlDataReader source, int sourceIndex, NpgsqlDataReader target,
        int targetIndex, string entity, long sourceId, string column, List<string> failures)
    {
        if (!SameDateTime(source, sourceIndex, target, targetIndex))
            failures.Add($"rerun-target-mismatch: {entity} source id {sourceId} column {column} differs from source/remap.");
    }

    private static async Task VerifyTargetUsersAsync(NpgsqlConnection source, NpgsqlTransaction sourceTx,
        NpgsqlConnection target, NpgsqlTransaction targetTx,
        Dictionary<(string Entity, long SourceId), MapEntry> maps, CancellationToken token, List<string> failures)
    {
        await CompareMappedRowsAsync(source, sourceTx,
            """SELECT "Id", "FullName", "Email", "BotStyle", "JoinedAt" FROM "Users" ORDER BY "Id" """,
            target, targetTx,
            """
            SELECT m.source_id, u."Id", u."FullName", u."Email", u."BotStyle", u."JoinedAt",
                   u."Role", u."IsBot", u."PasswordHash"
            FROM "Users" u JOIN hgen_promotion_id_map m ON m.entity = 'User' AND m.target_id = u."Id"
            ORDER BY m.source_id
            """,
            PromotionConstants.EntityUser, maps, token, failures,
            (s, t, sid, _, _, f) =>
            {
                if (s.GetInt32(0) != t.GetInt64(0))
                    f.Add($"rerun-target-mismatch: User source id {sid} mapped id order differs.");
                CheckTargetEqual<string>(s, 1, t, 2, "User", sid, "FullName", f);
                CheckTargetEqual<string>(s, 2, t, 3, "User", sid, "Email", f);
                CheckTargetEqual<string>(s, 3, t, 4, "User", sid, "BotStyle", f);
                CheckTargetDateTime(s, 4, t, 5, "User", sid, "JoinedAt", f);
                if (t.GetInt32(6) != PromotionConstants.InvestorRoleValue)
                    f.Add($"rerun-target-mismatch: User source id {sid} Role is not Investor.");
                if (t.GetBoolean(7))
                    f.Add($"rerun-target-mismatch: User source id {sid} IsBot is true.");
                if (t.GetString(8) != PromotionConstants.NonfunctionalPasswordSentinel)
                    f.Add($"rerun-target-mismatch: User source id {sid} password sentinel changed.");
            });
    }

    private static async Task VerifyTargetStocksAsync(NpgsqlConnection source, NpgsqlTransaction sourceTx,
        NpgsqlConnection target, NpgsqlTransaction targetTx,
        Dictionary<(string Entity, long SourceId), MapEntry> maps, CancellationToken token, List<string> failures)
    {
        await CompareMappedRowsAsync(source, sourceTx,
            """SELECT "Id", "Symbol", "CompanyName", "Sector", "TotalShares", "IsActive", "ListedAt" FROM "Stocks" ORDER BY "Id" """,
            target, targetTx,
            """
            SELECT m.source_id, s."Id", s."Symbol", s."CompanyName", s."Sector", s."TotalShares", s."IsActive", s."ListedAt"
            FROM "Stocks" s JOIN hgen_promotion_id_map m ON m.entity = 'Stock' AND m.target_id = s."Id"
            ORDER BY m.source_id
            """,
            PromotionConstants.EntityStock, maps, token, failures,
            (s, t, sid, _, _, f) =>
            {
                CheckTargetEqual<string>(s, 1, t, 2, "Stock", sid, "Symbol", f);
                CheckTargetEqual<string>(s, 2, t, 3, "Stock", sid, "CompanyName", f);
                CheckTargetEqual<string>(s, 3, t, 4, "Stock", sid, "Sector", f);
                CheckTargetEqual<long>(s, 4, t, 5, "Stock", sid, "TotalShares", f);
                CheckTargetEqual<bool>(s, 5, t, 6, "Stock", sid, "IsActive", f);
                CheckTargetDateTime(s, 6, t, 7, "Stock", sid, "ListedAt", f);
            });
    }

    private static async Task VerifyTargetIposAsync(NpgsqlConnection source, NpgsqlTransaction sourceTx,
        NpgsqlConnection target, NpgsqlTransaction targetTx,
        Dictionary<(string Entity, long SourceId), MapEntry> maps, CancellationToken token, List<string> failures)
    {
        await CompareMappedRowsAsync(source, sourceTx,
            """
            SELECT "Id", "CompanyUserId", "CompanyName", "Symbol", "Sector", "Description",
                   "ContactEmail", "ContactPhone", "TotalShares", "SharesApplied", "PricePerShare",
                   "Status", "ProposedOpenDate", "OpenDate", "RejectionReason", "SubmittedAt",
                   "ReviewedAt", "OpenedAt", "AllottedAt"
            FROM "Ipos" ORDER BY "Id"
            """,
            target, targetTx,
            """
            SELECT m.source_id, i."Id", i."CompanyUserId", i."CompanyName", i."Symbol", i."Sector", i."Description",
                   i."ContactEmail", i."ContactPhone", i."TotalShares", i."SharesApplied", i."PricePerShare",
                   i."Status", i."ProposedOpenDate", i."OpenDate", i."RejectionReason", i."SubmittedAt",
                   i."ReviewedAt", i."OpenedAt", i."AllottedAt"
            FROM "Ipos" i JOIN hgen_promotion_id_map m ON m.entity = 'Ipo' AND m.target_id = i."Id"
            ORDER BY m.source_id
            """,
            PromotionConstants.EntityIpo, maps, token, failures,
            (s, t, sid, _, m, f) =>
            {
                CheckTargetMappedInt(s, 1, t, 2, "Ipo", sid, "CompanyUserId", PromotionConstants.EntityUser, m, f);
                CheckTargetEqual<string>(s, 2, t, 3, "Ipo", sid, "CompanyName", f);
                CheckTargetEqual<string>(s, 3, t, 4, "Ipo", sid, "Symbol", f);
                CheckTargetEqual<string>(s, 4, t, 5, "Ipo", sid, "Sector", f);
                CheckTargetEqual<string>(s, 5, t, 6, "Ipo", sid, "Description", f);
                CheckTargetEqual<string>(s, 6, t, 7, "Ipo", sid, "ContactEmail", f);
                CheckTargetEqual<string>(s, 7, t, 8, "Ipo", sid, "ContactPhone", f);
                CheckTargetEqual<long>(s, 8, t, 9, "Ipo", sid, "TotalShares", f);
                CheckTargetEqual<long>(s, 9, t, 10, "Ipo", sid, "SharesApplied", f);
                CheckTargetEqual<decimal>(s, 10, t, 11, "Ipo", sid, "PricePerShare", f);
                CheckTargetIntEqual(s, 11, t, 12, "Ipo", sid, "Status", f);
                CheckTargetDateTime(s, 12, t, 13, "Ipo", sid, "ProposedOpenDate", f);
                CheckTargetDateTime(s, 13, t, 14, "Ipo", sid, "OpenDate", f);
                CheckTargetEqual<string>(s, 14, t, 15, "Ipo", sid, "RejectionReason", f);
                CheckTargetDateTime(s, 15, t, 16, "Ipo", sid, "SubmittedAt", f);
                CheckTargetDateTime(s, 16, t, 17, "Ipo", sid, "ReviewedAt", f);
                CheckTargetDateTime(s, 17, t, 18, "Ipo", sid, "OpenedAt", f);
                CheckTargetDateTime(s, 18, t, 19, "Ipo", sid, "AllottedAt", f);
            });
    }

    private static async Task VerifyTargetIpoApplicationsAsync(NpgsqlConnection source, NpgsqlTransaction sourceTx,
        NpgsqlConnection target, NpgsqlTransaction targetTx,
        Dictionary<(string Entity, long SourceId), MapEntry> maps, CancellationToken token, List<string> failures)
    {
        await CompareMappedRowsAsync(source, sourceTx,
            """SELECT "Id", "IpoId", "UserId", "SharesRequested", "SharesAllotted", "AmountPaid", "Status", "AppliedAt" FROM "IpoApplications" ORDER BY "Id" """,
            target, targetTx,
            """
            SELECT m.source_id, a."Id", a."IpoId", a."UserId", a."SharesRequested", a."SharesAllotted",
                   a."AmountPaid", a."Status", a."AppliedAt"
            FROM "IpoApplications" a JOIN hgen_promotion_id_map m ON m.entity = 'IpoApplication' AND m.target_id = a."Id"
            ORDER BY m.source_id
            """,
            PromotionConstants.EntityIpoApplication, maps, token, failures,
            (s, t, sid, _, m, f) =>
            {
                CheckTargetMappedInt(s, 1, t, 2, "IpoApplication", sid, "IpoId", PromotionConstants.EntityIpo, m, f);
                CheckTargetMappedInt(s, 2, t, 3, "IpoApplication", sid, "UserId", PromotionConstants.EntityUser, m, f);
                CheckTargetEqual<long>(s, 3, t, 4, "IpoApplication", sid, "SharesRequested", f);
                CheckTargetEqual<long>(s, 4, t, 5, "IpoApplication", sid, "SharesAllotted", f);
                CheckTargetEqual<decimal>(s, 5, t, 6, "IpoApplication", sid, "AmountPaid", f);
                CheckTargetIntEqual(s, 6, t, 7, "IpoApplication", sid, "Status", f);
                CheckTargetDateTime(s, 7, t, 8, "IpoApplication", sid, "AppliedAt", f);
            });
    }

    private static async Task VerifyTargetDepositsAsync(NpgsqlConnection source, NpgsqlTransaction sourceTx,
        NpgsqlConnection target, NpgsqlTransaction targetTx,
        Dictionary<(string Entity, long SourceId), MapEntry> maps, CancellationToken token, List<string> failures)
    {
        await CompareMappedRowsAsync(source, sourceTx,
            """SELECT "Id", "UserId", "Amount", "Method", "Status", "ReferenceId", "MadeAt" FROM "Deposits" ORDER BY "Id" """,
            target, targetTx,
            """
            SELECT m.source_id, d."Id", d."UserId", d."Amount", d."Method", d."Status", d."ReferenceId", d."MadeAt"
            FROM "Deposits" d JOIN hgen_promotion_id_map m ON m.entity = 'Deposit' AND m.target_id = d."Id"
            ORDER BY m.source_id
            """,
            PromotionConstants.EntityDeposit, maps, token, failures,
            (s, t, sid, _, m, f) =>
            {
                CheckTargetMappedInt(s, 1, t, 2, "Deposit", sid, "UserId", PromotionConstants.EntityUser, m, f);
                CheckTargetEqual<decimal>(s, 2, t, 3, "Deposit", sid, "Amount", f);
                CheckTargetIntEqual(s, 3, t, 4, "Deposit", sid, "Method", f);
                CheckTargetIntEqual(s, 4, t, 5, "Deposit", sid, "Status", f);
                CheckTargetEqual<string>(s, 5, t, 6, "Deposit", sid, "ReferenceId", f);
                CheckTargetDateTime(s, 6, t, 7, "Deposit", sid, "MadeAt", f);
            });
    }

    private static async Task VerifyTargetOrdersAsync(NpgsqlConnection source, NpgsqlTransaction sourceTx,
        NpgsqlConnection target, NpgsqlTransaction targetTx,
        Dictionary<(string Entity, long SourceId), MapEntry> maps, CancellationToken token, List<string> failures)
    {
        await CompareMappedRowsAsync(source, sourceTx,
            """
            SELECT "Id", "UserId", "StockId", "Side", "Type", "Status", "Quantity", "LimitPrice",
                   "FilledQuantity", "FilledAmount", "ReservedCash", "CreatedAt", "ClosedAt"
            FROM "Orders" ORDER BY "Id"
            """,
            target, targetTx,
            """
            SELECT m.source_id, o."Id", o."UserId", o."StockId", o."Side", o."Type", o."Status", o."Quantity",
                   o."LimitPrice", o."FilledQuantity", o."FilledAmount", o."ReservedCash", o."CreatedAt", o."ClosedAt"
            FROM "Orders" o JOIN hgen_promotion_id_map m ON m.entity = 'Order' AND m.target_id = o."Id"
            ORDER BY m.source_id
            """,
            PromotionConstants.EntityOrder, maps, token, failures,
            (s, t, sid, _, m, f) =>
            {
                CheckTargetMappedInt(s, 1, t, 2, "Order", sid, "UserId", PromotionConstants.EntityUser, m, f);
                CheckTargetMappedInt(s, 2, t, 3, "Order", sid, "StockId", PromotionConstants.EntityStock, m, f);
                CheckTargetIntEqual(s, 3, t, 4, "Order", sid, "Side", f);
                CheckTargetIntEqual(s, 4, t, 5, "Order", sid, "Type", f);
                CheckTargetIntEqual(s, 5, t, 6, "Order", sid, "Status", f);
                CheckTargetEqual<long>(s, 6, t, 7, "Order", sid, "Quantity", f);
                CheckTargetEqual<decimal>(s, 7, t, 8, "Order", sid, "LimitPrice", f);
                CheckTargetEqual<long>(s, 8, t, 9, "Order", sid, "FilledQuantity", f);
                CheckTargetEqual<decimal>(s, 9, t, 10, "Order", sid, "FilledAmount", f);
                CheckTargetEqual<decimal>(s, 10, t, 11, "Order", sid, "ReservedCash", f);
                CheckTargetDateTime(s, 11, t, 12, "Order", sid, "CreatedAt", f);
                CheckTargetDateTime(s, 12, t, 13, "Order", sid, "ClosedAt", f);
            });
    }

    private static async Task VerifyTargetTradesAsync(NpgsqlConnection source, NpgsqlTransaction sourceTx,
        NpgsqlConnection target, NpgsqlTransaction targetTx,
        Dictionary<(string Entity, long SourceId), MapEntry> maps, CancellationToken token, List<string> failures)
    {
        await CompareMappedRowsAsync(source, sourceTx,
            """
            SELECT "Id", "StockId", "BuyOrderId", "SellOrderId", "BuyerId", "SellerId",
                   "Quantity", "Price", "TotalValue", "TradedAt"
            FROM "Trades" ORDER BY "Id"
            """,
            target, targetTx,
            """
            SELECT m.source_id, t."Id", t."StockId", t."BuyOrderId", t."SellOrderId", t."BuyerId", t."SellerId",
                   t."Quantity", t."Price", t."TotalValue", t."TradedAt"
            FROM "Trades" t JOIN hgen_promotion_id_map m ON m.entity = 'Trade' AND m.target_id = t."Id"
            ORDER BY m.source_id
            """,
            PromotionConstants.EntityTrade, maps, token, failures,
            (s, t, sid, _, m, f) =>
            {
                CheckTargetMappedInt(s, 1, t, 2, "Trade", sid, "StockId", PromotionConstants.EntityStock, m, f);
                CheckTargetMappedInt(s, 2, t, 3, "Trade", sid, "BuyOrderId", PromotionConstants.EntityOrder, m, f);
                CheckTargetMappedInt(s, 3, t, 4, "Trade", sid, "SellOrderId", PromotionConstants.EntityOrder, m, f);
                CheckTargetMappedInt(s, 4, t, 5, "Trade", sid, "BuyerId", PromotionConstants.EntityUser, m, f);
                CheckTargetMappedInt(s, 5, t, 6, "Trade", sid, "SellerId", PromotionConstants.EntityUser, m, f);
                CheckTargetEqual<long>(s, 6, t, 7, "Trade", sid, "Quantity", f);
                CheckTargetEqual<decimal>(s, 7, t, 8, "Trade", sid, "Price", f);
                CheckTargetEqual<decimal>(s, 8, t, 9, "Trade", sid, "TotalValue", f);
                CheckTargetDateTime(s, 9, t, 10, "Trade", sid, "TradedAt", f);
            });
    }

    private static async Task VerifyTargetHoldingsAsync(NpgsqlConnection source, NpgsqlTransaction sourceTx,
        NpgsqlConnection target, NpgsqlTransaction targetTx,
        Dictionary<(string Entity, long SourceId), MapEntry> maps, CancellationToken token, List<string> failures)
    {
        await CompareMappedRowsAsync(source, sourceTx,
            """SELECT "Id", "UserId", "StockId" FROM "Holdings" ORDER BY "Id" """,
            target, targetTx,
            """
            SELECT m.source_id, h."Id", h."UserId", h."StockId"
            FROM "Holdings" h JOIN hgen_promotion_id_map m ON m.entity = 'Holding' AND m.target_id = h."Id"
            ORDER BY m.source_id
            """,
            PromotionConstants.EntityHolding, maps, token, failures,
            (s, t, sid, _, m, f) =>
            {
                // Quantity/AverageBuyPrice are mutable via later trading activity; identity/remap must hold.
                CheckTargetMappedInt(s, 1, t, 2, "Holding", sid, "UserId", PromotionConstants.EntityUser, m, f);
                CheckTargetMappedInt(s, 2, t, 3, "Holding", sid, "StockId", PromotionConstants.EntityStock, m, f);
            });
    }

    private static async Task VerifyTargetLedgerAsync(NpgsqlConnection source, NpgsqlTransaction sourceTx,
        NpgsqlConnection target, NpgsqlTransaction targetTx,
        Dictionary<(string Entity, long SourceId), MapEntry> maps, CancellationToken token, List<string> failures)
    {
        await CompareMappedRowsAsync(source, sourceTx,
            """SELECT "Id", "UserId", "Type", "Description", "Amount", "BalanceAfter", "ReferenceId", "HappenedAt" FROM "LedgerEntries" ORDER BY "Id" """,
            target, targetTx,
            """
            SELECT m.source_id, l."Id", l."UserId", l."Type", l."Description", l."Amount", l."BalanceAfter", l."ReferenceId", l."HappenedAt"
            FROM "LedgerEntries" l JOIN hgen_promotion_id_map m ON m.entity = 'LedgerEntry' AND m.target_id = l."Id"
            ORDER BY m.source_id
            """,
            PromotionConstants.EntityLedgerEntry, maps, token, failures,
            (s, t, sid, _, m, f) =>
            {
                CheckTargetMappedInt(s, 1, t, 2, "LedgerEntry", sid, "UserId", PromotionConstants.EntityUser, m, f);
                CheckTargetEqual<string>(s, 2, t, 3, "LedgerEntry", sid, "Type", f);
                CheckTargetEqual<string>(s, 3, t, 4, "LedgerEntry", sid, "Description", f);
                CheckTargetEqual<decimal>(s, 4, t, 5, "LedgerEntry", sid, "Amount", f);
                CheckTargetEqual<decimal>(s, 5, t, 6, "LedgerEntry", sid, "BalanceAfter", f);
                CheckTargetEqual<string>(s, 6, t, 7, "LedgerEntry", sid, "ReferenceId", f);
                CheckTargetDateTime(s, 7, t, 8, "LedgerEntry", sid, "HappenedAt", f);
            });
    }

    private static async Task VerifyTargetPricePointsAsync(NpgsqlConnection source, NpgsqlTransaction sourceTx,
        NpgsqlConnection target, NpgsqlTransaction targetTx,
        Dictionary<(string Entity, long SourceId), MapEntry> maps, CancellationToken token, List<string> failures)
    {
        await CompareMappedRowsAsync(source, sourceTx,
            """SELECT "Id", "StockId", "Price", "RecordedAt" FROM "PricePoints" ORDER BY "Id" """,
            target, targetTx,
            """
            SELECT m.source_id, p."Id", p."StockId", p."Price", p."RecordedAt"
            FROM "PricePoints" p JOIN hgen_promotion_id_map m ON m.entity = 'PricePoint' AND m.target_id = p."Id"
            ORDER BY m.source_id
            """,
            PromotionConstants.EntityPricePoint, maps, token, failures,
            (s, t, sid, _, m, f) =>
            {
                CheckTargetMappedInt(s, 1, t, 2, "PricePoint", sid, "StockId", PromotionConstants.EntityStock, m, f);
                CheckTargetEqual<decimal>(s, 2, t, 3, "PricePoint", sid, "Price", f);
                CheckTargetDateTime(s, 3, t, 4, "PricePoint", sid, "RecordedAt", f);
            });
    }

    private static async Task VerifyTargetWatchlistAsync(NpgsqlConnection source, NpgsqlTransaction sourceTx,
        NpgsqlConnection target, NpgsqlTransaction targetTx,
        Dictionary<(string Entity, long SourceId), MapEntry> maps, CancellationToken token, List<string> failures)
    {
        await CompareMappedRowsAsync(source, sourceTx,
            """SELECT "Id", "UserId", "StockId", "AddedAt" FROM "WatchlistItems" ORDER BY "Id" """,
            target, targetTx,
            """
            SELECT m.source_id, w."Id", w."UserId", w."StockId", w."AddedAt"
            FROM "WatchlistItems" w JOIN hgen_promotion_id_map m ON m.entity = 'WatchlistItem' AND m.target_id = w."Id"
            ORDER BY m.source_id
            """,
            PromotionConstants.EntityWatchlistItem, maps, token, failures,
            (s, t, sid, _, m, f) =>
            {
                CheckTargetMappedInt(s, 1, t, 2, "WatchlistItem", sid, "UserId", PromotionConstants.EntityUser, m, f);
                CheckTargetMappedInt(s, 2, t, 3, "WatchlistItem", sid, "StockId", PromotionConstants.EntityStock, m, f);
                CheckTargetDateTime(s, 3, t, 4, "WatchlistItem", sid, "AddedAt", f);
            });
    }

    private static async Task VerifyTargetNewsAsync(NpgsqlConnection source, NpgsqlTransaction sourceTx,
        NpgsqlConnection target, NpgsqlTransaction targetTx, CancellationToken token, List<string> failures)
    {
        await using var sCmd = new NpgsqlCommand("""SELECT "Id", "Headline", "CreatedAt" FROM "NewsItems" ORDER BY "Id" """, source, sourceTx);
        await using var tCmd = new NpgsqlCommand("SELECT source_id, headline, created_at_utc FROM hgen_promotion_news ORDER BY source_id", target, targetTx);
        await using var s = await sCmd.ExecuteReaderAsync(token);
        await using var t = await tCmd.ExecuteReaderAsync(token);
        while (true)
        {
            var hs = await s.ReadAsync(token);
            var ht = await t.ReadAsync(token);
            if (!hs && !ht) break;
            if (hs != ht) { failures.Add("rerun-target-row-count: NewsItem private source/target count differs."); break; }
            var sid = s.GetInt32(0);
            if (t.GetInt64(0) != sid) { failures.Add($"rerun-target-map-order: NewsItem source id {sid} differs."); break; }
            if (s.GetString(1) != t.GetString(1)) failures.Add($"rerun-target-mismatch: NewsItem source id {sid} headline differs.");
            if (RowHashing.Utc(s.GetDateTime(2)) != RowHashing.Utc(t.GetDateTime(2)))
                failures.Add($"rerun-target-mismatch: NewsItem source id {sid} CreatedAt differs.");
        }
    }

    private static async Task VerifyTargetActionsAsync(NpgsqlConnection source, NpgsqlTransaction sourceTx,
        NpgsqlConnection target, NpgsqlTransaction targetTx, CancellationToken token, List<string> failures)
    {
        await using var sCmd = new NpgsqlCommand("""
            SELECT id, action_key, stage, business_time_utc, kind, details::text, recorded_at_utc
            FROM hgen_lifecycle_actions ORDER BY id
            """, source, sourceTx);
        await using var tCmd = new NpgsqlCommand("""
            SELECT source_id, action_key, stage, business_time_utc, kind, details::text, recorded_at_utc
            FROM hgen_promotion_actions ORDER BY source_id
            """, target, targetTx);
        await using var s = await sCmd.ExecuteReaderAsync(token);
        await using var t = await tCmd.ExecuteReaderAsync(token);
        while (true)
        {
            var hs = await s.ReadAsync(token);
            var ht = await t.ReadAsync(token);
            if (!hs && !ht) break;
            if (hs != ht) { failures.Add("rerun-target-row-count: Action private source/target count differs."); break; }
            var sid = s.GetInt64(0);
            if (t.GetInt64(0) != sid) { failures.Add($"rerun-target-map-order: Action source id {sid} differs."); break; }
            if (s.GetString(1) != t.GetString(1)) failures.Add($"rerun-target-mismatch: Action source id {sid} action_key differs.");
            if (s.GetString(2) != t.GetString(2)) failures.Add($"rerun-target-mismatch: Action source id {sid} stage differs.");
            if (RowHashing.Utc(s.GetDateTime(3)) != RowHashing.Utc(t.GetDateTime(3)))
                failures.Add($"rerun-target-mismatch: Action source id {sid} business_time differs.");
            if (s.GetString(4) != t.GetString(4)) failures.Add($"rerun-target-mismatch: Action source id {sid} kind differs.");
            if (s.GetString(5) != t.GetString(5)) failures.Add($"rerun-target-mismatch: Action source id {sid} details differs.");
            if (RowHashing.Utc(s.GetDateTime(6)) != RowHashing.Utc(t.GetDateTime(6)))
                failures.Add($"rerun-target-mismatch: Action source id {sid} recorded_at differs.");
        }
    }

    private static async Task VerifySourceUsersAsync(NpgsqlConnection source, NpgsqlTransaction tx,
        Dictionary<(string Entity, long SourceId), MapEntry> maps, Dictionary<string, long> seen, CancellationToken token,
        List<string> failures)
    {
        await using var read = new NpgsqlCommand("""
            SELECT "Id", "FullName", "Email", "Role", "IsBot", "BotStyle", "WalletBalance", "JoinedAt"
            FROM "Users" ORDER BY "Id"
            """, source, tx);
        await using var reader = await read.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
        {
            var id = reader.GetInt32(0);
            var hash = RowHashing.HashRow(id, reader.GetString(1), reader.GetString(2), reader.GetInt32(3),
                reader.GetBoolean(4), reader.GetString(5), reader.GetDecimal(6), RowHashing.Utc(reader.GetDateTime(7)));
            CheckRerunRow(maps, PromotionConstants.EntityUser, id, hash, seen, failures);
        }
    }

    private static async Task VerifySourceStocksAsync(NpgsqlConnection source, NpgsqlTransaction tx,
        Dictionary<(string Entity, long SourceId), MapEntry> maps, Dictionary<string, long> seen, CancellationToken token,
        List<string> failures)
    {
        await using var read = new NpgsqlCommand("""
            SELECT "Id", "Symbol", "CompanyName", "Sector", "CurrentPrice", "PreviousClose",
                   "TotalShares", "IsActive", "ListedAt", "LastTickedDate"
            FROM "Stocks" ORDER BY "Id"
            """, source, tx);
        await using var reader = await read.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
        {
            var id = reader.GetInt32(0);
            var hash = RowHashing.HashRow(id, reader.GetString(1), reader.GetString(2), reader.GetString(3),
                reader.GetDecimal(4), reader.GetDecimal(5), reader.GetInt64(6), reader.GetBoolean(7),
                RowHashing.Utc(reader.GetDateTime(8)), RowHashing.Utc(reader.GetDateTime(9)));
            CheckRerunRow(maps, PromotionConstants.EntityStock, id, hash, seen, failures);
        }
    }

    private static async Task VerifySourceIposAsync(NpgsqlConnection source, NpgsqlTransaction tx,
        Dictionary<(string Entity, long SourceId), MapEntry> maps, Dictionary<string, long> seen, CancellationToken token,
        List<string> failures)
    {
        await using var read = new NpgsqlCommand("""
            SELECT "Id", "CompanyUserId", "CompanyName", "Symbol", "Sector", "Description",
                   "ContactEmail", "ContactPhone", "TotalShares", "SharesApplied", "PricePerShare",
                   "Status", "ProposedOpenDate", "OpenDate", "RejectionReason", "SubmittedAt",
                   "ReviewedAt", "OpenedAt", "AllottedAt"
            FROM "Ipos" ORDER BY "Id"
            """, source, tx);
        await using var reader = await read.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
        {
            var id = reader.GetInt32(0);
            var hash = RowHashing.HashRow(id, reader.GetInt32(1), reader.GetString(2), reader.GetString(3),
                reader.GetString(4), reader.GetString(5), reader.GetString(6), reader.GetString(7),
                reader.GetInt64(8), reader.GetInt64(9), reader.GetDecimal(10), reader.GetInt32(11),
                RowHashing.Utc(reader.GetDateTime(12)), NullableUtc(reader, 13), reader.GetString(14),
                RowHashing.Utc(reader.GetDateTime(15)), NullableUtc(reader, 16), NullableUtc(reader, 17),
                NullableUtc(reader, 18));
            CheckRerunRow(maps, PromotionConstants.EntityIpo, id, hash, seen, failures);
        }
    }

    private static async Task VerifySourceIpoApplicationsAsync(NpgsqlConnection source, NpgsqlTransaction tx,
        Dictionary<(string Entity, long SourceId), MapEntry> maps, Dictionary<string, long> seen, CancellationToken token,
        List<string> failures)
    {
        await using var read = new NpgsqlCommand("""
            SELECT "Id", "IpoId", "UserId", "SharesRequested", "SharesAllotted", "AmountPaid", "Status", "AppliedAt"
            FROM "IpoApplications" ORDER BY "Id"
            """, source, tx);
        await using var reader = await read.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
        {
            var id = reader.GetInt32(0);
            var hash = RowHashing.HashRow(id, reader.GetInt32(1), reader.GetInt32(2), reader.GetInt64(3),
                reader.GetInt64(4), reader.GetDecimal(5), reader.GetInt32(6), RowHashing.Utc(reader.GetDateTime(7)));
            CheckRerunRow(maps, PromotionConstants.EntityIpoApplication, id, hash, seen, failures);
        }
    }

    private static async Task VerifySourceDepositsAsync(NpgsqlConnection source, NpgsqlTransaction tx,
        Dictionary<(string Entity, long SourceId), MapEntry> maps, Dictionary<string, long> seen, CancellationToken token,
        List<string> failures)
    {
        await using var read = new NpgsqlCommand("""
            SELECT "Id", "UserId", "Amount", "Method", "Status", "ReferenceId", "MadeAt"
            FROM "Deposits" ORDER BY "Id"
            """, source, tx);
        await using var reader = await read.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
        {
            var id = reader.GetInt32(0);
            var hash = RowHashing.HashRow(id, reader.GetInt32(1), reader.GetDecimal(2), reader.GetInt32(3),
                reader.GetInt32(4), reader.GetString(5), RowHashing.Utc(reader.GetDateTime(6)));
            CheckRerunRow(maps, PromotionConstants.EntityDeposit, id, hash, seen, failures);
        }
    }

    private static async Task VerifySourceOrdersAsync(NpgsqlConnection source, NpgsqlTransaction tx,
        Dictionary<(string Entity, long SourceId), MapEntry> maps, Dictionary<string, long> seen, CancellationToken token,
        List<string> failures)
    {
        await using var read = new NpgsqlCommand("""
            SELECT "Id", "UserId", "StockId", "Side", "Type", "Status", "Quantity", "LimitPrice",
                   "FilledQuantity", "FilledAmount", "ReservedCash", "CreatedAt", "ClosedAt"
            FROM "Orders" ORDER BY "Id"
            """, source, tx);
        await using var reader = await read.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
        {
            var id = reader.GetInt32(0);
            var hash = RowHashing.HashRow(id, reader.GetInt32(1), reader.GetInt32(2), reader.GetInt32(3),
                reader.GetInt32(4), reader.GetInt32(5), reader.GetInt64(6), reader.GetDecimal(7),
                reader.GetInt64(8), reader.GetDecimal(9), reader.GetDecimal(10),
                RowHashing.Utc(reader.GetDateTime(11)), NullableUtc(reader, 12));
            CheckRerunRow(maps, PromotionConstants.EntityOrder, id, hash, seen, failures);
        }
    }

    private static async Task VerifySourceTradesAsync(NpgsqlConnection source, NpgsqlTransaction tx,
        Dictionary<(string Entity, long SourceId), MapEntry> maps, Dictionary<string, long> seen, CancellationToken token,
        List<string> failures)
    {
        await using var read = new NpgsqlCommand("""
            SELECT "Id", "StockId", "BuyOrderId", "SellOrderId", "BuyerId", "SellerId",
                   "Quantity", "Price", "TotalValue", "TradedAt"
            FROM "Trades" ORDER BY "Id"
            """, source, tx);
        await using var reader = await read.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
        {
            var id = reader.GetInt32(0);
            var hash = RowHashing.HashRow(id, reader.GetInt32(1), reader.GetInt32(2), reader.GetInt32(3),
                reader.GetInt32(4), reader.GetInt32(5), reader.GetInt64(6), reader.GetDecimal(7),
                reader.GetDecimal(8), RowHashing.Utc(reader.GetDateTime(9)));
            CheckRerunRow(maps, PromotionConstants.EntityTrade, id, hash, seen, failures);
        }
    }

    private static async Task VerifySourceHoldingsAsync(NpgsqlConnection source, NpgsqlTransaction tx,
        Dictionary<(string Entity, long SourceId), MapEntry> maps, Dictionary<string, long> seen, CancellationToken token,
        List<string> failures)
    {
        await using var read = new NpgsqlCommand("""
            SELECT "Id", "UserId", "StockId", "Quantity", "AverageBuyPrice" FROM "Holdings" ORDER BY "Id"
            """, source, tx);
        await using var reader = await read.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
        {
            var id = reader.GetInt32(0);
            var hash = RowHashing.HashRow(id, reader.GetInt32(1), reader.GetInt32(2), reader.GetInt64(3), reader.GetDecimal(4));
            CheckRerunRow(maps, PromotionConstants.EntityHolding, id, hash, seen, failures);
        }
    }

    private static async Task VerifySourceLedgerAsync(NpgsqlConnection source, NpgsqlTransaction tx,
        Dictionary<(string Entity, long SourceId), MapEntry> maps, Dictionary<string, long> seen, CancellationToken token,
        List<string> failures)
    {
        await using var read = new NpgsqlCommand("""
            SELECT "Id", "UserId", "Type", "Description", "Amount", "BalanceAfter", "ReferenceId", "HappenedAt"
            FROM "LedgerEntries" ORDER BY "Id"
            """, source, tx);
        await using var reader = await read.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
        {
            var id = reader.GetInt32(0);
            var hash = RowHashing.HashRow(id, reader.GetInt32(1), reader.GetString(2), reader.GetString(3),
                reader.GetDecimal(4), reader.GetDecimal(5), reader.GetString(6), RowHashing.Utc(reader.GetDateTime(7)));
            CheckRerunRow(maps, PromotionConstants.EntityLedgerEntry, id, hash, seen, failures);
        }
    }

    private static async Task VerifySourcePricePointsAsync(NpgsqlConnection source, NpgsqlTransaction tx,
        Dictionary<(string Entity, long SourceId), MapEntry> maps, Dictionary<string, long> seen, CancellationToken token,
        List<string> failures)
    {
        await using var read = new NpgsqlCommand("""
            SELECT "Id", "StockId", "Price", "RecordedAt" FROM "PricePoints" ORDER BY "Id"
            """, source, tx);
        await using var reader = await read.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
        {
            var id = reader.GetInt32(0);
            var hash = RowHashing.HashRow(id, reader.GetInt32(1), reader.GetDecimal(2), RowHashing.Utc(reader.GetDateTime(3)));
            CheckRerunRow(maps, PromotionConstants.EntityPricePoint, id, hash, seen, failures);
        }
    }

    private static async Task VerifySourceWatchlistAsync(NpgsqlConnection source, NpgsqlTransaction tx,
        Dictionary<(string Entity, long SourceId), MapEntry> maps, Dictionary<string, long> seen, CancellationToken token,
        List<string> failures)
    {
        await using var read = new NpgsqlCommand("""
            SELECT "Id", "UserId", "StockId", "AddedAt" FROM "WatchlistItems" ORDER BY "Id"
            """, source, tx);
        await using var reader = await read.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
        {
            var id = reader.GetInt32(0);
            var hash = RowHashing.HashRow(id, reader.GetInt32(1), reader.GetInt32(2), RowHashing.Utc(reader.GetDateTime(3)));
            CheckRerunRow(maps, PromotionConstants.EntityWatchlistItem, id, hash, seen, failures);
        }
    }

    private static async Task VerifySourceNewsAsync(NpgsqlConnection source, NpgsqlTransaction tx,
        Dictionary<long, string> hashes, CancellationToken token, List<string> failures)
    {
        long count = 0;
        await using var read = new NpgsqlCommand("""
            SELECT "Id", "Headline", "CreatedAt" FROM "NewsItems" ORDER BY "Id"
            """, source, tx);
        await using var reader = await read.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
        {
            count++;
            var id = reader.GetInt32(0);
            var hash = RowHashing.HashRow(id, reader.GetString(1), RowHashing.Utc(reader.GetDateTime(2)));
            if (!hashes.TryGetValue(id, out var stored) || stored != hash)
                failures.Add($"rerun-news-hash: source news {id} does not match stored provenance hash.");
        }
        if (count != hashes.Count)
            failures.Add($"rerun-news-stream-count: source={count} stored={hashes.Count}");
    }

    private static async Task VerifySourceActionsAsync(NpgsqlConnection source, NpgsqlTransaction tx,
        Dictionary<long, string> hashes, CancellationToken token, List<string> failures)
    {
        long count = 0;
        await using var read = new NpgsqlCommand("""
            SELECT id, action_key, stage, business_time_utc, kind, details::text, recorded_at_utc
            FROM hgen_lifecycle_actions ORDER BY id
            """, source, tx);
        await using var reader = await read.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
        {
            count++;
            var id = reader.GetInt64(0);
            var hash = RowHashing.HashRow(id, reader.GetString(1), reader.GetString(2), RowHashing.Utc(reader.GetDateTime(3)),
                reader.GetString(4), reader.GetString(5), RowHashing.Utc(reader.GetDateTime(6)));
            if (!hashes.TryGetValue(id, out var stored) || stored != hash)
                failures.Add($"rerun-action-hash: source action {id} does not match stored provenance hash.");
        }
        if (count != hashes.Count)
            failures.Add($"rerun-action-stream-count: source={count} stored={hashes.Count}");
    }

    private static void CheckRerunRow(Dictionary<(string Entity, long SourceId), MapEntry> maps, string entity,
        long sourceId, string hash, Dictionary<string, long> seen, List<string> failures)
    {
        seen[entity] = seen.GetValueOrDefault(entity) + 1;
        if (!maps.TryGetValue((entity, sourceId), out var entry) || entry.RowSha256 != hash)
            failures.Add($"rerun-source-hash: {entity} source id {sourceId} differs from stored provenance.");
    }

    private static DateTime? NullableUtc(NpgsqlDataReader reader, int index) =>
        reader.IsDBNull(index) ? null : RowHashing.Utc(reader.GetDateTime(index));

    private static async Task<long> MappedIdAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        string entity, long sourceId, CancellationToken token)
    {
        var value = await Db.StringAsync(connection, transaction,
            "SELECT target_id::text FROM hgen_promotion_id_map WHERE entity = @e AND source_id = @s", token, cmd =>
            {
                Db.Add(cmd, "e", NpgsqlDbType.Text).Value = entity;
                Db.Add(cmd, "s", NpgsqlDbType.Bigint).Value = sourceId;
            });
        if (value == null)
            throw new PromotionGateException("verification", $"Missing provenance map for {entity} source id {sourceId}.");
        return long.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
    }

    internal static async Task<Dictionary<string, long>> CaptureCountsAsync(NpgsqlConnection connection,
        NpgsqlTransaction transaction, CancellationToken token)
    {
        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var table in PromotionConstants.AppTableNames.Append("Settings"))
        {
            counts[table] = await Db.LongAsync(connection, transaction,
                $"SELECT COUNT(*)::bigint FROM \"{table}\"", token);
        }
        return counts;
    }

    private static Task<long> CountSqlAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql,
        CancellationToken token) => Db.LongAsync(connection, transaction, sql, token);
}
