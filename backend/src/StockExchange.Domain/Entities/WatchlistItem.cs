namespace StockExchange.Domain.Entities;

/// <summary>A stock a user wants to keep an eye on.</summary>
public class WatchlistItem
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public int StockId { get; set; }
    public DateTime AddedAt { get; set; } = BusinessClock.UtcNow;
}
