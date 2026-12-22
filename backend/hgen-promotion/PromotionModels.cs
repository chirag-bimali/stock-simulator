namespace StockExchange.HgenPromotion;

public sealed class PromotionGateException : Exception
{
    public string Gate { get; }

    public PromotionGateException(string gate, string message) : base(message)
    {
        Gate = gate;
    }
}

public enum PromotionMode
{
    DryRun = 0,
    Apply = 1
}

public enum PromotionProfile
{
    Production = 0,
    Fixture = 1
}

public sealed record PromotionOptions(
    string SourceConnectionString,
    string TargetConnectionString,
    string ExportDirectory,
    string ExpectedSummarySha256,
    PromotionProfile Profile = PromotionProfile.Production,
    PromotionMode Mode = PromotionMode.DryRun,
    bool ConfirmApply = false);

public sealed record CandleExpectation(
    DateTime StartedAtUtc,
    decimal Open,
    decimal High,
    decimal Low,
    decimal Close,
    long Volume);

public sealed record CompanyExpectation(
    string Name,
    string Symbol,
    string Sector,
    long TotalShares,
    decimal PricePerShare,
    long MinimumApplicationShares,
    string Status,
    long ApplicationsSubmitted,
    long SharesRequested,
    long SharesAllotted,
    decimal ProceedsNpr,
    decimal RefundsNpr,
    bool Oversubscribed);

public sealed record ExportEvidenceFile(string FileName, string Sha256, long ByteSize);

public sealed class ExportManifest
{
    public string SummarySha256 { get; init; } = "";
    public string PlanVersion { get; init; } = "";
    public string PlanHash { get; init; } = "";
    public string CheckpointStage { get; init; } = "";
    public bool VerificationPassed { get; init; }
    public bool SummaryWrittenLast { get; init; }
    public Dictionary<string, decimal> Totals { get; init; } = new(StringComparer.Ordinal);
    public CompanyExpectation Company { get; init; } = new("", "", "", 0, 0, 0, "", 0, 0, 0, 0, 0, false);
    public List<CandleExpectation> Candles { get; init; } = new();
    public Dictionary<string, string> FileHashes { get; init; } = new(StringComparer.Ordinal);
    public List<ExportEvidenceFile> Files { get; init; } = new();

    public long TotalLong(string key) => checked((long)Totals[key]);
    public decimal TotalDecimal(string key) => Totals[key];
}

public sealed class SourceSnapshot
{
    public string SchemaDigest { get; init; } = "";
    public string SourceFingerprint { get; init; } = "";
    public Dictionary<string, long> Counts { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, long> MaxIds { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, decimal> Totals { get; init; } = new(StringComparer.Ordinal);
    public long SourceStockId { get; init; }
    public long SourceIpoId { get; init; }
}

public sealed class ImportResult
{
    public string ImporterVersion { get; set; } = PromotionConstants.ImporterVersion;
    public string Mode { get; set; } = "dry-run";
    public string Profile { get; set; } = "production";
    public bool DryRun { get; set; }
    public bool Applied { get; set; }
    public bool Noop { get; set; }
    public bool VerificationPassed { get; set; }
    public string SummarySha256 { get; set; } = "";
    public string PlanVersion { get; set; } = "";
    public string PlanHash { get; set; } = "";
    public string SourceFingerprint { get; set; } = "";
    public string SchemaDigest { get; set; } = "";
    public long? RunId { get; set; }
    public Dictionary<string, long> Counts { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, decimal> Totals { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, long> TargetBeforeCounts { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, long> TargetAfterCounts { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, long> TargetOffsets { get; set; } = new(StringComparer.Ordinal);
    public List<string> Checks { get; set; } = new();
}

internal sealed record ProvenanceState(bool IsRerun, long? RunId);
