namespace StockExchange.Domain.Entities;

/// <summary>One opt-in simulated investor's durable expansion cohort and scheduler state.</summary>
public class StrategyParticipant
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public int RosterIndex { get; set; }
    public string StrategyStyle { get; set; } = "";
    public Enums.StrategyParticipantState State { get; set; } = Enums.StrategyParticipantState.PendingFunding;
    public int? FundingDepositId { get; set; }
    public long ScheduleTurn { get; set; }
    public DateTime CreatedAt { get; set; } = BusinessClock.UtcNow;
    public DateTime UpdatedAt { get; set; } = BusinessClock.UtcNow;
}
