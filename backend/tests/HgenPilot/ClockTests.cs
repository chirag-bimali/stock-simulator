using Microsoft.EntityFrameworkCore;
using StockExchange.Application;
using StockExchange.Application.Contracts;
using StockExchange.Application.Services;
using StockExchange.Domain;
using StockExchange.Domain.Entities;
using StockExchange.Domain.Enums;
using StockExchange.Infrastructure;

internal static class ClockTests
{
    private static DbContextOptions<AppDbContext> Options(string host, string db) =>
        new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(new Npgsql.NpgsqlConnectionStringBuilder
            {
                Host = host, Port = 5432, Database = db, Username = "hgen_test", Pooling = false
            }.ConnectionString).Options;

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    private static async Task<AppDbContext> NewDbAsync(string host, string db)
    {
        var options = Options(host, db);
        var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();
        return context;
    }

    private sealed class NoTokens : ITokenService
    {
        public string CreateToken(int userId, string email, string role) => "pilot-no-login";
    }

    internal static async Task DefaultAndScopedAsync(string host, string db)
    {
        await using var context = await NewDbAsync(host, db + "_default");
        var accounts = new AccountService(context, new NoTokens());
        var before = DateTime.UtcNow.AddSeconds(-2);
        var normal = await accounts.RegisterAsync(new RegisterRequest("Normal User", "normal@example.test", "secret1", "Investor"));
        Check(normal.User.WalletBalance == AccountService.SignupBonus, "default signup bonus is unchanged");
        Check(await context.LedgerEntries.CountAsync(e => e.UserId == normal.User.Id && e.Type == "WelcomeBonus") == 1,
            "default welcome ledger entry exists");
        Check(normal.User.JoinedAt >= before && normal.User.JoinedAt <= DateTime.UtcNow.AddSeconds(2),
            "default timestamp is real UTC");

        var fixedTime = new DateTime(2024, 1, 10, 5, 15, 0, DateTimeKind.Utc);
        using (BusinessClock.Enter(fixedTime, signupBonus: false, botHoldings: false, passwordWorkFactor: 4))
        {
            Check(BusinessClock.UtcNow == fixedTime && !BusinessClock.SignupBonusEnabled && !BusinessClock.BotHoldingsEnabled &&
                  BusinessClock.PasswordWorkFactor == 4,
                "scope exposes fixed business clock and opt-ins");
            var company = await accounts.RegisterAsync(new RegisterRequest("HGEN Company", "company@example.test", "secret1", "Company"));
            Check(company.User.WalletBalance == 0, "scoped registration starts at zero");
            Check(company.User.JoinedAt == fixedTime, "scoped registration uses business time");
            Check(await context.LedgerEntries.CountAsync(e => e.UserId == company.User.Id) == 0,
                "scoped zero registration creates no welcome ledger entry");
            var companyRow = await context.Users.AsNoTracking().SingleAsync(u => u.Id == company.User.Id);
            Check(companyRow.PasswordHash.Split('$')[2] == "04", "scoped pilot password work factor");
        }
        Check(Math.Abs((DateTime.UtcNow - BusinessClock.UtcNow).TotalSeconds) < 5,
            "scope disposal restores real UTC");
        Check(BusinessClock.SignupBonusEnabled && BusinessClock.BotHoldingsEnabled && BusinessClock.PasswordWorkFactor == null,
            "scope disposal restores default opt-ins");
        var normalRow = await context.Users.AsNoTracking().SingleAsync(u => u.Id == normal.User.Id);
        Check(normalRow.PasswordHash.Split('$')[2] != "04", "default password work factor is unchanged");
    }

