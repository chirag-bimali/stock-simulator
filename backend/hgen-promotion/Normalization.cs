namespace StockExchange.HgenPromotion;

internal static class Normalization
{
    public static string Identity(string value) => value.Trim().ToLowerInvariant();
    public static string Symbol(string value) => value.Trim().ToUpperInvariant();
}
