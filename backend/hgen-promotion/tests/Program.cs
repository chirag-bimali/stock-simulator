using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using StockExchange.Domain.Enums;
using StockExchange.HgenPromotion;

namespace HgenPromotionTests;

internal static class Program
{
    private static string _socket = "";

    public static async Task<int> Main(string[] args)
    {
        if (args.Length != 1 || !Path.IsPathFullyQualified(args[0]) || !Directory.Exists(args[0]))
            throw new ArgumentException("Use run.sh to pass the private PostgreSQL socket directory.");
        _socket = args[0];
        var failures = new List<string>();
        await Run("production-constants", ProductionConstantsAsync);
        await Run("endpoint-safety-gates", EndpointSafetyGatesAsync);
        await Run("collision-normalization-gate", CollisionNormalizationGateAsync);
        await Run("run-status-and-verification-rollback", RunStatusAndVerificationRollbackAsync);
        await Run("exact-import-and-verified-rerun", ExactImportAndRerunAsync);
        await Run("rerun-detects-immutable-target-drift", RerunDetectsImmutableTargetDriftAsync);
        await Run("dry-run-no-writes", DryRunNoWritesAsync);
        await Run("checksum-and-plan-gates", ChecksumAndPlanGatesAsync);
        await Run("schema-mismatch-gate", SchemaMismatchGateAsync);
        await Run("collision-gate", CollisionGateAsync);
        await Run("rollback-gate", RollbackGateAsync);
        await Run("open-order-rejection", OpenOrderRejectionAsync);
        await Run("rerun-mismatch-gate", RerunMismatchGateAsync);
        await Run("cli-operator-gates", CliOperatorGatesAsync);

        if (failures.Count > 0)
        {
            Console.Error.WriteLine(string.Join("\n", failures));
            Environment.Exit(1);
        }
        Console.WriteLine("ALL PASS");
        return 0;

        async Task Run(string name, Func<Task> test)
        {
            try
            {
                await test();
                Console.WriteLine("PASS: " + name);
            }
            catch (Exception ex)
            {
                failures.Add($"{name}: {ex}");
                Console.WriteLine("FAIL: " + name + " :: " + ex.Message);
            }
        }
    }

    private static Task ProductionConstantsAsync()
    {
        Check(PromotionConstants.ProductionSummarySha256 ==
              "d563d05404a4e13b29d0140e6a025947d3ea231bccc99c76643ab90c6edf4ab6", "summary hash constant");
        Check(PromotionConstants.PlanHash ==
              "553623f7ba62e79192168d1cb00e6a30e5c85d8f8343513b18f0072d71c2e5de", "plan hash constant");
        Check(PromotionConstants.ProductionFinalClose == 181734.29m, "final close constant");
        Check(PromotionConstants.ProductionTotals["investors"] == 1000m, "investors total");
        Check(PromotionConstants.ProductionTotals["users"] == 1002m, "users total");
        Check(PromotionConstants.ProductionTotals["ipoApplications"] == 600m, "apps total");
        Check(PromotionConstants.ProductionTotals["holdingsShares"] == 20000m, "shares total");
        Check(PromotionConstants.ProductionTotals["deposits"] == 15262m, "deposits total");
        Check(PromotionConstants.ProductionTotals["depositsNpr"] == 576163000m, "deposits npr");
        Check(PromotionConstants.ProductionTotals["ledgerEntries"] == 49628m, "ledger total");
        Check(PromotionConstants.ProductionTotals["investorCashNpr"] == 574163000m, "cash total");
        Check(PromotionConstants.ProductionTotals["trades"] == 16583m, "trades total");
        Check(PromotionConstants.ProductionTotals["pricePoints"] == 16583m, "pricepoints total");
        Check(PromotionConstants.ProductionTotals["tradeVolume"] == 43756m, "volume total");
        Check(PromotionConstants.ProductionTotals["dailyCandles"] == 679m, "candles total");
        Check(PromotionConstants.NonfunctionalPasswordSentinel.Length == 60 &&
              PromotionConstants.NonfunctionalPasswordSentinel.StartsWith("$2a$12$", StringComparison.Ordinal),
            "sentinel shape");
        Check(Fixture.Users.All(u => u.PasswordHash != PromotionConstants.NonfunctionalPasswordSentinel),
            "sentinel must differ from source hashes");
        return Task.CompletedTask;
    }

