using StockExchange.HgenPilot;

internal static class CalendarPlanTests
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    internal static Task RunAsync()
    {
        // Evidence for January 2024 NEPSE:
        // Jan 1 2024 (Mon) traded (Himalayan Times/Khabarhub closing reports), Jan 11 2024 (Thu) traded
        // (Himalayan Times closing report), Jan 15 2024 (Mon) closed for Maghe Sankranti (ShareSansar NEPSE
        // closure notice), Jan 30 2024 (Tue) traded despite Martyrs' Day (OnlineKhabar closing report).
        // Jan 12 2024 was a Friday (regular Sun-Thu session did not trade Fridays in 2024).
        var jan1 = new DateOnly(2024, 1, 1);
        var jan31 = new DateOnly(2024, 1, 31);
        var days = PilotCalendar.TradingDays(jan1, jan31);
        Check(days.Count == 22, $"January 2024 has 22 Sun-Thu trading days excluding only Maghe Sankranti, got {days.Count}");
        Check(days.Contains(new DateOnly(2024, 1, 1)), "Jan 1 2024 traded");
        Check(days.Contains(new DateOnly(2024, 1, 11)), "Jan 11 2024 traded (not a closure)");
        Check(days.Contains(new DateOnly(2024, 1, 30)), "Jan 30 2024 traded");
        Check(!days.Contains(new DateOnly(2024, 1, 15)), "Jan 15 2024 Maghe Sankranti closure excluded");
        Check(!days.Contains(new DateOnly(2024, 1, 5)) && !days.Contains(new DateOnly(2024, 1, 6)) &&
              !days.Contains(new DateOnly(2024, 1, 12)),
            "Friday and Saturday are not regular trading days");
        Check(PilotCalendar.VerifiedClosures.Count == 1 &&
              PilotCalendar.VerifiedClosures.ContainsKey(new DateOnly(2024, 1, 15)) &&
              !PilotCalendar.VerifiedClosures.ContainsKey(new DateOnly(2024, 1, 1)) &&
              !PilotCalendar.VerifiedClosures.ContainsKey(new DateOnly(2024, 1, 11)) &&
              !PilotCalendar.VerifiedClosures.ContainsKey(new DateOnly(2024, 1, 30)),
            "only evidence-verified Jan 15 closure; no invented closures");
        Check(PilotCalendar.IsTradingDay(new DateOnly(2024, 1, 4)) &&
              PilotCalendar.IsTradingDay(new DateOnly(2024, 1, 11)),
            "Thursday open including Jan 11");

        var start = PilotCalendar.SessionStartUtc(new DateOnly(2024, 1, 1));
        var end = PilotCalendar.SessionEndUtc(new DateOnly(2024, 1, 1));
        Check(start == new DateTime(2024, 1, 1, 5, 15, 0, DateTimeKind.Utc), "11:00 NPT is 05:15 UTC");
        Check(end == new DateTime(2024, 1, 1, 9, 15, 0, DateTimeKind.Utc), "15:00 NPT is 09:15 UTC");
        Check(PilotCalendar.LocalDate(start) == new DateOnly(2024, 1, 1) &&
              PilotCalendar.LocalTime(start) == new TimeOnly(11, 0), "NPT local conversion round-trips");
        Check(PilotCalendar.IsWithinSession(start) && PilotCalendar.IsWithinSession(end) &&
              !PilotCalendar.IsWithinSession(start.AddMinutes(-1)),
            "session boundaries inclusive at 11:00/15:00 NPT");

        // Production plan metadata without executing it.
        Check(PilotPlan.DefaultBaseDate == new DateOnly(2023, 12, 19), "fixed default base date");
        Check(PilotPlan.PlanVersion == "hgen-pilot-v3", "plan version bumped for Feb 1 2024 cutoff");
        var options = new PilotPlanOptions(PilotPlan.DefaultBaseDate);
        var plan = new PilotPlan(options);
        var cutoffUtc = new DateTime(2024, 1, 31, 18, 15, 0, DateTimeKind.Utc); // 2024-02-01 00:00 NPT
        Check(plan.BaseDayUtc == new DateTime(2023, 12, 19, 0, 0, 0, DateTimeKind.Utc), "pilot starts Dec 19 2023 UTC");
        Check(plan.RegistrationStartUtc == plan.BaseDayUtc, "no prehistory before pilot start");
        Check(plan.HorizonUtc == new DateTime(2026, 12, 19, 0, 0, 0, DateTimeKind.Utc),
            "three-year horizon retained only as gradual-entrant schedule divisor");
        Check(plan.TradingMonthStart == new DateOnly(2024, 1, 1) &&
              plan.TradingMonthEnd == new DateOnly(2024, 1, 31),
            "trading month is first full month after start");
        Check(plan.TradingDays.Count == 22, "plan uses verified January 2024 calendar");
        Check(plan.Options.InitialInvestors == 600 && plan.Options.TargetInvestors == 1000 &&
              plan.Options.IpoTotalShares == 20000 && plan.Options.IpoPrice == 100m &&
              plan.Options.MinApplicationShares == 10,
            "approved HGEN plan parameters");
        Check(PilotPlan.CompanyEmail == "hgen.company@pilot.invalid" &&
              plan.InvestorEmail(1) == "investor0001@hgen.pilot.invalid",
            "pilot-only identities");

        // Initial Dec 19 cohort only: company, officer, 600 investors + initial deposits, then IPO.
        var initial = plan.InitialEvents;
        var initialInvestorRegs = initial.Where(e => e.Kind == "register" && e.Role == "Investor").ToList();
        Check(initialInvestorRegs.Count == 600, "pilot starts with only 600 investors");
        Check(initial.All(e => e.AtUtc >= plan.BaseDayUtc && e.AtUtc < plan.IpoSubmitUtc),
            "initial cohort and deposits happen on Dec 19 2023 before IPO");
        Check(initial.Count(e => e.Kind == "register" && e.Role == "Company") == 1 &&
              initial.Count(e => e.Kind == "register" && e.Role == "Officer") == 1,
            "company and officer register upfront");

        var registrations = plan.RegistrationEvents;
        var investorRegs = registrations.Where(e => e.Kind == "register" && e.Role == "Investor").ToList();
        Check(investorRegs.Count == 616,
            $"three-year divisor plus Feb 1 2024 cutoff leaves 600 initial + 16 gradual = 616 investors, got {investorRegs.Count}");
        Check(investorRegs.Count < plan.Options.TargetInvestors && investorRegs.Count < 1000,
            "must stop at roughly 610 accounts, not 1000 target investors");
        var upfront = investorRegs.Where(e => e.InvestorIndex <= 600).ToList();
        var gradual = investorRegs.Where(e => e.InvestorIndex > 600).ToList();
        Check(upfront.Count == 600 && upfront.All(e => e.AtUtc >= plan.BaseDayUtc && e.AtUtc < plan.BaseDayUtc.AddDays(1)),
            "600 investors register on the Dec 19 2023 start day");
        Check(gradual.Count == 16 &&
              gradual.Min(e => e.AtUtc) > plan.BaseDayUtc &&
              gradual.Max(e => e.AtUtc) < cutoffUtc,
            "16 gradual entrants fit before Feb 1 2024 Nepal cutoff using the three-year divisor");
        Check(gradual.All(e => PilotCalendar.LocalDate(e.AtUtc) < new DateOnly(2024, 2, 1)),
            "gradual entrants stop before Feb 1 2024 Nepal local date");
        Check(gradual.Any(e => e.AtUtc >= new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc) &&
                              e.AtUtc < cutoffUtc),
            "some NEW registrations occur during January 2024 trading month");
        var initialDeposits = registrations.Where(e => e.Kind == "deposit" && e.DepositOrdinal == 0).ToList();
        var periodicDeposits = registrations.Where(e => e.Kind == "deposit" && e.DepositOrdinal > 0).ToList();
        Check(initialDeposits.Count == 616 && initialDeposits.All(e => e.Amount >= 100000m),
            "every registered investor gets an initial varied bank deposit");
        Check(initialDeposits.Where(e => e.InvestorIndex <= 600).All(e => e.AtUtc >= plan.BaseDayUtc && e.AtUtc < plan.IpoSubmitUtc),
            "upfront initial deposits occur before the IPO");
        Check(initialDeposits.Where(e => e.InvestorIndex > 600).All(e => e.AtUtc > plan.BaseDayUtc && e.AtUtc < cutoffUtc),
            "gradual initial deposits occur after start and before cutoff");
        Check(periodicDeposits.Count > 100 && periodicDeposits.Count < 1000 &&
              initialDeposits.Select(e => e.Amount).Distinct().Count() > 20 &&
              periodicDeposits.Select(e => e.Amount).Distinct().Count() > 20,
            $"deposits are varied and recurring within the one-month window (periodic={periodicDeposits.Count})");
        Check(periodicDeposits.All(e => e.AtUtc >= plan.BaseDayUtc && e.AtUtc < cutoffUtc),
            "no periodic deposit at/after Feb 1 2024 Nepal cutoff");
        Check(periodicDeposits.Any(e => e.AtUtc >= new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc) &&
                                       e.AtUtc < cutoffUtc),
            "recurring deposits occur during January 2024 trading month");
        Check(registrations.All(e => e.AtUtc >= plan.BaseDayUtc && e.AtUtc < cutoffUtc),
            "no registration/deposit prehistory or events at/after Feb 1 2024 Nepal cutoff");
        Check(registrations.Zip(registrations.Skip(1), (a, b) => a.AtUtc < b.AtUtc).All(x => x),
            "registration and recurring deposits are in strict chronological order");
        Check(registrations.Select(e => e.Key).Distinct().Count() == registrations.Count,
            "registration event keys unique");

        // Timeline merges cutoff-truncated gradual registration/deposits, deposits and trading days chronologically.
        var timeline = plan.TimelineEvents;
        Check(timeline.Count > 0 && timeline.All(e => e.AtUtc >= plan.BaseDayUtc && e.AtUtc < cutoffUtc),
            "timeline has no prehistory or events at/after Feb 1 2024 Nepal cutoff");
        Check(timeline.All(e => PilotCalendar.LocalDate(e.AtUtc) < new DateOnly(2024, 2, 1)),
            "every timeline event is before Feb 1 2024 Nepal local date");
        Check(timeline.Count(e => e.Kind == "register") == 16,
            "timeline contains only the 16 gradual entrants that fit before cutoff; no later registration batches");
        Check(timeline.Zip(timeline.Skip(1), (a, b) => a.AtUtc < b.AtUtc).All(x => x),
            "timeline events are strictly chronological");
        var tradingMarkers = timeline.Where(e => e.Kind == "trading").ToList();
        Check(tradingMarkers.Count == plan.TradingDays.Count &&
              tradingMarkers.Select(e => e.TradingDayIndex!.Value).SequenceEqual(Enumerable.Range(0, plan.TradingDays.Count)),
            "one timeline trading marker per January 2024 trading day");
        Check(timeline.Where(e => e.Kind != "trading").All(e => e.AtUtc.TimeOfDay < TimeSpan.FromHours(4)),
            "timeline registration/deposits happen before 04:00 UTC so they sort before Nepal session news/orders");
        Check(plan.TimelineBatches.SelectMany(b => b).SequenceEqual(timeline),
            "timeline batches preserve the full chronological stream");
        Check(plan.TimelineBatches.SelectMany(b => b).All(e => e.AtUtc < cutoffUtc),
            "no later timeline batch contains events at/after cutoff");
        Check(plan.TimelineBatches.Where(b => b.Any(e => e.Kind == "trading")).All(b => b.Count == 1),
            "trading days are dedicated atomic batches");
        Check(plan.TimelineBatches.All(b => b.Count <= PilotPlan.TimelineBatchSize), "small sequential timeline batches");

        Check(plan.StrategyCounts.Count == 6 && plan.StrategyCounts.Values.All(v => v > 0),
            "all six seeded strategies represented");
        Check(plan.ApplicationBatchCount == (600 + PilotPlan.ApplicationBatchSize - 1) / PilotPlan.ApplicationBatchSize,
            "IPO only processes the initial 600 applications");
        Check(Enumerable.Range(1, 600).All(i => plan.ApplicationShares(i) >= 10) &&
              plan.TotalApplicationShares == Enumerable.Range(1, 600).Sum(plan.ApplicationShares) &&
              plan.TotalApplicationShares > 20000,
            "initial 600 IPO applications respect min 10 and oversubscribe 20,000 shares");
        Check(plan.OrdersPerDay is >= 8 and <= 80, "orders are small sequential batches");
        Check(plan.VerificationClockUtc < cutoffUtc &&
              PilotCalendar.LocalDate(plan.VerificationClockUtc) == new DateOnly(2024, 1, 31),
            "candle verification clock stays before Feb 1 2024 Nepal cutoff on Jan 31");

        var dayNews = plan.NewsForDay(0);
        Check(dayNews.Count == 2 && dayNews.Any(n => n.Category == "Company") &&
              dayNews.Any(n => n.Category == "Economic") &&
              dayNews.All(n => n.Sentiment is >= -1m and <= 1m),
            "each trading day has seeded company and economic news");
        Check(dayNews.SequenceEqual(plan.NewsForDay(0)), "news generation is deterministic");
        Check(dayNews.Select(n => n.Headline).Distinct().Count() == 2, "company/economic headlines distinct");

        var momentum = Enumerable.Range(1, 1000).Select(plan.ProfileFor)
            .First(p => p.Strategy == PilotStrategyKind.Momentum);
        var positive = new StrategyContext(100m, 100m, 0.8m, 0m, 100, 500000m, false);
        var negative = new StrategyContext(100m, 100m, -0.8m, 0m, 100, 500000m, false);
        var buy = PilotStrategy.Decide(momentum, positive, PilotRandom.For(1, "news-buy"));
        var sell = PilotStrategy.Decide(momentum, negative, PilotRandom.For(1, "news-sell"));
        Check(buy is { Side: "Buy" } && sell is { Side: "Sell" }, "positive/negative news changes order side");

        // Small test plan is valid, starts with 8 and still oversubscribes its scaled IPO; the three-year
        // divisor places its scaled gradual entrants after the cutoff so none register before Feb 1 2024 NPT.
        var small = new PilotPlan(new PilotPlanOptions(new DateOnly(2023, 12, 19), 20240101, 8, 12, 200, 100m, 10));
        Check(small.InitialEvents.Count(e => e.Kind == "register" && e.Role == "Investor") == 8,
            "small plan starts with only initial investors");
        Check(small.RegistrationEvents.Count(e => e.Kind == "register" && e.Role == "Investor") == 8,
            "small plan stops before cutoff with no gradual entrant registered");
        Check(small.RegistrationEvents.All(e => e.AtUtc < cutoffUtc),
            "small plan registration/deposit events all stop before cutoff");
        Check(small.TotalApplicationShares > 200, "small plan also oversubscribes its IPO");
        Check(!small.TimelineEvents.Any(e => e.Kind == "register"),
            "small plan gradual entrants are scheduled after cutoff and not batched");
        Check(small.TimelineEvents.All(e => e.AtUtc < cutoffUtc) &&
              small.TimelineBatches.SelectMany(b => b).All(e => e.AtUtc < cutoffUtc),
            "small plan timeline and batches have no events at/after cutoff");

        Check(plan.PlanHash == new PilotPlan(options).PlanHash, "plan hash stable");
        Check(plan.PlanHash != small.PlanHash, "plan hash distinguishes plan options");
        Console.WriteLine($"PASS: verified Jan 2024 calendar, Feb 1 NPT cutoff, 616 investors, small plan; planVersion={plan.PlanVersionValue} planHash={plan.PlanHash}");
        return Task.CompletedTask;
    }
}
