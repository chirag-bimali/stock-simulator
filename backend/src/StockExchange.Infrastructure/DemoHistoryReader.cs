using System.Data;
using Microsoft.EntityFrameworkCore;
using StockExchange.Application.Contracts;

namespace StockExchange.Infrastructure;

public static class DemoHistoryReader
{
    private record Coverage(DateTime? StartUtc, DateTime? EndUtc, DateTime ListedAt);

    public static async Task<DemoHistoryPage?> ReadDemoHistoryAsync(this AppDbContext db, int stockId,
        int seconds, int limit, DateTime? before, CancellationToken token)
    {
        // Metadata and minute rows must belong to the same publication, even during pruning.
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
        var range = await db.Database.SqlQuery<Coverage>($"""
            SELECT p.start_utc AS "StartUtc",p.end_utc AS "EndUtc",s."ListedAt"
            FROM "Stocks" s LEFT JOIN demo_history.publication p ON s."Id"=p.stock_id
            WHERE s."Id"={stockId} AND s."IsActive"
            """).SingleOrDefaultAsync(token);
        if (range == null) return null;
        if (range.StartUtc is not DateTime start || range.EndUtc is not DateTime end)
            throw new DemoHistoryPendingException();

        var interval = TimeSpan.FromSeconds(seconds);
        DateTime Floor(DateTime t) => t.AddTicks(-(t.Ticks % interval.Ticks));
        var upper = before is DateTime cursor && cursor < end ? cursor : end;
        var firstBucket = Floor(start);
        List<CandleView> candles = [];
        if (upper > firstBucket)
        {
            // Cursor compares bucket starts, not constituent minutes. Never split a bucket.
            var lastBucket = Floor(upper.AddTicks(-1));
            var lower = lastBucket.AddSeconds(-(long)(limit-1) * seconds);
            if (lower < start) lower = start;
            var until = lastBucket + interval;
            if (until > end) until = end;
            if (seconds == 86400)
            {
                var completeStart = lower == lower.Date ? lower : lower.Date.AddDays(1);
                var completeEnd = until.Date;
                if (completeStart < completeEnd)
                {
                    if (lower < completeStart) candles.AddRange(await Minutes(lower, completeStart));
                    candles.AddRange(await db.Database.SqlQuery<CandleView>($"""
                        SELECT at AS "StartedAt",o AS "Open",h AS "High",l AS "Low",c AS "Close",v AS "Volume"
                        FROM demo_history.day WHERE stock_id={stockId} AND at>={completeStart} AND at<{completeEnd} ORDER BY at
                        """).ToListAsync(token));
                    if (completeEnd < until) candles.AddRange(await Minutes(completeEnd, until));
                }
                else candles = await Minutes(lower, until);
            }
            else candles = await Minutes(lower, until);
        }
        await tx.CommitAsync(token);
        DateTime? next = candles.Count > 0 && candles[0].StartedAt > firstBucket ? candles[0].StartedAt : null;
        return new(candles, "Synthetic demo history", start, end, next, "v1", range.ListedAt);

        Task<List<CandleView>> Minutes(DateTime lower, DateTime until) => db.Database.SqlQuery<CandleView>($"""
                SELECT date_bin({interval},at,timestamptz 'epoch') AS "StartedAt",
                       (array_agg(o ORDER BY at))[1] AS "Open",max(h) AS "High",min(l) AS "Low",
                       (array_agg(c ORDER BY at DESC))[1] AS "Close",sum(v) AS "Volume"
                FROM demo_history.minute WHERE stock_id={stockId} AND at>={lower} AND at<{until}
                GROUP BY 1 ORDER BY 1
                """).ToListAsync(token);
    }
}

public sealed class DemoHistoryPendingException : Exception;
