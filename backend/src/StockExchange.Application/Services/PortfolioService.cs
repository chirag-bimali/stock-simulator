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
        var totalPnl = totalValue - totalCost;

        return new PortfolioView(totalValue, totalPnl,
            totalCost == 0 ? 0 : Math.Round(totalPnl / totalCost * 100, 2), views);
    }

    /// <summary>Rank cash and current share value net of completed mock bank deposits.</summary>
    public async Task<List<LeaderboardRow>> GetLeaderboardAsync()
    {
        return await (
            from user in _db.Users
            where user.Role == UserRole.Investor && !user.IsBot
            let shares = (from holding in _db.Holdings
                          join stock in _db.Stocks on holding.StockId equals stock.Id
                          where holding.UserId == user.Id
                          select stock.CurrentPrice * holding.Quantity).Sum()
            let deposits = _db.Deposits.Where(d => d.UserId == user.Id && d.Method == PaymentMethod.BankTransfer
                && d.Status == DepositStatus.Completed).Sum(d => d.Amount)
            let wealth = user.WalletBalance + shares
            let score = wealth - deposits
            orderby score descending, user.Id
            select new LeaderboardRow(user.Id, user.FullName, user.WalletBalance, shares, wealth, score)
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
