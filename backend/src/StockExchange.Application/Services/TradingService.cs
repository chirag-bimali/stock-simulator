using Microsoft.EntityFrameworkCore;
using StockExchange.Application.Contracts;
using StockExchange.Domain.Entities;
using StockExchange.Domain.Enums;

namespace StockExchange.Application.Services;

/// <summary>
/// The matching engine. When a user places an order it is checked against the order book:
/// a buy meets the cheapest sell that accepts its price, a sell meets the highest buy.
/// Shares that cannot trade yet stay in the book as an open order.
/// </summary>
public class TradingService
{
    private readonly IAppDatabase _db;
    private readonly MarketService _market;

    public TradingService(IAppDatabase db, MarketService market)
    {
        _db = db;
        _market = market;
    }

    public async Task<PlaceOrderResult> PlaceOrderAsync(int userId, PlaceOrderRequest request)
    {
        var side = ParseSide(request.Side);
        var type = ParseType(request.Type);
        var quantity = Input.PositiveWholeNumber(request.Quantity, "Quantity");

        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId)
                   ?? throw new AppProblem("User not found.", 404);
        var stock = await _db.Stocks.FirstOrDefaultAsync(s => s.Id == request.StockId && s.IsActive)
                    ?? throw new AppProblem("Stock not found.", 404);

        var limitPrice = 0m;
        if (type == OrderType.Limit)
        {
            limitPrice = Input.PositiveAmount(request.LimitPrice ?? 0, "Limit price");
        }
        else
        {
            // A market order is willing to pay the current price; it does not rest in the book.
            limitPrice = stock.CurrentPrice;
        }

        var order = new Order
        {
            UserId = userId,
            StockId = stock.Id,
            Side = side,
            Type = type,
            Status = OrderStatus.Open,
            Quantity = quantity,
            LimitPrice = limitPrice,
            CreatedAt = DateTime.UtcNow
        };

        if (side == OrderSide.Buy)
        {
            // Hold the cash the buyer might need for the whole order.
            var needed = limitPrice * quantity;
            if (user.WalletBalance < needed)
                throw new AppProblem($"Not enough cash. You need {needed:N2} for this order.");
            order.ReservedCash = needed;
            user.WalletBalance -= needed;
        }
        else
        {
            await EnsureUserOwnsSharesAsync(userId, stock.Id, quantity);
        }

        _db.Orders.Add(order);
        await _db.SaveChangesAsync();

        var trades = await MatchOrderAsync(order, stock);

        // Market orders never wait: they are finished once no more shares can trade at the market price.
        if (type == OrderType.Market)
        {
            order.Status = order.FilledQuantity > 0 ? OrderStatus.Filled : OrderStatus.Cancelled;
            order.ClosedAt = DateTime.UtcNow;
        }

        await _db.SaveChangesAsync();

        var message = trades.Count > 0
            ? $"Order placed. {trades.Sum(t => t.Quantity)} share(s) traded right away."
            : "Order placed and waiting in the order book.";

