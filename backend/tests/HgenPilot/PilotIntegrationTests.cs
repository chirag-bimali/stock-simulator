using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using StockExchange.Domain;
using StockExchange.Domain.Enums;
using StockExchange.HgenPilot;
using StockExchange.Infrastructure;

internal static class PilotIntegrationTests
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    private static PilotPlan SmallPlan() =>
        new(new PilotPlanOptions(new DateOnly(2023, 12, 19), 20240101, 8, 12, 200, 100m, 10));

    private static string Connection(string host, string db) =>
        new Npgsql.NpgsqlConnectionStringBuilder
        {
            Host = host, Port = 5432, Database = db, Username = "hgen_test", Pooling = false
        }.ConnectionString;

    private static DbContextOptions<AppDbContext> DbOptions(string host, string db) =>
        new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(Connection(host, db)).Options;

    private static async Task<JsonDocument> ReadJsonAsync(string path) =>
        JsonDocument.Parse(await File.ReadAllTextAsync(path));

    internal static async Task RunAsync(string host)
    {
        var plan = SmallPlan();
        var cutoffUtc = new DateTime(2024, 1, 31, 18, 15, 0, DateTimeKind.Utc); // 2024-02-01 00:00 NPT
        var expectedInvestorCount = plan.RegistrationEvents.Count(e => e.Kind == "register" && e.Role == "Investor");
        var expectedDepositCount = plan.RegistrationEvents.Count(e => e.Kind == "deposit");
        var rootA = Path.Combine(host, "pilot-a");
        var rootB = Path.Combine(host, "pilot-b");
        Directory.CreateDirectory(rootA);
        Directory.CreateDirectory(rootB);
        var csA = Connection(host, "pilot_run_a");
        var csB = Connection(host, "pilot_run_b");
        var exportsA = Path.Combine(rootA, "exports");
        Directory.CreateDirectory(exportsA);
        var sentinelPath = Path.Combine(rootA, "export-sentinel.txt");
        const string sentinelContent = "HGEN_EXPORT_SENTINEL_MUST_REMAIN_UNCHANGED\n";
        await File.WriteAllTextAsync(sentinelPath, sentinelContent);
        var predictableTemp = Path.Combine(exportsA, "summary.json.tmp");
        File.CreateSymbolicLink(predictableTemp, sentinelPath);

        // Full small run + verification + export.
        var runA = await new PilotRunner(new PilotRunOptions(plan, csA, rootA)).RunAsync();
        Check(await File.ReadAllTextAsync(sentinelPath) == sentinelContent,
            "export followed predictable .tmp symlink and overwrote external sentinel");
        Check(new FileInfo(Path.Combine(exportsA, "summary.json")).LinkTarget == null,
            "summary.json must be a freshly written regular file, not the moved predictable temp symlink");
        Check(new FileInfo(predictableTemp).LinkTarget != null,
            "predictable .tmp symlink must not be consumed or replaced");
        File.Delete(predictableTemp);
        var expectedExportFiles = new[] { "summary.json", "daily-candles.json", "trades.json", "investor-ledger.json",
            "holdings.json", "applications.json", "news.json", "actions.json" };
        Check(Directory.GetFiles(exportsA).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal)
                .SequenceEqual(expectedExportFiles.OrderBy(n => n, StringComparer.Ordinal)),
            "export directory contains an unexpected leftover temp file");
        Check(runA.Completed && !runA.StoppedEarly && runA.Checkpoint.Stage == "complete",
            $"pilot A did not complete: {runA.Checkpoint.Stage}");
        Check(runA.Report is { Passed: true }, "verifier report did not pass");
        Check(new[] { "ledger-replay-with-reserves", "market-service-daily-ohlcv", "ipo-proceeds",
            "holdings-conserved-no-bot-shares", "no-welcome-funds", "daily-trade-coverage",
            "nepal-session-and-verified-closures", "seeded-news-logged", "diverse-strategies-used",
            "action-log-chronological", "business-window-no-prehistory-no-future",
            "plan-events-before-cutoff", "ipo-only-initial-investors" }
            .All(runA.Report!.Checks.Contains), "missing required verification checks");

        foreach (var file in expectedExportFiles)
            Check(File.Exists(Path.Combine(exportsA, file)), "missing export " + file);

        await using (var db = new AppDbContext(DbOptions(host, "pilot_run_a")))
        {
            Check(!await db.Users.AnyAsync(u => u.IsBot), "pilot DB has a bot user");
            Check(expectedInvestorCount == 8 && await db.Users.CountAsync() == 10,
                $"small plan should keep only company, officer and initial 8 investors before cutoff; got {await db.Users.CountAsync()} users");
            Check(await db.Deposits.CountAsync() == expectedDepositCount,
                "deposits persisted for every cutoff-truncated plan event");
            Check(await db.Trades.CountAsync() > 0, "no trades persisted");
            Check(await db.Stocks.CountAsync() == 1 && await db.Stocks.AnyAsync(s => s.Symbol == "HGEN"), "HGEN listing");
            Check(await db.LedgerEntries.CountAsync(e => e.Type == "WelcomeBonus") == 0, "welcome bonus leaked");
            var ipo = await db.Ipos.SingleAsync();
            var apps = await db.IpoApplications.AsNoTracking().ToListAsync();
            var initialUsers = await db.Users.AsNoTracking()
                .Where(u => u.JoinedAt < plan.BaseDayUtc.AddDays(1)).OrderBy(u => u.Email).ToListAsync();
            Check(initialUsers.Count == 10, "only company, officer and 8 investors exist on start day");
            Check(apps.Count == 8, "IPO is only for the initial 8 investors");
            Check(ipo.Status == IpoStatus.Allotted && ipo.TotalShares == 200 && ipo.PricePerShare == 100m &&
                  apps.All(a => a.SharesRequested >= 10) &&
                  apps.Sum(a => a.SharesRequested) > 200 && apps.Sum(a => a.SharesAllotted) == 200,
                "IPO terms/allotment mismatch");
            Check(apps.All(a => initialUsers.Any(u => u.Id == a.UserId && u.Role == UserRole.Investor)),
                "newer entrants were not part of the IPO");
            Check(await db.Holdings.SumAsync(h => h.Quantity) == 200, "holdings not conserved");
            var orders = await db.Orders.AsNoTracking().ToListAsync();
            var trades = await db.Trades.AsNoTracking().ToListAsync();
            var points = await db.PricePoints.AsNoTracking().ToListAsync();
            Check(trades.Count == points.Count && trades.Count > 0, "price points mirror trades");
            Check(orders.Count > trades.Count, "orders persisted");
            Check(trades.Zip(points.OrderBy(p => p.Id), (t, p) => t.Price == p.Price && t.TradedAt == p.RecordedAt).All(x => x),
                "price point values differ");
            Check(!await db.Users.AnyAsync(u => u.JoinedAt < plan.BaseDayUtc || u.JoinedAt >= cutoffUtc),
                "a user registered before pilot start or at/after Feb 1 2024 Nepal cutoff");
            Check(!await db.Deposits.AnyAsync(d => d.MadeAt < plan.BaseDayUtc || d.MadeAt >= cutoffUtc),
                "a deposit occurred before pilot start or at/after Feb 1 2024 Nepal cutoff");
            Check(!await db.Users.AnyAsync(u => u.JoinedAt > plan.TradingMonthEnd.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)),
                "gradual entrants must not register after January 2024 trading before the cutoff");
            var expectedJanDeposits = plan.RegistrationEvents.Any(e => e.Kind == "deposit" &&
                e.AtUtc >= new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc) && e.AtUtc < cutoffUtc);
            Check(await db.Deposits.AnyAsync(d => d.MadeAt >= new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc) &&
                                                 d.MadeAt < cutoffUtc) == expectedJanDeposits,
                "January deposit activity must match the cutoff-truncated plan");
            var holders = await db.Holdings.AsNoTracking().Select(h => h.UserId).Distinct().ToListAsync();
            var holderEmails = await db.Users.AsNoTracking().Where(u => holders.Contains(u.Id)).Select(u => u.Email).ToListAsync();
            Check(holderEmails.All(e => e.StartsWith("investor000", StringComparison.Ordinal) ||
                                        e.StartsWith("investor001", StringComparison.Ordinal)),
                "only initial investors hold shares");
        }

        using (var summary = await ReadJsonAsync(Path.Combine(exportsA, "summary.json")))
        {
            var root = summary.RootElement;
            Check(root.GetProperty("planHash").GetString() == plan.PlanHash, "summary plan hash");
            Check(root.GetProperty("planVersion").GetString() == "hgen-pilot-v3", "summary plan version bumped");
            Check(root.GetProperty("verification").GetProperty("passed").GetBoolean(), "summary verification passed");
            Check(root.GetProperty("initialInvestors").GetInt32() == 8 &&
                  root.GetProperty("targetInvestors").GetInt32() == 12, "summary initial/target investors");
            Check(root.TryGetProperty("businessCutoffUtc", out var cutoffProperty) &&
                  cutoffProperty.GetDateTime() == cutoffUtc, "summary business cutoff is Feb 1 2024 00:00 NPT");
            Check(root.GetProperty("registrationEndUtc").GetDateTime() == cutoffUtc,
                "summary registration end stops at Feb 1 2024 00:00 NPT cutoff");
            var totals = root.GetProperty("totals");
            Check(totals.GetProperty("investors").GetInt32() == expectedInvestorCount,
                $"summary investors at cutoff should be {expectedInvestorCount}");
            Check(totals.GetProperty("ipoProceedsNpr").GetDecimal() == 20000m, "summary IPO proceeds");
            Check(totals.GetProperty("ipoRefundsNpr").GetDecimal() > 0m, "summary refunds");
            Check(totals.GetProperty("holdingsShares").GetInt64() == 200, "summary holdings shares");
            Check(totals.GetProperty("trades").GetInt32() > 0, "summary trades");
            Check(root.GetProperty("company").GetProperty("oversubscribed").GetBoolean(), "summary oversubscribed");
            Check(root.GetProperty("company").GetProperty("applicationsSubmitted").GetInt32() == 8,
                "summary IPO applications only initial 8");
        }
        using (var candles = await ReadJsonAsync(Path.Combine(exportsA, "daily-candles.json")))
        {
            var arr = candles.RootElement.GetProperty("candles");
            Check(arr.GetArrayLength() == plan.TradingDays.Count, "daily candles count");
            Check(arr.EnumerateArray().All(c => c.GetProperty("volume").GetInt64() > 0 &&
                                                c.GetProperty("high").GetDecimal() >= c.GetProperty("low").GetDecimal()),
                "daily candles OHLCV valid");
            Check(candles.RootElement.GetProperty("source").GetString() == "MarketService.GetCandlesAsync", "candle source");
        }
        using (var trades = await ReadJsonAsync(Path.Combine(exportsA, "trades.json")))
        {
            var arr = trades.RootElement;
            var tradeCount = Convert.ToInt32(runA.Report!.Totals["trades"]);
            Check(arr.GetArrayLength() == tradeCount, "exported trades count");
            foreach (var t in arr.EnumerateArray())
            {
                var at = t.GetProperty("tradedAt").GetDateTime();
                Check(PilotCalendar.IsWithinSession(at), "exported trade outside Nepal session");
                Check(t.GetProperty("totalValue").GetDecimal() ==
                      t.GetProperty("price").GetDecimal() * t.GetProperty("quantity").GetInt64(), "trade value math");
            }
        }
        using (var apps = await ReadJsonAsync(Path.Combine(exportsA, "applications.json")))
        {
            var arr = apps.RootElement;
            Check(arr.GetArrayLength() == 8, "IPO applications exported only initial 8");
            Check(arr.EnumerateArray().All(a => a.GetProperty("sharesRequested").GetInt64() >= 10), "min 10 shares exported");
            Check(arr.EnumerateArray().Sum(a => a.GetProperty("sharesAllotted").GetInt64()) == 200, "exported alloted shares");
        }
        using (var holdings = await ReadJsonAsync(Path.Combine(exportsA, "holdings.json")))
            Check(holdings.RootElement.GetProperty("totalShares").GetInt64() == 200, "exported holdings total");
        using (var news = await ReadJsonAsync(Path.Combine(exportsA, "news.json")))
        {
            var first = plan.NewsForDay(0)[0];
            Check(news.RootElement.EnumerateArray().Any(n =>
                n.GetProperty("headline").GetString() == first.Headline &&
                n.GetProperty("createdAt").GetDateTime() == first.AtUtc), "planned news exported");
        }
        using (var actions = await ReadJsonAsync(Path.Combine(exportsA, "actions.json")))
        {
            var actionRows = actions.RootElement.EnumerateArray().ToList();
            var keys = actionRows.Select(a => a.GetProperty("actionKey").GetString()).ToList();
            Check(keys.Count == keys.Distinct().Count(), "exported action keys not unique");
            Check(keys.Contains("ipo:submit") && keys.Contains("ipo:approve") && keys.Contains("ipo:allot"),
                "key actions missing from audit log");
            var actionTimes = actionRows.Select(a => a.GetProperty("businessTimeUtc").GetDateTime()).ToList();
            Check(actionTimes.Count > 0 && actionTimes.All(t => t >= plan.BaseDayUtc && t < cutoffUtc),
                "exported action business timestamps outside Feb 1 2024 Nepal cutoff window");
        }

        // Interrupt after committed batches, resume, and compare full deterministic exports.
        var stopAfter = 5;
        var part = await new PilotRunner(new PilotRunOptions(plan, csB, rootB, stopAfter)).RunAsync();
        Check(!part.Completed && part.StoppedEarly && part.Checkpoint.Stage != "complete", "first run did not stop early");
        Check(part.CommittedBatches == stopAfter, "stop-after count");
        var resumed = await new PilotRunner(new PilotRunOptions(plan, csB, rootB)).RunAsync();
        Check(resumed.Completed && resumed.ResumedFromCheckpoint && resumed.Report is { Passed: true },
            "resumed run did not complete and verify");
        Check(part.CommittedBatches + resumed.CommittedBatches == runA.CommittedBatches,
            "resumed batch count differs from uninterrupted run");
        var exportsB = Path.Combine(rootB, "exports");
        foreach (var file in Directory.GetFiles(exportsA).Select(Path.GetFileName))
        {
            var a = await File.ReadAllBytesAsync(Path.Combine(exportsA, file!));
            var b = await File.ReadAllBytesAsync(Path.Combine(exportsB, file!));
            Check(a.SequenceEqual(b), "interrupted/resumed export differs: " + file);
        }
        Console.WriteLine("PASS: full pilot, audits, exports and identical resume");

        // Transactional rollback: fail inside an IPO apply batch and verify no partial apps or checkpoint.
        var rootC = Path.Combine(host, "pilot-c");
        Directory.CreateDirectory(rootC);
        var csC = Connection(host, "pilot_run_c");
        var stopBeforeApply = plan.InitialBatchCount + 2;
        var pre = await new PilotRunner(new PilotRunOptions(plan, csC, rootC, stopBeforeApply)).RunAsync();
        Check(pre.StoppedEarly && pre.Checkpoint.Stage == "ipo-apply" && pre.Checkpoint.Position == 0,
            $"unexpected checkpoint before apply: {pre.Checkpoint.Stage}/{pre.Checkpoint.Position}");
        await using (var dbC = new AppDbContext(DbOptions(host, "pilot_run_c")))
        {
            await dbC.Database.ExecuteSqlRawAsync(
                "ALTER TABLE hgen_pilot_actions ADD CONSTRAINT reject_hgen_test CHECK (action_key <> 'ipo:apply:investor:0005')");
        }
        var failed = false;
        try
        {
            await new PilotRunner(new PilotRunOptions(plan, csC, rootC)).RunAsync();
        }
        catch (Exception ex) when (ex.ToString().Contains("reject_hgen_test", StringComparison.Ordinal))
        {
            failed = true;
        }
        Check(failed, "forced apply-batch failure did not surface constraint error");
        await using (var dbC = new AppDbContext(DbOptions(host, "pilot_run_c")))
        {
            Check(await dbC.IpoApplications.CountAsync() == 0, "failed apply batch left partial applications");
            Check(await dbC.LedgerEntries.CountAsync(e => e.Type == "IpoApplication") == 0,
                "failed apply batch left partial ledger rows");
            var stage = await dbC.Database.SqlQuery<string>(
                $"SELECT stage AS \"Value\" FROM hgen_pilot_checkpoint WHERE name = 'hgen-pilot'").SingleAsync();
            var position = await dbC.Database.SqlQuery<long>(
                $"SELECT position AS \"Value\" FROM hgen_pilot_checkpoint WHERE name = 'hgen-pilot'").SingleAsync();
            Check(stage == "ipo-apply" && position == 0, "failed batch changed checkpoint");
            await dbC.Database.ExecuteSqlRawAsync("ALTER TABLE hgen_pilot_actions DROP CONSTRAINT reject_hgen_test");
        }
        var afterRollback = await new PilotRunner(new PilotRunOptions(plan, csC, rootC)).RunAsync();
        Check(afterRollback.Completed && afterRollback.ResumedFromCheckpoint && afterRollback.Report is { Passed: true },
            "run after transactional rollback did not complete and verify");
        Console.WriteLine("PASS: transactional rollback keeps checkpoint and ledger atomic");
    }
}
