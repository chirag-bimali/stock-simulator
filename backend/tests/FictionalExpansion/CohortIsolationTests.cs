using Microsoft.EntityFrameworkCore;
using StockExchange.Application;
using StockExchange.Application.Contracts;
using StockExchange.Application.Services;
using StockExchange.Domain.Entities;
using StockExchange.Domain.Enums;
using StockExchange.Infrastructure;

internal static class CohortIsolationTests
{
    internal static async Task RunAsync(DbContextOptions<AppDbContext> options)
    {
        int legacyBotId;
        int regularInvestorId;
        int ipoId;
        int historicalStockId;
        var today = DateTime.UtcNow.Date;
        await using (var seed = new AppDbContext(options))
        {
            var bot = new User
            {
                FullName = "Legacy market maker",
                Email = "legacy-expansion-control@fictional.invalid",
                Role = UserRole.Investor,
                IsBot = true,
                BotStyle = "MarketMaker",
                WalletBalance = 1000m
            };
            var company = new User
            {
                FullName = "Reserved Pilot Company",
                Email = "reserved-company@fictional.invalid",
                Role = UserRole.Company
            };
            var regularInvestor = new User
            {
                FullName = "Unregistered participant control",
                Email = "regular-expansion-control@fictional.invalid",
                Role = UserRole.Investor,
                WalletBalance = 100m
            };
            seed.Users.AddRange(bot, company, regularInvestor);
            var stock = new Stock
            {
                Symbol = "FEXPTEST",
                CompanyName = "Reserved Pilot One",
                Sector = "Fixture",
                CurrentPrice = 10m,
                PreviousClose = 9m,
                TotalShares = 100,
                IsActive = true,
                LastTickedDate = today.AddDays(-1)
            };
            var historical = new Stock
            {
                Symbol = "HGEN",
                CompanyName = "Executed-history control",
                Sector = "Fixture",
                CurrentPrice = 50m,
                PreviousClose = 45m,
                TotalShares = 100,
                IsActive = false,
                LastTickedDate = today.AddDays(-1)
            };
            var ipo = new Ipo
            {
                CompanyUserId = 1,
                CompanyName = "Reserved Pilot One",
                Symbol = "FEXPTEST",
                Sector = "Fixture",
                TotalShares = 100,
                PricePerShare = 10m,
                Status = IpoStatus.Open,
                ProposedOpenDate = DateTime.UtcNow.Date,
                OpenDate = DateTime.UtcNow.Date
            };
            seed.Stocks.AddRange(stock, historical);
            seed.Ipos.Add(ipo);
            await seed.SaveChangesAsync();
            legacyBotId = bot.Id;
            regularInvestorId = regularInvestor.Id;
            ipoId = ipo.Id;
            historicalStockId = historical.Id;
            seed.ExpansionIpos.Add(new ExpansionIpo { IpoId = ipo.Id, Symbol = "FEXPTEST", StockId = stock.Id });
            seed.Holdings.Add(new Holding { UserId = bot.Id, StockId = stock.Id, Quantity = 20 });
            seed.Trades.Add(new Trade
            {
                StockId = historical.Id,
                BuyOrderId = 800,
                SellOrderId = 801,
                BuyerId = bot.Id,
                SellerId = company.Id,
                Quantity = 1,
                Price = 50m,
                TotalValue = 50m,
                TradedAt = DateTime.UtcNow.AddDays(-10)
            });
            await seed.SaveChangesAsync();
        }

        await using (var apply = new AppDbContext(options))
        {
            var denied = false;
            try
            {
                await new IpoService(apply).ApplyAsync(legacyBotId, new ApplyIpoRequest(ipoId, 1));
            }
            catch (AppProblem problem) when (problem.StatusCode == 403)
            {
                denied = true;
            }
            if (!denied) throw new Exception("Legacy bots must not apply to a reserved expansion IPO.");
            var regularInvestorDenied = false;
            try
            {
                await new IpoService(apply).ApplyAsync(regularInvestorId, new ApplyIpoRequest(ipoId, 1));
            }
            catch (AppProblem problem) when (problem.StatusCode == 403)
            {
                regularInvestorDenied = true;
            }
            if (!regularInvestorDenied)
                throw new Exception("Unregistered regular investors must not apply to a private fictional expansion IPO.");
        }

        await using (var trade = new AppDbContext(options))
        {
            await new BotTrader(trade, new TradingService(trade, new MarketService(trade))).RunRoundAsync();
            var mappedStock = await trade.Stocks.SingleAsync(stock => stock.Symbol == "FEXPTEST");
            await BotHoldings.GiveBotsSharesAsync(trade, mappedStock);
        }
        await using var verify = new AppDbContext(options);
        var expansionStockId = await verify.Stocks.Where(s => s.Symbol == "FEXPTEST").Select(s => s.Id).SingleAsync();
        var applicationCount = await verify.IpoApplications.CountAsync(a => a.IpoId == ipoId);
        var legacyOrderCount = await verify.Orders.CountAsync(o => o.UserId == legacyBotId && o.StockId == expansionStockId);
        var expansionTradeCount = await verify.Trades.CountAsync(t => t.StockId == expansionStockId);
        var legacyExpansionShares = await verify.Holdings.Where(holding => holding.UserId == legacyBotId &&
            holding.StockId == expansionStockId).Select(holding => holding.Quantity).SingleAsync();
        var expansionControl = await verify.Stocks.SingleAsync(stock => stock.Id == expansionStockId);
        var historicalControl = await verify.Stocks.SingleAsync(stock => stock.Id == historicalStockId);
        var historicalTradeCount = await verify.Trades.CountAsync(trade => trade.StockId == historicalStockId);
        var historicalOrderCount = await verify.Orders.CountAsync(order => order.StockId == historicalStockId);
        if (applicationCount > 0 || legacyOrderCount > 0 || expansionTradeCount > 0 || legacyExpansionShares != 20 ||
            expansionControl.PreviousClose != 10m || expansionControl.LastTickedDate != today ||
            historicalControl.PreviousClose != 45m || historicalControl.LastTickedDate != today.AddDays(-1) ||
            historicalTradeCount != 1 || historicalOrderCount != 0)
            throw new Exception($"Legacy bots must not apply, quote, or trade on expansion listings; previous-close bookkeeping must remain independent and history-only HGEN must stay excluded (applications={applicationCount}, orders={legacyOrderCount}, trades={expansionTradeCount}).");
        await using (var seed = new AppDbContext(options))
        {
            var participant = new User
            {
                FullName = "New expansion participant",
                Email = "new-expansion-participant@fictional.invalid",
                Role = UserRole.Investor,
                IsBot = true,
                BotStyle = "Expansion",
                WalletBalance = 1000m
            };
            seed.Users.Add(participant);
            await seed.SaveChangesAsync();
            seed.StrategyParticipants.Add(new StrategyParticipant
            {
                UserId = participant.Id,
                RosterIndex = 99,
                StrategyStyle = "Momentum",
                State = StrategyParticipantState.Active
            });
            await seed.SaveChangesAsync();
            await AssertForbidden(() => new TradingService(seed, new MarketService(seed))
                .PlaceOrderAsync(participant.Id, new PlaceOrderRequest(expansionStockId, "Buy", "Limit", 1, 8m)),
                "expansion participants must not use the ordinary order route");
            var oldStockId = await seed.Stocks.Where(s => s.Symbol == "UNDER").Select(s => s.Id).SingleAsync();
            await BotHoldings.GiveBotsSharesAsync(seed, await seed.Stocks.SingleAsync(stock => stock.Id == oldStockId));
            if (await seed.Holdings.AnyAsync(holding => holding.UserId == participant.Id))
                throw new Exception("The legacy free-share grant hook must never grant shares to a new expansion participant.");
            await AssertForbidden(() => new TradingService(seed, new MarketService(seed))
                .PlaceOrderAsync(participant.Id, new PlaceOrderRequest(oldStockId, "Buy", "Limit", 1, 8m)),
                "expansion participants must not trade legacy listings");
        }
        await using (var trade = new AppDbContext(options))
        {
            await AssertForbidden(() => new TradingService(trade, new MarketService(trade))
                .PlaceOrderAsync(legacyBotId, new PlaceOrderRequest(expansionStockId, "Buy", "Limit", 1, 8m)),
                "legacy bots must not trade expansion listings through the service");
        }
        Console.WriteLine("PASS: only registered applicants and expansion participants can access fictional IPO books");
    }

    private static async Task AssertForbidden(Func<Task<PlaceOrderResult>> place, string message)
    {
        try
        {
            await place();
        }
        catch (AppProblem problem) when (problem.StatusCode == 403)
        {
            return;
        }
        throw new Exception(message);
    }
}
