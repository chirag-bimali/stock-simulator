using Microsoft.EntityFrameworkCore;
using StockExchange.Api.Controllers;
using StockExchange.Application.Services;
using StockExchange.Domain.Enums;
using StockExchange.Domain.Entities;
using StockExchange.Infrastructure;
using Xunit;

public sealed class ReviewRegressionTests(PrivatePostgres postgres) : IClassFixture<PrivatePostgres>
{
    [Fact]
    public Task B1_CancellationRefundsOnlyReservedCash() =>
        OrderSettlementTests.RunCase("refund", postgres.Options("refund"));

    [Fact]
    public Task B2_MarketOrdersCannotFillBeyondTheirPriceBand() =>
        OrderSettlementTests.RunCase("band", postgres.Options("band"));

    [Fact]
    public async Task B6_PortfolioSeparatesCompletedSalesFromOpenHoldings()
    {
        await using var db = new AppDbContext(postgres.Options("portfolio"));
        await db.Database.EnsureCreatedAsync();
        db.Users.AddRange(new User { Id = 1, Email = "investor", WalletBalance = 1000 },
            new User { Id = 2, Email = "counterparty", WalletBalance = 2000 });
        db.Stocks.Add(new Stock { Id = 1, Symbol = "TEST", CurrentPrice = 100, IsActive = true });
        db.Holdings.Add(new Holding { UserId = 2, StockId = 1, Quantity = 10, AverageBuyPrice = 100 });
        await db.SaveChangesAsync();
        var engine = new TradingService(db, new MarketService(db));
        var portfolios = new PortfolioService(db);

        await engine.PlaceOrderAsync(2, new(1, "Sell", "Limit", 10, 100));
        await engine.PlaceOrderAsync(1, new(1, "Buy", "Limit", 10, 100));
        await engine.PlaceOrderAsync(2, new(1, "Buy", "Limit", 4, 120));
        await engine.PlaceOrderAsync(1, new(1, "Sell", "Limit", 4, 120));
        db.ChangeTracker.Clear();
        var partial = await portfolios.GetPortfolioAsync(1);
        Assert.Equal(6, Assert.Single(partial.Holdings).Quantity);
        Assert.Equal(80m, partial.RealizedProfitLoss);
        Assert.Equal(120m, partial.UnrealizedProfitLoss);
        Assert.Equal(200m, partial.TotalProfitLoss); // 80 realized plus 120 unrealized

        await engine.PlaceOrderAsync(2, new(1, "Buy", "Limit", 6, 90));
        await engine.PlaceOrderAsync(1, new(1, "Sell", "Limit", 6, 90));
        db.ChangeTracker.Clear();
        var closed = await portfolios.GetPortfolioAsync(1);
        Assert.Empty(closed.Holdings);
        Assert.Equal(20m, closed.RealizedProfitLoss);
        Assert.Equal(0m, closed.UnrealizedProfitLoss);
        Assert.Equal(20m, closed.TotalProfitLoss); // 80 gained, then 60 lost

        // Existing databases contain fills without snapshots. Replay supported
        // history, and flag imported opening inventory rather than guessing its cost.
        await db.Trades.ExecuteUpdateAsync(update => update.SetProperty(t => t.SellerAverageBuyPrice, (decimal?)null));
        var historical = await portfolios.GetPortfolioAsync(1);
        Assert.Equal(20m, historical.RealizedProfitLoss);
        Assert.Equal(0, historical.SalesWithoutCostBasis);
        var imported = await portfolios.GetPortfolioAsync(2);
        Assert.Equal(1, imported.SalesWithoutCostBasis);
    }

