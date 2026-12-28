using Microsoft.EntityFrameworkCore;
using StockExchange.Application.Contracts;
using StockExchange.Domain;
using StockExchange.Domain.Entities;
using StockExchange.Domain.Enums;

namespace StockExchange.Application.Services;

// After settlement fails the bot round must end, not continue with detached entities.
internal sealed class SettlementProblem(string message) : AppProblem(message) { }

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

    public Task<PlaceOrderResult> PlaceOrderAsync(int userId, PlaceOrderRequest request) =>
        PlaceOrderCoreAsync(userId, request, strategyParticipantId: null, postOnly: false);

    /// <summary>Places a post-only strategy order for its active fictional-expansion participant.</summary>
    public Task<PlaceOrderResult> PlaceStrategyOrderAsync(int userId, int strategyParticipantId,
        PlaceOrderRequest request, bool postOnly = false) =>
        PlaceOrderCoreAsync(userId, request, strategyParticipantId, postOnly);

    private async Task<PlaceOrderResult> PlaceOrderCoreAsync(int userId, PlaceOrderRequest request,
        int? strategyParticipantId, bool postOnly)
    {
        var side = ParseSide(request.Side);
        var type = ParseType(request.Type);
        var quantity = Input.PositiveWholeNumber(request.Quantity, "Quantity");
        // Even at the minimum limit price (one paisa), a larger order cannot fit.
        if (quantity > 9_999_999_999_999_999L)
            throw new AppProblem("Order quantity exceeds the maximum of 9,999,999,999,999,999 shares.");
        decimal? limitPrice = type == OrderType.Limit
            ? Input.PositiveAmount(request.LimitPrice ?? 0m, "Limit price") : null;

        var outcome = await _db.InTransactionAsync<(PlaceOrderResult? Result, AppProblem? Rejection)>(async () =>
        {
            if (strategyParticipantId != null) await _db.LockExpansionStrategyAsync();
            await _db.LockOrderBookAsync(request.StockId);
            // Read the latest persisted price under the book lock, including for a bot
            // whose DbContext may already be tracking this stock from earlier in its round.
            var executionLimit = limitPrice ?? await MarketOrderLimitAsync(request.StockId, side);
            if (executionLimit > Input.MaxMoney / quantity)
                throw new AppProblem("Order value exceeds the maximum. Reduce the price or quantity.");
            var oppositeSide = side == OrderSide.Buy ? OrderSide.Sell : OrderSide.Buy;
            var oppositeOrders = _db.Orders.Where(o => o.StockId == request.StockId &&
                o.Side == oppositeSide && (o.Status == OrderStatus.Open || o.Status == OrderStatus.PartiallyFilled));
            oppositeOrders = side == OrderSide.Buy
                ? oppositeOrders.Where(order => order.LimitPrice <= executionLimit)
                : oppositeOrders.Where(order => order.LimitPrice >= executionLimit);
            var walletIds = await oppositeOrders.Select(o => o.UserId).Distinct().ToListAsync();
            if (type == OrderType.Limit && walletIds.Contains(userId))
                return (null, new AppProblem("This limit order crosses your own open order. Change the price or cancel the existing order first.", 409));
            foreach (var walletId in walletIds.Append(userId).Distinct().OrderBy(id => id))
                await _db.LockWalletAsync(walletId);

            (User user, Order order, Stock stock) placement;
            try
            {
                placement = await PrepareOrderAsync(userId, request.StockId, side, type, quantity, executionLimit, strategyParticipantId);
                if (postOnly && (type != OrderType.Limit || await WouldCrossAsync(placement.order)))
                    throw new AppProblem("Post-only quote would immediately trade; no order was placed.", 409);
            }
            catch (AppProblem rejection)
            {
                return (null, rejection);
            }

            var result = await PlaceAndMatchAsync(placement.user, placement.order, placement.stock);
            return (result, null);
        });

        if (outcome.Rejection is not null) throw outcome.Rejection;
        return outcome.Result!;
    }

    private async Task<decimal> MarketOrderLimitAsync(int stockId, OrderSide side)
    {
        var quote = await _db.Stocks.Where(stock => stock.Id == stockId && stock.IsActive)
            .Select(stock => (decimal?)stock.CurrentPrice).SingleOrDefaultAsync()
            ?? throw new AppProblem("Stock not found.", 404);
        if (quote <= 0m) throw new AppProblem("A positive market quote is required.");
        // Round inward to whole paisa: rounding must never widen the 5% band.
        return side == OrderSide.Buy
            ? decimal.Floor(quote * 105m) / 100m
            : decimal.Ceiling(quote * 95m) / 100m;
    }

    private async Task<bool> WouldCrossAsync(Order incoming)
    {
        var opposite = await _db.Orders.Where(o =>
            o.StockId == incoming.StockId && o.UserId != incoming.UserId && o.Side != incoming.Side &&
            (o.Status == OrderStatus.Open || o.Status == OrderStatus.PartiallyFilled)).ToListAsync();
        return opposite.Any(o => PricesCross(incoming, o));
    }

    private async Task<(User, Order, Stock)> PrepareOrderAsync(int userId, int stockId,
        OrderSide side, OrderType type, long quantity, decimal limitPrice, int? strategyParticipantId)
    {
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId)
                   ?? throw new AppProblem("User not found.", 404);
        var stock = await _db.Stocks.FirstOrDefaultAsync(s => s.Id == stockId && s.IsActive)
                    ?? throw new AppProblem("Stock not found.", 404);
        var participant = await _db.StrategyParticipants.FirstOrDefaultAsync(p => p.UserId == userId);
        var isExpansionListing = await _db.ExpansionIpos.AnyAsync(entry => entry.StockId == stock.Id);
        if (user.IsBot && participant == null && isExpansionListing)
            throw new AppProblem("Legacy bots cannot trade fictional expansion listings.", 403);
        if (participant != null && (!isExpansionListing || participant.State != StrategyParticipantState.Active ||
                                    strategyParticipantId != participant.Id))
            throw new AppProblem("Expansion participants can trade only their active expansion strategy listings.", 403);
        if (strategyParticipantId != null && participant?.Id != strategyParticipantId)
            throw new AppProblem("Strategy order owner does not match the investor.", 403);

        var order = new Order
        {
            UserId = userId,
            StockId = stock.Id,
            StrategyParticipantId = strategyParticipantId,
            Side = side,
            Type = type,
            Status = OrderStatus.Open,
            Quantity = quantity,
            LimitPrice = limitPrice,
            CreatedAt = BusinessClock.UtcNow
        };

        if (side == OrderSide.Buy)
        {
            order.ReservedCash = limitPrice * quantity;
            if (user.WalletBalance < order.ReservedCash)
                throw new AppProblem($"Not enough cash. You need {order.ReservedCash:N2} for this order.");
        }
        else await EnsureUserOwnsSharesAsync(userId, stock.Id, quantity);

        return (user, order, stock);
    }

    private async Task<PlaceOrderResult> PlaceAndMatchAsync(User user, Order order, Stock stock)
    {
        user.WalletBalance -= order.ReservedCash;
        _db.Orders.Add(order);
        await _db.SaveChangesAsync();

        var trades = await MatchOrderAsync(order, stock);

        // Market orders never wait: they are finished once no more shares can trade at the market price.
        if (order.Type == OrderType.Market)
        {
            user.WalletBalance += order.ReservedCash;
            order.ReservedCash = 0;
            order.Status = order.FilledQuantity == order.Quantity ? OrderStatus.Filled : OrderStatus.Cancelled;
            order.ClosedAt = BusinessClock.UtcNow;
        }

        await _db.SaveChangesAsync();

        string message;
        if (order.Status == OrderStatus.Cancelled)
        {
            var counterparties = order.Side == OrderSide.Buy ? "sellers" : "buyers";
            message = $"{order.FilledQuantity} of {order.Quantity} filled. {order.Quantity - order.FilledQuantity} cancelled: " +
                $"no more eligible {counterparties} within the 5% price limit.";
        }
        else message = trades.Count > 0
            ? $"Order placed. {order.FilledQuantity} share(s) traded right away."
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
            if (tradePrice > Input.MaxMoney / tradeQuantity)
                throw new SettlementProblem("Trade value exceeds the maximum. Reduce the quantity.");
            var tradeValue = tradePrice * tradeQuantity;
            if (order.FilledAmount + tradeValue > Input.MaxMoney || resting.FilledAmount + tradeValue > Input.MaxMoney)
                throw new SettlementProblem("Total filled order value exceeds the maximum.");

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
                buyer.FullName, seller.FullName, BusinessClock.UtcNow));
        }

        return tradeViews;
    }

    /// <summary>True when the two orders accept each other's price.</summary>
    private static bool PricesCross(Order incoming, Order resting)
    {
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
        // A market buy never rests: its whole hold is available at the execution price.
        var buyerReserved = buyOrder.ReservedCash;
        if (buyOrder.Type == OrderType.Market)
            buyerReserved = Math.Min(buyerReserved, total);
        else if (quantity < buyOrder.Quantity - buyOrder.FilledQuantity)
            buyerReserved = Math.Min(buyerReserved, buyOrder.LimitPrice * quantity);
        // A final limit fill releases the entire remaining hold, even for an old rounded price.
        if (buyer.WalletBalance + buyerReserved < total)
            throw new SettlementProblem("Not enough cash at the execution price.");
        buyOrder.ReservedCash -= buyerReserved;
        // The reserved cash already left the wallet; return any difference and charge the trade.
        buyer.WalletBalance += buyerReserved - total;

        // The seller receives the money.
        if (!await WalletService.CanCreditAsync(_db, seller, total))
            throw new SettlementProblem("Sale proceeds would exceed the seller's maximum wallet balance.");
        seller.WalletBalance += total;

        // Shares move from seller to buyer, and average buy price is recalculated.
        var sellerHolding = await _db.Holdings.FirstOrDefaultAsync(h => h.UserId == seller.Id && h.StockId == stock.Id)
                            ?? throw new SettlementProblem("Seller does not own these shares.");
        sellerHolding.Quantity -= quantity;
        if (sellerHolding.Quantity <= 0) _db.Holdings.Remove(sellerHolding);

        // An earlier fill in this match may have created the holding since the first save.
        var buyerHolding = _db.Holdings.Local.FirstOrDefault(h => h.UserId == buyer.Id && h.StockId == stock.Id)
            ?? await _db.Holdings.FirstOrDefaultAsync(h => h.UserId == buyer.Id && h.StockId == stock.Id);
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
            buyerHolding.AverageBuyPrice = Holding.AverageAfterPurchase(buyerHolding.Quantity, buyerHolding.AverageBuyPrice, quantity, total);
            buyerHolding.Quantity += quantity;
        }

        var now = BusinessClock.UtcNow;
        var reference = $"TRD-{stock.Symbol}-{now:HHmmssfff}";

        _db.LedgerEntries.Add(new LedgerEntry
        {
            UserId = buyer.Id,
            Type = "Buy",
            Description = $"Bought {quantity} {stock.Symbol} at {price:N2}",
            Amount = -total,
            BalanceAfter = buyer.WalletBalance + (buyOrder.Type == OrderType.Market ? buyOrder.ReservedCash : 0),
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
            SellerAverageBuyPrice = sellerHolding.AverageBuyPrice,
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
            order.ClosedAt = BusinessClock.UtcNow;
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
        var snapshot = await _db.Orders.Where(o => o.Id == orderId && o.UserId == userId)
            .Select(o => new { o.StockId, o.StrategyParticipantId }).SingleOrDefaultAsync()
            ?? throw new AppProblem("Order not found.", 404);

        return await _db.InTransactionAsync(async () =>
        {
            if (snapshot.StrategyParticipantId != null) await _db.LockExpansionStrategyAsync();
            await _db.LockOrderBookAsync(snapshot.StockId);
            await _db.LockWalletAsync(userId);
            var order = await _db.Orders.FirstOrDefaultAsync(o => o.Id == orderId && o.UserId == userId)
                        ?? throw new AppProblem("Order not found.", 404);

            if (order.Status != OrderStatus.Open && order.Status != OrderStatus.PartiallyFilled)
                throw new AppProblem("This order is already finished and cannot be cancelled.");

            if (order.Side == OrderSide.Buy)
            {
                // Give the reserved cash for the unfilled part back to the buyer.
                var user = await _db.Users.FirstAsync(u => u.Id == userId);
                if (order.ReservedCash > Input.MaxMoney - user.WalletBalance)
                    throw new AppProblem("Refund would exceed the maximum wallet balance.");
                user.WalletBalance += order.ReservedCash;
                order.ReservedCash = 0;
            }

            order.Status = OrderStatus.Cancelled;
            order.ClosedAt = BusinessClock.UtcNow;
            await _db.SaveChangesAsync();

            var stock = await _db.Stocks.FirstAsync(s => s.Id == order.StockId);
            return ToView(order, stock.Symbol);
        });
    }

    public async Task<List<OrderView>> GetMyOrdersAsync(int userId, bool openOnly = false)
    {
        var orders = _db.Orders.AsNoTracking().Where(o => o.UserId == userId);
        if (openOnly) orders = orders.Where(o => o.Status == OrderStatus.Open || o.Status == OrderStatus.PartiallyFilled);
        orders = orders.OrderByDescending(o => o.CreatedAt).ThenByDescending(o => o.Id);
        if (!openOnly) orders = orders.Take(100);

        return await orders.Select(o => ToView(o, _db.Stocks.Where(s => s.Id == o.StockId)
            .Select(s => s.Symbol).FirstOrDefault() ?? "")).ToListAsync();
    }

    public async Task<List<InvestorTradeView>> GetMyTradesAsync(int userId)
    {
        var rows = await (from t in _db.Trades.AsNoTracking()
            where t.BuyerId == userId || t.SellerId == userId
            let isBuy = t.BuyerId == userId
            let orderId = isBuy ? t.BuyOrderId : t.SellOrderId
            orderby t.TradedAt descending, t.Id descending
            select new
            {
                t, isBuy,
                Symbol = _db.Stocks.Where(s => s.Id == t.StockId).Select(s => s.Symbol).FirstOrDefault(),
                Buyer = _db.Users.Where(u => u.Id == t.BuyerId).Select(u => u.FullName).FirstOrDefault(),
                Seller = _db.Users.Where(u => u.Id == t.SellerId).Select(u => u.FullName).FirstOrDefault(),
                Type = _db.Orders.Where(o => o.Id == orderId && o.UserId == userId).Select(o => (OrderType?)o.Type).FirstOrDefault()
            }).Take(100).ToListAsync();

        return rows.Select(r => new InvestorTradeView(r.t.Id, r.t.StockId, r.Symbol ?? "", r.t.Quantity,
            r.t.Price, r.t.TotalValue, r.Buyer ?? "Unknown", r.Seller ?? "Unknown", r.t.TradedAt,
            r.isBuy ? "Buy" : "Sell", r.Type?.ToString() ?? "Unknown")).ToList();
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

    private static OrderSide ParseSide(string? text)
    {
        if (string.Equals(text, "Buy", StringComparison.OrdinalIgnoreCase)) return OrderSide.Buy;
        if (string.Equals(text, "Sell", StringComparison.OrdinalIgnoreCase)) return OrderSide.Sell;
        throw new AppProblem("Order side must be Buy or Sell.");
    }

    private static OrderType ParseType(string? text)
    {
        if (string.Equals(text, "Limit", StringComparison.OrdinalIgnoreCase)) return OrderType.Limit;
        if (string.Equals(text, "Market", StringComparison.OrdinalIgnoreCase)) return OrderType.Market;
        throw new AppProblem("Order type must be Limit or Market.");
    }

    public static OrderView ToView(Order o, string symbol) =>
        // Older partially executed market orders were stored as Filled.
        new(o.Id, o.StockId, symbol, o.Side.ToString(), o.Type.ToString(),
            o.Type == OrderType.Market && o.Status == OrderStatus.Filled && o.FilledQuantity < o.Quantity
                ? nameof(OrderStatus.Cancelled) : o.Status.ToString(),
            o.Quantity, o.FilledQuantity, o.LimitPrice, o.FilledAmount, o.CreatedAt);
}
