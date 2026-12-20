namespace StockExchange.HgenPilot;

public enum PilotStrategyKind
{
    Value = 0,
    Momentum = 1,
    Contrarian = 2,
    Noise = 3,
    LongTerm = 4,
    Liquidity = 5
}

public sealed record PilotPlanOptions(
    DateOnly BaseDate,
    int Seed = 20240101,
    int InitialInvestors = 600,
    int TargetInvestors = 1000,
    long IpoTotalShares = 20000,
    decimal IpoPrice = 100m,
    long MinApplicationShares = 10);

public sealed record InvestorProfile(
    int Index,
    PilotStrategyKind Strategy,
    int CadenceMonths,
    int RiskTone);

public sealed record RegistrationEvent(
    string Key,
    DateTime AtUtc,
    string Kind,
    string Email,
    string FullName,
    string Role,
    int InvestorIndex,
    decimal Amount,
    int DepositOrdinal,
    string? Strategy);

public sealed record TimelineEvent(
    string Key,
    DateTime AtUtc,
    string Kind,
    int? TradingDayIndex,
    string Email = "",
    string FullName = "",
    string Role = "",
    int InvestorIndex = 0,
    decimal Amount = 0m,
    int DepositOrdinal = 0,
    string? Strategy = null);

public sealed record NewsPlanItem(
    string Key,
    DateTime AtUtc,
    string Category,
    string Headline,
    decimal Sentiment);

public sealed record StrategyContext(
    decimal CurrentPrice,
    decimal FairValue,
    decimal NewsSentiment,
    decimal Trend,
    long AvailableShares,
    decimal Cash,
    bool LiquidityBuySlot);

public sealed record OrderIntent(
    string Side,
    string Type,
    long Quantity,
    decimal? LimitPrice);

public sealed record PilotCheckpoint
{
    public string PlanVersion { get; set; } = "";
    public string PlanHash { get; set; } = "";
    public string Stage { get; set; } = "registration";
    public long Position { get; set; }
    public DateTime BusinessTimeUtc { get; set; }
    public int? CompanyUserId { get; set; }
    public int? OfficerUserId { get; set; }
    public int? IpoId { get; set; }
    public int? StockId { get; set; }

    public PilotCheckpoint Copy() => (PilotCheckpoint)MemberwiseClone();
}

public sealed record PilotRunOptions(
    PilotPlan Plan,
    string ConnectionString,
    string RootDirectory,
    int? StopAfterCommittedBatches = null);

public sealed record PilotRunResult(
    bool Completed,
    bool StoppedEarly,
    bool ResumedFromCheckpoint,
    int CommittedBatches,
    PilotCheckpoint Checkpoint,
    string? ExportDirectory,
    PilotVerificationReport? Report);

public sealed class PilotVerificationException(string message) : Exception(message);

public sealed record PilotVerificationReport(
    bool Passed,
    List<string> Checks,
    Dictionary<string, object?> Totals);
