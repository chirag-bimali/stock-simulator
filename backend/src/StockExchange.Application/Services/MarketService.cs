using Microsoft.EntityFrameworkCore;
using StockExchange.Application.Contracts;
using StockExchange.Domain;
using StockExchange.Domain.Entities;

namespace StockExchange.Application.Services;

/// <summary>Reading market data: stocks, charts, order book, watchlist and news.</summary>
public class MarketService
{
    private readonly IAppDatabase _db;

    public MarketService(IAppDatabase db)
    {
        _db = db;
    }

    public async Task<List<StockQuoteView>> GetStocksAsync()
    {
        var stocks = await _db.Stocks.Where(s => s.IsActive).OrderBy(s => s.Symbol).ToListAsync();
        var startOfToday = BusinessClock.UtcNow.Date;

        var tomorrow = startOfToday.AddDays(1);
        var todayTrades = await _db.Trades
            .Where(t => t.TradedAt >= startOfToday && t.TradedAt < tomorrow)
            .GroupBy(t => t.StockId)
            .Select(g => new { StockId = g.Key, Volume = g.Sum(t => t.Quantity), High = g.Max(t => t.Price), Low = g.Min(t => t.Price) })
            .ToDictionaryAsync(v => v.StockId);

        return stocks.Select(s =>
        {
            var day = todayTrades.GetValueOrDefault(s.Id);
            return new StockQuoteView(ToView(s, day?.Volume ?? 0), day?.High, day?.Low);
        }).ToList();
    }

    public async Task<StockView> GetStockAsync(int stockId)
    {
        var stock = await _db.Stocks.FirstOrDefaultAsync(s => s.Id == stockId)
                    ?? throw new AppProblem("Stock not found.", 404);
        return ToView(stock, 0);
    }

    public StockView ToView(Stock s, long volumeToday)
    {
        var changePercent = s.PreviousClose == 0
            ? 0
            : Math.Round((s.CurrentPrice - s.PreviousClose) / s.PreviousClose * 100, 2);

        return new StockView(s.Id, s.Symbol, s.CompanyName, s.Sector,
            s.CurrentPrice, s.PreviousClose, changePercent, s.TotalShares, volumeToday);
    }

    /// <summary>
    /// Builds candlestick candles for a stock: each candle covers a slice of time (30 seconds by default)
    /// and holds the open, high, low and close price from the real trades in that slice.
    /// </summary>
    public async Task<List<CandleView>> GetCandlesAsync(int stockId, int seconds = 30, int count = 60, bool deep = false)
    {
        if (seconds is not (30 or 60 or 300 or 900 or 1800 or 3600 or 14400 or 86400))
            throw new AppProblem("Unsupported candle interval.");
        if (count < 1 || count > (deep ? 1200 : 300))
            throw new AppProblem(deep ? "Candle count must be between 1 and 1200." : "Candle count must be between 1 and 300.");

        if (!await _db.Stocks.AnyAsync(s => s.Id == stockId))
            throw new AppProblem("Stock not found.", 404);

        var now = new DateTimeOffset(BusinessClock.UtcNow);
        var currentBucket = now.ToUnixTimeSeconds() / seconds * seconds;
        var since = DateTimeOffset.FromUnixTimeSeconds(currentBucket - (count - 1L) * seconds);
        return await _db.ReadCandlesAsync(stockId, TimeSpan.FromSeconds(seconds), since.UtcDateTime, now.UtcDateTime);
    }

    /// <summary>Reads one bounded UTC-aligned range of executed candles, with a direct prior-trade jump.</summary>
    public async Task<CandleHistoryView> GetCandleHistoryAsync(int stockId, int seconds, int count, DateTimeOffset before)
    {
        var range = CandleHistoryWindow.Create(seconds, count, before, BusinessClock.UtcNow);
        if (!await _db.Stocks.AnyAsync(s => s.Id == stockId))
            throw new AppProblem("Stock not found.", 404);

        var candles = await _db.ReadCandleHistoryAsync(stockId, TimeSpan.FromSeconds(seconds), range.StartUtc, range.EndUtc);
        var previousTradeAt = await _db.Trades
            .Where(t => t.StockId == stockId && t.TradedAt < range.StartUtc)
            .OrderByDescending(t => t.TradedAt)
            .ThenByDescending(t => t.Id)
            .Select(t => (DateTime?)t.TradedAt)
            .FirstOrDefaultAsync();
        DateTime? previousBucket = null;
        if (previousTradeAt is DateTime tradedAt)
        {
            var unixSeconds = new DateTimeOffset(DateTime.SpecifyKind(tradedAt, DateTimeKind.Utc)).ToUnixTimeSeconds();
            var remainder = unixSeconds % seconds;
            if (remainder < 0) remainder += seconds;
            previousBucket = DateTimeOffset.FromUnixTimeSeconds(unixSeconds - remainder).UtcDateTime;
        }

        return new CandleHistoryView(range.StartUtc, range.EndUtc, candles, previousBucket);
    }

