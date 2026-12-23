using StockExchange.Application;

static void Check(bool success, string scenario)
{
    if (!success) throw new Exception("FAIL: " + scenario);
    Console.WriteLine("PASS: " + scenario);
}

static void Reject(Action action, string scenario)
{
    try { action(); }
    catch (AppProblem problem) when (problem.StatusCode == 400) { Console.WriteLine("PASS: " + scenario); return; }
    throw new Exception("Expected a 400 for " + scenario);
}

var now = new DateTime(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);
var oneMinute = CandleHistoryWindow.Create(60, 72, new DateTimeOffset(2026, 12, 22, 0, 0, 0, TimeSpan.Zero), now);
Check(oneMinute.StartUtc == new DateTime(2026, 12, 21, 22, 48, 0, DateTimeKind.Utc) &&
      oneMinute.EndUtc == new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc),
    "1m range includes 72 fixed slots and excludes its before boundary");
var fiveMinute = CandleHistoryWindow.Create(300, 72, new DateTimeOffset(2026, 12, 22, 0, 0, 0, TimeSpan.Zero), now);
Check(fiveMinute.StartUtc == new DateTime(2026, 12, 21, 18, 0, 0, DateTimeKind.Utc),
    "5m range includes 72 fixed slots");
foreach (var seconds in new[] { 30, 60, 300, 900, 1800, 3600, 14400, 86400 })
{
    var range = CandleHistoryWindow.Create(seconds, 72,
        new DateTimeOffset(2026, 12, 22, 0, 0, 0, TimeSpan.Zero), now);
    Check(range.EndUtc == new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc) &&
          range.StartUtc == range.EndUtc.AddSeconds(-72L * seconds),
        $"{seconds}s history interval accepts a 72-slot aligned range");
}
Check(CandleHistoryWindow.Create(60, 1200, new DateTimeOffset(2026, 12, 22, 0, 0, 0, TimeSpan.Zero), now).EndUtc ==
      new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc), "1200-slot upper bound is accepted");

Reject(() => CandleHistoryWindow.Create(31, 72, new DateTimeOffset(2026, 12, 22, 0, 0, 0, TimeSpan.Zero), now), "unsupported interval");
Reject(() => CandleHistoryWindow.Create(60, 0, new DateTimeOffset(2026, 12, 22, 0, 0, 0, TimeSpan.Zero), now), "zero count");
Reject(() => CandleHistoryWindow.Create(60, 1201, new DateTimeOffset(2026, 12, 22, 0, 0, 0, TimeSpan.Zero), now), "count above 1200");
Reject(() => CandleHistoryWindow.Create(60, 72, new DateTimeOffset(2026, 12, 22, 0, 0, 30, TimeSpan.Zero), now), "unaligned cursor");
Reject(() => CandleHistoryWindow.Create(60, 72, new DateTimeOffset(2026, 12, 22, 0, 0, 0, TimeSpan.FromMinutes(345)), now), "non-UTC cursor offset");
Reject(() => CandleHistoryWindow.Create(60, 72, new DateTimeOffset(2026, 12, 22, 12, 1, 0, TimeSpan.Zero), now), "future cursor");
Reject(() => CandleHistoryWindow.Create(86400, 1200, DateTimeOffset.MinValue, now), "range underflow");
