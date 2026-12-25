using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using StockExchange.Application.Contracts;
using StockExchange.Domain;
using StockExchange.Domain.Entities;
using StockExchange.Domain.Enums;

namespace StockExchange.Application.Services;

public sealed record ExpansionRoundResult(bool Ran, int ParticipantsVisited, int OrdersPlaced, int TradesExecuted, string Detail);

/// <summary>One bounded, fair serial scheduler for fictional expansion market makers and directional traders.</summary>
public sealed class ExpansionStrategyTrader
{
    private readonly IAppDatabase _db;
    private readonly TradingService _trading;
    private readonly FictionalExpansionOptions _options;

    public ExpansionStrategyTrader(IAppDatabase db, TradingService trading, FictionalExpansionOptions options)
    {
        _db = db;
        _trading = trading;
        _options = options;
    }

    public Task<ExpansionRoundResult> RunRoundAsync() => _db.InTransactionAsync(async () =>
    {
        if (!_options.Enabled)
            return new ExpansionRoundResult(false, 0, 0, 0, "Expansion is disabled.");

        await _db.LockExpansionStrategyAsync();
        if (await _db.ExpansionControls.AnyAsync(control => control.Id == 1 && control.Stopped))
            return new ExpansionRoundResult(false, 0, 0, 0, "Expansion is stopped.");

        var participants = await _db.StrategyParticipants
            .Where(p => p.State == StrategyParticipantState.Active)
            .OrderBy(p => p.ScheduleTurn).ThenBy(p => p.Id)
            .ToListAsync();
        if (participants.Count == 0)
            return new ExpansionRoundResult(false, 0, 0, 0, "No active expansion participants.");

        var legacyActors = await CountLegacyActorsWithOpenOrdersAsync();
        var reservedExpansionActors = await _db.StrategyParticipants.CountAsync(p => p.State != StrategyParticipantState.Stopped);
        if (legacyActors + reservedExpansionActors > FictionalExpansionOptions.ActorCap)
            return new ExpansionRoundResult(false, 0, 0, 0,
                $"Deferred: {legacyActors} legacy and {reservedExpansionActors} expansion actor(s) exceed the five-actor cap; no existing orders were cancelled.");

        var entries = await _db.ExpansionIpos.Where(entry => entry.StockId != null).OrderBy(entry => entry.Symbol).ToListAsync();
        var stockIds = entries.Select(entry => entry.StockId!.Value).ToList();
        var stocks = await _db.Stocks.Where(stock => stock.IsActive && stockIds.Contains(stock.Id))
            .OrderBy(stock => stock.Symbol).ToListAsync();
        if (stocks.Count == 0)
            return new ExpansionRoundResult(false, 0, 0, 0, "No allotted expansion listings are ready.");

        var clock = Stopwatch.StartNew();
        var actions = 0;
        var ordersPlaced = 0;
        var tradesBefore = await _db.Trades.CountAsync();
        var nextTurn = participants.Max(participant => participant.ScheduleTurn);
        foreach (var participant in participants.Take(_options.MaximumActionsPerRound))
        {
            if (clock.ElapsedMilliseconds >= _options.MaximumRoundMilliseconds) break;
            nextTurn++;
            participant.ScheduleTurn = nextTurn;
            participant.UpdatedAt = BusinessClock.UtcNow;
            if (participant.StrategyStyle == "MarketMaker")
                ordersPlaced += await MaintainMakerQuotesAsync(participant, stocks, clock);
            else
                ordersPlaced += await PlaceDirectionalOrderAsync(participant, stocks);
            actions++;
        }
        await _db.SaveChangesAsync();
        var tradesAfter = await _db.Trades.CountAsync();
        return new ExpansionRoundResult(true, actions, ordersPlaced, tradesAfter - tradesBefore,
            "One bounded serial expansion round completed; only TradingService matches changed prices.");
    });

