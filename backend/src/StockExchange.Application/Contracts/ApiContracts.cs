using StockExchange.Domain.Enums;

namespace StockExchange.Application.Contracts;

// ---------- Users and login ----------

public record RegisterRequest(string FullName, string Email, string Password, string Role);
public record CreateOfficerRequest(string FullName, string Email, string Password);
public record AutomatedGrantRequest(decimal Amount, Guid RequestId);
public record LoginRequest(string Email, string Password);

public record UserView(
    int Id,
    string FullName,
    string Email,
    string Role,
    decimal WalletBalance,
    DateTime JoinedAt,
    bool IsBot,
    bool IsAutomated = false);

public record LoginResult(string Token, UserView User);

// ---------- Shared market views ----------

public record StockView(
    int Id,
    string Symbol,
    string CompanyName,
    string Sector,
    decimal CurrentPrice,
    decimal PreviousClose,
    decimal ChangePercent,
    long TotalShares,
    long VolumeToday);

public record StockQuoteView : StockView
{
    public StockQuoteView(StockView stock, decimal? dayHigh, decimal? dayLow) : base(stock)
        => (DayHigh, DayLow) = (dayHigh, dayLow);

    public decimal? DayHigh { get; }
    public decimal? DayLow { get; }
}

public record OrderView(
    int Id,
    int StockId,
    string Symbol,
    string Side,
    string Type,
    string Status,
    long Quantity,
    long FilledQuantity,
    decimal LimitPrice,
    decimal FilledAmount,
    DateTime CreatedAt);

public record TradeView(
    int Id,
    int StockId,
    string Symbol,
    long Quantity,
    decimal Price,
    decimal TotalValue,
    string BuyerName,
    string SellerName,
    DateTime TradedAt);

public record InvestorTradeView(int Id, int StockId, string Symbol, long Quantity, decimal Price,
    decimal TotalValue, string BuyerName, string SellerName, DateTime TradedAt, string Side, string Type)
    : TradeView(Id, StockId, Symbol, Quantity, Price, TotalValue, BuyerName, SellerName, TradedAt);

public record HoldingView(
    int StockId,
    string Symbol,
    string CompanyName,
    long Quantity,
    decimal AverageBuyPrice,
    decimal CurrentPrice,
    decimal CurrentValue,
    decimal ProfitLoss);

public record PortfolioView(
    decimal TotalValue,
    decimal TotalProfitLoss,
    decimal TotalProfitLossPercent,
    List<HoldingView> Holdings,
    decimal RealizedProfitLoss,
    decimal UnrealizedProfitLoss,
    int SalesWithoutCostBasis);

public record WatchlistItemView(int Id, int StockId, string Symbol, string CompanyName, decimal CurrentPrice, decimal ChangePercent);

public record LedgerEntryView(int Id, string Type, string Description, decimal Amount, decimal BalanceAfter, string ReferenceId, DateTime HappenedAt);

public record DepositView(int Id, decimal Amount, string Method, string Status, string ReferenceId, DateTime MadeAt);

public record PricePointView(decimal Price, DateTime RecordedAt);

/// <summary>One candlestick: the open, high, low and close price for a short slice of time.</summary>
public record CandleView(DateTime StartedAt, decimal Open, decimal High, decimal Low, decimal Close, long Volume);

/// <summary>A bounded, exclusive range of executed candles plus a same-stock predecessor cursor.</summary>
public record CandleHistoryView(DateTime StartUtc, DateTime EndUtc, List<CandleView> Candles, DateTime? PreviousTradeBucketUtc);

public record NewsView(string Headline, DateTime CreatedAt);

public record OrderBookLevel(decimal Price, long Quantity);

public record OrderBookView(int StockId, string Symbol, decimal CurrentPrice, List<OrderBookLevel> Buys, List<OrderBookLevel> Sells);

public record PlaceOrderRequest(int StockId, string Side, string Type, long Quantity, decimal? LimitPrice);

public record PlaceOrderResult(string Message, List<TradeView> Trades, OrderView Order);

public record EquityPointView(DateTime At, decimal Value);

// ---------- Wallet ----------

public record DepositRequest(decimal Amount, string Method, string? EsEwaMobileNumber, string? IdempotencyKey = null);
public record EsewaInitiateRequest(decimal Amount);
public record KhaltiInitiateRequest(decimal Amount);
public record PaymentProviderOption(string Provider, bool Enabled, string Message);
public record PaymentProvidersView(List<PaymentProviderOption> Providers);
public record SandboxPaymentForm(int AttemptId, string FormUrl, Dictionary<string, string> Fields);
public record SandboxPaymentRedirect(int AttemptId, string PaymentUrl);
public record PaymentAttemptView(int Id, string Provider, decimal Amount, string Status, DateTime CreatedAt,
    DateTime? LastCheckedAt, int StatusChecksRemaining);
public record PaymentCheckResult(int AttemptId, string Provider, decimal Amount, string Status, string Message);
public record WalletView(decimal Balance, List<DepositView> Deposits);

// ---------- IPO ----------

/// <summary>What a company representative fills in when applying for an IPO (also used when editing).</summary>
public record SubmitIpoRequest(
    string CompanyName,
    string Symbol,
    string Sector,
    string Description,
    long TotalShares,
    decimal PricePerShare,
    DateTime ProposedOpenDate,
    string? ContactEmail,
    string? ContactPhone);

/// <summary>What the officer confirms when verifying an application: the final details and the opening date.</summary>
public record ReviewIpoRequest(
    string CompanyName,
    string Symbol,
    string Sector,
    string Description,
    long TotalShares,
    decimal PricePerShare,
    DateTime OpenDate);

public record RejectIpoRequest(string Reason);

public record IpoView(
    int Id,
    string CompanyName,
    string Symbol,
    string Sector,
    string Description,
    string ContactEmail,
    string ContactPhone,
    long TotalShares,
    long SharesApplied,
    decimal PricePerShare,
    string Status,
    DateTime SubmittedAt,
    DateTime ProposedOpenDate,
    DateTime? OpenDate,
    DateTime? OpenedAt,
    DateTime? AllottedAt,
    string RejectionReason,
    long MySharesRequested,
    long MySharesAllotted,
    string MyApplicationStatus);

public record ApplyIpoRequest(int IpoId, long SharesRequested);

public record AllotResultView(int IpoId, string Symbol, int ApplicationsProcessed, int AllottedInvestors, decimal SharesAllotted, decimal RefundedAmount);

/// <summary>One row in the officer's list of who applied for an IPO.</summary>
public record IpoApplicantRowView(int Id, string Applicant, long SharesRequested, long SharesAllotted, decimal AmountPaid, string Status, DateTime AppliedAt);

// ---------- Admin ----------

public record CreateStockRequest(string Symbol, string CompanyName, string Sector, decimal OpeningPrice, long TotalShares);
public record UpdateUserRoleRequest(string Role);
public record DashboardStats(
    int TotalUsers,
    int TotalInvestors,
    int TotalStocks,
    int OpenIpos,
    int OrdersToday,
    int TradesToday,
    decimal TradedValueToday,
    int PendingOrders);
