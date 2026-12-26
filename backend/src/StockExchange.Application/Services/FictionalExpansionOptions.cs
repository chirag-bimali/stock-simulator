namespace StockExchange.Application.Services;

/// <summary>Limits for a private fictional-IPO rehearsal; none of these are approved live budgets.</summary>
public sealed class FictionalExpansionOptions
{
    public const string FirstSymbol = "FEXP1";
    public const string SecondSymbol = "FEXP2";
    public const int ActorCap = 5;

    public bool Enabled { get; set; }

    // Small fixture-only virtual amounts. Enabling this feature does not authorize live funding budgets.
    public decimal FixtureFundingAmount { get; set; } = 1_000m;
    public long OfferSharesPerIpo { get; set; } = 60;
    public long SharesRequestedPerApplication { get; set; } = 20;

    public decimal QuoteSpread { get; set; } = 0.01m;
    public long QuoteQuantity { get; set; } = 10;
    public long MaximumDirectionalQuantity { get; set; } = 3;
    public int MaximumActionsPerRound { get; set; } = 1;
    public int MaximumOpenOrdersPerParticipant { get; set; } = 4;
    public int MaximumOpenOrdersTotal { get; set; } = 12;
    public int MaximumRoundMilliseconds { get; set; } = 1_000;

    public void Validate()
    {
        if (FixtureFundingAmount <= 0 || OfferSharesPerIpo <= 0 || SharesRequestedPerApplication <= 0 ||
            SharesRequestedPerApplication > OfferSharesPerIpo / 3 || QuoteSpread <= 0 || QuoteSpread >= 0.1m ||
            QuoteQuantity <= 0 || MaximumDirectionalQuantity <= 0 || MaximumActionsPerRound is < 1 or > ActorCap ||
            MaximumOpenOrdersPerParticipant is < 1 or > 8 || MaximumOpenOrdersTotal is < 1 or > 40 ||
            MaximumRoundMilliseconds is < 1 or > 5_000)
            throw new InvalidOperationException("Fictional expansion options exceed the safe rehearsal limits.");
    }
}
