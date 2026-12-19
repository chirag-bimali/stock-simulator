namespace StockExchange.Domain.Entities;

/// <summary>How many shares of one company a user owns.</summary>
public class Holding
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public int StockId { get; set; }
    public long Quantity { get; set; }
    public decimal AverageBuyPrice { get; set; }   // average price the user paid, for profit/loss
}
