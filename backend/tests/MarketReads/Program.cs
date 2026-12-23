using System.Text.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using StockExchange.Api.Controllers;
using StockExchange.Application.Contracts;
using StockExchange.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using StockExchange.Application.Services;
using StockExchange.Domain.Entities;
using StockExchange.Infrastructure;

if (args.Length != 1 || !Path.IsPathFullyQualified(args[0]) || !Directory.Exists(Path.Combine(args[0], "data/base")))
    throw new ArgumentException("Use run.sh to create a disposable PostgreSQL cluster.");
var connection = new Npgsql.NpgsqlConnectionStringBuilder { Host = args[0], Database = "postgres", Username = "market_test" };
await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connection.ConnectionString).Options);
await db.Database.EnsureCreatedAsync();
var market = new MarketService(db);
var today = DateTime.UtcNow.Date;
db.Stocks.AddRange(new Stock { Id = 1, Symbol = "A" }, new Stock { Id = 2, Symbol = "B" });
Trade Fill(int id, DateTime at, decimal price) => new() { Id = id, StockId = 1, TradedAt = at, Price = price, Quantity = 2 };
db.Trades.AddRange(Fill(1, today.AddSeconds(-1), 1), Fill(2, today, 10), Fill(3, today, 20), Fill(4, today.AddDays(1), 100));
await db.SaveChangesAsync();
var stocks = JsonSerializer.SerializeToElement(await market.GetStocksAsync(), new JsonSerializerOptions(JsonSerializerDefaults.Web));
Check(stocks[0].TryGetProperty("dayHigh", out var high) && high.GetDecimal() == 20 && stocks[0].GetProperty("dayLow").GetDecimal() == 10 && stocks[0].GetProperty("volumeToday").GetInt64() == 4, "UTC day trade extrema and volume");
Check(stocks[1].GetProperty("dayHigh").ValueKind == JsonValueKind.Null && stocks[1].GetProperty("dayLow").ValueKind == JsonValueKind.Null && stocks[1].GetProperty("volumeToday").GetInt64() == 0, "untraded stock has null extrema");
db.Stocks.Add(new Stock { Id = 3, Symbol = "C" });
await db.SaveChangesAsync();

var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
var minute = DateTimeOffset.FromUnixTimeSeconds(now - now % 60 - 180).UtcDateTime;
Trade CandleFill(int id, DateTime at, decimal price) { var t = Fill(id, at, price); t.StockId = 2; return t; }
db.Trades.AddRange(CandleFill(12, minute.AddSeconds(3), 9), CandleFill(11, minute.AddSeconds(3), 12),
    CandleFill(10, minute.AddSeconds(2), 8), CandleFill(13, minute.AddMinutes(2), 30),
    CandleFill(14, minute.AddYears(-1), 1));
db.PricePoints.Add(new PricePoint { StockId = 2, RecordedAt = minute.AddMinutes(1), Price = 999 });
await db.SaveChangesAsync();
var candles = await market.GetCandlesAsync(2, 60, 5);
Check(candles.SequenceEqual(new[] { new StockExchange.Application.Contracts.CandleView(minute, 8, 12, 8, 9, 6), new(minute.AddMinutes(2), 30, 30, 30, 30, 2) }), "trade-only OHLCV, UTC alignment, gaps, range and tie order");
foreach (var seconds in new[] { 30, 60, 300, 900, 1800, 3600, 14400, 86400 })
{
    var result = await market.GetCandlesAsync(2, seconds, 300);
    Check(result.Count > 0 && result.All(c => c.StartedAt.Kind == DateTimeKind.Utc && new DateTimeOffset(c.StartedAt).ToUnixTimeSeconds() % seconds == 0) && result.Sum(c => c.Volume) == 8, $"{seconds}s candles with max count");
}
Check((await market.GetCandlesAsync(2)).SequenceEqual(await market.GetCandlesAsync(2, 30, 60)), "legacy candle defaults");
foreach (var (seconds, count) in new[] { (0, 10), (31, 10), (60, 0), (60, 301), (int.MaxValue, int.MaxValue) })
{
    try { await market.GetCandlesAsync(2, seconds, count); }
    catch (StockExchange.Application.AppProblem ex) when (ex.StatusCode == 400) { continue; }
    throw new Exception($"Expected 400 for {seconds}s/count {count}");
}
try { await market.GetCandlesAsync(2, 60, 301); throw new Exception("Expected legacy count rejection"); }
catch (StockExchange.Application.AppProblem ex) when (ex.StatusCode == 400 && ex.Message == "Candle count must be between 1 and 300.") { }
Console.WriteLine("PASS: invalid candle requests rejected");

