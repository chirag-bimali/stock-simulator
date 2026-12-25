namespace StockExchange.Domain.Entities;

/// <summary>Marks an IPO and its listed stock as belonging to the isolated expansion cohort.</summary>
public class ExpansionIpo
{
    public int Id { get; set; }
    public int IpoId { get; set; }
    public string Symbol { get; set; } = "";
    public int? StockId { get; set; }
    public DateTime CreatedAt { get; set; } = BusinessClock.UtcNow;
}
