using Microsoft.EntityFrameworkCore;
using StockExchange.Application.Contracts;
using StockExchange.Application.Services;
using StockExchange.Domain;
using StockExchange.Domain.Entities;
using StockExchange.Domain.Enums;
using StockExchange.Infrastructure;

namespace StockExchange.HgenPilot;

/// <summary>Independent verification of persisted pilot records; never changes business data.</summary>
public static class PilotVerifier
{
    private sealed class ActionRow
    {
        public string ActionKey { get; set; } = "";
        public string Kind { get; set; } = "";
        public DateTime BusinessTimeUtc { get; set; }
        public string Details { get; set; } = "";
    }

    private sealed class CashEvent
    {
        public DateTime At { get; init; }
        public int Priority { get; init; }
        public long Tie { get; init; }
        public string Kind { get; init; } = "";
        public int UserId { get; init; }
        public decimal Amount { get; init; }
        public string Reference { get; init; } = "";
        public int OrderId { get; init; }
        public Trade? Trade { get; init; }
    }

    private sealed record LedgerExpectation(DateTime At, string Type, decimal Amount, decimal BalanceAfter, string Reference);

    public static async Task<PilotVerificationReport> VerifyAsync(PilotPlan plan, AppDbContext db, PilotCheckpoint checkpoint,
        CancellationToken token = default)
    {
        db.ChangeTracker.Clear();
        var failures = new List<string>();
        var checks = new List<string>();
        var totals = new Dictionary<string, object?>();

        void Check(string name, bool ok, string? detail = null)
        {
            if (ok) checks.Add(name);
            else failures.Add(detail == null ? name : $"{name}: {detail}");
        }

        var users = await db.Users.AsNoTracking().ToListAsync(token);
        var investors = users.Where(u => u.Role == UserRole.Investor).OrderBy(u => u.Email, StringComparer.Ordinal).ToList();
        var company = users.SingleOrDefault(u => u.Email == PilotPlan.CompanyEmail);
        var officer = users.SingleOrDefault(u => u.Email == PilotPlan.OfficerEmail);
        var planRegisterEvents = plan.RegistrationEvents.Where(e => e.Kind == "register").ToList();
        var expectedInvestorEvents = planRegisterEvents
            .Where(e => e.Role == "Investor")
            .OrderBy(e => e.Email, StringComparer.Ordinal).ToList();
        var expectedEmails = planRegisterEvents.Select(e => e.Email)
            .OrderBy(e => e, StringComparer.Ordinal).ToList();
        Check("no-hosted-bots", users.All(u => !u.IsBot), "pilot DB contains IsBot user");
        Check("expected-users",
            users.Count == planRegisterEvents.Count &&
            users.Select(u => u.Email).OrderBy(e => e, StringComparer.Ordinal).SequenceEqual(expectedEmails) &&
            company != null && officer != null && company.Role == UserRole.Company && officer.Role == UserRole.Officer &&
            investors.Count == expectedInvestorEvents.Count &&
            investors.Select(u => u.Email).SequenceEqual(expectedInvestorEvents.Select(e => e.Email)),
            $"users={users.Count}, expected={planRegisterEvents.Count}, investors={investors.Count}, " +
            $"expectedInvestors={expectedInvestorEvents.Count}");
        Check("company-officer-zero-start", company?.WalletBalance == 0m && officer?.WalletBalance == 0m,
            "company/officer wallets must start at zero");
        Check("no-welcome-funds", !await db.LedgerEntries.AsNoTracking().AnyAsync(e => e.Type == "WelcomeBonus", token),
            "welcome bonus ledger entry exists");

        var deposits = await db.Deposits.AsNoTracking().ToListAsync(token);
        var ledger = await db.LedgerEntries.AsNoTracking().ToListAsync(token);
        var ipo = await db.Ipos.AsNoTracking().SingleOrDefaultAsync(i => i.Symbol == PilotPlan.Symbol, token);
        var applications = ipo == null
            ? new List<IpoApplication>()
            : await db.IpoApplications.AsNoTracking().Where(a => a.IpoId == ipo.Id).ToListAsync(token);
        var stock = await db.Stocks.AsNoTracking().SingleOrDefaultAsync(s => s.Symbol == PilotPlan.Symbol, token);
        Check("hgen-listed", stock != null && stock.IsActive && ipo != null && ipo.Status == IpoStatus.Allotted,
            "HGEN IPO/listing missing");

        var orders = await db.Orders.AsNoTracking().ToListAsync(token);
        var trades = await db.Trades.AsNoTracking().ToListAsync(token);
        var holdings = stock == null ? new List<Holding>() : await db.Holdings.AsNoTracking().Where(h => h.StockId == stock.Id).ToListAsync(token);
        var pricePoints = stock == null ? new List<PricePoint>() : await db.PricePoints.AsNoTracking().Where(p => p.StockId == stock.Id).ToListAsync(token);
        var news = await db.NewsItems.AsNoTracking().ToListAsync(token);
        var actionRows = await db.Database.SqlQuery<ActionRow>($"""
            SELECT action_key AS "ActionKey", kind AS "Kind", business_time_utc AS "BusinessTimeUtc",
                   details::text AS "Details"
            FROM hgen_pilot_actions ORDER BY id
            """).ToListAsync(token);
        Check("action-log-unique", actionRows.Count > 0 && actionRows.Select(a => a.ActionKey).Distinct().Count() == actionRows.Count,
            "duplicate or missing action keys");
        var chronological = true;
        var previousActionTime = DateTime.MinValue;
        foreach (var row in actionRows)
        {
            var at = DateTime.SpecifyKind(row.BusinessTimeUtc, DateTimeKind.Utc);
            if (at < previousActionTime)
            {
                chronological = false;
                break;
            }
            previousActionTime = at;
        }
        Check("action-log-chronological", chronological, "action log business time moved backwards");
        Check("checkpoint-complete", checkpoint.Stage == "complete", $"stage={checkpoint.Stage}");
        Check("plan-events-before-cutoff",
            plan.InitialEvents.All(e => e.AtUtc >= plan.BaseDayUtc && e.AtUtc < plan.BusinessCutoffUtc) &&
            plan.TimelineEvents.All(e => e.AtUtc >= plan.IpoAllotUtc && e.AtUtc < plan.BusinessCutoffUtc) &&
            plan.RegistrationEvents.All(e => e.AtUtc >= plan.BaseDayUtc && e.AtUtc < plan.BusinessCutoffUtc) &&
            plan.TimelineBatches.SelectMany(b => b).All(e => e.AtUtc < plan.BusinessCutoffUtc) &&
            planRegisterEvents.Count(e => e.Role == "Investor") < plan.Options.TargetInvestors &&
            plan.TradingDays.All(d => d < PilotPlan.BusinessCutoffLocalDate),
            $"cutoff={plan.BusinessCutoffUtc:o}, timeline={plan.TimelineEvents.Count}, " +
            $"registeredInvestors={planRegisterEvents.Count(e => e.Role == "Investor")}");

        // Registration identities and bank deposit schedule from the plan.
        var emailToUser = users.ToDictionary(u => u.Email, StringComparer.Ordinal);
        var registerEvents = plan.RegistrationEvents.Where(e => e.Kind == "register").ToList();
        var joinedOk = registerEvents.All(e => emailToUser.TryGetValue(e.Email, out var u) &&
                                               u.JoinedAt == e.AtUtc && u.Role.ToString() == e.Role);
        Check("registration-timestamps-and-roles", joinedOk, "registered user does not match plan event");
        Check("investor-start-zero-and-first-deposit",
            investors.All(u =>
            {
                var rows = ledger.Where(l => l.UserId == u.Id).OrderBy(l => l.HappenedAt).ThenBy(l => l.Id).ToList();
                return rows.Count > 0 && rows[0].Type == "Deposit" && rows[0].Amount > 0 &&
                       rows[0].BalanceAfter == rows[0].Amount;
            }),
            "an investor did not start from a zero balance and a first bank deposit");

        var depositEvents = plan.RegistrationEvents.Where(e => e.Kind == "deposit").ToList();
        var expectedDeposits = depositEvents
            .Select(e => (Event: e, UserId: emailToUser.TryGetValue(e.Email, out var u) ? u.Id : -1))
            .OrderBy(x => x.Event.AtUtc).ThenBy(x => x.Event.Key, StringComparer.Ordinal).ToList();
        var actualDeposits = deposits.OrderBy(d => d.MadeAt).ThenBy(d => d.Id).ToList();
        var depositsMatch = expectedDeposits.Count == actualDeposits.Count;
        if (depositsMatch)
        {
            for (var i = 0; i < actualDeposits.Count; i++)
            {
                var expected = expectedDeposits[i];
                var actual = actualDeposits[i];
                if (actual.UserId != expected.UserId || actual.MadeAt != expected.Event.AtUtc ||
                    actual.Amount != expected.Event.Amount || actual.Method != PaymentMethod.BankTransfer ||
                    actual.Status != DepositStatus.Completed)
                {
                    depositsMatch = false;
                    break;
                }
            }
        }
        Check("bank-deposits-via-portal-schedule", depositsMatch,
            $"expected={expectedDeposits.Count}, actual={actualDeposits.Count}");
        Check("deposit-references-unique",
            deposits.All(d => d.ReferenceId.StartsWith("DEP-", StringComparison.Ordinal)) &&
            deposits.Select(d => d.ReferenceId).Distinct().Count() == deposits.Count,
            "deposit reference missing or duplicated");
        Check("deposit-ledger-count", ledger.Count(e => e.Type == "Deposit") == deposits.Count,
            "deposit ledger rows do not match Deposits");

        // Full cash/reserve replay against every ledger entry.
        var replay = ReplayLedger(plan, users, investors, company, officer, orders, trades, ledger, deposits,
            applications, ipo, stock);
        foreach (var failure in replay.Failures) failures.Add(failure);
        if (replay.Failures.Count == 0) checks.Add("ledger-replay-with-reserves");

        // IPO terms, applications, proceeds and refunds.
        if (ipo != null)
        {
            var appliedShares = applications.Sum(a => a.SharesRequested);
            var allottedShares = applications.Sum(a => a.SharesAllotted);
            var allocatedCost = allottedShares * ipo.PricePerShare;
            var expectedRefund = applications.Sum(a => a.AmountPaid - a.SharesAllotted * ipo.PricePerShare);
            var actualRefund = ledger.Where(e => e.Type == "IpoRefund").Sum(e => e.Amount);
            var netIpoLedger = -(ledger.Where(e => e.Type is "IpoApplication" or "IpoRefund").Sum(e => e.Amount));
            Check("ipo-submit-approve-open-allot",
                ipo.CompanyName == PilotPlan.CompanyName && ipo.Sector == PilotPlan.Sector &&
                ipo.TotalShares == plan.Options.IpoTotalShares && ipo.PricePerShare == plan.Options.IpoPrice &&
                ipo.SubmittedAt == plan.IpoSubmitUtc && ipo.ReviewedAt == plan.IpoApproveUtc &&
                ipo.OpenedAt == plan.IpoApproveUtc && ipo.AllottedAt == plan.IpoAllotUtc &&
                stock?.ListedAt == ipo.AllottedAt && stock.TotalShares == ipo.TotalShares,
                "IPO metadata or business timestamps differ from plan");
            Check("ipo-only-initial-investors",
                applications.Count == plan.Options.InitialInvestors &&
                applications.All(a =>
                {
                    var user = users.FirstOrDefault(u => u.Id == a.UserId);
                    var index = user == null ? -1 : Enumerable.Range(1, plan.Options.InitialInvestors)
                        .FirstOrDefault(i => plan.InvestorEmail(i) == user.Email, -1);
                    return index >= 1 && user != null && user.JoinedAt >= plan.BaseDayUtc && user.JoinedAt < plan.IpoSubmitUtc &&
                           user.Role == UserRole.Investor;
                }),
                "IPO applications must belong only to the initial 600 on the start day");
            Check("ipo-applications-min-and-oversubscribed",
                applications.Count == plan.Options.InitialInvestors &&
                applications.All(a => a.SharesRequested >= plan.Options.MinApplicationShares) &&
                applications.All(a => a.AmountPaid == a.SharesRequested * ipo.PricePerShare) &&
                appliedShares == plan.TotalApplicationShares && appliedShares > ipo.TotalShares,
                $"apps={applications.Count}, requested={appliedShares}, offer={ipo.TotalShares}");
            Check("ipo-allotment-and-refunds",
                appliedShares == ipo.SharesApplied && allottedShares == ipo.TotalShares &&
                applications.All(a => a.SharesAllotted <= a.SharesRequested && a.SharesAllotted > 0 &&
                                      a.Status == IpoApplicationStatus.Allotted) &&
                actualRefund == expectedRefund,
                $"allotted={allottedShares}, refundLedger={actualRefund}, expectedRefund={expectedRefund}");
            Check("ipo-proceeds", netIpoLedger == ipo.TotalShares * ipo.PricePerShare && allocatedCost == netIpoLedger,
                $"netLedger={netIpoLedger}, expected={ipo.TotalShares * ipo.PricePerShare}");
            totals["ipoApplications"] = applications.Count;
            totals["ipoSharesRequested"] = appliedShares;
            totals["ipoSharesAllotted"] = allottedShares;
            totals["ipoProceedsNpr"] = ipo.TotalShares * ipo.PricePerShare;
            totals["ipoRefundsNpr"] = expectedRefund;
        }

        // Holdings: exactly the allotted shares exist; no free bot holdings.
        var totalHeld = holdings.Sum(h => h.Quantity);
        Check("holdings-conserved-no-bot-shares",
            stock != null && totalHeld == stock.TotalShares && holdings.All(h => h.Quantity > 0 && h.AverageBuyPrice > 0) &&
            holdings.All(h => users.Any(u => u.Id == h.UserId && u.Role == UserRole.Investor && !u.IsBot)) &&
            holdings.Count(h => h.UserId == company?.Id || h.UserId == officer?.Id) == 0,
            $"held={totalHeld}, shares={stock?.TotalShares}");

        // Orders, trade pairs, price points and daily sessions.
        if (stock != null)
        {
            var ordersById = orders.ToDictionary(o => o.Id);
            var tradePairsOk = orders.All(o => o.StockId == stock.Id && o.Quantity > 0 &&
                (o.CreatedAt.Kind == DateTimeKind.Utc || o.CreatedAt.Kind == DateTimeKind.Unspecified)) &&
                trades.Count > 0 && trades.All(t =>
                    t.StockId == stock.Id && t.Quantity > 0 && t.Price > 0 &&
                    t.TotalValue == t.Price * t.Quantity && t.BuyerId != t.SellerId &&
                    ordersById.TryGetValue(t.BuyOrderId, out var bo) && bo.Side == OrderSide.Buy && bo.UserId == t.BuyerId &&
                    ordersById.TryGetValue(t.SellOrderId, out var so) && so.Side == OrderSide.Sell && so.UserId == t.SellerId &&
                    users.Any(u => u.Id == t.BuyerId && u.Role == UserRole.Investor) &&
                    users.Any(u => u.Id == t.SellerId && u.Role == UserRole.Investor));
            Check("trade-pairs-link-orders-and-investors", tradePairsOk, "trade/order pair mismatch");

            var orderTotals = trades.GroupBy(t => t.BuyOrderId)
                .ToDictionary(g => g.Key, g => (Qty: g.Sum(t => t.Quantity), Amount: g.Sum(t => t.TotalValue)));
            var sellTotals = trades.GroupBy(t => t.SellOrderId)
                .ToDictionary(g => g.Key, g => (Qty: g.Sum(t => t.Quantity), Amount: g.Sum(t => t.TotalValue)));
            var fillsOk = true;
            var fillFailure = "";
            foreach (var o in orders)
            {
                var totalsForOrder = o.Side == OrderSide.Buy
                    ? orderTotals.GetValueOrDefault(o.Id)
                    : sellTotals.GetValueOrDefault(o.Id);
                var expectedReserved = o.Side == OrderSide.Buy && o.Status is OrderStatus.Open or OrderStatus.PartiallyFilled
                    ? o.LimitPrice * (o.Quantity - o.FilledQuantity)
                    : 0m;
                var statusOk = o.Status switch
                {
                    OrderStatus.Open => o.FilledQuantity == 0 && o.ClosedAt == null,
                    OrderStatus.PartiallyFilled => o.FilledQuantity > 0 && o.FilledQuantity < o.Quantity && o.ClosedAt == null,
                    // A market order that filled part of its size does not rest; TradingService marks it Filled.
                    OrderStatus.Filled => o.FilledQuantity > 0 && o.FilledQuantity <= o.Quantity && o.ClosedAt != null &&
                                          (o.Type == OrderType.Market || o.FilledQuantity == o.Quantity),
                    OrderStatus.Cancelled => o.FilledQuantity < o.Quantity && o.ClosedAt != null,
                    _ => false
                };
                if (!(totalsForOrder.Qty == o.FilledQuantity && totalsForOrder.Amount == o.FilledAmount &&
                      o.ReservedCash == expectedReserved && statusOk))
                {
                    fillsOk = false;
                    fillFailure = $"order {o.Id} side={o.Side} type={o.Type} status={o.Status} qty={o.Quantity} " +
                                  $"filled={o.FilledQuantity} tradeQty={totalsForOrder.Qty} filledAmt={o.FilledAmount} " +
                                  $"tradeAmt={totalsForOrder.Amount} reserved={o.ReservedCash} expectedRes={expectedReserved} " +
                                  $"closed={o.ClosedAt:o}";
                    break;
                }
            }
            Check("order-fills-reserves-and-status", fillsOk, fillFailure);

            var inSession = trades.All(t => PilotCalendar.IsWithinSession(t.TradedAt) &&
                PilotCalendar.LocalDate(t.TradedAt) >= plan.TradingMonthStart &&
                PilotCalendar.LocalDate(t.TradedAt) <= plan.TradingMonthEnd) &&
                orders.All(o => PilotCalendar.IsWithinSession(o.CreatedAt) &&
                    PilotCalendar.LocalDate(o.CreatedAt) >= plan.TradingMonthStart &&
                    PilotCalendar.LocalDate(o.CreatedAt) <= plan.TradingMonthEnd);
            Check("nepal-session-and-verified-closures", inSession,
                "order/trade outside Sunday-Thursday 11-15 NPT or on a verified closure");

            var tradeDays = trades.Select(t => PilotCalendar.LocalDate(t.TradedAt)).Distinct().OrderBy(d => d).ToList();
            Check("daily-trade-coverage", tradeDays.SequenceEqual(plan.TradingDays),
                $"missing trading days with trades: {string.Join(",", plan.TradingDays.Except(tradeDays))}");

            var orderedTrades = trades.OrderBy(t => t.TradedAt).ThenBy(t => t.Id).ToList();
            var orderedPoints = pricePoints.OrderBy(p => p.Id).ToList();
            var pointsById = pricePoints.OrderBy(p => p.Id).ToList();
            var pointsOk = pointsById.Count == trades.OrderBy(t => t.Id).Count() &&
                trades.OrderBy(t => t.Id).Zip(pointsById, (t, p) =>
                    p.StockId == stock.Id && p.Price == t.Price && p.RecordedAt == t.TradedAt).All(x => x);
            Check("price-points-from-trades", pointsOk, "price points do not mirror persisted trades");
            Check("last-trade-sets-current-price", stock.CurrentPrice == orderedTrades[^1].Price &&
                stock.PreviousClose == plan.Options.IpoPrice,
                $"current={stock.CurrentPrice}, last={orderedTrades[^1].Price}");

            using (BusinessClock.Enter(plan.VerificationClockUtc, signupBonus: false, botHoldings: false))
            {
                var candles = await new MarketService(db).GetCandlesAsync(stock.Id, 86400, plan.DaysInTradingMonth);
                var expectedCandles = orderedTrades
                    .GroupBy(t => new DateTime(t.TradedAt.Year, t.TradedAt.Month, t.TradedAt.Day, 0, 0, 0, DateTimeKind.Utc))
                    .OrderBy(g => g.Key)
                    .Select(g => new CandleView(g.Key, g.First().Price, g.Max(t => t.Price),
                        g.Min(t => t.Price), g.Last().Price, g.Sum(t => t.Quantity)))
                    .ToList();
                Check("market-service-daily-ohlcv", candles.SequenceEqual(expectedCandles),
                    $"marketCandles={candles.Count}, expected={expectedCandles.Count}");
                totals["dailyCandles"] = candles.Count;
            }

            totals["trades"] = trades.Count;
            totals["tradeVolume"] = trades.Sum(t => t.Quantity);
            totals["tradeNotionalNpr"] = trades.Sum(t => t.TotalValue);
            totals["pricePoints"] = pricePoints.Count;
            totals["openBuyReserveNpr"] = orders.Where(o => o.Side == OrderSide.Buy &&
                o.Status is OrderStatus.Open or OrderStatus.PartiallyFilled).Sum(o => o.ReservedCash);

            var orderActionStrategies = actionRows.Where(a => a.Kind == "order")
                .Select(a => System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, System.Text.Json.JsonElement>>(a.Details))
                .Where(d => d != null && d.TryGetValue("strategy", out _))
                .Select(d => d!["strategy"].GetString())
                .Where(s => !string.IsNullOrEmpty(s))
                .Distinct()
                .Count();
            Check("diverse-strategies-used", orderActionStrategies >= Math.Min(6, plan.Options.TargetInvestors),
                $"distinct order strategies={orderActionStrategies}");
        }

        // Logged seeded company/economic news.
        var plannedNewsOk = true;
        for (var dayIndex = 0; dayIndex < plan.TradingDays.Count; dayIndex++)
        {
            foreach (var item in plan.NewsForDay(dayIndex))
            {
                if (!news.Any(n => n.Headline == item.Headline && n.CreatedAt == item.AtUtc))
                {
                    plannedNewsOk = false;
                    failures.Add($"news: missing planned {item.Category} item on {plan.TradingDays[dayIndex]}");
                }
            }
        }
        if (plannedNewsOk) checks.Add("seeded-news-logged");
        Check("action-log-news-count", actionRows.Count(a => a.Kind == "news") == 2 * plan.TradingDays.Count,
            $"logged news actions={actionRows.Count(a => a.Kind == "news")}");
        Check("news-within-business-window", news.All(n => n.CreatedAt >= plan.BaseDayUtc &&
                                                        n.CreatedAt < plan.BusinessCutoffUtc),
            "news timestamp outside pilot window");

        // No prehistory and no events at/after the Feb 1 2024 Nepal-time cutoff across all business timestamps.
        var businessTimestamps = new List<DateTime>();
        businessTimestamps.AddRange(users.Select(u => u.JoinedAt));
        businessTimestamps.AddRange(deposits.Select(d => d.MadeAt));
        businessTimestamps.AddRange(ledger.Select(e => e.HappenedAt));
        businessTimestamps.AddRange(applications.Select(a => a.AppliedAt));
        businessTimestamps.AddRange(orders.Select(o => o.CreatedAt));
        businessTimestamps.AddRange(orders.Where(o => o.ClosedAt is DateTime).Select(o => o.ClosedAt!.Value));
        businessTimestamps.AddRange(trades.Select(t => t.TradedAt));
        businessTimestamps.AddRange(pricePoints.Select(p => p.RecordedAt));
        businessTimestamps.AddRange(news.Select(n => n.CreatedAt));
        businessTimestamps.AddRange(actionRows.Select(a => DateTime.SpecifyKind(a.BusinessTimeUtc, DateTimeKind.Utc)));
        businessTimestamps.Add(DateTime.SpecifyKind(checkpoint.BusinessTimeUtc, DateTimeKind.Utc));
        if (stock != null) businessTimestamps.Add(stock.ListedAt);
        if (ipo != null)
        {
            businessTimestamps.Add(ipo.SubmittedAt);
            if (ipo.ReviewedAt is DateTime reviewed) businessTimestamps.Add(reviewed);
            if (ipo.OpenedAt is DateTime opened) businessTimestamps.Add(opened);
            if (ipo.AllottedAt is DateTime allotted) businessTimestamps.Add(allotted);
        }
        Check("business-window-no-prehistory-no-future",
            businessTimestamps.Count > 0 &&
            businessTimestamps.All(t => t >= plan.BaseDayUtc && t < plan.BusinessCutoffUtc),
            $"min={businessTimestamps.Min():o}, max={businessTimestamps.Max():o}, " +
            $"window=[{plan.BaseDayUtc:o},{plan.BusinessCutoffUtc:o})");

        totals["investors"] = investors.Count;
        totals["users"] = users.Count;
        totals["deposits"] = deposits.Count;
        totals["depositsNpr"] = deposits.Sum(d => d.Amount);
        totals["ledgerEntries"] = ledger.Count;
        totals["investorCashNpr"] = investors.Sum(u => u.WalletBalance);
        totals["holdingsRows"] = holdings.Count;
        totals["holdingsShares"] = holdings.Sum(h => h.Quantity);
        totals["newsItems"] = news.Count;
        totals["actions"] = actionRows.Count;
        totals["tradingDays"] = plan.TradingDays.Count;

        if (failures.Count > 0)
            throw new PilotVerificationException(string.Join("\n", failures));
        return new PilotVerificationReport(true, checks, totals);
    }

