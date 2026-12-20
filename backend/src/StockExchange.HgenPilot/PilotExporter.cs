using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StockExchange.Application.Contracts;
using StockExchange.Application.Services;
using StockExchange.Domain;
using StockExchange.Infrastructure;

namespace StockExchange.HgenPilot;

/// <summary>Writes deterministic auditable artifacts under HGEN_ROOT/exports for QA and the user.</summary>
public static class PilotExporter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private sealed class ActionExportRow
    {
        public string ActionKey { get; set; } = "";
        public string Stage { get; set; } = "";
        public DateTime BusinessTimeUtc { get; set; }
        public string Kind { get; set; } = "";
        public string Details { get; set; } = "";
    }

    public static async Task ExportAsync(PilotPlan plan, AppDbContext db, PilotCheckpoint checkpoint,
        string exportDirectory, PilotVerificationReport report, CancellationToken token = default)
    {
        Directory.CreateDirectory(exportDirectory);
        db.ChangeTracker.Clear();
        var users = await db.Users.AsNoTracking().ToListAsync(token);
        var emailById = users.ToDictionary(u => u.Id, u => u.Email);
        var ipo = await db.Ipos.AsNoTracking().SingleAsync(i => i.Symbol == PilotPlan.Symbol, token);
        var stock = await db.Stocks.AsNoTracking().SingleAsync(s => s.Symbol == PilotPlan.Symbol, token);
        var applications = await db.IpoApplications.AsNoTracking().Where(a => a.IpoId == ipo.Id).ToListAsync(token);
        var trades = await db.Trades.AsNoTracking().Where(t => t.StockId == stock.Id)
            .OrderBy(t => t.TradedAt).ThenBy(t => t.Id).ToListAsync(token);
        var ledger = await db.LedgerEntries.AsNoTracking()
            .OrderBy(e => e.UserId).ThenBy(e => e.HappenedAt).ThenBy(e => e.Id).ToListAsync(token);
        var holdings = await db.Holdings.AsNoTracking().Where(h => h.StockId == stock.Id)
            .OrderBy(h => h.UserId).ToListAsync(token);
        var news = await db.NewsItems.AsNoTracking().OrderBy(n => n.CreatedAt).ThenBy(n => n.Id).ToListAsync(token);
        var actions = await db.Database.SqlQuery<ActionExportRow>($"""
            SELECT action_key AS "ActionKey", stage AS "Stage", business_time_utc AS "BusinessTimeUtc",
                   kind AS "Kind", details::text AS "Details"
            FROM hgen_pilot_actions ORDER BY id
            """).ToListAsync(token);

        List<CandleView> candles;
        using (BusinessClock.Enter(plan.VerificationClockUtc, signupBonus: false, botHoldings: false))
        {
            candles = await new MarketService(db).GetCandlesAsync(stock.Id, 86400, plan.DaysInTradingMonth);
        }

        var tradeRows = trades.Select(t => new
        {
            tradeId = t.Id,
            tradedAt = t.TradedAt,
            quantity = t.Quantity,
            price = t.Price,
            totalValue = t.TotalValue,
            buyOrderId = t.BuyOrderId,
            sellOrderId = t.SellOrderId,
            buyerId = t.BuyerId,
            buyerEmail = emailById.GetValueOrDefault(t.BuyerId, ""),
            sellerId = t.SellerId,
            sellerEmail = emailById.GetValueOrDefault(t.SellerId, "")
        }).ToList();

        var applicationRows = applications.OrderBy(a => emailById.GetValueOrDefault(a.UserId, "")).Select(a => new
        {
            userId = a.UserId,
            email = emailById.GetValueOrDefault(a.UserId, ""),
            sharesRequested = a.SharesRequested,
            sharesAllotted = a.SharesAllotted,
            amountPaid = a.AmountPaid,
            refundAmount = a.AmountPaid - a.SharesAllotted * ipo.PricePerShare,
            status = a.Status.ToString(),
            appliedAt = a.AppliedAt
        }).ToList();

        var ledgerRows = ledger.Select(e => new
        {
            userId = e.UserId,
            email = emailById.GetValueOrDefault(e.UserId, ""),
            type = e.Type,
            description = e.Description,
            amount = e.Amount,
            balanceAfter = e.BalanceAfter,
            referenceId = e.ReferenceId,
            happenedAt = e.HappenedAt
        }).ToList();

        var holdingsRows = holdings.Select(h => new
        {
            userId = h.UserId,
            email = emailById.GetValueOrDefault(h.UserId, ""),
            stockId = h.StockId,
            symbol = stock.Symbol,
            quantity = h.Quantity,
            averageBuyPrice = h.AverageBuyPrice
        }).ToList();

        var newsRows = news.Select(n => new { headline = n.Headline, createdAt = n.CreatedAt }).ToList();
        var actionExport = actions.Select(a => new
        {
            actionKey = a.ActionKey,
            stage = a.Stage,
            businessTimeUtc = DateTime.SpecifyKind(a.BusinessTimeUtc, DateTimeKind.Utc),
            kind = a.Kind,
            details = string.IsNullOrWhiteSpace(a.Details)
                ? (JsonElement?)null
                : JsonDocument.Parse(a.Details).RootElement.Clone()
        }).ToList();

        var candleRows = candles.Select(c => new
        {
            startedAt = c.StartedAt,
            open = c.Open,
            high = c.High,
            low = c.Low,
            close = c.Close,
            volume = c.Volume
        }).ToList();

        var files = new[]
        {
            "summary.json", "daily-candles.json", "trades.json", "investor-ledger.json",
            "holdings.json", "applications.json", "news.json", "actions.json"
        };

        var summary = new Dictionary<string, object?>
        {
            ["planVersion"] = plan.PlanVersionValue,
            ["planHash"] = plan.PlanHash,
            ["seed"] = plan.Options.Seed,
            ["baseDate"] = plan.Options.BaseDate.ToString("yyyy-MM-dd"),
            ["registrationStartUtc"] = plan.RegistrationStartUtc,
            ["registrationEndUtc"] = plan.BusinessCutoffUtc,
            ["businessCutoffUtc"] = plan.BusinessCutoffUtc,
            ["scheduleHorizonUtc"] = plan.HorizonUtc,
            ["initialInvestors"] = plan.Options.InitialInvestors,
            ["targetInvestors"] = plan.Options.TargetInvestors,
            ["ipoInvestorCount"] = plan.Options.InitialInvestors,
            ["ipoSubmitUtc"] = plan.IpoSubmitUtc,
            ["ipoAllotUtc"] = plan.IpoAllotUtc,
            ["tradingMonthStart"] = plan.TradingMonthStart.ToString("yyyy-MM-dd"),
            ["tradingMonthEnd"] = plan.TradingMonthEnd.ToString("yyyy-MM-dd"),
            ["tradingDays"] = plan.TradingDays.Select(d => d.ToString("yyyy-MM-dd")).ToList(),
            ["verifiedClosures"] = PilotCalendar.VerifiedClosures
                .Where(c => c.Key >= plan.TradingMonthStart && c.Key <= plan.TradingMonthEnd)
                .OrderBy(c => c.Key)
                .ToDictionary(c => c.Key.ToString("yyyy-MM-dd"), c => c.Value),
            ["company"] = new
            {
                name = ipo.CompanyName,
                symbol = ipo.Symbol,
                sector = ipo.Sector,
                totalShares = ipo.TotalShares,
                pricePerShare = ipo.PricePerShare,
                minimumApplicationShares = plan.Options.MinApplicationShares,
                status = ipo.Status.ToString(),
                applicationsSubmitted = applications.Count,
                sharesRequested = applications.Sum(a => a.SharesRequested),
                sharesAllotted = applications.Sum(a => a.SharesAllotted),
                proceedsNpr = ipo.TotalShares * ipo.PricePerShare,
                refundsNpr = applications.Sum(a => a.AmountPaid - a.SharesAllotted * ipo.PricePerShare),
                oversubscribed = applications.Sum(a => a.SharesRequested) > ipo.TotalShares
            },
            ["strategyCounts"] = plan.StrategyCounts.OrderBy(k => k.Key).ToDictionary(k => k.Key.ToString(), k => k.Value),
            ["totals"] = report.Totals,
            ["verification"] = new
            {
                passed = report.Passed,
                checks = report.Checks,
                totals = report.Totals
            },
            ["checkpoint"] = new
            {
                stage = checkpoint.Stage,
                position = checkpoint.Position,
                businessTimeUtc = checkpoint.BusinessTimeUtc
            },
            ["files"] = files
        };

        await WriteAtomicAsync(Path.Combine(exportDirectory, "daily-candles.json"), JsonSerializer.Serialize(new
        {
            symbol = stock.Symbol,
            stockId = stock.Id,
            intervalSeconds = 86400,
            source = "MarketService.GetCandlesAsync",
            monthStart = plan.TradingMonthStart.ToString("yyyy-MM-dd"),
            monthEnd = plan.TradingMonthEnd.ToString("yyyy-MM-dd"),
            count = candleRows.Count,
            candles = candleRows
        }, JsonOptions), token);

        await WriteAtomicAsync(Path.Combine(exportDirectory, "trades.json"), JsonSerializer.Serialize(tradeRows, JsonOptions), token);
        await WriteAtomicAsync(Path.Combine(exportDirectory, "investor-ledger.json"), JsonSerializer.Serialize(ledgerRows, JsonOptions), token);
        await WriteAtomicAsync(Path.Combine(exportDirectory, "holdings.json"), JsonSerializer.Serialize(new
        {
            symbol = stock.Symbol,
            totalShares = holdingsRows.Sum(h => h.quantity),
            holdings = holdingsRows
        }, JsonOptions), token);
        await WriteAtomicAsync(Path.Combine(exportDirectory, "applications.json"), JsonSerializer.Serialize(applicationRows, JsonOptions), token);
        await WriteAtomicAsync(Path.Combine(exportDirectory, "news.json"), JsonSerializer.Serialize(newsRows, JsonOptions), token);
        await WriteAtomicAsync(Path.Combine(exportDirectory, "actions.json"), JsonSerializer.Serialize(actionExport, JsonOptions), token);
        await WriteAtomicAsync(Path.Combine(exportDirectory, "summary.json"), JsonSerializer.Serialize(summary, JsonOptions), token);
    }

    private static async Task WriteAtomicAsync(string path, string content, CancellationToken token)
    {
        var directory = Path.GetDirectoryName(path)
            ?? throw new InvalidOperationException("Export path must have a parent directory.");
        var fileName = Path.GetFileName(path);
        var bytes = new UTF8Encoding(false).GetBytes(content);
        for (var attempt = 0; attempt < 8; attempt++)
        {
            var temp = Path.Combine(directory,
                $".{fileName}.{Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant()}.tmp");
            try
            {
                // O_CREAT|O_EXCL refuses an existing path (including a symlink), so a predictable
                // .tmp symlink can never redirect the write to an external target.
                await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write,
                                 FileShare.None, bufferSize: 4096, FileOptions.Asynchronous))
                {
                    await stream.WriteAsync(bytes, token);
                    await stream.FlushAsync(token);
                }
                File.Move(temp, path, overwrite: true);
                return;
            }
            catch (IOException) when (attempt < 7)
            {
                try { File.Delete(temp); } catch { /* best-effort cleanup of our random temp */ }
            }
            catch
            {
                try { File.Delete(temp); } catch { /* best-effort cleanup of our random temp */ }
                throw;
            }
        }
        throw new IOException("Could not atomically write export file: " + path);
    }
}
