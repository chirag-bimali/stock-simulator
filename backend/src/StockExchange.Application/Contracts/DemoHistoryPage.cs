namespace StockExchange.Application.Contracts;

public record DemoHistoryPage(List<CandleView> Candles, string Source, DateTime StartUtc, DateTime EndUtc,
    DateTime? NextBefore, string Version, DateTime ListedAt);
