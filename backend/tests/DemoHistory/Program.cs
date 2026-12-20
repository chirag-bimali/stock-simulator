using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StockExchange.Api.Controllers;
using StockExchange.Application.Contracts;
using StockExchange.Domain.Entities;
using StockExchange.Infrastructure;

if (args.Length != 2 || !Path.IsPathFullyQualified(args[0]) || !Directory.Exists(Path.Combine(args[0], "data/base")))
    throw new Exception("Use run.sh with a private PostgreSQL socket");
var cs = new Npgsql.NpgsqlConnectionStringBuilder { Host = args[0], Database = "postgres", Username = "demo_test" }.ConnectionString;
await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(cs).Options);
if (args[1] == "setup" || args[1] == "later")
{
    await db.Database.EnsureCreatedAsync();
    Stock Listing(int id, string symbol, decimal price, bool active = true) => new() { Id=id, Symbol=symbol, CurrentPrice=price, IsActive=active };
    if (args[1] == "later") db.Stocks.Add(Listing(3,"LATER",300));
    else
    {
        // Only the five demo listings and an inactive control; no app seeder or bot workers.
        db.Stocks.AddRange(Listing(1,"NHPC",245.50m), Listing(2,"INACTIVE",200,false), Listing(4,"NTC",612),
            Listing(5,"NABIL",485), Listing(6,"HIDCL",198), Listing(7,"SHIVM",340));
        db.Users.Add(new User { Id=1, Email="fixture@example.invalid", WalletBalance=850 });
        db.Orders.Add(new Order { UserId=1, StockId=1, Quantity=2, LimitPrice=75, ReservedCash=150 });
        db.LedgerEntries.Add(new LedgerEntry { UserId=1, Type="Deposit", Amount=1000, BalanceAfter=1000 });
        db.Trades.Add(new Trade { StockId=1, Price=120, Quantity=7, TotalValue=840 });
        db.Holdings.Add(new Holding { UserId=1, StockId=1, Quantity=7 });
        db.PricePoints.Add(new PricePoint { StockId=1, Price=120 });
    }
    await db.SaveChangesAsync(); return;
}
// Exercise MVC routing, query binding, JSON and the real data reader without trading workers.
var builder = WebApplication.CreateBuilder();
builder.Logging.ClearProviders();
builder.WebHost.UseUrls("http://127.0.0.1:0");
builder.Services.AddControllers().AddApplicationPart(typeof(MarketController).Assembly);
builder.Services.AddDbContext<AppDbContext>(o => o.UseNpgsql(cs));
await using var app = builder.Build();
app.MapControllers(); await app.StartAsync();
using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
string url = "/api/market/stocks/1/demo-candles";
void Check(bool ok,string message) { if (!ok) throw new Exception(message); }
var response = await client.GetAsync(url);
if (args[1] == "unpublished")
{
    Check((int)response.StatusCode == 503, "never serve an incomplete publication");
    return;
}
Check(response.IsSuccessStatusCode,$"Expected a published demo history page; got {response.StatusCode}");
var json = await response.Content.ReadFromJsonAsync<JsonElement>();
Check(json.GetProperty("source").GetString()=="Synthetic demo history" && json.GetProperty("version").GetString()!=null && json.GetProperty("listedAt").GetDateTime()>json.GetProperty("startUtc").GetDateTime(),"source and listing metadata");
var end = json.GetProperty("endUtc").GetDateTime();
if (args[1] == "edges")
{
    var daily = await client.GetFromJsonAsync<JsonElement>($"{url}?seconds=86400&limit=1");
    Check(daily.GetProperty("candles")[0].GetProperty("volume").GetInt64()==json.GetProperty("candles")[299].GetProperty("volume").GetInt64(), "last partial day contains one minute");
    var first = await client.GetFromJsonAsync<JsonElement>($"{url}?seconds=86400&limit=1&before=2023-03-01T00:01:00Z");
    var volume = await db.Database.SqlQuery<long>($"""SELECT sum(v) AS "Value" FROM demo_history.minute WHERE stock_id=1 AND at<timestamptz '2023-03-02Z'""").SingleAsync();
    Check(first.GetProperty("nextBefore").ValueKind==JsonValueKind.Null && first.GetProperty("candles")[0].GetProperty("volume").GetInt64()==volume,"first partial day excludes pruned minute");
    Console.WriteLine("PASS: rolling publication, both partial UTC days, exhausted non-aligned cursor"); return;
}
foreach (int seconds in new[]{60,300,900,1800,3600,14400,86400})
{
    var timer=Stopwatch.StartNew();
    var page=await client.GetFromJsonAsync<JsonElement>($"{url}?seconds={seconds}&limit=300");
    Console.WriteLine($"{seconds}s: 300-bar page in {timer.ElapsedMilliseconds}ms");
    var bars=page.GetProperty("candles").Deserialize<List<CandleView>>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    Check(bars.Count==300 && bars[0].StartedAt==end.AddSeconds(-300*seconds) && bars[^1].StartedAt==end.AddSeconds(-seconds),"aligned ascending range");
    var next=await client.GetFromJsonAsync<JsonElement>($"{url}?seconds={seconds}&limit=1&before={page.GetProperty("nextBefore").GetString()}");
    Check(next.GetProperty("candles")[0].GetProperty("startedAt").GetDateTime()==bars[0].StartedAt.AddSeconds(-seconds),"exclusive cursor");
    var since=end.AddSeconds(-seconds);
    var expected=await db.Database.SqlQuery<CandleView>($"""
       SELECT {since} AS "StartedAt",(array_agg(o ORDER BY at))[1] AS "Open",max(h) AS "High",min(l) AS "Low",(array_agg(c ORDER BY at DESC))[1] AS "Close",sum(v) AS "Volume" FROM demo_history.minute WHERE stock_id=1 AND at>={since} AND at<{end}
       """).SingleAsync();
    Check(expected==bars[^1],"OHLCV aggregation");
}
foreach(var query in new[]{"seconds=30","seconds=61","limit=301","limit=0","before=nonsense","before=2024-12-01"})
    Check((int)(await client.GetAsync($"{url}?{query}")).StatusCode==400,$"invalid {query}");
var empty=await client.GetFromJsonAsync<JsonElement>($"{url}?before={json.GetProperty("startUtc").GetString()}");
Check(empty.GetProperty("candles").GetArrayLength()==0 && empty.GetProperty("nextBefore").ValueKind==JsonValueKind.Null,"exhausted coverage");
foreach(var stockId in new[]{2,999})
    Check((int)(await client.GetAsync($"/api/market/stocks/{stockId}/demo-candles")).StatusCode == 404,"inactive or absent listing");
var later = await client.GetFromJsonAsync<JsonElement>("/api/market/stocks/3/demo-candles?limit=1");
Check(later.GetProperty("startUtc").GetDateTime()==json.GetProperty("startUtc").GetDateTime(), "later listing gets two years");
Console.WriteLine("PASS: HTTP contract and independent aggregation for all seven intervals");
