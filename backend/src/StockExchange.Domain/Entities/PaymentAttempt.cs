namespace StockExchange.Domain.Entities;

/// <summary>A persisted sandbox checkout owned by one investor.</summary>
public class PaymentAttempt
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public Enums.PaymentProvider Provider { get; set; }
    public string OrderId { get; set; } = "";
    /// <summary>eSewa transaction_uuid or Khalti pidx; assigned before returning checkout to the browser.</summary>
    public string? ProviderReference { get; set; }
    /// <summary>Provider's final receipt/transaction identifier, only set after verified settlement.</summary>
    public string? ProviderTransactionId { get; set; }
    /// <summary>The exact amount sent to providers, in paisa.</summary>
    public long AmountPaisa { get; set; }
    public Enums.PaymentAttemptStatus Status { get; set; } = Enums.PaymentAttemptStatus.Pending;
    public int StatusCheckCount { get; set; }
    public DateTime CreatedAt { get; set; } = BusinessClock.UtcNow;
    public DateTime UpdatedAt { get; set; } = BusinessClock.UtcNow;
    public DateTime? LastCheckedAt { get; set; }
}
