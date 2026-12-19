using Microsoft.EntityFrameworkCore;
using StockExchange.Application.Contracts;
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

    public async Task<List<StockView>> GetStocksAsync()
    {
        var stocks = await _db.Stocks.Where(s => s.IsActive).OrderBy(s => s.Symbol).ToListAsync();
        var startOfToday = DateTime.UtcNow.Date;

        // Total shares traded today, per stock.
        var todayTrades = await _db.Trades
            .Where(t => t.TradedAt >= startOfToday)
            .GroupBy(t => t.StockId)
            .Select(g => new { StockId = g.Key, Volume = g.Sum(t => t.Quantity) })
            .ToListAsync();
        var volumeByStock = todayTrades.ToDictionary(v => v.StockId, v => v.Volume);

        return stocks.Select(s => ToView(s, volumeByStock.GetValueOrDefault(s.Id))).ToList();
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
    public async Task<List<CandleView>> GetCandlesAsync(int stockId, int seconds = 30, int count = 60)
    {
        if (!await _db.Stocks.AnyAsync(s => s.Id == stockId))
            throw new AppProblem("Stock not found.", 404);

        var since = DateTime.UtcNow.AddSeconds(-seconds * (count + 1));
        var points = await _db.PricePoints
            .Where(p => p.StockId == stockId && p.RecordedAt >= since)
            .OrderBy(p => p.RecordedAt)
            .ToListAsync();
        var trades = await _db.Trades
            .Where(t => t.StockId == stockId && t.TradedAt >= since)
            .ToListAsync();

        // Which time slice a moment belongs to: the start of the 30-second block it falls in.
        static DateTime BucketStart(DateTime time, int sizeSeconds)
        {
            var utc = time.Kind == DateTimeKind.Utc ? time : DateTime.SpecifyKind(time, DateTimeKind.Utc);
            var epochSeconds = new DateTimeOffset(utc).ToUnixTimeSeconds();
            var start = epochSeconds - (epochSeconds % sizeSeconds);
            return DateTimeOffset.FromUnixTimeSeconds(start).UtcDateTime;
        }

        var pricesByBucket = new SortedDictionary<DateTime, List<decimal>>();
        foreach (var point in points)
        {
            var key = BucketStart(point.RecordedAt, seconds);
            if (!pricesByBucket.TryGetValue(key, out var list))
            {
                list = new List<decimal>();
                pricesByBucket[key] = list;
            }
            list.Add(point.Price);
        }

        var volumeByBucket = trades
            .GroupBy(t => BucketStart(t.TradedAt, seconds))
            .ToDictionary(g => g.Key, g => g.Sum(t => t.Quantity));

        var candles = pricesByBucket
            .Select(pair => new CandleView(
                pair.Key,
                pair.Value.First(),          // open: first price in the slice
                pair.Value.Max(),            // high
                pair.Value.Min(),            // low
                pair.Value.Last(),           // close: last price in the slice
                volumeByBucket.GetValueOrDefault(pair.Key)))
            .ToList();

        return candles.TakeLast(count).ToList();
    }

    /// <summary>The latest price points for the chart of one stock.</summary>
    public async Task<List<PricePointView>> GetPriceHistoryAsync(int stockId, int take = 60)
    {
        var points = await _db.PricePoints
            .Where(p => p.StockId == stockId)
            .OrderByDescending(p => p.RecordedAt)
            .Take(take)
            .ToListAsync();

        return points
            .OrderBy(p => p.RecordedAt)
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

        _db.WatchlistItems.Add(new WatchlistItem { UserId = userId, StockId = stockId, AddedAt = DateTime.UtcNow });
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
