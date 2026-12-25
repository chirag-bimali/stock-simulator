namespace StockExchange.Domain.Entities;

/// <summary>Uniqueness fence for a verified provider payment and wallet settlement.</summary>
public class PaymentSettlement
{
    public int Id { get; set; }
    public int PaymentAttemptId { get; set; }
    public int UserId { get; set; }
    public Enums.PaymentProvider Provider { get; set; }
    public string ProviderTransactionId { get; set; } = "";
    public DateTime SettledAt { get; set; } = BusinessClock.UtcNow;
}
