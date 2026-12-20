namespace StockExchange.Domain.Entities;

/// <summary>A company whose shares can be traded on the exchange.</summary>
public class Stock
{
    public int Id { get; set; }
    public string Symbol { get; set; } = "";       // short code, for example "NABIL"
    public string CompanyName { get; set; } = "";
    public string Sector { get; set; } = "";
    public decimal CurrentPrice { get; set; }       // the last price a share traded at
    public decimal PreviousClose { get; set; }      // price at the start of the day, used for % change
    public long TotalShares { get; set; }           // how many shares exist in total
    public bool IsActive { get; set; } = true;
    public DateTime ListedAt { get; set; } = BusinessClock.UtcNow;

    /// <summary>The last calendar day the ticker rolled over the previous close.</summary>
    public DateTime LastTickedDate { get; set; } = BusinessClock.UtcNow.Date;
}
