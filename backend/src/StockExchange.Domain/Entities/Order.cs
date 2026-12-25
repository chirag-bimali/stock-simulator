namespace StockExchange.Domain.Entities;

/// <summary>
/// An order is a request to buy or sell a number of shares.
/// Open orders wait in the order book. When a matching order arrives they trade.
/// </summary>
public class Order
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public int StockId { get; set; }
    public int? StrategyParticipantId { get; set; } // Null for ordinary and legacy orders; durable expansion-owner ID otherwise.
    public Enums.OrderSide Side { get; set; }
    public Enums.OrderType Type { get; set; }
    public Enums.OrderStatus Status { get; set; } = Enums.OrderStatus.Open;

    public long Quantity { get; set; }               // how many shares the user asked for
    public decimal LimitPrice { get; set; }          // price named on the order (0 for market orders)
    public long FilledQuantity { get; set; }         // how many shares have already traded
    public decimal FilledAmount { get; set; }        // total money spent or received so far

    /// <summary>Cash set aside while a buy order waits. Returned if the order is cancelled.</summary>
    public decimal ReservedCash { get; set; }

    public DateTime CreatedAt { get; set; } = BusinessClock.UtcNow;
    public DateTime? ClosedAt { get; set; }
}
