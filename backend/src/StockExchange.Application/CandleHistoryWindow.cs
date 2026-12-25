namespace StockExchange.Application;

/// <summary>One fixed-width, exclusive UTC range of executed candle slots.</summary>
public sealed record CandleHistoryWindow(DateTime StartUtc, DateTime EndUtc)
{
    private static readonly HashSet<int> SupportedIntervals = [30, 60, 300, 900, 1800, 3600, 14400, 86400];
    private const long TicksPerSecond = TimeSpan.TicksPerSecond;

    public static CandleHistoryWindow Create(int seconds, int count, DateTimeOffset before, DateTime nowUtc)
    {
        if (!SupportedIntervals.Contains(seconds))
            throw new AppProblem("Unsupported candle interval.");
        if (count < 1 || count > 1200)
            throw new AppProblem("Candle history count must be between 1 and 1200.");
        if (before.Offset != TimeSpan.Zero || before.Ticks % TicksPerSecond != 0 || before.ToUnixTimeSeconds() % seconds != 0)
            throw new AppProblem("Candle history cursor must be an aligned UTC boundary.");

        var utcNow = nowUtc.Kind switch
        {
            DateTimeKind.Utc => nowUtc,
            DateTimeKind.Local => nowUtc.ToUniversalTime(),
            _ => DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc)
        };
        var nowSeconds = new DateTimeOffset(utcNow).ToUnixTimeSeconds();
        var nowRemainder = nowSeconds % seconds;
        if (nowRemainder < 0) nowRemainder += seconds;
        var latestBoundary = nowSeconds - nowRemainder;
        if (before.ToUnixTimeSeconds() > latestBoundary)
            throw new AppProblem("Candle history cursor cannot be in the future.");

        var durationTicks = (long)seconds * count * TicksPerSecond;
        var end = before.UtcDateTime;
        if (end.Ticks < durationTicks)
            throw new AppProblem("Candle history cursor range is out of bounds.");

        return new CandleHistoryWindow(new DateTime(end.Ticks - durationTicks, DateTimeKind.Utc), end);
    }
}
