namespace StockExchange.Domain.Entities;

/// <summary>One point on a price chart: the price of a share at a moment in time.</summary>
public class PricePoint
{
    public int Id { get; set; }
    public int StockId { get; set; }
    public decimal Price { get; set; }
    public DateTime RecordedAt { get; set; } = BusinessClock.UtcNow;
}
