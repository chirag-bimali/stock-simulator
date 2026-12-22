using Microsoft.EntityFrameworkCore;
using StockExchange.Application.Contracts;
using StockExchange.Domain.Entities;
using StockExchange.Domain.Enums;

namespace StockExchange.Application.Services;

/// <summary>
/// The simulated traders ("bots") that keep the market alive.
/// They trade through the same matching engine as people, so every price move
/// comes from a real buy meeting a real sell - no fake price counter.
///
/// The bots:
///  - Market maker: quotes a buy and a sell around the current price all the time.
///  - Momentum trader: buys when the price is climbing, sells when it is falling.
///  - Contrarian trader: does the opposite, buying dips and selling rallies.
///  - Noise trader: small random trades, like ordinary people buying and selling.
/// </summary>
public class BotTrader
{
    private readonly IAppDatabase _db;
    private readonly TradingService _trading;
    private readonly Random _random = new();

    public BotTrader(IAppDatabase db, TradingService trading)
    {
        _db = db;
        _trading = trading;
    }

    /// <summary>One round of bot activity. Runs every few seconds in the background.</summary>
    public async Task RunRoundAsync()
    {
        var activeStocks = await _db.Stocks.Where(s => s.IsActive).ToListAsync();
        var today = DateTime.UtcNow.Date;

        // Imported HGEN history is executed-only; bots never quote or trade it, but its daily
        // UTC previous-close rollover must still happen even when no bots are active.
        var hgenRolledOver = false;
        foreach (var stock in activeStocks.Where(s =>
                     HgenPilotPolicy.IsHgenSymbol(s.Symbol) && s.LastTickedDate < today))
        {
            stock.PreviousClose = stock.CurrentPrice;
            stock.LastTickedDate = today;
            hgenRolledOver = true;
        }

        var stocks = activeStocks.Where(s => !HgenPilotPolicy.IsHgenSymbol(s.Symbol)).ToList();
        var bots = await _db.Users.ExcludeReservedUsers().Where(u => u.IsBot).ToListAsync();
        if (stocks.Count == 0 || bots.Count == 0)
        {
            if (hgenRolledOver) await _db.SaveChangesAsync();
            return;
        }

        var maker = bots.FirstOrDefault(b => b.BotStyle == "MarketMaker");
        var momentum = bots.FirstOrDefault(b => b.BotStyle == "Momentum");
        var contrarian = bots.FirstOrDefault(b => b.BotStyle == "Contrarian");
        var noise = bots.FirstOrDefault(b => b.BotStyle == "Noise");

        // A new day starts: today's first price becomes the "previous close".
        foreach (var stock in stocks.Where(s => s.LastTickedDate < today))
        {
            stock.PreviousClose = stock.CurrentPrice;
            stock.LastTickedDate = today;
        }

        foreach (var stock in stocks)
        {
            // The market maker always puts a buy and a sell into the book.
            if (maker != null) await QuoteAsync(maker, stock);

            // Momentum and contrarian traders act now and then, trading with the order book.
            var trend = await GetTrendAsync(stock);
            if (momentum != null && trend != 0 && _random.NextDouble() < 0.55)
                await TradeWithTrendAsync(momentum, stock, followTrend: true, trend);

            if (contrarian != null && trend != 0 && _random.NextDouble() < 0.35)
                await TradeWithTrendAsync(contrarian, stock, followTrend: false, trend);
        }

        // A little random trading noise each round.
        if (noise != null)
        {
            for (var i = 0; i < 2; i++)
                if (_random.NextDouble() < 0.8) await NoiseTradeAsync(noise, stocks);
        }

        await _db.SaveChangesAsync();
    }

    /// <summary>+1 when the price is above its recent average, -1 when below, 0 when flat.</summary>
    private async Task<int> GetTrendAsync(Stock stock)
    {
        var recent = await _db.PricePoints
            .Where(p => p.StockId == stock.Id)
            .OrderByDescending(p => p.RecordedAt)
            .ThenByDescending(p => p.Id)
            .Take(20)
            .Select(p => p.Price)
            .ToListAsync();
        if (recent.Count == 0) return 0;

        var average = recent.Average();
        if (stock.CurrentPrice > average * 1.0005m) return 1;
        if (stock.CurrentPrice < average * 0.9995m) return -1;
        return 0;
    }