    internal static async Task WalletIpoAndHoldingsAsync(string host, string db)
    {
        await using var context = await NewDbAsync(host, db + "_wallet");
        var accounts = new AccountService(context, new NoTokens());
        var wallet = new WalletService(context);
        var ipos = new IpoService(context);
        var t0 = new DateTime(2024, 1, 10, 1, 0, 0, DateTimeKind.Utc);

        int investorId, companyId;
        using (BusinessClock.Enter(t0, signupBonus: false, botHoldings: false))
        {
            companyId = (await accounts.RegisterAsync(new RegisterRequest("Hima Co", "hima@example.test", "secret1", "Company"))).User.Id;
            investorId = (await accounts.RegisterAsync(new RegisterRequest("Inv One", "inv1@example.test", "secret1", "Investor"))).User.Id;
        }
        // A bot existing in the database must not receive free IPO shares in pilot scope.
        context.Users.Add(new User { FullName = "Hosted Bot", Email = "bot@example.test", Role = UserRole.Investor, IsBot = true, WalletBalance = 100000 });
        await context.SaveChangesAsync();

        var t1 = t0.AddHours(1);
        DepositView d1, d2;
        using (BusinessClock.Enter(t1, signupBonus: false, botHoldings: false))
        {
            d1 = await wallet.DepositAsync(investorId, new DepositRequest(200000m, "BankTransfer", null));
            using (BusinessClock.Enter(t1.AddMinutes(5), signupBonus: false, botHoldings: false))
                d2 = await wallet.DepositAsync(investorId, new DepositRequest(50000m, "BankTransfer", null));
        }
        Check(d1.MadeAt == t1 && d2.MadeAt == t1.AddMinutes(5), "deposit business timestamps");
        Check(d1.ReferenceId != d2.ReferenceId, "deposit ledger references unique");
        var deposits = await context.LedgerEntries.Where(e => e.UserId == investorId && e.Type == "Deposit")
            .OrderBy(e => e.Id).ToListAsync();
        Check(deposits.Count == 2 && deposits[0].HappenedAt == t1 && deposits[0].BalanceAfter == 200000m &&
              deposits[1].HappenedAt == t1.AddMinutes(5) && deposits[1].BalanceAfter == 250000m,
            "deposit ledger timestamps and balance trail");

        var openDate = new DateTime(2024, 1, 10, 0, 0, 0, DateTimeKind.Utc);
        var submit = t0.AddMinutes(30);
        using (BusinessClock.Enter(submit, signupBonus: false, botHoldings: false))
        {
            var ipo = await ipos.SubmitAsync(companyId, new SubmitIpoRequest("Hima Co", "HIMA", "Energy", "Test",
                100, 100m, openDate, "c@example.test", "98"));
            Check(ipo.SubmittedAt == submit && ipo.ProposedOpenDate == openDate, "IPO submit business timestamp");
            var approve = submit.AddMinutes(5);
            using (BusinessClock.Enter(approve, signupBonus: false, botHoldings: false))
            {
                var approved = await ipos.ApproveAsync(ipo.Id, new ReviewIpoRequest("Hima Co", "HIMA", "Energy", "Test", 100, 100m, openDate));
                var approvedRow = await context.Ipos.AsNoTracking().SingleAsync(i => i.Id == ipo.Id);
                Check(approved.Status == "Open" && approvedRow.ReviewedAt == approve && approvedRow.OpenedAt == approve,
                    "IPO approve opens with business timestamp");
            }
            var applyAt = submit.AddMinutes(10);
            using (BusinessClock.Enter(applyAt, signupBonus: false, botHoldings: false))
            {
                var applied = await ipos.ApplyAsync(investorId, new ApplyIpoRequest(ipo.Id, 100));
                Check(applied.MySharesRequested == 100 && applied.Status == "Open", "IPO apply");
            }
            var applyLedger = await context.LedgerEntries.FirstAsync(e => e.UserId == investorId && e.Type == "IpoApplication");
            Check(applyLedger.HappenedAt == applyAt && applyLedger.Amount == -10000m, "IPO apply ledger timestamp");
            context.ChangeTracker.Clear();
            var allotAt = submit.AddMinutes(20);
            using (BusinessClock.Enter(allotAt, signupBonus: false, botHoldings: false))
            {
                var result = await ipos.AllotAsync(ipo.Id);
                Check(result.SharesAllotted == 100m, "IPO allotted all shares");
            }
            var listed = await context.Stocks.SingleAsync(s => s.Symbol == "HIMA");
            Check(listed.ListedAt == allotAt, "IPO listing timestamp");
            Check(await context.Holdings.CountAsync(h => h.UserId == investorId && h.StockId == listed.Id && h.Quantity == 100) == 1,
                "investor receives allotted holding");
            var bot = await context.Users.SingleAsync(u => u.Email == "bot@example.test");
            Check(await context.Holdings.CountAsync(h => h.UserId == bot.Id) == 0,
                "scoped opt-out prevents free BotHoldings");
            var ipoRow = await context.Ipos.SingleAsync(i => i.Id == ipo.Id);
            Check(ipoRow.AllottedAt == allotAt, "IPO allot timestamp");
        }
    }

