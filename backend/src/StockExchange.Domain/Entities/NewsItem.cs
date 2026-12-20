namespace StockExchange.Domain.Entities;

/// <summary>A short friendly headline shown in the market news ticker.</summary>
public class NewsItem
{
    public int Id { get; set; }
    public string Headline { get; set; } = "";
    public DateTime CreatedAt { get; set; } = BusinessClock.UtcNow;
}
