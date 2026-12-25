namespace StockExchange.Domain.Entities;

/// <summary>Durable kill switch for the opt-in fictional expansion scheduler.</summary>
public class ExpansionControl
{
    public int Id { get; set; } = 1;
    public bool Stopped { get; set; }
    public DateTime? StoppedAt { get; set; }
    public string Detail { get; set; } = "";
}