// Executed-history pages have fixed empty slots, exclusive boundaries and a same-stock direct predecessor.
var historyNow = new DateTime(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);
var historyMidnight = new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc);
DateTime HistoryAt(int day, int hour, int minute, int second = 0) => new(2026, 12, day, hour, minute, second, DateTimeKind.Utc);
Trade HistoryFill(int id, int stockId, DateTime at, decimal price) => new()
{ Id = id, StockId = stockId, TradedAt = at, Price = price, Quantity = 1 };
db.Stocks.AddRange(new Stock { Id = 8, Symbol = "HGEN" }, new Stock { Id = 9, Symbol = "OTHER" }, new Stock { Id = 10, Symbol = "NEVER" });
db.Trades.AddRange(
    HistoryFill(800, 8, HistoryAt(18, 6, 21, 12), 181734.29m),
    HistoryFill(801, 8, historyMidnight, 181735m),
    HistoryFill(802, 9, HistoryAt(21, 12, 0), 99m));
await db.SaveChangesAsync();
using (StockExchange.Domain.BusinessClock.Enter(historyNow))
{
    var before = new DateTimeOffset(historyMidnight, TimeSpan.Zero);
    var emptyOne = await market.GetCandleHistoryAsync(8, 60, 72, before);
    Check(emptyOne.StartUtc == HistoryAt(21, 22, 48) && emptyOne.EndUtc == historyMidnight && emptyOne.Candles.Count == 0 &&
          emptyOne.PreviousTradeBucketUtc == HistoryAt(18, 6, 21), "empty 1m range, exclusive end trade and same-stock predecessor");
    var emptyFive = await market.GetCandleHistoryAsync(8, 300, 72, before);
    Check(emptyFive.StartUtc == HistoryAt(21, 18, 0) && emptyFive.Candles.Count == 0 &&
          emptyFive.PreviousTradeBucketUtc == HistoryAt(18, 6, 20), "empty 5m range and interval-aligned predecessor");

    var oneMinuteJump = new DateTimeOffset(HistoryAt(18, 6, 22), TimeSpan.Zero);
    var jumpedOne = await market.GetCandleHistoryAsync(8, 60, 72, oneMinuteJump);
    Check(jumpedOne.Candles.Single().StartedAt == HistoryAt(18, 6, 21), "one 1m predecessor jump includes its trade bucket");
    var fiveMinuteJump = new DateTimeOffset(HistoryAt(18, 6, 25), TimeSpan.Zero);
    var jumpedFive = await market.GetCandleHistoryAsync(8, 300, 72, fiveMinuteJump);
    Check(jumpedFive.Candles.Single().StartedAt == HistoryAt(18, 6, 20), "one 5m predecessor jump includes its trade bucket");

    var inclusiveStart = await market.GetCandleHistoryAsync(8, 60, 1, oneMinuteJump);
    Check(inclusiveStart.Candles.Single().StartedAt == HistoryAt(18, 6, 21), "history start boundary is inclusive");
    var otherStock = await market.GetCandleHistoryAsync(9, 60, 72, before);
    Check(otherStock.PreviousTradeBucketUtc == HistoryAt(21, 12, 0), "predecessor trade is isolated by stock");
    var never = await market.GetCandleHistoryAsync(10, 60, 72, before);
    Check(never.Candles.Count == 0 && never.PreviousTradeBucketUtc == null, "never-traded stock is exhausted");
    try { await market.GetCandleHistoryAsync(999, 60, 72, before); throw new Exception("Expected missing-stock rejection"); }
    catch (StockExchange.Application.AppProblem ex) when (ex.StatusCode == 404) { Console.WriteLine("PASS: missing history stock returns 404"); }

    var historyController = await new MarketController(market, new TradingService(db, market)).CandleHistory(8, before, 60, 72);
    Check(historyController.StartUtc == emptyOne.StartUtc && historyController.Candles.Count == 0,
        "candle-history controller forwards bounded range");
}