    internal static async Task TradingMarketAndDefaultsAsync(string host, string db)
    {
        var fixedTime = new DateTime(2024, 1, 15, 6, 0, 0, DateTimeKind.Utc);
        using (BusinessClock.Enter(fixedTime, signupBonus: false, botHoldings: false))
        {
            var user = new User { FullName = "Default Probe", Email = "defaults@example.test" };
            Check(user.JoinedAt == fixedTime, "User default clock");
            Check(new Deposit().MadeAt == fixedTime, "Deposit default clock");
            Check(new Ipo().SubmittedAt == fixedTime, "Ipo default clock");
            Check(new IpoApplication().AppliedAt == fixedTime, "IpoApplication default clock");
            Check(new LedgerEntry().HappenedAt == fixedTime, "LedgerEntry default clock");
            Check(new NewsItem().CreatedAt == fixedTime, "NewsItem default clock");
            Check(new Order().CreatedAt == fixedTime, "Order default clock");
            Check(new PricePoint().RecordedAt == fixedTime, "PricePoint default clock");
            Check(new Trade().TradedAt == fixedTime, "Trade default clock");
            var stockDefault = new Stock();
            Check(stockDefault.ListedAt == fixedTime && stockDefault.LastTickedDate == fixedTime.Date, "Stock default clock");
            Check(new WatchlistItem().AddedAt == fixedTime, "WatchlistItem default clock");
        }

        await using var context = await NewDbAsync(host, db + "_trading");
        context.Users.AddRange(
            new User { Id = 1, FullName = "Buyer", Email = "buyer@example.test", Role = UserRole.Investor, WalletBalance = 1000m },
            new User { Id = 2, FullName = "Seller", Email = "seller@example.test", Role = UserRole.Investor, WalletBalance = 0m });
        context.Stocks.Add(new Stock { Id = 1, Symbol = "HGEN", CompanyName = "Himalayan Green Energy", CurrentPrice = 100m, PreviousClose = 100m, TotalShares = 100, IsActive = true });
        context.Holdings.Add(new Holding { UserId = 2, StockId = 1, Quantity = 5, AverageBuyPrice = 100m });
        context.Orders.Add(new Order { UserId = 2, StockId = 1, Side = OrderSide.Sell, Type = OrderType.Limit, Status = OrderStatus.Open, Quantity = 5, LimitPrice = 100m });
        await context.SaveChangesAsync();

        var market = new MarketService(context);
        var trading = new TradingService(context, market);
        using (BusinessClock.Enter(fixedTime, signupBonus: false, botHoldings: false))
        {
            var placed = await trading.PlaceOrderAsync(1, new PlaceOrderRequest(1, "Buy", "Limit", 5, 100m));
            Check(placed.Order.Status == "Filled" && placed.Trades.Count == 1, "trade matched");
        }
        var trade = await context.Trades.AsNoTracking().SingleAsync();
        Check(trade.TradedAt == fixedTime && trade.Price == 100m && trade.Quantity == 5, "trade business timestamp");
        Check((await context.Orders.AsNoTracking().SingleAsync(o => o.UserId == 1)).CreatedAt == fixedTime,
            "order business timestamp");
        Check((await context.PricePoints.AsNoTracking().SingleAsync()).RecordedAt == fixedTime,
            "price point business timestamp");
        Check((await context.LedgerEntries.AsNoTracking().Where(e => e.Type == "Buy").SingleAsync()).HappenedAt == fixedTime,
            "trade ledger business timestamp");

        // MarketService daily candles must use the scoped business clock, not wall time.
        using (BusinessClock.Enter(fixedTime, signupBonus: false, botHoldings: false))
        {
            var candle = (await market.GetCandlesAsync(1, 86400, 5)).Single();
            Check(candle.StartedAt == fixedTime.Date && candle.Open == 100m && candle.Close == 100m && candle.Volume == 5,
                "candles read with business clock");
        }
        var realNowCandles = await new MarketService(context).GetCandlesAsync(1, 86400, 5);
        Check(realNowCandles.Count == 0, "candles outside scope use real UTC");
    }

    internal static async Task TransactionJoinAsync(string host, string db)
    {
        await using var setup = await NewDbAsync(host, db + "_tx");
        setup.Users.AddRange(
            new User { Id = 1, FullName = "Buyer", Email = "buyer@example.test", WalletBalance = 1000m },
            new User { Id = 2, FullName = "Seller", Email = "seller@example.test", WalletBalance = 0m });
        setup.Stocks.Add(new Stock { Id = 1, Symbol = "HGEN", CurrentPrice = 100m, PreviousClose = 100m, TotalShares = 100 });
        setup.Holdings.Add(new Holding { UserId = 2, StockId = 1, Quantity = 5 });
        setup.Orders.Add(new Order { UserId = 2, StockId = 1, Side = OrderSide.Sell, Type = OrderType.Limit, Status = OrderStatus.Open, Quantity = 5, LimitPrice = 100m });
        await setup.SaveChangesAsync();

        var at = new DateTime(2024, 1, 16, 6, 0, 0, DateTimeKind.Utc);
        await using (var rollback = new AppDbContext(Options(host, db + "_tx")))
        {
            await using var outer = await rollback.Database.BeginTransactionAsync();
            using (BusinessClock.Enter(at, false, false))
                await new TradingService(rollback, new MarketService(rollback))
                    .PlaceOrderAsync(1, new PlaceOrderRequest(1, "Buy", "Limit", 5, 100m));
            Check(await rollback.Trades.CountAsync() == 1, "placement visible inside outer transaction");
            await outer.RollbackAsync();
            rollback.ChangeTracker.Clear();
        }
        await using var check = new AppDbContext(Options(host, db + "_tx"));
        Check(await check.Trades.CountAsync() == 0, "outer rollback removed trade");
        Check(await check.Orders.CountAsync(o => o.UserId == 1) == 0, "outer rollback removed buy order");
        Check((await check.Users.FindAsync(1))!.WalletBalance == 1000m, "outer rollback restored cash");
        Check(await check.PricePoints.CountAsync() == 0 && await check.LedgerEntries.CountAsync() == 0,
            "outer rollback removed derived rows");
    }
}
