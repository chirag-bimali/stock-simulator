using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace StockExchange.HgenPilot;

/// <summary>
/// Deterministic HGEN pilot plan. There is no prehistory: the pilot starts on 2023-12-19 UTC
/// with company, officer and 600 investors, runs the IPO for those 600, trades the first full
/// month (January 2024), and registers a few gradual entrants before the hard cutoff of
/// 2024-02-01 00:00 Nepal time (2024-01-31 18:15 UTC). The three-year span is retained only as
/// the divisor for gradual-entrant spacing, never as a business-event horizon.
/// </summary>
public sealed class PilotPlan
{
    public const string PlanVersion = "hgen-pilot-v3";
    public static readonly DateOnly DefaultBaseDate = new(2023, 12, 19);
    public static readonly DateOnly BusinessCutoffLocalDate = new(2024, 2, 1);
    public const string CompanyName = "Himalayan Green Energy";
    public const string Symbol = "HGEN";
    public const string Sector = "Energy";
    public const string Description = "Himalayan Green Energy develops community hydropower and solar hybrid projects in Nepal.";
    public const string CompanyEmail = "hgen.company@pilot.invalid";
    public const string OfficerEmail = "hgen.officer@pilot.invalid";
    public const string ContactPhone = "+977-01-5550000";
    public const string PilotPassword = "HGEN-pilot-local";
    public const int RegistrationBatchSize = 20;
    public const int ApplicationBatchSize = 25;
    public const int TimelineBatchSize = 20;

    private static readonly (string Headline, decimal Sentiment)[] CompanyNews =
    {
        ("HGEN commissions a 12 MW micro-hydro plant in Kaski", 0.60m),
        ("HGEN signs a 25-year PPA with Nepal Electricity Authority", 0.50m),
        ("HGEN completes grid connection for its Taplejung project", 0.45m),
        ("HGEN expands its solar-hybrid pilot in the Terai", 0.35m),
        ("Planned maintenance trims HGEN quarterly generation", -0.40m),
        ("HGEN reviews bond coupon as financing costs rise", -0.30m),
        ("HGEN delays one turbine delivery due to road repairs", -0.25m),
        ("HGEN publishes audited generation and safety report", 0.15m)
    };

    private static readonly (string Headline, decimal Sentiment)[] EconomicNews =
    {
        ("Nepal Rastra Bank keeps its policy rate unchanged", 0.05m),
        ("Hydropower exports rise on stronger regional demand", 0.40m),
        ("NEPSE energy index posts broad gains", 0.30m),
        ("Fuel import costs ease, supporting industrial margins", 0.15m),
        ("Monsoon delays national grid maintenance", -0.20m),
        ("NEA arrears to producers widen in the quarter", -0.35m),
        ("Deposit rates edge higher across commercial banks", -0.10m),
        ("Power-sector credit growth stays stable, says NRB", 0.10m)
    };

    private readonly InvestorProfile[] _profiles;
    private readonly long[] _applicationShares;
    private readonly Dictionary<PilotStrategyKind, int> _strategyCounts = new();