    private async Task<int> MaintainMakerQuotesAsync(StrategyParticipant maker, IReadOnlyList<Stock> stocks, Stopwatch clock)
    {
        var openOrders = await _db.Orders.Where(order => order.StrategyParticipantId == maker.Id &&
            (order.Status == OrderStatus.Open || order.Status == OrderStatus.PartiallyFilled)).ToListAsync();
        var totalOpen = await _db.Orders.CountAsync(order => order.StrategyParticipantId != null &&
            (order.Status == OrderStatus.Open || order.Status == OrderStatus.PartiallyFilled));
        var added = 0;

        foreach (var stock in stocks)
        {
            if (clock.ElapsedMilliseconds >= _options.MaximumRoundMilliseconds ||
                openOrders.Count >= _options.MaximumOpenOrdersPerParticipant || totalOpen >= _options.MaximumOpenOrdersTotal)
                break;

            var bidExists = openOrders.Any(order => order.StockId == stock.Id && order.Side == OrderSide.Buy);
            var askExists = openOrders.Any(order => order.StockId == stock.Id && order.Side == OrderSide.Sell);
            var mid = stock.CurrentPrice;
            if (mid <= 0m) continue;
            var bid = Math.Max(0.01m, Math.Round(mid * (1m - _options.QuoteSpread), 2));
            var ask = Math.Round(mid * (1m + _options.QuoteSpread), 2);
            if (ask <= bid) ask = bid + 0.01m;

            if (!bidExists && openOrders.Count < _options.MaximumOpenOrdersPerParticipant &&
                totalOpen < _options.MaximumOpenOrdersTotal)
            {
                var placed = await TryPlaceAsync(maker, stock.Id,
                    new PlaceOrderRequest(stock.Id, "Buy", "Limit", _options.QuoteQuantity, bid), postOnly: true);
                if (placed)
                {
                    added++;
                    totalOpen++;
                    openOrders.Add(new Order { StockId = stock.Id, Side = OrderSide.Buy, Status = OrderStatus.Open });
                }
            }

            if (clock.ElapsedMilliseconds >= _options.MaximumRoundMilliseconds ||
                openOrders.Count >= _options.MaximumOpenOrdersPerParticipant || totalOpen >= _options.MaximumOpenOrdersTotal)
                break;

            if (!askExists)
            {
                var holding = await _db.Holdings.FirstOrDefaultAsync(row => row.UserId == maker.UserId && row.StockId == stock.Id);
                var promised = await _db.Orders.Where(order => order.UserId == maker.UserId && order.StockId == stock.Id &&
                    order.Side == OrderSide.Sell &&
                    (order.Status == OrderStatus.Open || order.Status == OrderStatus.PartiallyFilled))
                    .SumAsync(order => order.Quantity - order.FilledQuantity);
                var available = Math.Max(0, (holding?.Quantity ?? 0) - promised);
                var quantity = Math.Min(_options.QuoteQuantity, available);
                if (quantity > 0)
                {
                    var placed = await TryPlaceAsync(maker, stock.Id,
                        new PlaceOrderRequest(stock.Id, "Sell", "Limit", quantity, ask), postOnly: true);
                    if (placed)
                    {
                        added++;
                        totalOpen++;
                        openOrders.Add(new Order { StockId = stock.Id, Side = OrderSide.Sell, Status = OrderStatus.Open });
                    }
                }
            }
        }
        return added;
    }

    private async Task<int> PlaceDirectionalOrderAsync(StrategyParticipant participant, IReadOnlyList<Stock> stocks)
    {
        if (participant.StrategyStyle is not ("Momentum" or "Contrarian")) return 0;
        var stockIndex = participant.RosterIndex is 1 or 2 ? 0 : 1;
        var stock = stocks[Math.Min(stockIndex, stocks.Count - 1)];
        var trend = await GetTrendAsync(stock);
        var buy = participant.StrategyStyle == "Momentum" ? trend >= 0 : trend < 0;
        var quantity = _options.MaximumDirectionalQuantity;
        if (buy)
        {
            var balance = await _db.Users.Where(user => user.Id == participant.UserId)
                .Select(user => user.WalletBalance).SingleAsync();
            quantity = Math.Min(quantity, (long)Math.Floor(balance / Math.Max(stock.CurrentPrice, 0.01m)));
        }
        else
        {
            var holding = await _db.Holdings.FirstOrDefaultAsync(row => row.UserId == participant.UserId && row.StockId == stock.Id);
            var promised = await _db.Orders.Where(order => order.UserId == participant.UserId && order.StockId == stock.Id &&
                order.Side == OrderSide.Sell &&
                (order.Status == OrderStatus.Open || order.Status == OrderStatus.PartiallyFilled))
                .SumAsync(order => order.Quantity - order.FilledQuantity);
            quantity = Math.Min(quantity, Math.Max(0, (holding?.Quantity ?? 0) - promised));
        }
        if (quantity <= 0) return 0;

        var side = buy ? "Buy" : "Sell";
        return await TryPlaceAsync(participant, stock.Id,
            new PlaceOrderRequest(stock.Id, side, "Market", quantity, null), postOnly: false) ? 1 : 0;
    }

    private async Task<bool> TryPlaceAsync(StrategyParticipant participant, int stockId,
        PlaceOrderRequest request, bool postOnly)
    {
        try
        {
            await _trading.PlaceStrategyOrderAsync(participant.UserId, participant.Id, request, postOnly);
            return true;
        }
        catch (AppProblem problem) when (problem.StatusCode is 400 or 409)
        {
            return false;
        }
    }

    private async Task<int> GetTrendAsync(Stock stock)
    {
        var recent = await _db.PricePoints.Where(point => point.StockId == stock.Id)
            .OrderByDescending(point => point.RecordedAt).ThenByDescending(point => point.Id)
            .Take(20).Select(point => point.Price).ToListAsync();
        if (recent.Count == 0) return 0;
        var average = recent.Average();
        if (stock.CurrentPrice > average * 1.0005m) return 1;
        if (stock.CurrentPrice < average * 0.9995m) return -1;
        return 0;
    }

    private async Task<int> CountLegacyActorsWithOpenOrdersAsync()
    {
        var userIds = await _db.Orders.Where(order => order.Status == OrderStatus.Open || order.Status == OrderStatus.PartiallyFilled)
            .Select(order => order.UserId).Distinct().ToListAsync();
        if (userIds.Count == 0) return 0;
        return await _db.Users.Where(user => userIds.Contains(user.Id) && user.IsBot &&
            !_db.StrategyParticipants.Any(participant => participant.UserId == user.Id)).CountAsync();
    }
}
