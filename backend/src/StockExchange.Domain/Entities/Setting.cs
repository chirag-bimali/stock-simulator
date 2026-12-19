namespace StockExchange.Domain.Entities;

/// <summary>One row of settings: for example the market currency.</summary>
public class Setting
{
    public string Key { get; set; } = "";
    public string Value { get; set; } = "";
}