    public PilotPlanOptions Options { get; }
    public string PlanVersionValue => PlanVersion;
    public string PlanHash { get; }
    public DateTime RegistrationStartUtc { get; }
    public DateTime BaseDayUtc { get; }
    /// <summary>2024-02-01 00:00 NPT in UTC: hard upper bound for every business event.</summary>
    public DateTime BusinessCutoffUtc { get; }
    /// <summary>Three-year span retained only as the divisor for gradual-entrant spacing.</summary>
    public DateTime HorizonUtc { get; }
    public DateOnly TradingMonthStart { get; }
    public DateOnly TradingMonthEnd { get; }
    public IReadOnlyList<DateOnly> TradingDays { get; }
    public DateTime IpoSubmitUtc { get; }
    public DateTime IpoApproveUtc { get; }
    public DateTime IpoApplyStartUtc { get; }
    public DateTime IpoAllotUtc { get; }
    public DateTime VerificationClockUtc { get; }
    public IReadOnlyList<RegistrationEvent> InitialEvents { get; }
    public IReadOnlyList<TimelineEvent> TimelineEvents { get; }
    public IReadOnlyList<IReadOnlyList<TimelineEvent>> TimelineBatches { get; }
    public IReadOnlyList<RegistrationEvent> RegistrationEvents { get; }
    public IReadOnlyDictionary<PilotStrategyKind, int> StrategyCounts => _strategyCounts;
    public int OrdersPerDay { get; }
    public long TotalApplicationShares { get; }
    public int InitialBatchCount => (InitialEvents.Count + RegistrationBatchSize - 1) / RegistrationBatchSize;
    public int ApplicationBatchCount => (Options.InitialInvestors + ApplicationBatchSize - 1) / ApplicationBatchSize;
    public int TimelineBatchCount => TimelineBatches.Count;
    public int DaysInTradingMonth => DateTime.DaysInMonth(TradingMonthStart.Year, TradingMonthStart.Month);

