namespace StockExchange.Domain.Entities;

/// <summary>Durable key for a mock bank deposit retry.</summary>
public class BankTransferRequest
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public string IdempotencyKey { get; set; } = "";
    public int DepositId { get; set; }
    public decimal Amount { get; set; }
    public DateTime CreatedAt { get; set; } = BusinessClock.UtcNow;
}
