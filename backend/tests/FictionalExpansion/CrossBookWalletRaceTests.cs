using Microsoft.EntityFrameworkCore;
using StockExchange.Application;
using StockExchange.Application.Contracts;
using StockExchange.Application.Services;
using StockExchange.Domain.Entities;
using StockExchange.Domain.Enums;
using StockExchange.Infrastructure;

internal static class CrossBookWalletRaceTests
{
    internal static async Task RunAsync(DbContextOptions<AppDbContext> options)
    {
        int userId;
        int[] stockIds;
        await using (var seed = new AppDbContext(options))
        {
            var user = new User
            {
                FullName = "Cross-book wallet race fixture",
                Email = "cross-book-wallet-race@fictional.invalid",
                Role = UserRole.Investor,
                WalletBalance = 100m
            };
            var stocks = new[]
            {
                new Stock { Symbol = "RACE1", CompanyName = "Race One", CurrentPrice = 10m, PreviousClose = 10m },
                new Stock { Symbol = "RACE2", CompanyName = "Race Two", CurrentPrice = 10m, PreviousClose = 10m }
            };
            seed.Users.Add(user);
            seed.Stocks.AddRange(stocks);
            await seed.SaveChangesAsync();
            userId = user.Id;
            stockIds = stocks.Select(stock => stock.Id).ToArray();
        }

        async Task<bool> TryReserve(int stockId)
        {
            await using var db = new AppDbContext(options);
            try
            {
                await new TradingService(db, new MarketService(db)).PlaceOrderAsync(userId,
                    new PlaceOrderRequest(stockId, "Buy", "Limit", 10, 10m));
                return true;
            }
            catch (AppProblem problem) when (problem.StatusCode == 400)
            {
                return false;
            }
        }

        var results = await Task.WhenAll(stockIds.Select(TryReserve));
        await using var verify = new AppDbContext(options);
        var wallet = await verify.Users.Where(user => user.Id == userId).Select(user => user.WalletBalance).SingleAsync();
        var orders = await verify.Orders.Where(order => order.UserId == userId).ToListAsync();
        if (results.Count(success => success) != 1 || wallet != 0m || orders.Count != 1 ||
            orders[0].ReservedCash != 100m || orders[0].Status != OrderStatus.Open ||
            await verify.Trades.AnyAsync(trade => stockIds.Contains(trade.StockId)))
            throw new Exception($"Concurrent orders on separate books must serialize the shared wallet; successes={results.Count(success => success)}, balance={wallet}, orders={orders.Count}.");

        Console.WriteLine("PASS: cross-book concurrent orders serialize shared wallet reservations without overdraft");
    }
}
