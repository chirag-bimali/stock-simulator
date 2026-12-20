using Microsoft.EntityFrameworkCore;
using StockExchange.Application;
using StockExchange.Application.Contracts;
using StockExchange.Application.Services;
using StockExchange.Domain;
using StockExchange.Domain.Entities;
using StockExchange.Domain.Enums;
using StockExchange.Infrastructure;

namespace StockExchange.HgenPilot;

/// <summary>Single-writer pilot orchestrator. Every batch commits actions and checkpoint together.</summary>
public sealed class PilotRunner
{
    private readonly PilotRunOptions _options;
    private PilotVerificationReport? _lastReport;

    public PilotRunner(PilotRunOptions options) => _options = options;

    private sealed class PilotTokenService : ITokenService
    {
        public string CreateToken(int userId, string email, string role) => "pilot-no-login";
    }

    private sealed class Services
    {
        public Services(AppDbContext db)
        {
            Account = new AccountService(db, new PilotTokenService());
            Wallet = new WalletService(db);
            Market = new MarketService(db);
            Trading = new TradingService(db, Market);
            Ipo = new IpoService(db);
        }

        public AccountService Account { get; }
        public WalletService Wallet { get; }
        public MarketService Market { get; }
        public TradingService Trading { get; }
        public IpoService Ipo { get; }
    }

    public async Task<PilotRunResult> RunAsync(CancellationToken token = default)
    {
        _lastReport = null;
        var plan = _options.Plan;
        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(_options.ConnectionString).Options;
        await using var db = new AppDbContext(options);
        await db.Database.EnsureCreatedAsync(token); // schema only: no DatabaseSeeder, no demo/bot rows
        var store = new PilotStore(db);
        var services = new Services(db);
        var (checkpoint, resumed) = await store.LoadOrCreateAsync(plan, token);
        var committed = 0;

        while (checkpoint.Stage != "complete")
        {
            await ExecuteNextAsync(db, store, services, checkpoint, token);
            committed++;
            checkpoint = await store.LoadAsync(token)
                         ?? throw new InvalidOperationException("Checkpoint disappeared during a committed batch.");
            if (_options.StopAfterCommittedBatches is int stop && committed >= stop && checkpoint.Stage != "complete")
                return new PilotRunResult(false, true, resumed, committed, checkpoint, null, null);
        }

        var exportDirectory = Path.Combine(_options.RootDirectory, "exports");
        return new PilotRunResult(true, false, resumed, committed, checkpoint, exportDirectory, _lastReport);
    }

    private async Task ExecuteNextAsync(AppDbContext db, PilotStore store, Services services,
        PilotCheckpoint checkpoint, CancellationToken token)
    {
        switch (checkpoint.Stage)
        {
            case "registration":
                await RunRegistrationBatchAsync(db, store, services, checkpoint, token);
                break;
            case "ipo-submit":
                await RunIpoSubmitAsync(db, store, services, checkpoint, token);
                break;
            case "ipo-approve":
                await RunIpoApproveAsync(db, store, services, checkpoint, token);
                break;
            case "ipo-apply":
                await RunIpoApplyBatchAsync(db, store, services, checkpoint, token);
                break;
            case "ipo-allot":
                await RunIpoAllotAsync(db, store, services, checkpoint, token);
                break;
            case "timeline":
                await RunTimelineBatchAsync(db, store, services, checkpoint, token);
                break;
            case "export":
                await RunExportAsync(db, store, services, checkpoint, token);
                break;
            default:
                throw new InvalidOperationException("Unknown checkpoint stage: " + checkpoint.Stage);
        }
    }