    /// <summary>The latest price points for the chart of one stock.</summary>
    public async Task<List<PricePointView>> GetPriceHistoryAsync(int stockId, int take = 60)
    {
        var points = await _db.PricePoints
            .Where(p => p.StockId == stockId)
            .OrderByDescending(p => p.RecordedAt)
            .ThenByDescending(p => p.Id)
            .Take(take)
            .ToListAsync();

        return points
            .OrderBy(p => p.RecordedAt)
            .ThenBy(p => p.Id)
            .Select(p => new PricePointView(p.Price, p.RecordedAt))
            .ToList();
    }

    /// <summary>The open buy and sell orders for one stock, grouped by price.</summary>
    public async Task<OrderBookView> GetOrderBookAsync(int stockId)
    {
        var stock = await _db.Stocks.FirstOrDefaultAsync(s => s.Id == stockId)
                    ?? throw new AppProblem("Stock not found.", 404);

        var openOrders = await _db.Orders
            .Where(o => o.StockId == stockId && (o.Status == Domain.Enums.OrderStatus.Open || o.Status == Domain.Enums.OrderStatus.PartiallyFilled))
            .ToListAsync();

        // Only limit orders sit in the book at a nameable price. Market orders trade immediately.
        var buys = openOrders
            .Where(o => o.Side == Domain.Enums.OrderSide.Buy)
            .GroupBy(o => o.LimitPrice)
            .Select(g => new OrderBookLevel(g.Key, g.Sum(o => o.Quantity - o.FilledQuantity)))
            .OrderByDescending(l => l.Price)
            .ToList();

        var sells = openOrders
            .Where(o => o.Side == Domain.Enums.OrderSide.Sell)
            .GroupBy(o => o.LimitPrice)
            .Select(g => new OrderBookLevel(g.Key, g.Sum(o => o.Quantity - o.FilledQuantity)))
            .OrderBy(l => l.Price)
            .ToList();

        return new OrderBookView(stock.Id, stock.Symbol, stock.CurrentPrice, buys, sells);
    }

    public async Task<List<NewsView>> GetNewsAsync(int take = 20)
    {
        return await _db.NewsItems
            .OrderByDescending(n => n.CreatedAt)
            .Take(take)
            .Select(n => new NewsView(n.Headline, n.CreatedAt))
            .ToListAsync();
    }

    /// <summary>Reads one setting, or the given default when it has not been saved yet.</summary>
    public async Task<string> GetSettingAsync(string key, string defaultValue)
    {
        var setting = await _db.Settings.FirstOrDefaultAsync(s => s.Key == key);
        return setting?.Value ?? defaultValue;
    }

    public async Task<List<WatchlistItemView>> GetWatchlistAsync(int userId)
    {
        var items = await _db.WatchlistItems.Where(w => w.UserId == userId).ToListAsync();
        var stockIds = items.Select(w => w.StockId).ToList();
        var stocks = await _db.Stocks.Where(s => stockIds.Contains(s.Id)).ToListAsync();
        var byId = stocks.ToDictionary(s => s.Id);

        return items
            .Where(w => byId.ContainsKey(w.StockId))
            .Select(w =>
            {
                var s = byId[w.StockId];
                var change = s.PreviousClose == 0 ? 0 : Math.Round((s.CurrentPrice - s.PreviousClose) / s.PreviousClose * 100, 2);
                return new WatchlistItemView(w.Id, s.Id, s.Symbol, s.CompanyName, s.CurrentPrice, change);
            })
            .OrderBy(v => v.Symbol)
            .ToList();
    }

    public async Task AddToWatchlistAsync(int userId, int stockId)
    {
        if (!await _db.Stocks.AnyAsync(s => s.Id == stockId))
            throw new AppProblem("Stock not found.", 404);
        if (await _db.WatchlistItems.AnyAsync(w => w.UserId == userId && w.StockId == stockId))
            return;

        _db.WatchlistItems.Add(new WatchlistItem { UserId = userId, StockId = stockId, AddedAt = BusinessClock.UtcNow });
        await _db.SaveChangesAsync();
    }

    public async Task RemoveFromWatchlistAsync(int userId, int stockId)
    {
        var item = await _db.WatchlistItems.FirstOrDefaultAsync(w => w.UserId == userId && w.StockId == stockId);
        if (item == null) return;
        _db.WatchlistItems.Remove(item);
        await _db.SaveChangesAsync();
    }
}