    public PilotPlan(PilotPlanOptions options)
    {
        if (options.TargetInvestors < 1) throw new ArgumentException("At least one investor is required.");
        if (options.InitialInvestors < 1 || options.InitialInvestors > options.TargetInvestors)
            throw new ArgumentException("Initial investors must be between one and target investors.");
        if (options.MinApplicationShares < 1) throw new ArgumentException("Minimum application shares must be positive.");
        if (options.IpoTotalShares < 1 || options.IpoPrice <= 0) throw new ArgumentException("IPO terms must be positive.");
        Options = options;

        BaseDayUtc = UtcDate(options.BaseDate);
        RegistrationStartUtc = BaseDayUtc; // no prehistory
        BusinessCutoffUtc = PilotCalendar.LocalToUtc(BusinessCutoffLocalDate, TimeOnly.MinValue);
        HorizonUtc = BaseDayUtc.AddYears(3); // schedule divisor only; no events may reach it
        var nextMonth = new DateOnly(options.BaseDate.Year, options.BaseDate.Month, 1).AddMonths(1);
        TradingMonthStart = nextMonth;
        TradingMonthEnd = nextMonth.AddMonths(1).AddDays(-1);
        TradingDays = PilotCalendar.TradingDays(TradingMonthStart, TradingMonthEnd);

        // Upfront cohort and IPO all happen on the start day, after initial registrations/deposits.
        IpoSubmitUtc = BaseDayUtc.AddHours(6);
        IpoApproveUtc = BaseDayUtc.AddHours(6).AddMinutes(5);
        IpoApplyStartUtc = BaseDayUtc.AddHours(7);
        IpoAllotUtc = BaseDayUtc.AddHours(8);
        VerificationClockUtc = BusinessCutoffUtc.AddMinutes(-1);

        _profiles = new InvestorProfile[options.TargetInvestors + 1];
        _strategyCounts = Enum.GetValues<PilotStrategyKind>().ToDictionary(k => k, _ => 0);
        for (var i = 1; i <= options.TargetInvestors; i++)
        {
            var profile = BuildProfile(i);
            _profiles[i] = profile;
            _strategyCounts[profile.Strategy]++;
        }

        _applicationShares = new long[options.TargetInvestors + 1];
        long requested = 0;
        for (var i = 1; i <= options.TargetInvestors; i++)
        {
            var rng = PilotRandom.For(options.Seed, $"ipo-shares:{i}");
            _applicationShares[i] = options.MinApplicationShares + rng.NextInt(0, 90);
        }
        for (var i = 1; i <= options.InitialInvestors; i++)
            requested += _applicationShares[i];
        TotalApplicationShares = requested;
        if (requested <= options.IpoTotalShares)
            throw new InvalidOperationException("Initial cohort must oversubscribe the IPO to exercise proportional allotment and refunds.");

        OrdersPerDay = Math.Clamp(options.TargetInvestors + 4, 16, 80);
        BuildEvents(out var initialEvents, out var timelineEvents, out var timelineBatches, out var registrationEvents);
        InitialEvents = initialEvents;
        TimelineEvents = timelineEvents;
        TimelineBatches = timelineBatches;
        RegistrationEvents = registrationEvents;

        var hashInput = string.Join("|",
            PlanVersion,
            PilotCalendar.ClosuresVersion,
            BusinessCutoffLocalDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            options.BaseDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            options.Seed.ToString(CultureInfo.InvariantCulture),
            options.InitialInvestors.ToString(CultureInfo.InvariantCulture),
            options.TargetInvestors.ToString(CultureInfo.InvariantCulture),
            options.IpoTotalShares.ToString(CultureInfo.InvariantCulture),
            options.IpoPrice.ToString(CultureInfo.InvariantCulture),
            options.MinApplicationShares.ToString(CultureInfo.InvariantCulture));
        PlanHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(hashInput))).ToLowerInvariant();
    }

    private static DateTime UtcDate(DateOnly date) =>
        DateTime.SpecifyKind(date.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc);

    private InvestorProfile BuildProfile(int index)
    {
        // Guarantee coverage of all strategies even in small test plans; remaining entries are seeded.
        if (index <= 6)
        {
            var rngSeed = PilotRandom.For(Options.Seed, $"profile:{index}");
            return new InvestorProfile(index, (PilotStrategyKind)(index - 1), 1 + rngSeed.NextInt(0, 4), 1 + rngSeed.NextInt(0, 5));
        }

        var rng = PilotRandom.For(Options.Seed, $"profile:{index}");
        var pick = rng.NextInt(0, 100);
        var strategy = pick switch
        {
            < 22 => PilotStrategyKind.Value,
            < 42 => PilotStrategyKind.Momentum,
            < 60 => PilotStrategyKind.Contrarian,
            < 80 => PilotStrategyKind.Noise,
            < 90 => PilotStrategyKind.LongTerm,
            _ => PilotStrategyKind.Liquidity
        };
        return new InvestorProfile(index, strategy, 1 + rng.NextInt(0, 4), 1 + rng.NextInt(0, 5));
    }

    public InvestorProfile ProfileFor(int index) => _profiles[index];

    public long ApplicationShares(int index) => _applicationShares[index];

    public string InvestorEmail(int index) => FormattableString.Invariant($"investor{index:0000}@hgen.pilot.invalid");

    public string InvestorFullName(int index) => FormattableString.Invariant($"HGEN Investor {index:0000}");

    private sealed record SeedEvent(
        string Key, DateTime AtUtc, string Kind, string Email, string FullName, string Role,
        int InvestorIndex, decimal Amount, int DepositOrdinal, string? Strategy, int? TradingDayIndex);

    private void BuildEvents(out List<RegistrationEvent> initialEvents,
        out List<TimelineEvent> timelineEvents,
        out List<IReadOnlyList<TimelineEvent>> timelineBatches,
        out List<RegistrationEvent> registrationEvents)
    {
        var baseDay = BaseDayUtc;
        var baseDayEnd = baseDay.AddDays(1);
        var seeds = new List<SeedEvent>();

        void Add(string key, DateTime at, string kind, string email, string fullName, string role,
            int investorIndex, decimal amount = 0m, int depositOrdinal = 0, string? strategy = null) =>
            seeds.Add(new SeedEvent(key, at, kind, email, fullName, role, investorIndex, amount, depositOrdinal, strategy, null));

        Add("register:company", baseDay.AddMinutes(1), "register", CompanyEmail, $"{CompanyName} (Pilot Company)", "Company", 0);
        Add("register:officer", baseDay.AddMinutes(2), "register", OfficerEmail, "HGEN Pilot Officer", "Officer", 0);

        var totalDays = (HorizonUtc.Date - BaseDayUtc.Date).Days; // 2023-12-19 -> 2026-12-19 = 1096
        var gradualCount = Options.TargetInvestors - Options.InitialInvestors;
        for (var i = 1; i <= Options.TargetInvestors; i++)
        {
            DateTime nominal;
            if (i <= Options.InitialInvestors)
            {
                // All 600 start-day registrations/deposits fit before the 06:00 UTC IPO submit.
                nominal = baseDay.AddMinutes(10).AddSeconds((i - 1) * 15);
            }
            else
            {
                var j = i - Options.InitialInvestors - 1;
                // Spread over start+1 day .. horizon-1 day, always before 02:30 UTC.
                var dayOffset = 1 + (long)(totalDays - 1) * (2L * j + 1) / (2L * gradualCount);
                var jitter = PilotRandom.For(Options.Seed, $"gradual-jitter:{i}").NextInt(0, 5400);
                nominal = baseDay.AddDays(dayOffset).AddHours(1).AddSeconds(jitter);
            }
            var profile = _profiles[i];
            var email = InvestorEmail(i);
            Add(FormattableString.Invariant($"register:investor:{i:0000}"), nominal, "register", email,
                InvestorFullName(i), "Investor", i, strategy: profile.Strategy.ToString());

            var depositRng = PilotRandom.For(Options.Seed, $"initial-deposit:{i}");
            var initialAmount = 100_000m + depositRng.NextInt(0, 500) * 1000m;
            Add(FormattableString.Invariant($"deposit:investor:{i:0000}:000"),
                nominal.AddMinutes(i <= Options.InitialInvestors ? 30 : 20), "deposit", email, "", "", i, initialAmount, 0);

            var periodicRng = PilotRandom.For(Options.Seed, $"periodic-profile:{i}");
            for (var k = 1; ; k++)
            {
                var at = nominal.AddMonths(k * profile.CadenceMonths);
                if (at >= BusinessCutoffUtc) break;
                var amount = 5_000m + periodicRng.NextInt(0, 45) * 500m;
                Add(FormattableString.Invariant($"deposit:investor:{i:0000}:{k:000}"),
                    at, "deposit", email, "", "", i, amount, k);
            }
        }

        // Trading markers sit at 10:30 NPT (04:45 UTC) on each Jan 2024 trading day, after all
        // same-day registration/deposit events (which are constrained before 04:00 UTC).
        for (var dayIndex = 0; dayIndex < TradingDays.Count; dayIndex++)
        {
            var news = NewsForDay(dayIndex);
            seeds.Add(new SeedEvent(FormattableString.Invariant($"trading:{TradingDays[dayIndex]:yyyy-MM-dd}"),
                news[0].AtUtc, "trading", "", "", "", 0, 0m, 0, null, dayIndex));
        }

        var initialSeeds = seeds
            .Where(s => s.AtUtc < baseDayEnd &&
                        (s.InvestorIndex <= Options.InitialInvestors || (s.Kind == "register" && s.InvestorIndex == 0)))
            .OrderBy(s => s.AtUtc).ThenBy(s => s.Key, StringComparer.Ordinal).ToList();
        var initial = Normalize(initialSeeds);
        initialEvents = initial.Select(s => new RegistrationEvent(s.Key, s.AtUtc, s.Kind, s.Email, s.FullName,
            s.Role, s.InvestorIndex, s.Amount, s.DepositOrdinal, s.Strategy)).ToList();
        if (initialEvents.Count == 0 || initialEvents.Any(e => e.AtUtc >= IpoSubmitUtc))
            throw new InvalidOperationException("Initial day events must complete before the IPO.");

        var timelineSeeds = seeds
            .Where(s => (s.Kind == "trading" || s.AtUtc >= baseDayEnd || (s.Kind == "deposit" && s.DepositOrdinal > 0)) &&
                        s.AtUtc < BusinessCutoffUtc)
            .OrderBy(s => s.AtUtc).ThenBy(s => s.Key, StringComparer.Ordinal).ToList();
        var timeline = Normalize(timelineSeeds);
        if (timeline.Any(e => e.AtUtc < IpoAllotUtc || e.AtUtc >= BusinessCutoffUtc))
            throw new InvalidOperationException("Timeline event outside post-IPO/no-prehistory/cutoff window.");
        if (timeline.Any(e => (e.Kind == "register" || e.Kind == "deposit") && e.AtUtc.TimeOfDay >= TimeSpan.FromHours(4)))
            throw new InvalidOperationException("Registration/deposit event collides with trading session ordering.");

        timelineEvents = timeline.Select(s => new TimelineEvent(s.Key, s.AtUtc, s.Kind, s.TradingDayIndex,
            s.Email, s.FullName, s.Role, s.InvestorIndex, s.Amount, s.DepositOrdinal, s.Strategy)).ToList();
        timelineBatches = BuildTimelineBatches(timelineEvents);
        registrationEvents = initialEvents.Concat(timelineEvents
                .Where(e => e.Kind is "register" or "deposit")
                .Select(e => new RegistrationEvent(e.Key, e.AtUtc, e.Kind, e.Email, e.FullName, e.Role,
                    e.InvestorIndex, e.Amount, e.DepositOrdinal, e.Strategy)))
            .OrderBy(e => e.AtUtc).ThenBy(e => e.Key, StringComparer.Ordinal).ToList();
    }

    private static List<SeedEvent> Normalize(List<SeedEvent> sorted)
    {
        var result = new List<SeedEvent>(sorted.Count);
        var previous = DateTime.MinValue;
        foreach (var seed in sorted)
        {
            var at = seed.AtUtc;
            if (at <= previous) at = previous.AddSeconds(1);
            previous = at;
            result.Add(seed with { AtUtc = at });
        }
        return result;
    }

    private static List<IReadOnlyList<TimelineEvent>> BuildTimelineBatches(List<TimelineEvent> events)
    {
        var batches = new List<IReadOnlyList<TimelineEvent>>();
        var current = new List<TimelineEvent>();
        foreach (var ev in events)
        {
            if (ev.Kind == "trading")
            {
                if (current.Count > 0)
                {
                    batches.Add(current);
                    current = new List<TimelineEvent>();
                }
                batches.Add(new[] { ev });
                continue;
            }
            current.Add(ev);
            if (current.Count >= TimelineBatchSize)
            {
                batches.Add(current);
                current = new List<TimelineEvent>();
            }
        }
        if (current.Count > 0) batches.Add(current);
        return batches;
    }

    public IReadOnlyList<NewsPlanItem> NewsForDay(int dayIndex)
    {
        var day = TradingDays[dayIndex];
        var rngCompany = PilotRandom.For(Options.Seed, $"news-company:{dayIndex}");
        var rngEconomic = PilotRandom.For(Options.Seed, $"news-economic:{dayIndex}");
        var company = CompanyNews[rngCompany.NextInt(0, CompanyNews.Length)];
        var economic = EconomicNews[rngEconomic.NextInt(0, EconomicNews.Length)];
        var dateKey = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return new[]
        {
            new NewsPlanItem(FormattableString.Invariant($"news:{dateKey}:company"),
                PilotCalendar.LocalToUtc(day, new TimeOnly(10, 30)), "Company", company.Headline, company.Sentiment),
            new NewsPlanItem(FormattableString.Invariant($"news:{dateKey}:economic"),
                PilotCalendar.LocalToUtc(day, new TimeOnly(10, 40)), "Economic", economic.Headline, economic.Sentiment)
        };
    }

    public DateTime OrderTimeUtc(int dayIndex, int slot, int slotsPerDay)
    {
        var day = TradingDays[dayIndex];
        var start = PilotCalendar.SessionStartUtc(day);
        var end = PilotCalendar.SessionEndUtc(day);
        var totalSeconds = (long)(end - start).TotalSeconds;
        var seconds = totalSeconds * (slot + 1L) / (slotsPerDay + 1L);
        return start.AddSeconds(seconds);
    }
}
