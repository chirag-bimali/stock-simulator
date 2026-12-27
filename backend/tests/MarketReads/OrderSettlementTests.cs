using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using StockExchange.Application;
using StockExchange.Application.Services;
using StockExchange.Domain.Entities;
using StockExchange.Domain.Enums;
using StockExchange.Infrastructure;

internal static class OrderSettlementTests
{
    private sealed class RequirePlacementTransaction : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.Transaction is null) throw new Exception("Placement read or write outside its transaction");
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    internal static async Task RunAsync(string privateConnection)
    {
        var failures = new List<string>();
        foreach (var scenario in new[] { "empty", "partial", "full", "multi", "overdraft", "missing", "finalsave", "bot", "normalbot", "limit", "overlap", "refund", "band" })
        {
            var connection = new NpgsqlConnectionStringBuilder(privateConnection) { Database = "settlement_" + scenario, Pooling = false };
            var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connection.ConnectionString).Options;
            try { await RunCase(scenario, options); Console.WriteLine("PASS: settlement " + scenario); }
            catch (Exception ex) { failures.Add($"{scenario}: {ex}"); }
        }
        if (failures.Count > 0) throw new Exception(string.Join("\n", failures));
    }

    private static void Equal<T>(T expected, T actual, string field)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception($"{field}: expected {expected}, got {actual}");
    }

    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);

    private static async Task CheckMarketBand(DbContextOptions<AppDbContext> options)
    {
        await using var db = new AppDbContext(options);
        var engine = new TradingService(db, new MarketService(db));
        // A cheap fill must not shift the floor or ceiling mid-order.
        await engine.PlaceOrderAsync(2, new(1, "Sell", "Limit", 1, 10.50m));
        var highAsk = await engine.PlaceOrderAsync(2, new(1, "Sell", "Limit", 1, 10.51m));
        var buy = await engine.PlaceOrderAsync(1, new(1, "Buy", "Market", 2, null));
        Equal(1L, buy.Order.FilledQuantity, "buy fills at the ceiling but not a paisa above");
        Equal(10.50m, buy.Order.FilledAmount, "only the eligible ask executes");
        Equal("Cancelled", buy.Order.Status, "unfilled market buy remainder is cancelled");
        Equal("1 of 2 filled. 1 cancelled: no more eligible sellers within the 5% price limit.", buy.Message, "partial buy explanation");
        await engine.CancelOrderAsync(2, highAsk.Order.Id);

        // Last trade was 10.50; 95% is 9.975, so the floor is 9.98.
        await engine.PlaceOrderAsync(1, new(1, "Buy", "Limit", 1, 9.98m));
        var lowBid = await engine.PlaceOrderAsync(1, new(1, "Buy", "Limit", 1, 9.97m));
        var sell = await engine.PlaceOrderAsync(2, new(1, "Sell", "Market", 2, null));
        Equal(1L, sell.Order.FilledQuantity, "sell fills at the floor but not a paisa below");
        Equal(9.98m, sell.Order.FilledAmount, "only the eligible bid executes");
        Equal("Cancelled", sell.Order.Status, "unfilled market sell remainder is cancelled");
        Equal("1 of 2 filled. 1 cancelled: no more eligible buyers within the 5% price limit.", sell.Message, "partial sell explanation");
        await engine.CancelOrderAsync(1, lowBid.Order.Id);
        Equal(40m - 10.50m - 9.98m, await db.Users.Where(u => u.Id == 1).Select(u => u.WalletBalance).SingleAsync(),
            "only actual fills are charged");
        var extreme = await engine.PlaceOrderAsync(2, new(1, "Sell", "Limit", 1, 9000m));
        var blocked = await engine.PlaceOrderAsync(1, new(1, "Buy", "Market", 1, null));
        Equal("Cancelled", blocked.Order.Status, "market buy cannot take an extreme ask");
        Equal(9.98m, await db.Stocks.Select(s => s.CurrentPrice).SingleAsync(), "blocked order cannot move the price");
        Equal(OrderStatus.Open, await db.Orders.Where(o => o.Id == extreme.Order.Id).Select(o => o.Status).SingleAsync(), "ask remains open");
    }

    private static async Task CheckLimitRefund(DbContextOptions<AppDbContext> options)
    {
        await using var db = new AppDbContext(options);
        var engine = new TradingService(db, new MarketService(db));
        try
        {
            await engine.PlaceOrderAsync(1, new(1, "Buy", "Limit", 3, 10.001m));
            throw new Exception("Accepted a fractional-paisa price");
        }
        catch (AppProblem ex) when (ex.StatusCode == 400 && ex.Message.Contains("decimal places")) { }
        Equal(0, await db.Orders.CountAsync(), "invalid price leaves no order");
        Equal(40m, await db.Users.Select(u => u.WalletBalance).SingleAsync(), "invalid price leaves cash untouched");

        var placed = await engine.PlaceOrderAsync(1, new(1, "Buy", "Limit", 3, 10.01m));
        db.ChangeTracker.Clear();
        await engine.CancelOrderAsync(1, placed.Order.Id);
        Equal(40m, await db.Users.Select(u => u.WalletBalance).SingleAsync(), "unfilled cancellation restores original balance");

        // Historical row: the stored price times unfilled shares differs from the actual hold.
        var old = new Order { UserId = 1, StockId = 1, Side = OrderSide.Buy, Type = OrderType.Limit,
            Quantity = 10, FilledQuantity = 4, Status = OrderStatus.PartiallyFilled, LimitPrice = 1.2346m, ReservedCash = 7.4073m };
        db.Orders.Add(old);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        await engine.CancelOrderAsync(1, old.Id);
        Equal(47.4073m, await db.Users.Select(u => u.WalletBalance).SingleAsync(), "legacy cancellation returns exact stored reserve");
        Equal(0m, await db.Orders.Where(o => o.Id == old.Id).Select(o => o.ReservedCash).SingleAsync(), "legacy reserve cleared");
    }

    private sealed class PauseBeforeCommit : DbTransactionInterceptor
    {
        internal readonly TaskCompletionSource Paused = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult> TransactionCommittingAsync(
            DbTransaction transaction, TransactionEventData eventData, InterceptionResult result,
            CancellationToken cancellationToken = default)
        {
            Paused.TrySetResult();
            await Release.Task.WaitAsync(Deadline, cancellationToken);
            return result;
        }
    }

    private static async Task CheckOverlappingPlacements(DbContextOptions<AppDbContext> options)
    {
        var gate = new PauseBeforeCommit();
        await using var sell = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>(options)
            .AddInterceptors(gate).Options);
        await using var buy = new AppDbContext(options);
        await using var verify = new AppDbContext(options);
        await sell.Database.OpenConnectionAsync();
        await buy.Database.OpenConnectionAsync();
        int sellerPid = ((NpgsqlConnection)sell.Database.GetDbConnection()).ProcessID;
        int buyerPid = ((NpgsqlConnection)buy.Database.GetDbConnection()).ProcessID;

        var seller = new TradingService(sell, new MarketService(sell))
            .PlaceOrderAsync(2, new(1, "Sell", "Limit", 1, 8));
        Task buyer = Task.CompletedTask;
        try
        {
            await gate.Paused.Task.WaitAsync(Deadline);
            buyer = new TradingService(buy, new MarketService(buy))
                .PlaceOrderAsync(1, new(1, "Buy", "Limit", 1, 10));

            // Without serialization the buyer finishes against an apparently empty book.
            // With serialization PostgreSQL identifies the seller as the buyer's blocker.
            using var timeout = new CancellationTokenSource(Deadline);
            while (!buyer.IsCompleted)
            {
                if (await verify.Database.SqlQuery<bool>(
                    $"SELECT {sellerPid} = ANY(pg_blocking_pids({buyerPid})) AS \"Value\"")
                    .SingleAsync(timeout.Token)) break;
                await Task.Delay(10, timeout.Token);
            }
        }
        finally
        {
            gate.Release.TrySetResult();
            await Task.WhenAll(seller, buyer).WaitAsync(Deadline);
        }

        var trades = await verify.Trades.AsNoTracking().ToListAsync();
        var orders = await verify.Orders.AsNoTracking().ToListAsync();
        var openShares = orders.Sum(o => o.Quantity - o.FilledQuantity);
        Equal((1, 0L), (trades.Count, openShares), "trade count and unfilled shares");
        Equal((1, 2, 1L, 8m), (trades[0].BuyerId, trades[0].SellerId,
            trades[0].Quantity, trades[0].Price), "fill at resting seller's price");
        Equal(2, orders.Count, "both orders persisted");
        Equal(true, orders.All(o => o.Status == OrderStatus.Filled && o.ReservedCash == 0),
            "both orders filled with no reserve");
        var users = await verify.Users.OrderBy(u => u.Id).ToListAsync();
        Equal((32m, 8m), (users[0].WalletBalance, users[1].WalletBalance), "settled wallets");
        var holding = await verify.Holdings.SingleAsync();
        Equal((1, 1, 1L, 8m), (holding.UserId, holding.StockId, holding.Quantity,
            holding.AverageBuyPrice), "sole remaining holding belongs to buyer");
    }

    internal static async Task RunCase(string scenario, DbContextOptions<AppDbContext> options)
    {
        // Each case owns a database inside run.sh's disposable socket-only cluster.
        decimal cash = scenario switch { "normalbot" => 0, "bot" => 1000, "overlap" or "refund" or "band" or "limit" or "overdraft" => 40, _ => 50 };
        var asks = scenario switch {
            "partial" => new[] { 10.5m }, "full" => new[] { 10.5m }, "multi" => new[] { 10.5m, 8m, 8m },
            "missing" => new[] { 8m, 9m }, "overdraft" => new[] { 8m, 20m },
            "bot" or "finalsave" or "limit" => new[] { 8m }, _ => Array.Empty<decimal>() };
        await using (var seed = new AppDbContext(options))
        {
            await seed.Database.EnsureCreatedAsync();
            seed.Users.Add(new User { Id = 1, Email = "buyer", WalletBalance = cash,
                IsBot = scenario is "bot" or "normalbot", BotStyle = "MarketMaker" });
            seed.Stocks.Add(new Stock { Id = 1, Symbol = "TEST", CurrentPrice = 10, PreviousClose = 10, IsActive = true });
            if (scenario == "normalbot") seed.Holdings.Add(new Holding { UserId = 1, StockId = 1, Quantity = 10 });
            for (int i = 0; i < asks.Length; i++)
            {
                long quantity = scenario == "full" ? 4 : scenario == "overdraft" && i == 1 ? 3 : 1;
                seed.Users.Add(new User { Id = i + 2, Email = "seller" + i });
                seed.Orders.Add(new Order { StockId = 1, UserId = i + 2, Type = OrderType.Limit, Side = OrderSide.Sell,
                    Status = OrderStatus.Open, Quantity = quantity, LimitPrice = asks[i], CreatedAt = DateTime.UtcNow.Date.AddSeconds(-i) });
                if (scenario != "bot" && !(scenario == "missing" && i == 1))
                    seed.Holdings.Add(new Holding { UserId = i + 2, StockId = 1, Quantity = quantity });
            }
            if (scenario is "overlap" or "band")
            {
                seed.Users.Add(new User { Id = 2, Email = "seller" });
                seed.Holdings.Add(new Holding { UserId = 2, StockId = 1, Quantity = scenario == "band" ? 4 : 1 });
            }
            await seed.SaveChangesAsync();
            if (scenario == "finalsave") await seed.Database.ExecuteSqlRawAsync("""
                ALTER TABLE "Trades" ADD CONSTRAINT reject_test_fill CHECK (false)
                """);
        }
        if (scenario == "band")
        {
            await CheckMarketBand(options);
            return;
        }
        if (scenario == "refund")
        {
            await CheckLimitRefund(options);
            return;
        }
        if (scenario == "overlap")
        {
            await CheckOverlappingPlacements(options);
            return;
        }
        bool rollback = scenario is "overdraft" or "missing" or "finalsave" or "bot";
        string? rejection = null, message = null;
        var placementOptions = scenario == "empty" ? new DbContextOptionsBuilder<AppDbContext>(options)
            .AddInterceptors(new RequirePlacementTransaction()).Options : options;
        await using (var work = new AppDbContext(placementOptions))
        {
            var engine = new TradingService(work, new MarketService(work));
            try
            {
                if (scenario is "bot" or "normalbot") await new BotTrader(work, engine).RunRoundAsync();
                else
                {
                    var result = await engine.PlaceOrderAsync(1, new(1, "Buy", scenario == "limit" ? "Limit" : "Market", 4, 10));
                    message = result.Message;
                }
            }
            catch (AppProblem ex) when (rollback) { rejection = ex.Message; }
            catch (DbUpdateException ex) when (scenario == "finalsave" && ex.InnerException is PostgresException { ConstraintName: "reject_test_fill" })
            { rejection = "constraint"; }
            if (rollback)
            {
                // Force a real subsequent write on the same context, as at the end of a bot round.
                work.Users.Add(new User { Id = 99, Email = "after-rollback" });
                await work.SaveChangesAsync();
            }
        }
        await using var verify = new AppDbContext(options);
        var orders = await verify.Orders.OrderBy(o => o.UserId).ToListAsync();
        var users = await verify.Users.OrderBy(u => u.Id).ToListAsync();
        var holdings = await verify.Holdings.OrderBy(h => h.UserId).ToListAsync();
        var trades = await verify.Trades.OrderBy(t => t.Id).ToListAsync();
        var ledger = await verify.LedgerEntries.ToListAsync();
        var stock = await verify.Stocks.SingleAsync();
        if (scenario == "normalbot")
        {
            Equal(OrderSide.Sell, orders.Single().Side, "maker can still quote after ordinary cash rejection");
            Equal(DateTime.UtcNow.Date, stock.LastTickedDate, "day rollover persisted");
            return;
        }
        if (rollback)
        {
            Equal(asks.Length, orders.Count, "only original asks persisted");
            Equal(true, orders.All(o => o.Status == OrderStatus.Open && o.FilledQuantity == 0 && o.FilledAmount == 0), "resting orders unchanged");
            Equal(cash, users[0].WalletBalance, "buyer cash");
            Equal(0m, users.Skip(1).Sum(u => u.WalletBalance), "seller cash");
            Equal(0, trades.Count + ledger.Count + await verify.NewsItems.CountAsync() + await verify.PricePoints.CountAsync(), "no settlement rows");
            Equal(10m, stock.CurrentPrice, "quote unchanged");
            Equal(true, holdings.All(h => h.UserId != 1), "no buyer holding");
            Equal(scenario switch { "bot" => 0L, "overdraft" => 4L, _ => 1L }, holdings.Sum(h => h.Quantity), "seller shares unchanged");
            Equal(true, users.Any(u => u.Email == "after-rollback"), "subsequent write persisted");
            Equal(scenario switch { "overdraft" => $"Not enough cash. You need {42m:N2} for this order.",
                "finalsave" => "constraint", _ => "Seller does not own these shares." }, rejection, "reason for rollback");
            return;
        }
        var buy = orders.First();
        long filled = scenario == "full" ? 4 : asks.Length;
        decimal cost = scenario == "full" ? 42 : asks.Sum();
        decimal hold = scenario == "limit" ? 30 : 0;
        Equal(cash - cost - hold, users[0].WalletBalance, "buyer wallet");
        Equal(hold, buy.ReservedCash, "remaining reserve");
        Equal(filled, buy.FilledQuantity, "filled shares"); Equal(cost, buy.FilledAmount, "filled value");
        Equal(scenario == "limit" ? OrderStatus.PartiallyFilled : filled == buy.Quantity ? OrderStatus.Filled : OrderStatus.Cancelled, buy.Status, "status");
        Equal(scenario != "limit", buy.ClosedAt != null, "closed timestamp");
        Equal(filled, holdings.Sum(h => h.Quantity), "shares conserved");
        if (filled > 0) Equal((1, filled, Math.Round(cost / filled, 4)), (holdings.Single().UserId, holdings.Single().Quantity, holdings.Single().AverageBuyPrice), "buyer position");
        Equal(true, orders.Skip(1).All(o => o.Status == OrderStatus.Filled), "resting sells filled");
        Equal(cost, users.Skip(1).Sum(u => u.WalletBalance), "seller proceeds");
        Equal(asks.Length * 2, ledger.Count, "ledger rows"); Equal(-cost, ledger.Where(l => l.UserId == 1).Sum(l => l.Amount), "buyer ledger debit");
        Equal(cost, ledger.Where(l => l.UserId != 1).Sum(l => l.Amount), "seller ledger credits");
        if (filled > 0) Equal(users[0].WalletBalance, ledger.Where(l => l.UserId == 1).OrderBy(l => l.Id).Last().BalanceAfter, "buyer ledger ending cash");
        Equal(asks.Length, trades.Count, "trade count"); Equal(asks.Length, await verify.PricePoints.CountAsync(), "chart points");
        Equal(asks.DefaultIfEmpty(10).Max(), stock.CurrentPrice, "latest quote");
        if (scenario == "multi") Equal("4,3,2", string.Join(",", trades.Select(x => x.SellerId)), "cheapest then oldest");
        if (scenario == "empty") Equal(true, message!.Contains("cancel", StringComparison.OrdinalIgnoreCase), "truthful no-fill message");
        if (scenario == "limit")
        {
            await new TradingService(verify, new MarketService(verify)).CancelOrderAsync(1, buy.Id);
            await using (var repeat = new AppDbContext(options))
            {
                try
                {
                    await new TradingService(repeat, new MarketService(repeat)).CancelOrderAsync(1, buy.Id);
                    throw new Exception("Second cancellation succeeded");
                }
                catch (AppProblem ex) when (ex.Message.Contains("already finished")) { }
            }
            await using var after = new AppDbContext(options);
            Equal(32m, (await after.Users.FindAsync(1))!.WalletBalance, "only remaining hold refunded");
            var cancelled = (await after.Orders.FindAsync(buy.Id))!;
            Equal((0m, OrderStatus.Cancelled), (cancelled.ReservedCash, cancelled.Status), "cancelled limit");
        }
    }
}
