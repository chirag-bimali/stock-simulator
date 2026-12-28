using Microsoft.EntityFrameworkCore;
using StockExchange.Application.Contracts;
using StockExchange.Domain.Entities;
using StockExchange.Domain.Enums;

namespace StockExchange.Application.Services;

/// <summary>Investor-facing views: portfolio, equity graph and the leaderboard.</summary>
public class PortfolioService
{
    private readonly IAppDatabase _db;

    public PortfolioService(IAppDatabase db)
    {
        _db = db;
    }

    public async Task<PortfolioView> GetPortfolioAsync(int userId)
    {
        var holdings = await _db.Holdings.Where(h => h.UserId == userId && h.Quantity > 0).ToListAsync();
        var stocks = await _db.Stocks.ToListAsync();
        var stockById = stocks.ToDictionary(s => s.Id);

        var views = holdings
            .Where(h => stockById.ContainsKey(h.StockId))
            .Select(h =>
            {
                var s = stockById[h.StockId];
                var currentValue = s.CurrentPrice * h.Quantity;
                var cost = h.AverageBuyPrice * h.Quantity;
                return new HoldingView(s.Id, s.Symbol, s.CompanyName, h.Quantity, h.AverageBuyPrice,
                    s.CurrentPrice, currentValue, currentValue - cost);
            })
            .OrderByDescending(v => v.CurrentValue)
            .ToList();

        var totalValue = views.Sum(v => v.CurrentValue);
        var totalCost = views.Sum(v => v.CurrentValue - v.ProfitLoss);
        var unrealized = totalValue - totalCost;
        var sales = _db.Trades.Where(t => t.SellerId == userId);
        var realized = await sales.Where(t => t.SellerAverageBuyPrice != null)
            .SumAsync(t => t.TotalValue - t.Quantity * t.SellerAverageBuyPrice!.Value);
        var legacyStocks = await sales.Where(t => t.SellerAverageBuyPrice == null)
            .Select(t => t.StockId).Distinct().ToListAsync();
        var missing = 0;
        if (legacyStocks.Count > 0)
        {
            var history = await ReconstructLegacySalesAsync(userId, legacyStocks, holdings);
            realized += history.Profit;
            missing = history.Missing;
        }

        return new PortfolioView(totalValue, realized + unrealized,
            totalCost == 0 ? 0 : Math.Round(unrealized / totalCost * 100, 2), views, realized, unrealized, missing);
    }

    // Older trades did not store their seller's basis. Replay recorded acquisitions
    // using the matching engine's weighted average; never price an unknown opening position at zero.
    private async Task<(decimal Profit, int Missing)> ReconstructLegacySalesAsync(int userId, List<int> stockIds, List<Holding> holdings)
    {
        var fills = await _db.Trades.Where(t => stockIds.Contains(t.StockId) && (t.BuyerId == userId || t.SellerId == userId))
            .OrderBy(t => t.Id)
            .Select(t => new { t.StockId, Buy = t.BuyerId == userId, t.Quantity, t.Price, t.TotalValue, t.SellerAverageBuyPrice })
            .ToListAsync();
        var allotments = await (from a in _db.IpoApplications
                                join ipo in _db.Ipos on a.IpoId equals ipo.Id
                                join stock in _db.Stocks on ipo.Symbol equals stock.Symbol
                                where a.UserId == userId && a.SharesAllotted > 0 && stockIds.Contains(stock.Id)
                                select new { stock.Id, a.SharesAllotted, ipo.PricePerShare }).ToDictionaryAsync(a => a.Id);
        decimal profit = 0;
        var missing = 0;
        foreach (var group in fills.GroupBy(t => t.StockId))
        {
            var allotment = allotments.GetValueOrDefault(group.Key);
            decimal quantity = allotment?.SharesAllotted ?? 0;
            var average = allotment?.PricePerShare ?? 0m;
            var sharesNow = holdings.FirstOrDefault(h => h.StockId == group.Key)?.Quantity ?? 0;
            var complete = quantity + group.Sum(t => t.Buy ? (decimal)t.Quantity : -t.Quantity) == sharesNow;
            decimal stockProfit = 0;
            foreach (var fill in group)
            {
                if (!complete) break;
                if (fill.Buy)
                {
                    average = quantity == 0 ? fill.Price
                        : Holding.AverageAfterPurchase(quantity, average, fill.Quantity, fill.TotalValue);
                    quantity += fill.Quantity;
                }
                else
                {
                    if (fill.SellerAverageBuyPrice == null) stockProfit += fill.TotalValue - fill.Quantity * average;
                    quantity -= fill.Quantity;
                    complete = quantity >= 0;
                }
            }
            if (complete) profit += stockProfit;
            else missing += group.Count(t => !t.Buy && t.SellerAverageBuyPrice == null);
        }
        return (profit, missing);
    }

    /// <summary>Rank spendable and reserved cash plus share value, net of completed deposits.</summary>
    public async Task<List<LeaderboardRow>> GetLeaderboardAsync()
    {
        return await (
            from user in _db.Users
            where user.Role == UserRole.Investor && !user.IsBot && !user.IsAutomated
            let shares = (from holding in _db.Holdings
                          join stock in _db.Stocks on holding.StockId equals stock.Id
                          where holding.UserId == user.Id
                          select stock.CurrentPrice * holding.Quantity).Sum()
            let orderHolds = _db.Orders.Where(o => o.UserId == user.Id && o.Side == OrderSide.Buy
                && (o.Status == OrderStatus.Open || o.Status == OrderStatus.PartiallyFilled)).Sum(o => o.ReservedCash)
            let ipoHolds = _db.IpoApplications.Where(a => a.UserId == user.Id
                && a.Status == IpoApplicationStatus.Applied).Sum(a => a.AmountPaid)
            let deposits = _db.Deposits.Where(d => d.UserId == user.Id
                && d.Status == DepositStatus.Completed).Sum(d => d.Amount)
            let cash = user.WalletBalance + orderHolds + ipoHolds
            let wealth = cash + shares
            let score = wealth - deposits
            orderby score descending, user.Id
            select new LeaderboardRow(user.Id, user.FullName, cash, shares, wealth, score)
        ).ToListAsync();
    }

    /// <summary>A simple equity curve: the user's total worth at the end of each day over the last days.</summary>
    public async Task<List<EquityPointView>> GetEquityCurveAsync(int userId, int days = 30)
    {
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId);
        if (user == null) return new List<EquityPointView>();

        var since = DateTime.UtcNow.Date.AddDays(-days);
        var ledger = await _db.LedgerEntries
            .Where(e => e.UserId == userId && e.HappenedAt >= since)
            .OrderBy(e => e.HappenedAt)
            .ToListAsync();

        // We rebuild the wallet balance day by day starting from the first entry in the window.
        var output = new List<EquityPointView>();
        var runningBalance = user.WalletBalance - ledger.Sum(e => e.Amount);

        for (var day = since; day <= DateTime.UtcNow.Date; day = day.AddDays(1))
        {
            var endOfDay = day.AddDays(1);
            runningBalance += ledger.Where(e => e.HappenedAt >= day && e.HappenedAt < endOfDay).Sum(e => e.Amount);
            output.Add(new EquityPointView(day, Math.Max(0, runningBalance)));
        }

        return output;
    }

    public record LeaderboardRow(int UserId, string FullName, decimal Cash, decimal SharesValue, decimal TotalWealth, decimal Score);
}