        return new PlaceOrderResult(message, trades, ToView(order, stock.Symbol));
    }

    /// <summary>Runs the order against resting orders on the other side of the book.</summary>
    private async Task<List<TradeView>> MatchOrderAsync(Order order, Stock stock)
    {
        var tradeViews = new List<TradeView>();
        var oppositeSide = order.Side == OrderSide.Buy ? OrderSide.Sell : OrderSide.Buy;

        var candidates = await _db.Orders
            .Where(o => o.StockId == order.StockId
                        && o.Side == oppositeSide
                        && o.UserId != order.UserId
                        && (o.Status == OrderStatus.Open || o.Status == OrderStatus.PartiallyFilled))
            .ToListAsync();

        // A buy should meet the cheapest seller first; a sell should meet the highest buyer first.
        candidates = order.Side == OrderSide.Buy
            ? candidates.OrderBy(o => o.LimitPrice).ThenBy(o => o.CreatedAt).ToList()
            : candidates.OrderByDescending(o => o.LimitPrice).ThenBy(o => o.CreatedAt).ToList();

        foreach (var resting in candidates)
        {
            var remaining = order.Quantity - order.FilledQuantity;
            if (remaining <= 0) break;

            if (!PricesCross(order, resting)) break;

            var tradeQuantity = Math.Min(remaining, resting.Quantity - resting.FilledQuantity);
            if (tradeQuantity <= 0) continue;

            // The resting order set the price; it is the one that was waiting first.
            var tradePrice = resting.LimitPrice;
            var tradeValue = tradePrice * tradeQuantity;

            var buyOrder = order.Side == OrderSide.Buy ? order : resting;
            var sellOrder = order.Side == OrderSide.Buy ? resting : order;

            await SettleTradeAsync(buyOrder, sellOrder, stock, tradeQuantity, tradePrice, tradeValue);

            order.FilledQuantity += tradeQuantity;
            order.FilledAmount += tradeValue;
            resting.FilledQuantity += tradeQuantity;
            resting.FilledAmount += tradeValue;

            UpdateStatus(order);
            UpdateStatus(resting);

            var buyer = await _db.Users.FirstAsync(u => u.Id == buyOrder.UserId);
            var seller = await _db.Users.FirstAsync(u => u.Id == sellOrder.UserId);

            tradeViews.Add(new TradeView(0, stock.Id, stock.Symbol, tradeQuantity, tradePrice, tradeValue,
                buyer.FullName, seller.FullName, DateTime.UtcNow));
        }

        return tradeViews;
    }

    /// <summary>True when the two orders accept each other's price.</summary>
    private static bool PricesCross(Order incoming, Order resting)
    {
        if (incoming.Type == OrderType.Market) return true;
        if (incoming.Side == OrderSide.Buy)
            return incoming.LimitPrice >= resting.LimitPrice;
        return incoming.LimitPrice <= resting.LimitPrice;
    }

    /// <summary>Moves cash, shares and ledger rows for one matched trade.</summary>
    private async Task SettleTradeAsync(Order buyOrder, Order sellOrder, Stock stock, long quantity, decimal price, decimal total)
    {
        var buyer = await _db.Users.FirstAsync(u => u.Id == buyOrder.UserId);
        var seller = await _db.Users.FirstAsync(u => u.Id == sellOrder.UserId);

        // Release the buyer's reserved cash for the shares bought, then charge the actual price.
        var buyerReserved = buyOrder.LimitPrice * quantity;
        buyOrder.ReservedCash -= buyerReserved;
        if (buyOrder.ReservedCash < 0) buyOrder.ReservedCash = 0;
        // The reserved cash already left the wallet; return any difference and charge the trade.
        buyer.WalletBalance += buyerReserved - total;

        // The seller receives the money.
        seller.WalletBalance += total;

        // Shares move from seller to buyer, and average buy price is recalculated.
        var sellerHolding = await _db.Holdings.FirstOrDefaultAsync(h => h.UserId == seller.Id && h.StockId == stock.Id)
                            ?? throw new AppProblem("Seller does not own these shares.");
        sellerHolding.Quantity -= quantity;
        if (sellerHolding.Quantity <= 0) _db.Holdings.Remove(sellerHolding);

        var buyerHolding = await _db.Holdings.FirstOrDefaultAsync(h => h.UserId == buyer.Id && h.StockId == stock.Id);
        if (buyerHolding == null)
        {
            _db.Holdings.Add(new Holding
            {
                UserId = buyer.Id,
                StockId = stock.Id,
                Quantity = quantity,
                AverageBuyPrice = price
            });
        }
        else
        {
            var oldValue = buyerHolding.AverageBuyPrice * buyerHolding.Quantity;
            buyerHolding.Quantity += quantity;
            buyerHolding.AverageBuyPrice = Math.Round((oldValue + total) / buyerHolding.Quantity, 2);
        }

        var now = DateTime.UtcNow;
        var reference = $"TRD-{stock.Symbol}-{now:HHmmssfff}";

        _db.LedgerEntries.Add(new LedgerEntry
        {
            UserId = buyer.Id,
            Type = "Buy",
            Description = $"Bought {quantity} {stock.Symbol} at {price:N2}",
            Amount = -total,
            BalanceAfter = buyer.WalletBalance,
            ReferenceId = reference,
            HappenedAt = now
        });
        _db.LedgerEntries.Add(new LedgerEntry
        {
            UserId = seller.Id,
            Type = "Sell",
            Description = $"Sold {quantity} {stock.Symbol} at {price:N2}",
            Amount = total,
            BalanceAfter = seller.WalletBalance,
            ReferenceId = reference,
            HappenedAt = now
        });

        _db.Trades.Add(new Trade
        {
            StockId = stock.Id,
            BuyOrderId = buyOrder.Id,
            SellOrderId = sellOrder.Id,
            BuyerId = buyer.Id,
            SellerId = seller.Id,
            Quantity = quantity,
            Price = price,
            TotalValue = total,
            TradedAt = now
        });

        // The last traded price becomes the market price, and we save one chart point.
        stock.CurrentPrice = price;
        _db.PricePoints.Add(new PricePoint { StockId = stock.Id, Price = price, RecordedAt = now });

        // A friendly headline when the price moves a lot.
        if (stock.PreviousClose > 0)
        {
            var jump = (price - stock.PreviousClose) / stock.PreviousClose * 100;
            if (Math.Abs(jump) >= 3)
            {
                var direction = jump > 0 ? "jumped" : "dropped";
                _db.NewsItems.Add(new NewsItem
                {
                    Headline = $"{stock.Symbol} {direction} {Math.Abs(jump):0.0}% to {price:N2}.",
                    CreatedAt = now
                });
            }
        }
    }

    private static void UpdateStatus(Order order)
    {
        if (order.FilledQuantity <= 0) order.Status = OrderStatus.Open;
        else if (order.FilledQuantity >= order.Quantity)
        {
            order.Status = OrderStatus.Filled;
            order.ClosedAt = DateTime.UtcNow;
        }
        else order.Status = OrderStatus.PartiallyFilled;
    }

    /// <summary>An investor can only sell shares they actually hold (and that are not already promised to another order).</summary>
    public async Task EnsureUserOwnsSharesAsync(int userId, int stockId, long wanted)
    {
        var holding = await _db.Holdings.FirstOrDefaultAsync(h => h.UserId == userId && h.StockId == stockId);
        var owned = holding?.Quantity ?? 0;

        var alreadySelling = await _db.Orders
            .Where(o => o.UserId == userId && o.StockId == stockId && o.Side == OrderSide.Sell
                        && (o.Status == OrderStatus.Open || o.Status == OrderStatus.PartiallyFilled))
            .SumAsync(o => o.Quantity - o.FilledQuantity);

        var available = owned - alreadySelling;
        if (available < wanted)
            throw new AppProblem($"You can sell at most {available} share(s) of this stock.");
    }

    public async Task<OrderView> CancelOrderAsync(int userId, int orderId)
    {
        var order = await _db.Orders.FirstOrDefaultAsync(o => o.Id == orderId && o.UserId == userId)
                    ?? throw new AppProblem("Order not found.", 404);

        if (order.Status != OrderStatus.Open && order.Status != OrderStatus.PartiallyFilled)
            throw new AppProblem("This order is already finished and cannot be cancelled.");

        if (order.Side == OrderSide.Buy)
        {
            // Give the reserved cash for the unfilled part back to the buyer.
            var unfilled = order.Quantity - order.FilledQuantity;
            var refund = order.LimitPrice * unfilled;
            var user = await _db.Users.FirstAsync(u => u.Id == userId);
            user.WalletBalance += refund;
            order.ReservedCash = 0;
        }

        order.Status = OrderStatus.Cancelled;
        order.ClosedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();

        var stock = await _db.Stocks.FirstAsync(s => s.Id == order.StockId);
        return ToView(order, stock.Symbol);
    }

    public async Task<List<OrderView>> GetMyOrdersAsync(int userId)
    {
        var orders = await _db.Orders.Where(o => o.UserId == userId).OrderByDescending(o => o.CreatedAt).Take(100).ToListAsync();
        var stocks = await _db.Stocks.ToListAsync();
        var symbols = stocks.ToDictionary(s => s.Id, s => s.Symbol);

        return orders.Select(o => ToView(o, symbols.GetValueOrDefault(o.StockId, ""))).ToList();
    }

    public async Task<List<TradeView>> GetMyTradesAsync(int userId)
    {
        var trades = await _db.Trades
            .Where(t => t.BuyerId == userId || t.SellerId == userId)
            .OrderByDescending(t => t.TradedAt)
            .Take(100)
            .ToListAsync();
        return await ToTradeViewsAsync(trades);
    }

    public async Task<List<TradeView>> GetRecentTradesAsync(int? stockId = null)
    {
        var query = _db.Trades.AsQueryable();
        if (stockId.HasValue) query = query.Where(t => t.StockId == stockId.Value);
        var trades = await query.OrderByDescending(t => t.TradedAt).Take(50).ToListAsync();
        return await ToTradeViewsAsync(trades);
    }

    private async Task<List<TradeView>> ToTradeViewsAsync(List<Trade> trades)
    {
        var stocks = await _db.Stocks.ToListAsync();
        var users = await _db.Users.ToListAsync();
        var symbols = stocks.ToDictionary(s => s.Id, s => s.Symbol);
        var names = users.ToDictionary(u => u.Id, u => u.FullName);

        return trades.Select(t => new TradeView(t.Id, t.StockId, symbols.GetValueOrDefault(t.StockId, ""),
            t.Quantity, t.Price, t.TotalValue,
            names.GetValueOrDefault(t.BuyerId, "Unknown"), names.GetValueOrDefault(t.SellerId, "Unknown"),
            t.TradedAt)).ToList();
    }

    private static OrderSide ParseSide(string? text) =>
        string.Equals(text, "Sell", StringComparison.OrdinalIgnoreCase) ? OrderSide.Sell : OrderSide.Buy;

    private static OrderType ParseType(string? text) =>
        string.Equals(text, "Market", StringComparison.OrdinalIgnoreCase) ? OrderType.Market : OrderType.Limit;

    public static OrderView ToView(Order o, string symbol) =>
        new(o.Id, o.StockId, symbol, o.Side.ToString(), o.Type.ToString(), o.Status.ToString(),
            o.Quantity, o.FilledQuantity, o.LimitPrice, o.FilledAmount, o.CreatedAt);
}
