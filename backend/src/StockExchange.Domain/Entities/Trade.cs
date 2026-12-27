namespace StockExchange.Domain.Entities;

/// <summary>A single trade: one buy order met one sell order. Both sides are in one row.</summary>
public class Trade
{
    public int Id { get; set; }
    public int StockId { get; set; }
    public int BuyOrderId { get; set; }
    public int SellOrderId { get; set; }
    public int BuyerId { get; set; }
    public int SellerId { get; set; }
    public long Quantity { get; set; }
    public decimal Price { get; set; }
    public decimal TotalValue { get; set; }
    // Older fills can lack this snapshot, particularly on imported exchanges.
    public decimal? SellerAverageBuyPrice { get; set; }
    public DateTime TradedAt { get; set; } = BusinessClock.UtcNow;
}
