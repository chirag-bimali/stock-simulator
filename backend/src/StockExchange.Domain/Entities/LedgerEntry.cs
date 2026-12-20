namespace StockExchange.Domain.Entities;

/// <summary>Every rupee that enters, leaves or moves inside a user's wallet.</summary>
public class LedgerEntry
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public string Type { get; set; } = "";        // "Deposit", "Buy", "Sell", "IpoRefund" and so on
    public string Description { get; set; } = "";
    public decimal Amount { get; set; }            // positive = money in, negative = money out
    public decimal BalanceAfter { get; set; }
    public string ReferenceId { get; set; } = "";  // receipt number the user can show
    public DateTime HappenedAt { get; set; } = BusinessClock.UtcNow;
}
