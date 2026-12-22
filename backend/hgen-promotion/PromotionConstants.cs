using System.Globalization;

namespace StockExchange.HgenPromotion;

/// <summary>Fixed production facts for the HGEN lifecycle-v4 promotion.</summary>
public static class PromotionConstants
{
    public const string ImporterVersion = "hgen-promotion-v1";
    public const string PlanVersion = "hgen-pilot-v4";
    public const string PlanHash = "553623f7ba62e79192168d1cb00e6a30e5c85d8f8343513b18f0072d71c2e5de";
    public const string ProductionSummarySha256 = "d563d05404a4e13b29d0140e6a025947d3ea231bccc99c76643ab90c6edf4ab6";
    public const string Symbol = "HGEN";
    public const string CompanyEmail = "hgen.company@pilot.invalid";
    public const string OfficerEmail = "hgen.officer@pilot.invalid";
    public const string InvestorEmailSuffix = "@hgen.pilot.invalid";
    public const string CheckpointName = "hgen-lifecycle-v4";

    // A syntactically valid 60-character bcrypt-shaped sentinel that is not the hash
    // of any password. Imported identities cannot log in; source hashes are never read
    // or copied by the importer.
    public const string NonfunctionalPasswordSentinel =
        "$2a$12$HgenImportDisabledSaltNonfunctionalSentinelNoLogin000";

    public const int InvestorRoleValue = 2;

    public const string EntityUser = "User";
    public const string EntityStock = "Stock";
    public const string EntityIpo = "Ipo";
    public const string EntityIpoApplication = "IpoApplication";
    public const string EntityDeposit = "Deposit";
    public const string EntityOrder = "Order";
    public const string EntityTrade = "Trade";
    public const string EntityHolding = "Holding";
    public const string EntityLedgerEntry = "LedgerEntry";
    public const string EntityPricePoint = "PricePoint";
    public const string EntityWatchlistItem = "WatchlistItem";
    public const string EntityNewsItem = "NewsItem";
    public const string EntityAction = "Action";

    public static readonly string[] ExportFileNames =
    {
        "summary.json", "daily-candles.json", "trades.json", "investor-ledger.json",
        "holdings.json", "applications.json", "news.json", "actions.json"
    };

    public static readonly string[] DataExportFileNames =
    {
        "daily-candles.json", "trades.json", "investor-ledger.json",
        "holdings.json", "applications.json", "news.json", "actions.json"
    };

    public static readonly string[] AppTableNames =
    {
        "Users", "Stocks", "Ipos", "IpoApplications", "Deposits", "Orders",
        "Trades", "Holdings", "LedgerEntries", "PricePoints", "WatchlistItems", "NewsItems"
    };

    public static readonly string[] IdTableNames =
    {
        "Users", "Stocks", "Ipos", "IpoApplications", "Deposits", "Orders",
        "Trades", "Holdings", "LedgerEntries", "PricePoints", "WatchlistItems", "NewsItems"
    };

    public static readonly string[] RequiredTotalKeys =
    {
        "ipoApplications", "ipoSharesRequested", "ipoSharesAllotted", "ipoProceedsNpr",
        "ipoRefundsNpr", "dailyCandles", "tradingDaysWithTrades", "tradingDays",
        "emptyTradingDays", "trades", "tradeVolume", "tradeNotionalNpr", "pricePoints",
        "openBuyReserveNpr", "cancellations", "investors", "users", "deposits",
        "depositsNpr", "ledgerEntries", "investorCashNpr", "holdingsRows",
        "holdingsShares", "newsItems", "actions", "strategiesUsed"
    };

    public static readonly IReadOnlyDictionary<string, decimal> ProductionTotals =
        new Dictionary<string, decimal>(StringComparer.Ordinal)
        {
            ["ipoApplications"] = 600m,
            ["ipoSharesRequested"] = 32944m,
            ["ipoSharesAllotted"] = 20000m,
            ["ipoProceedsNpr"] = 2000000m,
            ["ipoRefundsNpr"] = 1294400m,
            ["dailyCandles"] = 679m,
            ["tradingDaysWithTrades"] = 679m,
            ["tradingDays"] = 679m,
            ["emptyTradingDays"] = 0m,
            ["trades"] = 16583m,
            ["tradeVolume"] = 43756m,
            ["tradeNotionalNpr"] = 2692930015.53m,
            ["pricePoints"] = 16583m,
            ["openBuyReserveNpr"] = 0m,
            ["cancellations"] = 3518m,
            ["investors"] = 1000m,
            ["users"] = 1002m,
            ["deposits"] = 15262m,
            ["depositsNpr"] = 576163000m,
            ["ledgerEntries"] = 49628m,
            ["investorCashNpr"] = 574163000m,
            ["holdingsRows"] = 663m,
            ["holdingsShares"] = 20000m,
            ["newsItems"] = 17407m,
            ["actions"] = 76064m,
            ["strategiesUsed"] = 6m
        };

    public const decimal ProductionFinalClose = 181734.29m;
    public const string ProductionCompanyName = "Himalayan Green Energy";
    public const string ProductionSector = "Energy";
    public const long ProductionIpoShares = 20000;
    public const decimal ProductionIpoPrice = 100m;
    public const long ProductionSharesRequested = 32944;
    public const long ProductionSharesAllotted = 20000;
    public const decimal ProductionProceeds = 2000000m;
    public const decimal ProductionRefunds = 1294400m;

    public static string FormatDecimal(decimal value) => value.ToString(CultureInfo.InvariantCulture);
}
