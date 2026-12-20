namespace StockExchange.Domain.Entities;

/// <summary>One investor's request for shares in an IPO.</summary>
public class IpoApplication
{
    public int Id { get; set; }
    public int IpoId { get; set; }
    public int UserId { get; set; }
    public long SharesRequested { get; set; }
    public long SharesAllotted { get; set; }
    public decimal AmountPaid { get; set; }        // money kept back when applying
    public Enums.IpoApplicationStatus Status { get; set; } = Enums.IpoApplicationStatus.Applied;
    public DateTime AppliedAt { get; set; } = BusinessClock.UtcNow;

    public Ipo? Ipo { get; set; }
    public User? User { get; set; }
}