    /// <summary>The market maker cancels its old quotes and puts fresh ones around the current price.</summary>
    private async Task QuoteAsync(User maker, Stock stock)
    {
        // Remove yesterday's quotes so the book only shows the current bid and ask.
        var oldQuotes = await _db.Orders
            .Where(o => o.UserId == maker.Id && o.StockId == stock.Id &&
                        (o.Status == OrderStatus.Open || o.Status == OrderStatus.PartiallyFilled))
            .ToListAsync();
        foreach (var quote in oldQuotes)
        {
            try { await _trading.CancelOrderAsync(maker.Id, quote.Id); }
            catch (AppProblem) { /* already gone */ }
        }

        var mid = stock.CurrentPrice;
        if (mid <= 0) return;

        // A small spread: the maker buys a little below the price and sells a little above it.
        var spread = 0.004m + (decimal)_random.NextDouble() * 0.003m;
        var bid = Math.Round(mid * (1 - spread), 2);
        var ask = Math.Round(mid * (1 + spread), 2);
        if (bid < 0.01m) bid = 0.01m;

        await PlaceSafelyAsync(maker.Id, stock.Id, OrderSide.Buy, OrderType.Limit, _random.Next(10, 41), bid);

        var holding = await _db.Holdings.FirstOrDefaultAsync(h => h.UserId == maker.Id && h.StockId == stock.Id);
        if (holding != null && holding.Quantity > 0)
        {
            var sellQty = Math.Min(_random.Next(10, 41), holding.Quantity);
            await PlaceSafelyAsync(maker.Id, stock.Id, OrderSide.Sell, OrderType.Limit, sellQty, ask);
        }
    }

    /// <summary>Momentum buys into a rising price; the contrarian buys into a falling one.</summary>
    private async Task TradeWithTrendAsync(User bot, Stock stock, bool followTrend, int trend)
    {
        var goWithTrend = trend > 0;
        var buy = followTrend ? goWithTrend : !goWithTrend;
        var quantity = _random.Next(3, 16);

        if (!buy)
        {
            var available = await AvailableSharesAsync(bot.Id, stock.Id);
            if (available <= 0) return;
            quantity = (int)Math.Min(quantity, available);
        }

        // Market orders take the best price in the book right now.
        await PlaceSafelyAsync(bot.Id, stock.Id, buy ? OrderSide.Buy : OrderSide.Sell, OrderType.Market, quantity, null);
    }

    /// <summary>A small random order: usually a market order, sometimes a resting limit order.</summary>
    private async Task NoiseTradeAsync(User bot, List<Stock> stocks)
    {
        var stock = stocks[_random.Next(stocks.Count)];
        var buy = _random.Next(2) == 0;

        if (!buy && await AvailableSharesAsync(bot.Id, stock.Id) <= 0)
            buy = true;

        if (_random.NextDouble() < 0.35)
        {
            // A resting limit order a little away from the current price.
            var offset = 0.008m + (decimal)_random.NextDouble() * 0.02m;
            var price = buy ? stock.CurrentPrice * (1 - offset) : stock.CurrentPrice * (1 + offset);
            await PlaceSafelyAsync(bot.Id, stock.Id, buy ? OrderSide.Buy : OrderSide.Sell,
                OrderType.Limit, _random.Next(5, 20), Math.Round(price, 2));
        }
        else
        {
            await PlaceSafelyAsync(bot.Id, stock.Id, buy ? OrderSide.Buy : OrderSide.Sell,
                OrderType.Market, _random.Next(2, 11), null);
        }
    }

    /// <summary>Shares the bot holds that are not already promised to an open sell order.</summary>
    private async Task<long> AvailableSharesAsync(int userId, int stockId)
    {
        var holding = await _db.Holdings.FirstOrDefaultAsync(h => h.UserId == userId && h.StockId == stockId);
        var owned = holding?.Quantity ?? 0;
        if (owned <= 0) return 0;

        var promised = await _db.Orders
            .Where(o => o.UserId == userId && o.StockId == stockId && o.Side == OrderSide.Sell &&
                        (o.Status == OrderStatus.Open || o.Status == OrderStatus.PartiallyFilled))
            .SumAsync(o => o.Quantity - o.FilledQuantity);

        return Math.Max(0, owned - promised);
    }

    /// <summary>Places an order for a bot and quietly skips it if the rules say no (for example not enough cash).</summary>
    private async Task PlaceSafelyAsync(int userId, int stockId, OrderSide side, OrderType type, long quantity, decimal? limitPrice)
    {
        try
        {
            await _trading.PlaceOrderAsync(userId, new PlaceOrderRequest(stockId, side.ToString(), type.ToString(), quantity, limitPrice));
        }
        catch (AppProblem ex) when (ex is not SettlementProblem)
        {
            // A bot order that breaks a rule is simply skipped. It is only pretend trading.
        }
    }
}

/// <summary>Gives the bots some shares of a stock so they have something to sell.</summary>
public static class BotHoldings
{
    public static async Task GiveBotsSharesAsync(IAppDatabase db, Stock stock)
    {
        if (HgenPilotPolicy.IsHgenSymbol(stock.Symbol)) return;

        var bots = await db.Users.ExcludeReservedUsers().Where(u => u.IsBot).ToListAsync();
        if (bots.Count == 0) return;

        // About 5% of the company's shares, split between the bots, with sensible limits.
        var perBot = Math.Clamp(stock.TotalShares / 20 / bots.Count, 100, 100_000);

        foreach (var bot in bots)
        {
            if (await db.Holdings.AnyAsync(h => h.UserId == bot.Id && h.StockId == stock.Id)) continue;
            db.Holdings.Add(new Holding
            {
                UserId = bot.Id,
                StockId = stock.Id,
                Quantity = perBot,
                AverageBuyPrice = stock.CurrentPrice
            });
        }

        await db.SaveChangesAsync();
    }
}