    [Fact]
    public async Task B7_FractionalPaisaAveragePreservesTheLossOnSale()
    {
        await using var db = new AppDbContext(postgres.Options("average_cost"));
        await db.Database.EnsureCreatedAsync();
        db.Users.AddRange(new User { Id = 1, Email = "buyer", WalletBalance = 300 },
            new User { Id = 2, Email = "seller" });
        db.Stocks.Add(new Stock { Id = 1, Symbol = "TEST", CurrentPrice = 100, IsActive = true });
        db.Holdings.Add(new Holding { UserId = 2, StockId = 1, Quantity = 2, AverageBuyPrice = 100 });
        await db.SaveChangesAsync();
        var engine = new TradingService(db, new MarketService(db));
        await engine.PlaceOrderAsync(2, new(1, "Sell", "Limit", 1, 100m));
        await engine.PlaceOrderAsync(2, new(1, "Sell", "Limit", 1, 100.01m));
        await engine.PlaceOrderAsync(1, new(1, "Buy", "Limit", 2, 100.01m));
        db.ChangeTracker.Clear();
        Assert.Equal(100.005m, (await db.Holdings.SingleAsync(h => h.UserId == 1)).AverageBuyPrice);

        await engine.PlaceOrderAsync(2, new(1, "Buy", "Limit", 2, 100m));
        await engine.PlaceOrderAsync(1, new(1, "Sell", "Limit", 2, 100m));
        var portfolio = new PortfolioService(db);
        Assert.Equal(-0.01m, (await portfolio.GetPortfolioAsync(1)).RealizedProfitLoss);

        await db.Trades.Where(t => t.SellerId == 1)
            .ExecuteUpdateAsync(update => update.SetProperty(t => t.SellerAverageBuyPrice, (decimal?)null));
        Assert.Equal(-0.01m, (await portfolio.GetPortfolioAsync(1)).RealizedProfitLoss);
    }

    [Fact]
    public async Task B8_CrossingOwnLimitOrderIsRejectedWithoutReplacingIt()
    {
        await using var db = new AppDbContext(postgres.Options("self_cross"));
        await db.Database.EnsureCreatedAsync();
        db.Users.AddRange(new User { Id = 1, Email = "maker", WalletBalance = 500 },
            new User { Id = 2, Email = "buyer", WalletBalance = 100 });
        db.Stocks.Add(new Stock { Id = 1, Symbol = "TEST", CurrentPrice = 100, IsActive = true });
        db.Holdings.Add(new Holding { UserId = 1, StockId = 1, Quantity = 3, AverageBuyPrice = 100 });
        await db.SaveChangesAsync();
        var engine = new TradingService(db, new MarketService(db));
        var ask = await engine.PlaceOrderAsync(1, new(1, "Sell", "Limit", 3, 100));
        await engine.PlaceOrderAsync(2, new(1, "Buy", "Limit", 1, 100));
        var bid = await engine.PlaceOrderAsync(1, new(1, "Buy", "Limit", 1, 99));

        var crossAsk = await Assert.ThrowsAsync<StockExchange.Application.AppProblem>(() =>
            engine.PlaceOrderAsync(1, new(1, "Buy", "Limit", 1, 101)));
        var touchBid = await Assert.ThrowsAsync<StockExchange.Application.AppProblem>(() =>
            engine.PlaceOrderAsync(1, new(1, "Sell", "Limit", 1, 99)));
        Assert.Equal(409, crossAsk.StatusCode);
        Assert.Equal(409, touchBid.StatusCode);
        db.ChangeTracker.Clear();
        Assert.Equal(3, await db.Orders.CountAsync());
        Assert.Equal(1, await db.Trades.CountAsync());
        Assert.Equal(501m, await db.Users.Where(u => u.Id == 1).Select(u => u.WalletBalance).SingleAsync());
        Assert.Equal(OrderStatus.PartiallyFilled, (await db.Orders.FindAsync(ask.Order.Id))!.Status);
        Assert.Equal(99m, (await db.Orders.FindAsync(bid.Order.Id))!.ReservedCash);

        await engine.CancelOrderAsync(1, ask.Order.Id);
        Assert.Equal("Open", (await engine.PlaceOrderAsync(1, new(1, "Buy", "Limit", 1, 101))).Order.Status);
    }

    [Fact]
    public async Task S1_PublicOfficerSignupCreatesAnInvestor()
    {
        await using var db = new AppDbContext(postgres.Options("signup"));
        await db.Database.EnsureCreatedAsync();
        var tokens = new TokenService(Guid.NewGuid().ToString("N"), "test-exchange");
        var auth = new AuthController(new AccountService(db, tokens));

        var login = await auth.Register(new("Test User", "investor@example.test", "fixture-password", "Officer"));

        Assert.Equal("Investor", login.User.Role);
        Assert.Equal(UserRole.Investor, await db.Users.Where(u => u.Id == login.User.Id).Select(u => u.Role).SingleAsync());
    }
}