// Equal timestamps use ascending Id as a stable price-history tie-breaker.
var cutoffTie = today.AddDays(-2).AddHours(8).AddMinutes(53);
var lastTie = cutoffTie.AddMinutes(1).AddSeconds(15);
var tiedPoints = new List<PricePoint>();
for (var i = 0; i < 15; i++)
    tiedPoints.Add(new PricePoint { StockId = 3, Price = 100m + i, RecordedAt = cutoffTie });
for (var i = 0; i < 45; i++)
    tiedPoints.Add(new PricePoint { StockId = 3, Price = 200m + i, RecordedAt = cutoffTie.AddSeconds(i + 1) });
tiedPoints.Add(new PricePoint { StockId = 3, Price = 179627.56m, RecordedAt = lastTie });
tiedPoints.Add(new PricePoint { StockId = 3, Price = 181734.29m, RecordedAt = lastTie });
db.PricePoints.AddRange(tiedPoints);
await db.SaveChangesAsync();
db.ChangeTracker.Clear();
var history = await market.GetPriceHistoryAsync(3);
var expectedHistory = new List<(decimal Price, DateTime At)>();
for (var i = 2; i < 15; i++) expectedHistory.Add((100m + i, cutoffTie));
for (var i = 0; i < 45; i++) expectedHistory.Add((200m + i, cutoffTie.AddSeconds(i + 1)));
expectedHistory.Add((179627.56m, lastTie));
expectedHistory.Add((181734.29m, lastTie));
Check(history.Count == 60 && history.Select(p => (p.Price, p.RecordedAt)).SequenceEqual(expectedHistory),
    "stable price-history ordering for equal timestamps and a 60-point window");

// More than 300 executed minute buckets, with deliberate gaps, verify deep opt-in.
var deepCurrent = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 60 * 60;
var deepTrades = new List<Trade>();
var deepId = 1000;
for (var i = 0; i < 340; i++)
{
    if (i % 17 == 0) continue; // gaps must stay absent rather than fabricated
    var bucket = DateTimeOffset.FromUnixTimeSeconds(deepCurrent - (i + 1) * 60L).UtcDateTime;
    var price = 50 + (i % 7);
    deepTrades.Add(new Trade { Id = deepId++, StockId = 3, TradedAt = bucket.AddSeconds(3), Price = price, Quantity = 1 });
    if (i == 10)
    {
        deepTrades.Add(new Trade { Id = deepId++, StockId = 3, TradedAt = bucket.AddSeconds(4), Price = price + 5, Quantity = 2 });
        deepTrades.Add(new Trade { Id = deepId++, StockId = 3, TradedAt = bucket.AddSeconds(5), Price = price - 2, Quantity = 3 });
    }
}
db.Trades.AddRange(deepTrades);
await db.SaveChangesAsync();
var deep = await market.GetCandlesAsync(3, 60, 600, deep: true);
Check(deep.Count > 300, $"deep query returns >300 executed buckets ({deep.Count})");
Check(deep.All(c => c.StartedAt.Kind == DateTimeKind.Utc && new DateTimeOffset(c.StartedAt).ToUnixTimeSeconds() % 60 == 0), "deep candles UTC bucket aligned");
Check(deep.Zip(deep.Skip(1), (a, b) => a.StartedAt < b.StartedAt).All(x => x) && deep.Select(c => c.StartedAt).Distinct().Count() == deep.Count, "deep candles ordered unique buckets with gaps absent");
var legacy300 = await market.GetCandlesAsync(3, 60, 300);
Check(legacy300.Count < deep.Count && legacy300.Count <= 300, "legacy 300 window returns fewer executed buckets than deep");
var detailBucket = DateTimeOffset.FromUnixTimeSeconds(deepCurrent - 11 * 60L).UtcDateTime;
var detail = deep.Single(c => c.StartedAt == detailBucket);
Check(detail.Open == 53 && detail.High == 58 && detail.Low == 51 && detail.Close == 51 && detail.Volume == 6, "deep OHLCV order and volume inside a bucket");
foreach (var count in new[] { 301, 600, 1200 })
{
    try { await market.GetCandlesAsync(3, 60, count, deep: true); }
    catch (Exception ex) { throw new Exception($"deep {count} should be accepted: {ex.Message}"); }
}
foreach (var (seconds, count, isDeep) in new[] { (60, 301, false), (60, 600, false), (60, 1200, false), (60, 1201, true), (60, 0, true) })
{
    try { await market.GetCandlesAsync(3, seconds, count, deep: isDeep); }
    catch (StockExchange.Application.AppProblem ex) when (ex.StatusCode == 400) { continue; }
    throw new Exception($"Expected 400 for {seconds}s/count {count}/deep {isDeep}");
}
Console.WriteLine("PASS: deep candle opt-in validation and >300 executed buckets");

