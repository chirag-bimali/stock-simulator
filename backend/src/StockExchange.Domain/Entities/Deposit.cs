namespace StockExchange.Domain.Entities;

/// <summary>A fake payment of virtual money into the wallet. Real money is never involved.</summary>
public class Deposit
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public decimal Amount { get; set; }
    public Enums.PaymentMethod Method { get; set; }
    public Enums.DepositStatus Status { get; set; } = Enums.DepositStatus.Completed;
    public string ReferenceId { get; set; } = "";  // receipt number
    public DateTime MadeAt { get; set; } = BusinessClock.UtcNow;
}
