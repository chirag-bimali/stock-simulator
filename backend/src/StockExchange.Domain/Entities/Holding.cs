namespace StockExchange.Domain.Entities;

/// <summary>How many shares of one company a user owns.</summary>
public class Holding
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public int StockId { get; set; }
    public long Quantity { get; set; }
    public decimal AverageBuyPrice { get; set; }   // average price the user paid, for profit/loss

    // Keep the weighted cost at the database's four-decimal precision, even
    // though individual limit prices are entered in whole paisa.
    public static decimal AverageAfterPurchase(decimal quantity, decimal averagePrice, long bought, decimal cost) =>
        Math.Round((quantity * averagePrice + cost) / (quantity + bought), 4, MidpointRounding.ToEven);
}