var trading = new TradingService(db, market);
var controllerCandles = await new MarketController(market, trading).Candles(3, 60, 600, true);
Check(controllerCandles.Count == deep.Count, "controller deep query forwards flag");
db.Trades.RemoveRange(deepTrades);
db.Stocks.RemoveRange(db.Stocks.Where(s => s.Id == 3));
await db.SaveChangesAsync();
InvestorController Investor(int id) => new(null!, trading, null!, market, null!, null!, null!)
{
    ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(
        new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, id.ToString()) }, "test")) } }
};
Order OrderRow(int id, int userId, OrderStatus status) => new() { Id = id, UserId = userId, StockId = 1,
    CreatedAt = today.AddSeconds(id), Status = status, Quantity = 10, FilledQuantity = status == OrderStatus.PartiallyFilled ? 3 : 0 };
for (int i = 1; i <= 202; i++) db.Orders.Add(OrderRow(i, 1, i == 1 ? OrderStatus.PartiallyFilled : i <= 101 ? OrderStatus.Open : OrderStatus.Filled));
db.Orders.Add(OrderRow(203, 2, OrderStatus.Open));
await db.SaveChangesAsync();
var openAction = typeof(InvestorController).GetMethods().SingleOrDefault(m => m.GetCustomAttributes(typeof(HttpGetAttribute), false).Cast<HttpGetAttribute>().Any(a => a.Template == "orders/open"));
Check(openAction != null, "GET orders/open exists");
var open = await (Task<List<OrderView>>)openAction!.Invoke(Investor(1), null)!;
Check(open.Select(o => o.Id).SequenceEqual(Enumerable.Range(1, 101).Reverse()) && open.Last().FilledQuantity == 3, "all own open and partial orders survive history limit");
Check((await Investor(1).MyOrders()).Count == 100, "order history retains limit");

db.Users.AddRange(new User { Id = 1, FullName = "Same", Email = "a@example.test" }, new User { Id = 2, FullName = "Same", Email = "b@example.test" });
var buy = OrderRow(204, 1, OrderStatus.Filled); buy.Type = OrderType.Market;
var sell = OrderRow(205, 2, OrderStatus.Filled); sell.Side = OrderSide.Sell; sell.Type = OrderType.Limit;
db.Orders.AddRange(buy, sell);
var fill = Fill(15, today, 25); fill.BuyerId = 1; fill.SellerId = 2; fill.BuyOrderId = buy.Id; fill.SellOrderId = sell.Id; fill.TotalValue = 50;
db.Trades.Add(fill);
await db.SaveChangesAsync();
// Compare persisted DTOs as separate API requests would, not tracked seed objects.
db.ChangeTracker.Clear();
var publicTrade = JsonSerializer.SerializeToElement((await trading.GetRecentTradesAsync()).Single(t => t.Id == fill.Id));
Check(!publicTrade.TryGetProperty("Side", out _) && !publicTrade.TryGetProperty("Type", out _), "public trades unchanged");
foreach (var (id, side, type) in new[] { (1, "Buy", "Market"), (2, "Sell", "Limit") })
{
    var mine = JsonSerializer.SerializeToElement((await Investor(id).MyTrades()).Single());
    Check(mine.TryGetProperty("Side", out var s) && s.GetString() == side && mine.GetProperty("Type").GetString() == type, $"same-name investor {id}: {side}/{type} from matching order");
    Check(publicTrade.EnumerateObject().All(p => mine.GetProperty(p.Name).GetRawText() == p.Value.GetRawText()), "existing investor trade fields preserved");
}

await OrderSettlementTests.RunAsync(connection.ConnectionString);

static void Check(bool success, string scenario)
{
    if (!success) throw new Exception("FAIL: " + scenario);
    Console.WriteLine("PASS: " + scenario);
}