    private static async Task EndpointSafetyGatesAsync()
    {
        if (!OperatingSystem.IsLinux())
            throw new PlatformNotSupportedException("Endpoint safety tests require Linux Unix socket semantics.");

        // Positive regression: a valid private fixture socket directory must be accepted.
        var validSocket = Path.Combine(_socket, "valid-socket-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(validSocket);
        try
        {
            File.SetUnixFileMode(validSocket,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            EndpointSafety.Validate(ConnFor(validSocket, "clone_source", "user_a"),
                ConnFor(validSocket, "clone_target", "user_b"));
        }
        finally
        {
            Directory.Delete(validSocket, true);
        }

        var sameDbSource = ConnFor(_socket, "shared_db", "user_a");
        var sameDbTarget = ConnFor(_socket, "shared_db", "user_b");
        var distinctTarget = ConnFor(_socket, "clone_target", "user_b");
        var distinctSource = ConnFor(_socket, "clone_source", "user_a");
        var dummyHash = new string('0', 64);

        PromotionOptions Options(string source, string target) =>
            new(source, target, _socket, dummyHash, PromotionProfile.Fixture, PromotionMode.DryRun, false);

        var ex = await ExpectGateAsync(() => new PromotionImporter().RunAsync(Options(sameDbSource, sameDbTarget)));
        Check(ex.Gate == "safety", "same endpoint/db different users must be refused, got " + ex.Gate);

        var insecure = Path.Combine(_socket, "insecure-socket-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(insecure);
        try
        {
            File.SetUnixFileMode(insecure,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            ex = await ExpectGateAsync(() => new PromotionImporter().RunAsync(
                Options(ConnFor(insecure, "clone_source", "user_a"), distinctTarget)));
            Check(ex.Gate == "safety", "non-0700 socket directory must be refused, got " + ex.Gate);
        }
        finally
        {
            Directory.Delete(insecure, true);
        }

        var realDir = Path.Combine(_socket, "real-socket-" + Guid.NewGuid().ToString("N"));
        var linkDir = Path.Combine(_socket, "link-socket-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(realDir);
        Directory.CreateSymbolicLink(linkDir, realDir);
        try
        {
            ex = await ExpectGateAsync(() => new PromotionImporter().RunAsync(
                Options(ConnFor(linkDir, "clone_source", "user_a"), distinctTarget)));
            Check(ex.Gate == "safety", "symlink socket directory must be refused, got " + ex.Gate);
        }
        finally
        {
            Directory.Delete(linkDir);
            Directory.Delete(realDir, true);
        }

        ex = await ExpectGateAsync(() => new PromotionImporter().RunAsync(
            Options(ConnFor("/home/ubuntu/hgen-state-BVDMWL0H/hgen-v4/s", "hgen_pilot", "hgen"), distinctTarget)));
        Check(ex.Gate == "safety", "retained original HGEN socket root must be refused, got " + ex.Gate);

        ex = await ExpectGateAsync(() => new PromotionImporter().RunAsync(
            Options(distinctSource, ConnFor(_socket, "stock_exchange", "user_b"))));
        Check(ex.Gate == "safety", "live target database must be refused, got " + ex.Gate);

        ex = await ExpectGateAsync(() => new PromotionImporter().RunAsync(
            Options(distinctSource, ConnFor("/run/postgresql", "clone_target", "user_b"))));
        Check(ex.Gate == "safety", "live/system socket directory must be refused, got " + ex.Gate);
    }

    private static async Task CollisionNormalizationGateAsync()
    {
        await using (var env = await TestEnv.CreateAsync("t_collide_norm_email",
                         collidingEmail: "  INVESTOR0001@HGEN.PILOT.INVALID "))
        {
            var before = await AppCountsAsync(env.TargetConn);
            var ex = await ExpectGateAsync(() => new PromotionImporter().RunAsync(env.Options(PromotionMode.Apply, confirm: true)));
            Check(ex.Gate == "collision", "trim/case normalized email collision, got " + ex.Gate);
            Check(CountsEqual(before, await AppCountsAsync(env.TargetConn)), "normalized email collision wrote target");
            Check(!await ProvenanceExistsAsync(env.TargetConn), "normalized email collision created provenance");
        }

        await using (var env = await TestEnv.CreateAsync("t_collide_norm_symbol"))
        {
            await using var conn = new NpgsqlConnection(env.TargetConn);
            await conn.OpenAsync();
            await using (var cmd = new NpgsqlCommand("UPDATE \"Stocks\" SET \"Symbol\" = ' hgen ' WHERE \"Id\" = 1", conn))
                await cmd.ExecuteNonQueryAsync();
            var before = await AppCountsAsync(env.TargetConn);
            var ex = await ExpectGateAsync(() => new PromotionImporter().RunAsync(env.Options(PromotionMode.Apply, confirm: true)));
            Check(ex.Gate == "collision", "trim/case normalized stock symbol collision, got " + ex.Gate);
            Check(CountsEqual(before, await AppCountsAsync(env.TargetConn)), "normalized stock collision wrote target");
            Check(!await ProvenanceExistsAsync(env.TargetConn), "normalized stock collision created provenance");

            await using (var restore = new NpgsqlCommand("UPDATE \"Stocks\" SET \"Symbol\" = 'NHPC' WHERE \"Id\" = 1; UPDATE \"Ipos\" SET \"Symbol\" = ' hGeN ' WHERE \"Id\" = 1", conn))
                await restore.ExecuteNonQueryAsync();
            ex = await ExpectGateAsync(() => new PromotionImporter().RunAsync(env.Options(PromotionMode.Apply, confirm: true)));
            Check(ex.Gate == "collision", "trim/case normalized IPO symbol collision, got " + ex.Gate);
        }
    }

    private static async Task RunStatusAndVerificationRollbackAsync()
    {
        await using (var env = await TestEnv.CreateAsync("t_status"))
        {
            var result = await new PromotionImporter().RunAsync(env.Options(PromotionMode.Apply, confirm: true));
            Check(result.Applied, "status test apply failed");
            await using var conn = new NpgsqlConnection(env.TargetConn);
            await conn.OpenAsync();
            Check(await ScalarLongAsync(conn, "SELECT COUNT(*)::bigint FROM hgen_promotion_runs WHERE status = 'completed'") == 1,
                "successful apply must commit exactly one completed run");
            Check(await ScalarLongAsync(conn, "SELECT COUNT(*)::bigint FROM hgen_promotion_runs WHERE status <> 'completed'") == 0,
                "successful apply must not leave pending runs");
        }

        await using (var env = await TestEnv.CreateAsync("t_verify_fail"))
        {
            await using (var conn = new NpgsqlConnection(env.TargetConn))
            {
                await conn.OpenAsync();
                await using var cmd = new NpgsqlCommand("""
                    CREATE OR REPLACE FUNCTION hgen_test_corrupt_price() RETURNS trigger AS $$
                    BEGIN
                      UPDATE "Stocks" SET "CurrentPrice" = 999 WHERE "Id" = NEW."StockId";
                      RETURN NEW;
                    END; $$ LANGUAGE plpgsql;
                    CREATE TRIGGER hgen_test_corrupt_price AFTER INSERT ON "Trades"
                    FOR EACH ROW EXECUTE FUNCTION hgen_test_corrupt_price();
                    """, conn);
                await cmd.ExecuteNonQueryAsync();
            }
            var before = await AppCountsAsync(env.TargetConn);
            var ex = await ExpectGateAsync(() => new PromotionImporter().RunAsync(env.Options(PromotionMode.Apply, confirm: true)));
            Check(ex.Gate == "verification", "verification failure should abort with verification gate, got " + ex.Gate);
            Check(CountsEqual(before, await AppCountsAsync(env.TargetConn)), "verification failure left rows behind");
            Check(!await ProvenanceExistsAsync(env.TargetConn), "verification failure left provenance/pending run behind");
            await using var check = new NpgsqlConnection(env.TargetConn);
            await check.OpenAsync();
            Check(await ScalarStringAsync(check, "SELECT \"CurrentPrice\"::text FROM \"Stocks\" WHERE \"Id\" = 1") == "200.0000",
                "verification failure changed baseline stock");
        }
    }

    private static string ConnFor(string socket, string database, string user) =>
        new NpgsqlConnectionStringBuilder
        {
            Host = socket, Port = 5432, Database = database, Username = user, Pooling = false
        }.ConnectionString;

    private static async Task ExactImportAndRerunAsync()
    {
        await using var env = await TestEnv.CreateAsync("t_exact");
        var baseline = await AppCountsAsync(env.TargetConn);
        var result = await new PromotionImporter().RunAsync(env.Options(PromotionMode.Apply, confirm: true));
        Check(result.Applied && !result.DryRun && !result.Noop && result.VerificationPassed, "apply result flags");
        Check(result.RunId.HasValue, "run id recorded");
        Check(result.TargetOffsets["Users"] == 1 && result.TargetOffsets["Stocks"] == 1 &&
              result.TargetOffsets["Ipos"] == 1 && result.TargetOffsets["IpoApplications"] == 0 &&
              result.TargetOffsets["Orders"] == 1 && result.TargetOffsets["Trades"] == 1 &&
              result.TargetOffsets["LedgerEntries"] == 2, "additive offsets");

        var after = await AppCountsAsync(env.TargetConn);
        Check(after["Users"] == baseline["Users"] + 4, "users additive");
        Check(after["Stocks"] == baseline["Stocks"] + 1, "stocks additive");
        Check(after["Ipos"] == baseline["Ipos"] + 1, "ipos additive");
        Check(after["IpoApplications"] == baseline["IpoApplications"] + 2, "apps additive");
        Check(after["Deposits"] == baseline["Deposits"] + 2, "deposits additive");
        Check(after["Orders"] == baseline["Orders"] + 5, "orders additive");
        Check(after["Trades"] == baseline["Trades"] + 2, "trades additive");
        Check(after["Holdings"] == baseline["Holdings"] + 2, "holdings additive");
        Check(after["LedgerEntries"] == baseline["LedgerEntries"] + 10, "ledger additive");
        Check(after["PricePoints"] == baseline["PricePoints"] + 2, "pricepoints additive");
        Check(after["WatchlistItems"] == baseline["WatchlistItems"] + 1, "watchlist additive");
        Check(after["NewsItems"] == baseline["NewsItems"], "global news untouched");
        Check(after["Settings"] == baseline["Settings"], "settings untouched");

        await using (var src = Fixture.NewContext(env.SourceConn))
        await using (var tgt = Fixture.NewContext(env.TargetConn))
        {
            var srcUsers = await src.Users.AsNoTracking().OrderBy(u => u.Id).ToListAsync();
            var tgtUsers = await tgt.Users.AsNoTracking().ToListAsync();
            var targetHashes = tgtUsers.Select(u => u.PasswordHash).ToHashSet();
            foreach (var u in srcUsers)
            {
                var mapped = tgtUsers.SingleOrDefault(x => x.Email == u.Email);
                Check(mapped != null, "missing imported user " + u.Email);
                Check(mapped!.Id == 1 + u.Id, "user id remap " + u.Email);
                Check(mapped.FullName == u.FullName && mapped.Email == u.Email &&
                      mapped.JoinedAt == u.JoinedAt && mapped.WalletBalance == u.WalletBalance &&
                      mapped.BotStyle == u.BotStyle, "user exact fields " + u.Email);
                Check(mapped.Role == UserRole.Investor && !mapped.IsBot, "user inert investor " + u.Email);
                Check(mapped.PasswordHash == PromotionConstants.NonfunctionalPasswordSentinel,
                    "user sentinel " + u.Email);
                Check(!targetHashes.Contains(u.PasswordHash), "source password hash copied " + u.Email);
            }
            Check(tgtUsers.Count(u => u.Email == PromotionConstants.CompanyEmail) == 1, "company email preserved");
            Check(tgtUsers.Count(u => u.Email == PromotionConstants.OfficerEmail) == 1, "officer email preserved");

            var srcStock = await src.Stocks.AsNoTracking().SingleAsync(s => s.Symbol == "HGEN");
            var tgtStock = await tgt.Stocks.AsNoTracking().SingleAsync(s => s.Id == 2);
            Check(tgtStock.Symbol == srcStock.Symbol && tgtStock.CompanyName == srcStock.CompanyName &&
                  tgtStock.Sector == srcStock.Sector && tgtStock.CurrentPrice == srcStock.CurrentPrice &&
                  tgtStock.PreviousClose == srcStock.PreviousClose && tgtStock.TotalShares == srcStock.TotalShares &&
                  tgtStock.IsActive == srcStock.IsActive && tgtStock.ListedAt == srcStock.ListedAt &&
                  tgtStock.LastTickedDate == srcStock.LastTickedDate, "stock exact fields");

            var srcIpo = await src.Ipos.AsNoTracking().SingleAsync(i => i.Symbol == "HGEN");
            var tgtIpo = await tgt.Ipos.AsNoTracking().SingleAsync(i => i.Id == 2);
            Check(tgtIpo.Symbol == srcIpo.Symbol && tgtIpo.CompanyName == srcIpo.CompanyName &&
                  tgtIpo.Sector == srcIpo.Sector && tgtIpo.Description == srcIpo.Description &&
                  tgtIpo.ContactEmail == srcIpo.ContactEmail && tgtIpo.ContactPhone == srcIpo.ContactPhone &&
                  tgtIpo.TotalShares == srcIpo.TotalShares && tgtIpo.SharesApplied == srcIpo.SharesApplied &&
                  tgtIpo.PricePerShare == srcIpo.PricePerShare && tgtIpo.Status == srcIpo.Status &&
                  tgtIpo.ProposedOpenDate == srcIpo.ProposedOpenDate && tgtIpo.OpenDate == srcIpo.OpenDate &&
                  tgtIpo.RejectionReason == srcIpo.RejectionReason && tgtIpo.SubmittedAt == srcIpo.SubmittedAt &&
                  tgtIpo.ReviewedAt == srcIpo.ReviewedAt && tgtIpo.OpenedAt == srcIpo.OpenedAt &&
                  tgtIpo.AllottedAt == srcIpo.AllottedAt, "ipo exact fields");
            Check(tgtIpo.CompanyUserId == 2, "ipo company attribution remapped");

            var srcApps = await src.IpoApplications.AsNoTracking().OrderBy(a => a.Id).ToListAsync();
            var tgtApps = await tgt.IpoApplications.AsNoTracking().Where(a => a.IpoId == 2).OrderBy(a => a.Id).ToListAsync();
            Check(tgtApps.Count == srcApps.Count, "app count");
            for (var i = 0; i < srcApps.Count; i++)
            {
                Check(tgtApps[i].Id == i + 1 && tgtApps[i].IpoId == 2 && tgtApps[i].UserId == 1 + srcApps[i].UserId &&
                      tgtApps[i].SharesRequested == srcApps[i].SharesRequested &&
                      tgtApps[i].SharesAllotted == srcApps[i].SharesAllotted &&
                      tgtApps[i].AmountPaid == srcApps[i].AmountPaid &&
                      tgtApps[i].Status == srcApps[i].Status &&
                      tgtApps[i].AppliedAt == srcApps[i].AppliedAt, "app exact row " + i);
            }

            var srcDeposits = await src.Deposits.AsNoTracking().OrderBy(d => d.Id).ToListAsync();
            var tgtDeposits = await tgt.Deposits.AsNoTracking().OrderBy(d => d.Id).ToListAsync();
            Check(tgtDeposits.Count == srcDeposits.Count + 1, "deposit count baseline+import");
            for (var i = 0; i < srcDeposits.Count; i++)
            {
                var s = srcDeposits[i];
                var t = tgtDeposits.Single(d => d.ReferenceId == s.ReferenceId);
                Check(t.Id == 1 + s.Id && t.UserId == 1 + s.UserId && t.Amount == s.Amount &&
                      t.Method == s.Method && t.Status == s.Status && t.MadeAt == s.MadeAt, "deposit exact " + s.ReferenceId);
            }

            var srcOrders = await src.Orders.AsNoTracking().OrderBy(o => o.Id).ToListAsync();
            var tgtOrders = await tgt.Orders.AsNoTracking().Where(o => o.Id > 1).OrderBy(o => o.Id).ToListAsync();
            Check(tgtOrders.Count == srcOrders.Count, "orders count");
            for (var i = 0; i < srcOrders.Count; i++)
            {
                var s = srcOrders[i];
                var t = tgtOrders[i];
                Check(t.Id == 1 + s.Id && t.UserId == 1 + s.UserId && t.StockId == 2 &&
                      t.Side == s.Side && t.Type == s.Type && t.Status == s.Status &&
                      t.Quantity == s.Quantity && t.LimitPrice == s.LimitPrice &&
                      t.FilledQuantity == s.FilledQuantity && t.FilledAmount == s.FilledAmount &&
                      t.ReservedCash == s.ReservedCash && t.CreatedAt == s.CreatedAt &&
                      t.ClosedAt == s.ClosedAt, "order exact " + s.Id);
                Check(t.Status != OrderStatus.Open, "imported order must not be open");
            }

            var srcTrades = await src.Trades.AsNoTracking().OrderBy(t => t.Id).ToListAsync();
            var tgtTrades = await tgt.Trades.AsNoTracking().Where(t => t.Id > 1).OrderBy(t => t.Id).ToListAsync();
            Check(tgtTrades.Count == srcTrades.Count, "trades count");
            for (var i = 0; i < srcTrades.Count; i++)
            {
                var s = srcTrades[i];
                var t = tgtTrades[i];
                Check(t.Id == 1 + s.Id && t.StockId == 2 && t.BuyOrderId == 1 + s.BuyOrderId &&
                      t.SellOrderId == 1 + s.SellOrderId && t.BuyerId == 1 + s.BuyerId &&
                      t.SellerId == 1 + s.SellerId && t.Quantity == s.Quantity && t.Price == s.Price &&
                      t.TotalValue == s.TotalValue && t.TradedAt == s.TradedAt, "trade exact " + s.Id);
            }

            var srcHoldings = await src.Holdings.AsNoTracking().OrderBy(h => h.Id).ToListAsync();
            var tgtHoldings = await tgt.Holdings.AsNoTracking().Where(h => h.Id > 1).OrderBy(h => h.Id).ToListAsync();
            Check(tgtHoldings.Count == srcHoldings.Count, "holdings count");
            for (var i = 0; i < srcHoldings.Count; i++)
            {
                var s = srcHoldings[i];
                var t = tgtHoldings[i];
                Check(t.Id == 1 + s.Id && t.UserId == 1 + s.UserId && t.StockId == 2 &&
                      t.Quantity == s.Quantity && t.AverageBuyPrice == s.AverageBuyPrice, "holding exact " + s.Id);
            }

            var srcLedger = await src.LedgerEntries.AsNoTracking().OrderBy(l => l.Id).ToListAsync();
            var tgtLedger = await tgt.LedgerEntries.AsNoTracking().Where(l => l.Id > 2).OrderBy(l => l.Id).ToListAsync();
            Check(tgtLedger.Count == srcLedger.Count, "ledger count");
            for (var i = 0; i < srcLedger.Count; i++)
            {
                var s = srcLedger[i];
                var t = tgtLedger[i];
                Check(t.Id == 2 + s.Id && t.UserId == 1 + s.UserId && t.Type == s.Type &&
                      t.Description == s.Description && t.Amount == s.Amount &&
                      t.BalanceAfter == s.BalanceAfter && t.ReferenceId == s.ReferenceId &&
                      t.HappenedAt == s.HappenedAt, "ledger exact " + s.Id);
            }

            var srcPoints = await src.PricePoints.AsNoTracking().OrderBy(p => p.Id).ToListAsync();
            var tgtPoints = await tgt.PricePoints.AsNoTracking().Where(p => p.Id > 1).OrderBy(p => p.Id).ToListAsync();
            Check(tgtPoints.Count == srcPoints.Count, "pricepoint count");
            for (var i = 0; i < srcPoints.Count; i++)
            {
                var s = srcPoints[i];
                var t = tgtPoints[i];
                Check(t.Id == 1 + s.Id && t.StockId == 2 && t.Price == s.Price &&
                      t.RecordedAt == s.RecordedAt, "pricepoint exact " + s.Id);
            }
            var srcWatch = await src.WatchlistItems.AsNoTracking().SingleAsync();
            var tgtWatch = await tgt.WatchlistItems.AsNoTracking().SingleAsync(w => w.Id == 2);
            Check(tgtWatch.UserId == 1 + srcWatch.UserId && tgtWatch.StockId == 2 &&
                  tgtWatch.AddedAt == srcWatch.AddedAt, "watchlist exact");

            // Baseline rows are unchanged.
            var admin = await tgt.Users.AsNoTracking().SingleAsync(u => u.Id == 1);
            Check(admin.Email == "admin@exchange.test" && admin.PasswordHash == "baseline-admin-hash" &&
                  admin.Role == UserRole.Admin && admin.WalletBalance == 1500m, "baseline user preserved");
            var nhpc = await tgt.Stocks.AsNoTracking().SingleAsync(s => s.Id == 1);
            Check(nhpc.Symbol == "NHPC" && nhpc.CurrentPrice == 200m && nhpc.TotalShares == 5000, "baseline stock preserved");
            Check(await tgt.NewsItems.AsNoTracking().CountAsync() == 1 &&
                  (await tgt.NewsItems.AsNoTracking().SingleAsync()).Headline == "Existing live news",
                "baseline global news preserved");
            Check(await tgt.Settings.AsNoTracking().CountAsync() == 2, "baseline settings preserved");
        }

        await using (var conn = new NpgsqlConnection(env.TargetConn))
        {
            await conn.OpenAsync();
            Check(await ScalarLongAsync(conn, "SELECT COUNT(*)::bigint FROM hgen_promotion_news") == 2, "private news count");
            Check(await ScalarLongAsync(conn, "SELECT COUNT(*)::bigint FROM hgen_promotion_actions") == 3, "private actions count");
            Check(await ScalarLongAsync(conn, "SELECT COUNT(*)::bigint FROM hgen_promotion_actions WHERE action_key='finalize:complete'") == 1, "finalize private action");
            Check(await ScalarLongAsync(conn, "SELECT COUNT(*)::bigint FROM hgen_promotion_evidence") == 8, "evidence rows");
            Check(await ScalarLongAsync(conn, "SELECT COUNT(*)::bigint FROM hgen_promotion_id_map") == 32, "map row count");
            Check(await ScalarLongAsync(conn, "SELECT COUNT(*)::bigint FROM hgen_promotion_runs WHERE status='completed'") == 1, "completed run");
            Check(await ScalarLongAsync(conn, "SELECT COUNT(*)::bigint FROM hgen_promotion_news WHERE headline LIKE '%HGEN fixture%'") == 2, "fixture news private");
        }

        // Simulate later live activity: must survive an idempotent verified rerun untouched.
        await using (var tgt = Fixture.NewContext(env.TargetConn))
        {
            var later = new StockExchange.Domain.Entities.User
            {
                FullName = "Later User", Email = "later@example.test", PasswordHash = "later-hash",
                Role = UserRole.Investor, WalletBalance = 100m, JoinedAt = new DateTime(2024, 2, 1, 0, 0, 0, DateTimeKind.Utc)
            };
            tgt.Users.Add(later);
            var laterNews = new StockExchange.Domain.Entities.NewsItem
            {
                Headline = "Later live news", CreatedAt = new DateTime(2024, 2, 1, 0, 0, 0, DateTimeKind.Utc)
            };
            tgt.NewsItems.Add(laterNews);
            var user4 = await tgt.Users.SingleAsync(u => u.Email == "investor0001@hgen.pilot.invalid");
            user4.WalletBalance += 777m;
            var holding = await tgt.Holdings.SingleAsync(h => h.UserId == user4.Id && h.StockId == 2);
            holding.Quantity += 5;
            holding.AverageBuyPrice += 1m;
            var stock = await tgt.Stocks.SingleAsync(s => s.Id == 2);
            stock.CurrentPrice = 123.45m;
            tgt.PricePoints.Add(new StockExchange.Domain.Entities.PricePoint
            {
                StockId = 2, Price = 123.45m, RecordedAt = new DateTime(2024, 2, 1, 0, 0, 0, DateTimeKind.Utc)
            });
            tgt.Deposits.Add(new StockExchange.Domain.Entities.Deposit
            {
                UserId = user4.Id, Amount = 100m, Method = PaymentMethod.BankTransfer,
                Status = DepositStatus.Completed, ReferenceId = "LATER-DEP-1",
                MadeAt = new DateTime(2024, 2, 1, 0, 0, 0, DateTimeKind.Utc)
            });
            var laterAt = new DateTime(2024, 2, 1, 1, 0, 0, DateTimeKind.Utc);
            var laterBuy = new StockExchange.Domain.Entities.Order
            {
                UserId = user4.Id, StockId = 2, Side = OrderSide.Buy, Type = OrderType.Limit,
                Status = OrderStatus.Filled, Quantity = 1, LimitPrice = 123.45m, FilledQuantity = 1,
                FilledAmount = 123.45m, ReservedCash = 0m, CreatedAt = laterAt, ClosedAt = laterAt
            };
            var laterSell = new StockExchange.Domain.Entities.Order
            {
                UserId = user4.Id, StockId = 2, Side = OrderSide.Sell, Type = OrderType.Limit,
                Status = OrderStatus.Filled, Quantity = 1, LimitPrice = 123.45m, FilledQuantity = 1,
                FilledAmount = 123.45m, ReservedCash = 0m, CreatedAt = laterAt, ClosedAt = laterAt
            };
            tgt.Orders.AddRange(laterBuy, laterSell);
            tgt.LedgerEntries.Add(new StockExchange.Domain.Entities.LedgerEntry
            {
                UserId = user4.Id, Type = "Deposit", Description = "Later activity adjustment",
                Amount = 777m, BalanceAfter = 9067m, ReferenceId = "LATER-ADJ-1", HappenedAt = laterAt
            });
            await tgt.SaveChangesAsync();
            tgt.Trades.Add(new StockExchange.Domain.Entities.Trade
            {
                StockId = 2, BuyOrderId = laterBuy.Id, SellOrderId = laterSell.Id,
                BuyerId = user4.Id, SellerId = user4.Id, Quantity = 1, Price = 123.45m,
                TotalValue = 123.45m, TradedAt = laterAt
            });
            await tgt.SaveChangesAsync();
            Check(later.Id == 6, "identity sequence advanced for later user, got " + later.Id);
            Check(laterNews.Id == 2, "identity sequence advanced for later news, got " + laterNews.Id);
            Check(laterBuy.Id == 7 && laterSell.Id == 8, "order sequence advanced for later orders");
            tgt.Holdings.Add(new StockExchange.Domain.Entities.Holding
            {
                UserId = later.Id, StockId = 2, Quantity = 5, AverageBuyPrice = 123.45m
            });
            tgt.WatchlistItems.Add(new StockExchange.Domain.Entities.WatchlistItem
            {
                UserId = later.Id, StockId = 2, AddedAt = laterAt
            });
            await tgt.SaveChangesAsync();
        }
        var beforeRerun = await AppCountsAsync(env.TargetConn);
        var rerun = await new PromotionImporter().RunAsync(env.Options(PromotionMode.Apply, confirm: true));
        Check(!rerun.Applied && rerun.Noop && rerun.VerificationPassed, "rerun noop flags");
        Check(rerun.RunId == result.RunId, "rerun same run id");
        var afterRerun = await AppCountsAsync(env.TargetConn);
        Check(CountsEqual(beforeRerun, afterRerun), "rerun must not change row counts");
        await using (var tgt = Fixture.NewContext(env.TargetConn))
        {
            var user4 = await tgt.Users.AsNoTracking().SingleAsync(u => u.Email == "investor0001@hgen.pilot.invalid");
            Check(user4.WalletBalance == 8290m + 777m, "rerun reset later wallet activity");
            Check(await tgt.Users.AsNoTracking().AnyAsync(u => u.Email == "later@example.test"), "later user removed");
            Check(await tgt.NewsItems.AsNoTracking().CountAsync() == 2, "later global news changed");
            var holding = await tgt.Holdings.AsNoTracking().SingleAsync(h => h.UserId == user4.Id && h.StockId == 2);
            Check(holding.Quantity == 22 && holding.AverageBuyPrice == 98.0588m, "rerun reset later holding activity");
            Check(await tgt.Holdings.AsNoTracking().CountAsync() == 4, "later/new holding changed");
            Check(await tgt.WatchlistItems.AsNoTracking().CountAsync() == 3, "later/new watchlist changed");
            var stock = await tgt.Stocks.AsNoTracking().SingleAsync(s => s.Id == 2);
            Check(stock.CurrentPrice == 123.45m, "rerun reset later stock price");
            Check(await tgt.Deposits.AsNoTracking().CountAsync() == 4, "later deposit changed");
            Check(await tgt.PricePoints.AsNoTracking().CountAsync() == 4, "later price point changed");
            Check(await tgt.Orders.AsNoTracking().CountAsync() == 8, "later orders changed");
            Check(await tgt.Trades.AsNoTracking().CountAsync() == 4, "later trade changed");
            Check(await tgt.LedgerEntries.AsNoTracking().CountAsync() == 13, "later ledger changed");
        }
        var dryRerun = await new PromotionImporter().RunAsync(env.Options(PromotionMode.DryRun));
        Check(dryRerun.Noop && dryRerun.DryRun && !dryRerun.Applied && dryRerun.VerificationPassed, "dry rerun noop");
    }

    private static async Task RerunDetectsImmutableTargetDriftAsync()
    {
        await using var env = await TestEnv.CreateAsync("t_rerun_drift");
        var first = await new PromotionImporter().RunAsync(env.Options(PromotionMode.Apply, confirm: true));
        Check(first.Applied, "drift test initial apply failed");

        await using var conn = new NpgsqlConnection(env.TargetConn);
        await conn.OpenAsync();
        async Task MutateAsync(string sql)
        {
            await using var cmd = new NpgsqlCommand(sql, conn);
            await cmd.ExecuteNonQueryAsync();
        }
        async Task ExpectTargetDriftAsync(string label, string mutateSql, string restoreSql)
        {
            await MutateAsync(mutateSql);
            try
            {
                var ex = await ExpectGateAsync(() => new PromotionImporter().RunAsync(env.Options(PromotionMode.Apply, confirm: true)));
                Check(ex.Gate == "verification", label + " should fail verification, got " + ex.Gate);
            }
            finally
            {
                await MutateAsync(restoreSql);
            }
        }

        await ExpectTargetDriftAsync("identity FullName drift",
            "UPDATE \"Users\" SET \"FullName\" = 'Tampered User' WHERE \"Id\" = 4",
            "UPDATE \"Users\" SET \"FullName\" = 'HGEN Investor 0001' WHERE \"Id\" = 4");
        await ExpectTargetDriftAsync("order FilledAmount drift",
            "UPDATE \"Orders\" SET \"FilledAmount\" = 401 WHERE \"Id\" = 2",
            "UPDATE \"Orders\" SET \"FilledAmount\" = 400 WHERE \"Id\" = 2");
        await ExpectTargetDriftAsync("trade Price drift",
            "UPDATE \"Trades\" SET \"Price\" = 101 WHERE \"Id\" = 2",
            "UPDATE \"Trades\" SET \"Price\" = 100 WHERE \"Id\" = 2");
        await ExpectTargetDriftAsync("private action stage drift",
            "UPDATE hgen_promotion_actions SET stage = 'tampered' WHERE source_id = 1",
            "UPDATE hgen_promotion_actions SET stage = 'registration' WHERE source_id = 1");
        await ExpectTargetDriftAsync("private news headline drift",
            "UPDATE hgen_promotion_news SET headline = 'Tampered news' WHERE source_id = 1",
            "UPDATE hgen_promotion_news SET headline = 'HGEN fixture IPO opened.' WHERE source_id = 1");
        await ExpectTargetDriftAsync("deposit Amount drift",
            "UPDATE \"Deposits\" SET \"Amount\" = 10001 WHERE \"Id\" = 2",
            "UPDATE \"Deposits\" SET \"Amount\" = 10000 WHERE \"Id\" = 2");
        await ExpectTargetDriftAsync("ledger BalanceAfter drift",
            "UPDATE \"LedgerEntries\" SET \"BalanceAfter\" = 10001 WHERE \"Id\" = 3",
            "UPDATE \"LedgerEntries\" SET \"BalanceAfter\" = 10000 WHERE \"Id\" = 3");
        await ExpectTargetDriftAsync("application AmountPaid drift",
            "UPDATE \"IpoApplications\" SET \"AmountPaid\" = 1401 WHERE \"Id\" = 1",
            "UPDATE \"IpoApplications\" SET \"AmountPaid\" = 1400 WHERE \"Id\" = 1");
        await ExpectTargetDriftAsync("pricepoint Price drift",
            "UPDATE \"PricePoints\" SET \"Price\" = 101 WHERE \"Id\" = 2",
            "UPDATE \"PricePoints\" SET \"Price\" = 100 WHERE \"Id\" = 2");
        await ExpectTargetDriftAsync("holding ownership drift",
            "UPDATE \"Holdings\" SET \"UserId\" = 1 WHERE \"Id\" = 2",
            "UPDATE \"Holdings\" SET \"UserId\" = 4 WHERE \"Id\" = 2");
        await ExpectTargetDriftAsync("holding stock drift",
            "UPDATE \"Holdings\" SET \"StockId\" = 1 WHERE \"Id\" = 2",
            "UPDATE \"Holdings\" SET \"StockId\" = 2 WHERE \"Id\" = 2");
        await ExpectTargetDriftAsync("holding missing row",
            "DELETE FROM \"Holdings\" WHERE \"Id\" = 2",
            "INSERT INTO \"Holdings\" (\"Id\", \"UserId\", \"StockId\", \"Quantity\", \"AverageBuyPrice\") VALUES (2, 4, 2, 17, 97.0588)");
        await ExpectTargetDriftAsync("watchlist ownership drift",
            "UPDATE \"WatchlistItems\" SET \"UserId\" = 1 WHERE \"Id\" = 2",
            "UPDATE \"WatchlistItems\" SET \"UserId\" = 4 WHERE \"Id\" = 2");
        await ExpectTargetDriftAsync("watchlist stock drift",
            "UPDATE \"WatchlistItems\" SET \"StockId\" = 1 WHERE \"Id\" = 2",
            "UPDATE \"WatchlistItems\" SET \"StockId\" = 2 WHERE \"Id\" = 2");
        await ExpectTargetDriftAsync("watchlist missing row",
            "DELETE FROM \"WatchlistItems\" WHERE \"Id\" = 2",
            "INSERT INTO \"WatchlistItems\" (\"Id\", \"UserId\", \"StockId\", \"AddedAt\") VALUES (2, 4, 2, '2024-01-01T00:00:00Z')");
        await ExpectTargetDriftAsync("stock CompanyName drift",
            "UPDATE \"Stocks\" SET \"CompanyName\" = 'Tampered' WHERE \"Id\" = 2",
            "UPDATE \"Stocks\" SET \"CompanyName\" = 'Himalayan Green Energy' WHERE \"Id\" = 2");
        await ExpectTargetDriftAsync("ipo Symbol drift",
            "UPDATE \"Ipos\" SET \"Symbol\" = 'BAD' WHERE \"Id\" = 2",
            "UPDATE \"Ipos\" SET \"Symbol\" = 'HGEN' WHERE \"Id\" = 2");

        var restored = await new PromotionImporter().RunAsync(env.Options(PromotionMode.Apply, confirm: true));
        Check(restored.Noop && restored.VerificationPassed, "rerun should be noop after restoring target rows");
    }

    private static async Task DryRunNoWritesAsync()
    {
        await using var env = await TestEnv.CreateAsync("t_dry");
        var before = await AppCountsAsync(env.TargetConn);
        var result = await new PromotionImporter().RunAsync(env.Options(PromotionMode.DryRun));
        Check(result.DryRun && !result.Applied && !result.Noop && result.VerificationPassed, "dry-run flags");
        Check(result.Checks.Contains("collision-gate-clear"), "dry-run collision check");
        var after = await AppCountsAsync(env.TargetConn);
        Check(CountsEqual(before, after), "dry-run changed counts");
        Check(!await ProvenanceExistsAsync(env.TargetConn), "dry-run created provenance tables");
    }

    private static async Task ChecksumAndPlanGatesAsync()
    {
        await using (var env = await TestEnv.CreateAsync("t_sum"))
        {
            var before = await AppCountsAsync(env.TargetConn);
            await File.AppendAllTextAsync(Path.Combine(env.ExportDir, "news.json"), "\n");
            var ex = await ExpectGateAsync(() => new PromotionImporter().RunAsync(env.Options(PromotionMode.Apply, confirm: true)));
            Check(ex.Gate == "checksum", "tampered export should fail checksum, got " + ex.Gate);
            Check(CountsEqual(before, await AppCountsAsync(env.TargetConn)), "checksum failure wrote target");
            Check(!await ProvenanceExistsAsync(env.TargetConn), "checksum failure created provenance");
        }
        await using (var env = await TestEnv.CreateAsync("t_expect"))
        {
            var options = env.Options(PromotionMode.Apply, confirm: true) with
            {
                ExpectedSummarySha256 = new string('0', 64)
            };
            var ex = await ExpectGateAsync(() => new PromotionImporter().RunAsync(options));
            Check(ex.Gate == "checksum", "wrong expected summary hash should fail checksum, got " + ex.Gate);
        }
        await using (var env = await TestEnv.CreateAsync("t_plan"))
        {
            var summaryPath = Path.Combine(env.ExportDir, "summary.json");
            var doc = JsonSerializer.Deserialize<Dictionary<string, object?>>(await File.ReadAllTextAsync(summaryPath))!;
            doc["planHash"] = "0000000000000000000000000000000000000000000000000000000000000000";
            await File.WriteAllTextAsync(summaryPath, JsonSerializer.Serialize(doc, new JsonSerializerOptions { WriteIndented = true }));
            var newHash = await Sha256FileAsync(summaryPath);
            var options = env.Options(PromotionMode.Apply, confirm: true) with { ExpectedSummarySha256 = newHash };
            var ex = await ExpectGateAsync(() => new PromotionImporter().RunAsync(options));
            Check(ex.Gate == "source-mismatch", "plan hash mismatch gate, got " + ex.Gate);
        }
    }

    private static async Task SchemaMismatchGateAsync()
    {
        await using var env = await TestEnv.CreateAsync("t_schema");
        await using (var conn = new NpgsqlConnection(env.SourceConn))
        {
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand("ALTER TABLE \"Trades\" DROP COLUMN \"TotalValue\"", conn);
            await cmd.ExecuteNonQueryAsync();
        }
        var before = await AppCountsAsync(env.TargetConn);
        var ex = await ExpectGateAsync(() => new PromotionImporter().RunAsync(env.Options(PromotionMode.Apply, confirm: true)));
        Check(ex.Gate == "schema", "schema mismatch gate, got " + ex.Gate);
        Check(CountsEqual(before, await AppCountsAsync(env.TargetConn)), "schema failure wrote target");
        Check(!await ProvenanceExistsAsync(env.TargetConn), "schema failure created provenance");
    }

    private static async Task CollisionGateAsync()
    {
        await using var env = await TestEnv.CreateAsync("t_collision", collidingEmail: "investor0001@hgen.pilot.invalid");
        var before = await AppCountsAsync(env.TargetConn);
        var ex = await ExpectGateAsync(() => new PromotionImporter().RunAsync(env.Options(PromotionMode.Apply, confirm: true)));
        Check(ex.Gate == "collision", "collision gate, got " + ex.Gate);
        Check(CountsEqual(before, await AppCountsAsync(env.TargetConn)), "collision failure wrote target");
        Check(!await ProvenanceExistsAsync(env.TargetConn), "collision failure created provenance");
    }

    private static async Task RollbackGateAsync()
    {
        await using var env = await TestEnv.CreateAsync("t_rollback");
        await using (var conn = new NpgsqlConnection(env.TargetConn))
        {
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand("""
                CREATE OR REPLACE FUNCTION hgen_test_fail_trades() RETURNS trigger AS $$
                BEGIN RAISE EXCEPTION 'injected trade failure'; END; $$ LANGUAGE plpgsql;
                CREATE TRIGGER hgen_test_fail_trades BEFORE INSERT ON "Trades"
                FOR EACH ROW EXECUTE FUNCTION hgen_test_fail_trades();
                """, conn);
            await cmd.ExecuteNonQueryAsync();
        }
        var before = await AppCountsAsync(env.TargetConn);
        var threw = false;
        try
        {
            await new PromotionImporter().RunAsync(env.Options(PromotionMode.Apply, confirm: true));
        }
        catch (Exception ex)
        {
            threw = true;
            Check(ex.ToString().Contains("injected trade failure", StringComparison.Ordinal),
                "rollback test failed for an unintended reason: " + ex);
        }
        Check(threw, "rollback test did not fail");
        Check(CountsEqual(before, await AppCountsAsync(env.TargetConn)), "failed transaction left rows behind");
        Check(!await ProvenanceExistsAsync(env.TargetConn), "failed transaction left provenance tables behind");
    }

    private static async Task OpenOrderRejectionAsync()
    {
        await using var env = await TestEnv.CreateAsync("t_open", includeOpenOrder: true);
        var before = await AppCountsAsync(env.TargetConn);
        var ex = await ExpectGateAsync(() => new PromotionImporter().RunAsync(env.Options(PromotionMode.Apply, confirm: true)));
        Check(ex.Gate == "source-mismatch", "open order gate, got " + ex.Gate);
        Check(CountsEqual(before, await AppCountsAsync(env.TargetConn)), "open order failure wrote target");
        Check(!await ProvenanceExistsAsync(env.TargetConn), "open order failure created provenance");
    }

    private static async Task RerunMismatchGateAsync()
    {
        await using var env = await TestEnv.CreateAsync("t_rerun_mismatch");
        await new PromotionImporter().RunAsync(env.Options(PromotionMode.Apply, confirm: true));
        await using (var conn = new NpgsqlConnection(env.SourceConn))
        {
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand("UPDATE \"Stocks\" SET \"CompanyName\" = 'Tampered' WHERE \"Id\" = 1", conn);
            await cmd.ExecuteNonQueryAsync();
        }
        var before = await AppCountsAsync(env.TargetConn);
        var ex = await ExpectGateAsync(() => new PromotionImporter().RunAsync(env.Options(PromotionMode.Apply, confirm: true)));
        Check(ex.Gate == "source-mismatch", "rerun source mutation gate, got " + ex.Gate);
        Check(CountsEqual(before, await AppCountsAsync(env.TargetConn)), "rerun mismatch wrote target");
    }

    private static async Task CliOperatorGatesAsync()
    {
        await using var env = await TestEnv.CreateAsync("t_cli");
        var oldOperator = Environment.GetEnvironmentVariable("HGEN_PROMOTION_OPERATOR");
        var oldConfirm = Environment.GetEnvironmentVariable("HGEN_PROMOTION_CONFIRM");
        var oldOut = Console.Out;
        var oldErr = Console.Error;
        try
        {
            var args = new[]
            {
                "--source-socket", _socket, "--source-database", env.SourceDb, "--source-user", "hgen_test",
                "--target-socket", _socket, "--target-database", env.TargetDb, "--target-user", "hgen_test",
                "--exports", env.ExportDir, "--mode", "dry-run", "--profile", "fixture",
                "--expected-summary-sha256", env.SummarySha
            };
            Environment.SetEnvironmentVariable("HGEN_PROMOTION_OPERATOR", "1");
            var outWriter = new StringWriter();
            var errWriter = new StringWriter();
            Console.SetOut(outWriter);
            Console.SetError(errWriter);
            var code = await StockExchange.HgenPromotion.Program.Main(args);
            Check(code == 0, "cli dry-run exit code " + code + " err=" + errWriter);
            var line = outWriter.ToString().Trim();
            using (var doc = JsonDocument.Parse(line))
            {
                Check(doc.RootElement.GetProperty("dryRun").GetBoolean(), "cli dryRun flag");
                Check(!doc.RootElement.GetProperty("applied").GetBoolean(), "cli applied flag");
                Check(doc.RootElement.GetProperty("verificationPassed").GetBoolean(), "cli verification flag");
            }

            Environment.SetEnvironmentVariable("HGEN_PROMOTION_OPERATOR", null);
            var outWriter2 = new StringWriter();
            var errWriter2 = new StringWriter();
            Console.SetOut(outWriter2);
            Console.SetError(errWriter2);
            var denied = await StockExchange.HgenPromotion.Program.Main(args);
            Check(denied == 2 && errWriter2.ToString().Contains("safety", StringComparison.OrdinalIgnoreCase),
                "cli operator gate failed: code=" + denied + " err=" + errWriter2);
        }
        finally
        {
            Console.SetOut(oldOut);
            Console.SetError(oldErr);
            Environment.SetEnvironmentVariable("HGEN_PROMOTION_OPERATOR", oldOperator);
            Environment.SetEnvironmentVariable("HGEN_PROMOTION_CONFIRM", oldConfirm);
        }
    }

    private static async Task<PromotionGateException> ExpectGateAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (PromotionGateException ex)
        {
            return ex;
        }
        throw new Exception("Expected PromotionGateException but call succeeded");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static bool CountsEqual(Dictionary<string, long> a, Dictionary<string, long> b) =>
        a.Count == b.Count && a.All(kv => b.TryGetValue(kv.Key, out var v) && v == kv.Value);

    private static async Task<Dictionary<string, long>> AppCountsAsync(string conn)
    {
        await using var connection = new NpgsqlConnection(conn);
        await connection.OpenAsync();
        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var table in PromotionConstants.AppTableNames.Append("Settings"))
            counts[table] = await ScalarLongAsync(connection, $"SELECT COUNT(*)::bigint FROM \"{table}\"");
        return counts;
    }

    private static async Task<bool> ProvenanceExistsAsync(string conn)
    {
        await using var connection = new NpgsqlConnection(conn);
        await connection.OpenAsync();
        foreach (var table in new[]
                 {
                     "hgen_promotion_runs", "hgen_promotion_id_map", "hgen_promotion_evidence",
                     "hgen_promotion_news", "hgen_promotion_actions"
                 })
        {
            var exists = await ScalarLongAsync(connection,
                $"SELECT (CASE WHEN to_regclass('public.{table}') IS NULL THEN 0 ELSE 1 END)::bigint");
            if (exists != 0) return true;
        }
        return false;
    }

    private static async Task<long> ScalarLongAsync(NpgsqlConnection connection, string sql)
    {
        await using var cmd = new NpgsqlCommand(sql, connection);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync());
    }

    private static async Task<string?> ScalarStringAsync(NpgsqlConnection connection, string sql)
    {
        await using var cmd = new NpgsqlCommand(sql, connection);
        return (await cmd.ExecuteScalarAsync())?.ToString();
    }

    private static async Task<string> Sha256FileAsync(string path) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(path))).ToLowerInvariant();

    private sealed class TestEnv : IAsyncDisposable
    {
        public string SourceDb { get; private init; } = "";
        public string TargetDb { get; private init; } = "";
        public string SourceConn { get; private init; } = "";
        public string TargetConn { get; private init; } = "";
        public string ExportDir { get; private init; } = "";
        public string SummarySha { get; private set; } = "";

        public PromotionOptions Options(PromotionMode mode, bool confirm = false) =>
            new(SourceConn, TargetConn, ExportDir, SummarySha, PromotionProfile.Fixture, mode, confirm);

        public static async Task<TestEnv> CreateAsync(string prefix, bool includeOpenOrder = false,
            string? collidingEmail = null)
        {
            var sourceDb = "promotion_" + prefix + "_src";
            var targetDb = "promotion_" + prefix + "_tgt";
            await DropDatabaseAsync(sourceDb);
            await DropDatabaseAsync(targetDb);
            await CreateDatabaseAsync(sourceDb);
            await CreateDatabaseAsync(targetDb);
            var sourceConn = ConnString(sourceDb);
            var targetConn = ConnString(targetDb);
            await Fixture.SeedSourceAsync(sourceConn, includeOpenOrder);
            await Fixture.SeedTargetBaselineAsync(targetConn, collidingEmail);
            var exportDir = Path.Combine(_socket, "exports-" + prefix);
            if (Directory.Exists(exportDir)) Directory.Delete(exportDir, true);
            var summary = await Fixture.WriteExportsAsync(exportDir);
            return new TestEnv
            {
                SourceDb = sourceDb, TargetDb = targetDb,
                SourceConn = sourceConn, TargetConn = targetConn,
                ExportDir = exportDir, SummarySha = summary
            };
        }

        public async ValueTask DisposeAsync()
        {
            await DropDatabaseAsync(SourceDb);
            await DropDatabaseAsync(TargetDb);
            if (Directory.Exists(ExportDir)) Directory.Delete(ExportDir, true);
        }

        private static string ConnString(string db) =>
            new NpgsqlConnectionStringBuilder
            {
                Host = _socket, Port = 5432, Database = db, Username = "hgen_test", Pooling = false
            }.ConnectionString;

        private static async Task CreateDatabaseAsync(string db)
        {
            await using var conn = new NpgsqlConnection(AdminConnString());
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand($"CREATE DATABASE \"{db}\"", conn);
            await cmd.ExecuteNonQueryAsync();
        }

        private static async Task DropDatabaseAsync(string db)
        {
            try
            {
                await using var conn = new NpgsqlConnection(AdminConnString());
                await conn.OpenAsync();
                await using var cmd = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{db}\" WITH (FORCE)", conn);
                await cmd.ExecuteNonQueryAsync();
            }
            catch
            {
                // Best-effort cleanup of disposable fixture databases.
            }
        }

        private static string AdminConnString() =>
            new NpgsqlConnectionStringBuilder
            {
                Host = _socket, Port = 5432, Database = "postgres", Username = "hgen_test", Pooling = false
            }.ConnectionString;
    }
}