    private static (Dictionary<int, decimal> Wallet, Dictionary<int, decimal> Reserved, List<string> Failures)
        ReplayLedger(PilotPlan plan, List<User> users, List<User> investors, User? company, User? officer,
            List<Order> orders, List<Trade> trades, List<LedgerEntry> ledger, List<Deposit> deposits,
            List<IpoApplication> applications, Ipo? ipo, Stock? stock)
    {
        var failures = new List<string>();
        var symbol = stock?.Symbol ?? PilotPlan.Symbol;
        var events = new List<CashEvent>();
        foreach (var d in deposits)
            events.Add(new CashEvent { At = d.MadeAt, Priority = 0, Tie = d.Id, Kind = "Deposit", UserId = d.UserId, Amount = d.Amount, Reference = d.ReferenceId });
        foreach (var a in applications)
            events.Add(new CashEvent { At = a.AppliedAt, Priority = 0, Tie = a.Id, Kind = "IpoApplication", UserId = a.UserId, Amount = -a.AmountPaid, Reference = $"IPO-{symbol}-{a.UserId}" });
        if (ipo?.AllottedAt is DateTime allottedAt)
        {
            foreach (var a in applications)
            {
                var refund = a.AmountPaid - a.SharesAllotted * ipo.PricePerShare;
                if (refund > 0)
                    events.Add(new CashEvent { At = allottedAt, Priority = 0, Tie = 1_000_000 + a.Id, Kind = "IpoRefund", UserId = a.UserId, Amount = refund, Reference = $"IPO-REFUND-{symbol}-{a.UserId}" });
            }
        }
        foreach (var o in orders.Where(o => o.Side == OrderSide.Buy))
        {
            events.Add(new CashEvent { At = o.CreatedAt, Priority = 1, Tie = o.Id, Kind = "PlaceBuy", UserId = o.UserId, OrderId = o.Id });
            if (o.Type == OrderType.Market && o.ClosedAt != null)
                events.Add(new CashEvent { At = o.ClosedAt.Value, Priority = 3, Tie = o.Id, Kind = "CloseMarketBuy", UserId = o.UserId, OrderId = o.Id });
            else if (o.Status == OrderStatus.Cancelled && o.ClosedAt != null)
                events.Add(new CashEvent { At = o.ClosedAt.Value, Priority = 3, Tie = o.Id, Kind = "CancelBuy", UserId = o.UserId, OrderId = o.Id });
        }
        foreach (var t in trades)
            events.Add(new CashEvent { At = t.TradedAt, Priority = 2, Tie = t.Id, Kind = "Trade", Trade = t });

        var wallet = users.ToDictionary(u => u.Id, _ => 0m);
        var reserved = new Dictionary<int, decimal>();
        var expected = users.ToDictionary(u => u.Id, _ => new List<LedgerExpectation>());
        var ordersById = orders.ToDictionary(o => o.Id);

        foreach (var ev in events.OrderBy(e => e.At).ThenBy(e => e.Priority).ThenBy(e => e.Tie))
        {
            switch (ev.Kind)
            {
                case "Deposit":
                case "IpoApplication":
                case "IpoRefund":
                    wallet[ev.UserId] += ev.Amount;
                    expected[ev.UserId].Add(new LedgerExpectation(ev.At, ev.Kind, ev.Amount, wallet[ev.UserId], ev.Reference));
                    break;
                case "PlaceBuy":
                    if (!ordersById.TryGetValue(ev.OrderId, out var placed))
                    {
                        failures.Add("ledger-replay: missing placed buy order " + ev.OrderId);
                        break;
                    }
                    var hold = placed.LimitPrice * placed.Quantity;
                    wallet[placed.UserId] -= hold;
                    reserved[placed.Id] = hold;
                    break;
                case "Trade":
                    var t = ev.Trade!;
                    if (!ordersById.TryGetValue(t.BuyOrderId, out var buy) || !ordersById.TryGetValue(t.SellOrderId, out var sell))
                    {
                        failures.Add("ledger-replay: trade references missing order");
                        break;
                    }
                    var currentReserved = reserved.GetValueOrDefault(buy.Id);
                    var buyerReserved = buy.Type == OrderType.Market
                        ? Math.Min(currentReserved, t.TotalValue)
                        : buy.LimitPrice * t.Quantity;
                    if (buyerReserved > currentReserved && buy.Type == OrderType.Limit)
                        failures.Add($"ledger-replay: order {buy.Id} reserve shorter than fill");
                    reserved[buy.Id] = Math.Max(0m, currentReserved - buyerReserved);
                    wallet[t.BuyerId] += buyerReserved - t.TotalValue;
                    wallet[t.SellerId] += t.TotalValue;
                    var reference = $"TRD-{symbol}-{t.TradedAt:HHmmssfff}";
                    expected[t.BuyerId].Add(new LedgerExpectation(t.TradedAt, "Buy", -t.TotalValue,
                        wallet[t.BuyerId] + (buy.Type == OrderType.Market ? reserved[buy.Id] : 0m), reference));
                    expected[t.SellerId].Add(new LedgerExpectation(t.TradedAt, "Sell", t.TotalValue, wallet[t.SellerId], reference));
                    break;
                case "CloseMarketBuy":
                    if (ordersById.TryGetValue(ev.OrderId, out var marketBuy))
                    {
                        wallet[marketBuy.UserId] += reserved.GetValueOrDefault(marketBuy.Id);
                        reserved[marketBuy.Id] = 0m;
                    }
                    break;
                case "CancelBuy":
                    if (ordersById.TryGetValue(ev.OrderId, out var cancelled))
                    {
                        var refund = cancelled.LimitPrice * (cancelled.Quantity - cancelled.FilledQuantity);
                        wallet[cancelled.UserId] += refund;
                        reserved[cancelled.Id] = Math.Max(0m, reserved.GetValueOrDefault(cancelled.Id) - refund);
                    }
                    break;
            }
        }

        foreach (var user in users)
        {
            var actual = ledger.Where(l => l.UserId == user.Id).OrderBy(l => l.HappenedAt).ThenBy(l => l.Id).ToList();
            var want = expected[user.Id];
            if (actual.Count != want.Count)
            {
                failures.Add($"ledger-replay: user {user.Email} expected {want.Count} rows, got {actual.Count}");
                continue;
            }
            for (var i = 0; i < want.Count; i++)
            {
                var a = actual[i];
                var w = want[i];
                if (a.HappenedAt != w.At || a.Type != w.Type || a.Amount != w.Amount ||
                    a.BalanceAfter != w.BalanceAfter || a.ReferenceId != w.Reference || string.IsNullOrWhiteSpace(a.Description))
                {
                    failures.Add($"ledger-replay: user {user.Email} row {i} mismatch " +
                                 $"(want {w.Type} {w.Amount} bal {w.BalanceAfter} {w.Reference}; " +
                                 $"got {a.Type} {a.Amount} bal {a.BalanceAfter} {a.ReferenceId})");
                    break;
                }
            }
            if (wallet[user.Id] != user.WalletBalance)
                failures.Add($"ledger-replay: user {user.Email} wallet {user.WalletBalance} != replay {wallet[user.Id]}");
        }
        foreach (var order in orders.Where(o => o.Side == OrderSide.Buy))
        {
            var expectedReserved = order.Status is OrderStatus.Open or OrderStatus.PartiallyFilled
                ? order.LimitPrice * (order.Quantity - order.FilledQuantity)
                : 0m;
            if (reserved.GetValueOrDefault(order.Id) != expectedReserved || order.ReservedCash != expectedReserved)
                failures.Add($"ledger-replay: order {order.Id} reserve mismatch " +
                             $"(replay {reserved.GetValueOrDefault(order.Id)}, persisted {order.ReservedCash}, expected {expectedReserved})");
        }
        return (wallet, reserved, failures);
    }
}