    private static async Task InTransactionAsync(AppDbContext db, Func<Task> work)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        try
        {
            await work();
            await transaction.CommitAsync();
        }
        catch
        {
            await transaction.RollbackAsync();
            throw;
        }
        finally
        {
            db.ChangeTracker.Clear();
        }
    }

    private static IDisposable BusinessScope(DateTime at) =>
        // Pilot accounts are mock-only and never log in; keep their hashing cheap under 0.5 core.
        BusinessClock.Enter(at, signupBonus: false, botHoldings: false, passwordWorkFactor: 4);

    private async Task RunRegistrationBatchAsync(AppDbContext db, PilotStore store, Services services,
        PilotCheckpoint checkpoint, CancellationToken token)
    {
        var plan = _options.Plan;
        var events = plan.InitialEvents;
        var batchIndex = (int)checkpoint.Position;
        var start = batchIndex * PilotPlan.RegistrationBatchSize;
        if (start >= events.Count)
        {
            var transition = checkpoint.Copy();
            transition.Stage = "ipo-submit";
            transition.Position = 0;
            await InTransactionAsync(db, async () => await store.SaveCheckpointAsync(transition, token));
            return;
        }

        var batch = events.Skip(start).Take(PilotPlan.RegistrationBatchSize).ToList();
        var next = checkpoint.Copy();
        await InTransactionAsync(db, async () =>
        {
            foreach (var ev in batch)
            {
                using (BusinessScope(ev.AtUtc))
                {
                    if (ev.Kind == "register")
                    {
                        var result = await services.Account.RegisterAsync(new RegisterRequest(
                            ev.FullName, ev.Email, PilotPlan.PilotPassword, ev.Role));
                        if (result.User.WalletBalance != 0m)
                            throw new InvalidOperationException("Pilot registration must start at zero.");
                        if (ev.Role == "Company") next.CompanyUserId = result.User.Id;
                        else if (ev.Role == "Officer") next.OfficerUserId = result.User.Id;

                        await store.AppendActionAsync(ev.Key, "registration", ev.AtUtc, "register", new
                        {
                            userId = result.User.Id,
                            email = ev.Email,
                            role = ev.Role,
                            investorIndex = ev.InvestorIndex,
                            strategy = ev.Strategy
                        }, token);
                    }
                    else
                    {
                        var userId = await db.Users.Where(u => u.Email == ev.Email)
                            .Select(u => u.Id).FirstAsync(token);
                        var deposit = await services.Wallet.DepositAsync(userId,
                            new DepositRequest(ev.Amount, "BankTransfer", null));
                        await store.AppendActionAsync(ev.Key, "registration", ev.AtUtc, "deposit", new
                        {
                            userId,
                            depositId = deposit.Id,
                            amount = deposit.Amount,
                            method = deposit.Method,
                            referenceId = deposit.ReferenceId,
                            ordinal = ev.DepositOrdinal
                        }, token);
                    }
                }
                db.ChangeTracker.Clear();
            }

            next.Position = batchIndex + 1;
            next.BusinessTimeUtc = batch[^1].AtUtc;
            if (next.Position >= plan.InitialBatchCount)
            {
                next.Stage = "ipo-submit";
                next.Position = 0;
            }
            await store.SaveCheckpointAsync(next, token);
        });
    }

    private async Task RunIpoSubmitAsync(AppDbContext db, PilotStore store, Services services,
        PilotCheckpoint checkpoint, CancellationToken token)
    {
        var plan = _options.Plan;
        var next = checkpoint.Copy();
        await InTransactionAsync(db, async () =>
        {
            using (BusinessScope(plan.IpoSubmitUtc))
            {
                var companyId = checkpoint.CompanyUserId
                    ?? await db.Users.Where(u => u.Email == PilotPlan.CompanyEmail).Select(u => u.Id).FirstAsync(token);
                var ipo = await services.Ipo.SubmitAsync(companyId, new SubmitIpoRequest(
                    PilotPlan.CompanyName, PilotPlan.Symbol, PilotPlan.Sector, PilotPlan.Description,
                    plan.Options.IpoTotalShares, plan.Options.IpoPrice, plan.BaseDayUtc,
                    PilotPlan.CompanyEmail, PilotPlan.ContactPhone));
                next.IpoId = ipo.Id;
                next.Stage = "ipo-approve";
                next.Position = 0;
                next.BusinessTimeUtc = plan.IpoSubmitUtc;
                await store.AppendActionAsync("ipo:submit", "ipo-submit", plan.IpoSubmitUtc, "ipo-submit", new
                {
                    ipoId = ipo.Id,
                    companyId,
                    symbol = ipo.Symbol,
                    totalShares = ipo.TotalShares,
                    pricePerShare = ipo.PricePerShare,
                    status = ipo.Status
                }, token);
            }
            await store.SaveCheckpointAsync(next, token);
        });
    }

    private async Task RunIpoApproveAsync(AppDbContext db, PilotStore store, Services services,
        PilotCheckpoint checkpoint, CancellationToken token)
    {
        var plan = _options.Plan;
        var next = checkpoint.Copy();
        await InTransactionAsync(db, async () =>
        {
            using (BusinessScope(plan.IpoApproveUtc))
            {
                var ipoId = checkpoint.IpoId
                    ?? await db.Ipos.Where(i => i.Symbol == PilotPlan.Symbol).Select(i => i.Id).FirstAsync(token);
                var approved = await services.Ipo.ApproveAsync(ipoId, new ReviewIpoRequest(
                    PilotPlan.CompanyName, PilotPlan.Symbol, PilotPlan.Sector, PilotPlan.Description,
                    plan.Options.IpoTotalShares, plan.Options.IpoPrice, plan.BaseDayUtc));
                if (approved.Status != "Open")
                    throw new InvalidOperationException("Approved IPO with today's open date must be Open.");
                next.IpoId = ipoId;
                next.Stage = "ipo-apply";
                next.Position = 0;
                next.BusinessTimeUtc = plan.IpoApproveUtc;
                await store.AppendActionAsync("ipo:approve", "ipo-approve", plan.IpoApproveUtc, "ipo-approve", new
                {
                    ipoId,
                    status = approved.Status,
                    openedAt = approved.OpenedAt
                }, token);
            }
            await store.SaveCheckpointAsync(next, token);
        });
    }

    private async Task RunIpoApplyBatchAsync(AppDbContext db, PilotStore store, Services services,
        PilotCheckpoint checkpoint, CancellationToken token)
    {
        var plan = _options.Plan;
        var batchIndex = (int)checkpoint.Position;
        var firstIndex = batchIndex * PilotPlan.ApplicationBatchSize + 1;
        if (firstIndex > plan.Options.InitialInvestors)
        {
            var transition = checkpoint.Copy();
            transition.Stage = "ipo-allot";
            transition.Position = 0;
            await InTransactionAsync(db, async () => await store.SaveCheckpointAsync(transition, token));
            return;
        }

        var lastIndex = Math.Min(plan.Options.InitialInvestors, firstIndex + PilotPlan.ApplicationBatchSize - 1);
        var emails = Enumerable.Range(firstIndex, lastIndex - firstIndex + 1).Select(plan.InvestorEmail).ToList();
        var userIds = await db.Users.AsNoTracking().Where(u => emails.Contains(u.Email))
            .ToDictionaryAsync(u => u.Email, u => u.Id, token);
        var next = checkpoint.Copy();
        var ipoId = checkpoint.IpoId
            ?? await db.Ipos.AsNoTracking().Where(i => i.Symbol == PilotPlan.Symbol).Select(i => i.Id).FirstAsync(token);

        await InTransactionAsync(db, async () =>
        {
            for (var index = firstIndex; index <= lastIndex; index++)
            {
                var at = plan.IpoApplyStartUtc.AddSeconds(index - 1);
                using (BusinessScope(at))
                {
                    if (!userIds.TryGetValue(plan.InvestorEmail(index), out var userId))
                        throw new InvalidOperationException("Missing investor for IPO application: " + index);
                    var shares = plan.ApplicationShares(index);
                    await services.Ipo.ApplyAsync(userId, new ApplyIpoRequest(ipoId, shares));
                    await store.AppendActionAsync(FormattableString.Invariant($"ipo:apply:investor:{index:0000}"),
                        "ipo-apply", at, "ipo-apply", new
                        {
                            investorIndex = index,
                            userId,
                            sharesRequested = shares,
                            amountPaid = shares * plan.Options.IpoPrice
                        }, token);
                }
                db.ChangeTracker.Clear();
            }

            next.IpoId = ipoId;
            next.Position = batchIndex + 1;
            next.BusinessTimeUtc = plan.IpoApplyStartUtc.AddSeconds(lastIndex - 1);
            if (next.Position >= plan.ApplicationBatchCount)
            {
                next.Stage = "ipo-allot";
                next.Position = 0;
            }
            await store.SaveCheckpointAsync(next, token);
        });
    }

    private async Task RunIpoAllotAsync(AppDbContext db, PilotStore store, Services services,
        PilotCheckpoint checkpoint, CancellationToken token)
    {
        var plan = _options.Plan;
        var next = checkpoint.Copy();
        await InTransactionAsync(db, async () =>
        {
            using (BusinessScope(plan.IpoAllotUtc))
            {
                var ipoId = checkpoint.IpoId
                    ?? await db.Ipos.Where(i => i.Symbol == PilotPlan.Symbol).Select(i => i.Id).FirstAsync(token);
                var result = await services.Ipo.AllotAsync(ipoId);
                if (result.SharesAllotted != plan.Options.IpoTotalShares)
                    throw new InvalidOperationException("Allotment did not fill the offer.");
                var stock = await db.Stocks.AsNoTracking().SingleAsync(s => s.Symbol == PilotPlan.Symbol, token);
                next.StockId = stock.Id;
                next.Stage = "timeline";
                next.Position = 0;
                next.BusinessTimeUtc = plan.IpoAllotUtc;
                await store.AppendActionAsync("ipo:allot", "ipo-allot", plan.IpoAllotUtc, "ipo-allot", new
                {
                    ipoId,
                    stockId = stock.Id,
                    applicationsProcessed = result.ApplicationsProcessed,
                    allottedInvestors = result.AllottedInvestors,
                    sharesAllotted = result.SharesAllotted,
                    refundedAmount = result.RefundedAmount
                }, token);
            }
            await store.SaveCheckpointAsync(next, token);
        });
    }

    private async Task RunTimelineBatchAsync(AppDbContext db, PilotStore store, Services services,
        PilotCheckpoint checkpoint, CancellationToken token)
    {
        var plan = _options.Plan;
        var batches = plan.TimelineBatches;
        var batchIndex = (int)checkpoint.Position;
        if (batchIndex >= batches.Count)
        {
            var transition = checkpoint.Copy();
            transition.Stage = "export";
            transition.Position = 0;
            await InTransactionAsync(db, async () => await store.SaveCheckpointAsync(transition, token));
            return;
        }

        var batch = batches[batchIndex];
        var next = checkpoint.Copy();
        var lastAt = checkpoint.BusinessTimeUtc;
        await InTransactionAsync(db, async () =>
        {
            foreach (var ev in batch)
            {
                if (ev.Kind == "trading")
                {
                    lastAt = await ExecuteTradingDayAsync(db, store, services, checkpoint, ev.TradingDayIndex!.Value, token);
                    continue;
                }

                lastAt = ev.AtUtc;
                using (BusinessScope(ev.AtUtc))
                {
                    if (ev.Kind == "register")
                    {
                        var result = await services.Account.RegisterAsync(new RegisterRequest(
                            ev.FullName, ev.Email, PilotPlan.PilotPassword, ev.Role));
                        if (result.User.WalletBalance != 0m)
                            throw new InvalidOperationException("Pilot registration must start at zero.");
                        await store.AppendActionAsync(ev.Key, "timeline", ev.AtUtc, "register", new
                        {
                            userId = result.User.Id,
                            email = ev.Email,
                            role = ev.Role,
                            investorIndex = ev.InvestorIndex,
                            strategy = ev.Strategy
                        }, token);
                    }
                    else if (ev.Kind == "deposit")
                    {
                        var userId = await db.Users.Where(u => u.Email == ev.Email)
                            .Select(u => u.Id).FirstAsync(token);
                        var deposit = await services.Wallet.DepositAsync(userId,
                            new DepositRequest(ev.Amount, "BankTransfer", null));
                        await store.AppendActionAsync(ev.Key, "timeline", ev.AtUtc, "deposit", new
                        {
                            userId,
                            depositId = deposit.Id,
                            amount = deposit.Amount,
                            method = deposit.Method,
                            referenceId = deposit.ReferenceId,
                            ordinal = ev.DepositOrdinal
                        }, token);
                    }
                    else
                    {
                        throw new InvalidOperationException("Unknown timeline event: " + ev.Kind);
                    }
                }
                db.ChangeTracker.Clear();
            }

            next.Position = batchIndex + 1;
            next.BusinessTimeUtc = lastAt;
            if (next.Position >= batches.Count)
            {
                next.Stage = "export";
                next.Position = 0;
            }
            await store.SaveCheckpointAsync(next, token);
        });
    }

    private async Task<DateTime> ExecuteTradingDayAsync(AppDbContext db, PilotStore store, Services services,
        PilotCheckpoint checkpoint, int dayIndex, CancellationToken token)
    {
        var plan = _options.Plan;
        var day = plan.TradingDays[dayIndex];
        var dayKey = day.ToString("yyyy-MM-dd");
        var news = plan.NewsForDay(dayIndex);
        var companySentiment = news.Where(n => n.Category == "Company").Sum(n => n.Sentiment);
        var economicSentiment = news.Where(n => n.Category == "Economic").Sum(n => n.Sentiment);
        var sentiment = Math.Clamp(companySentiment * 0.7m + economicSentiment * 0.3m, -1m, 1m);

        foreach (var item in news)
        {
            using (BusinessScope(item.AtUtc))
            {
                db.NewsItems.Add(new NewsItem { Headline = item.Headline, CreatedAt = item.AtUtc });
                await db.SaveChangesAsync(token);
                await store.AppendActionAsync(item.Key, "trading", item.AtUtc, "news", new
                {
                    category = item.Category,
                    headline = item.Headline,
                    sentiment = item.Sentiment
                }, token);
            }
            db.ChangeTracker.Clear();
        }

        var stockId = checkpoint.StockId
            ?? await db.Stocks.AsNoTracking().Where(s => s.Symbol == PilotPlan.Symbol).Select(s => s.Id).FirstAsync(token);
        var registered = await db.Users.AsNoTracking().Where(u => u.Role == UserRole.Investor)
            .Select(u => new { u.Id, u.Email }).ToListAsync(token);
        var emailToId = registered.ToDictionary(r => r.Email, r => r.Id);
        var existingIndices = new List<int>();
        var investorIdByIndex = new Dictionary<int, int>();
        for (var i = 1; i <= plan.Options.TargetInvestors; i++)
        {
            if (emailToId.TryGetValue(plan.InvestorEmail(i), out var id))
            {
                existingIndices.Add(i);
                investorIdByIndex[i] = id;
            }
        }
        if (existingIndices.Count == 0) throw new InvalidOperationException("No registered investors for trading day.");

        var liquidityIndices = existingIndices
            .Where(i => plan.ProfileFor(i).Strategy == PilotStrategyKind.Liquidity).ToList();
        var stock = await db.Stocks.AsNoTracking().FirstAsync(s => s.Id == stockId, token);
        var currentPrice = stock.CurrentPrice;
        var recent = await db.PricePoints.AsNoTracking().Where(p => p.StockId == stockId)
            .OrderByDescending(p => p.Id).Take(20).Select(p => p.Price).ToListAsync(token);
        var trend = 0m;
        if (recent.Count >= 2)
        {
            var average = recent.Average();
            if (average > 0) trend = Math.Clamp((currentPrice - average) / average * 10m, -1m, 1m);
        }

        var slots = plan.OrdersPerDay;
        var dayOrder = existingIndices
            .OrderBy(i => PilotRandom.For(plan.Options.Seed, $"slot-order:{dayIndex}:{i}").NextInt(0, 1_000_000))
            .ThenBy(i => i)
            .ToList();
        var lastAt = news[^1].AtUtc;
        for (var slot = 0; slot < slots; slot++)
        {
            var at = plan.OrderTimeUtc(dayIndex, slot, slots);
            lastAt = at;
            int investorIndex;
            var liquidityBuySlot = false;
            if (slot < 2 && liquidityIndices.Count > 0)
            {
                investorIndex = liquidityIndices[(dayIndex * 2 + slot) % liquidityIndices.Count];
                liquidityBuySlot = slot == 0;
            }
            else
            {
                investorIndex = dayOrder[(slot - 2) % dayOrder.Count];
                liquidityBuySlot = ((dayIndex + slot) & 1) == 0;
            }

            using (BusinessScope(at))
            {
                var userId = investorIdByIndex[investorIndex];
                var profile = plan.ProfileFor(investorIndex);
                var cash = await db.Users.AsNoTracking().Where(u => u.Id == userId)
                    .Select(u => u.WalletBalance).FirstAsync(token);
                var owned = await db.Holdings.AsNoTracking()
                    .Where(h => h.UserId == userId && h.StockId == stockId)
                    .Select(h => h.Quantity).FirstOrDefaultAsync(token);
                var promised = await db.Orders.AsNoTracking()
                    .Where(o => o.UserId == userId && o.StockId == stockId && o.Side == OrderSide.Sell &&
                                (o.Status == OrderStatus.Open || o.Status == OrderStatus.PartiallyFilled))
                    .SumAsync(o => o.Quantity - o.FilledQuantity, token);
                var available = Math.Max(0L, owned - promised);
                var fairValue = plan.Options.IpoPrice * (1m + 0.10m * sentiment);
                var ctx = new StrategyContext(currentPrice, fairValue, sentiment, trend, available, cash, liquidityBuySlot);
                var rng = PilotRandom.For(plan.Options.Seed, $"order:{dayIndex}:{slot}");
                var intent = PilotStrategy.Decide(profile, ctx, rng);
                var key = FormattableString.Invariant($"order:{dayKey}:{slot:000}");

                if (intent == null)
                {
                    await store.AppendActionAsync(key, "trading", at, "order-skip", new
                    {
                        investorIndex,
                        userId,
                        strategy = profile.Strategy.ToString(),
                        reason = "strategy-pass",
                        newsSentiment = sentiment,
                        trend,
                        currentPrice
                    }, token);
                }
                else
                {
                    var result = await services.Trading.PlaceOrderAsync(userId, new PlaceOrderRequest(
                        stockId, intent.Side, intent.Type, intent.Quantity, intent.LimitPrice));
                    await store.AppendActionAsync(key, "trading", at, "order", new
                    {
                        investorIndex,
                        userId,
                        strategy = profile.Strategy.ToString(),
                        side = intent.Side,
                        type = intent.Type,
                        quantity = intent.Quantity,
                        limitPrice = intent.LimitPrice,
                        orderId = result.Order.Id,
                        status = result.Order.Status,
                        filledQuantity = result.Order.FilledQuantity,
                        filledAmount = result.Order.FilledAmount,
                        newsSentiment = sentiment,
                        trend,
                        priceBefore = currentPrice,
                        trades = result.Trades.Select(t => new
                        {
                            quantity = t.Quantity,
                            price = t.Price,
                            totalValue = t.TotalValue
                        }).ToList()
                    }, token);
                    if (result.Trades.Count > 0)
                        currentPrice = result.Trades[^1].Price;
                }
            }
            db.ChangeTracker.Clear();
        }
        return lastAt;
    }

    private async Task RunExportAsync(AppDbContext db, PilotStore store, Services services,
        PilotCheckpoint checkpoint, CancellationToken token)
    {
        var plan = _options.Plan;
        var exportDirectory = Path.Combine(_options.RootDirectory, "exports");
        var next = checkpoint.Copy();
        next.Stage = "complete";
        next.Position = 0;
        // Keep the final checkpoint business time at the last timeline event (not the earlier candle clock).
        var report = await PilotVerifier.VerifyAsync(plan, db, next, token);
        await PilotExporter.ExportAsync(plan, db, next, exportDirectory, report, token);
        _lastReport = report;

        await InTransactionAsync(db, async () =>
        {
            await store.AppendActionAsync("export:complete", "export", next.BusinessTimeUtc, "export", new
            {
                files = new[]
                {
                    "summary.json", "daily-candles.json", "trades.json", "investor-ledger.json",
                    "holdings.json", "applications.json", "news.json", "actions.json"
                },
                checks = report.Checks.Count
            }, token);
            await store.SaveCheckpointAsync(next, token);
        });
    }
}
