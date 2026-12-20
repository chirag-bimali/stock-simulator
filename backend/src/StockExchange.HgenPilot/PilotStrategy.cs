namespace StockExchange.HgenPilot;

/// <summary>Pure seeded strategy decisions. News and trend only influence order intent; execution is TradingService.</summary>
public static class PilotStrategy
{
    public static OrderIntent? Decide(InvestorProfile profile, StrategyContext ctx, PilotRandom rng)
    {
        return profile.Strategy switch
        {
            PilotStrategyKind.Liquidity => DecideLiquidity(ctx, rng),
            PilotStrategyKind.Value => DecideValue(profile, ctx, rng),
            PilotStrategyKind.Momentum => DecideMomentum(profile, ctx, rng),
            PilotStrategyKind.Contrarian => DecideContrarian(profile, ctx, rng),
            PilotStrategyKind.Noise => DecideNoise(profile, ctx, rng),
            PilotStrategyKind.LongTerm => DecideLongTerm(profile, ctx, rng),
            _ => null
        };
    }

    private static OrderIntent? DecideLiquidity(StrategyContext ctx, PilotRandom rng)
    {
        var spread = 0.002m + (decimal)rng.NextDouble() * 0.003m;
        var quantity = rng.NextInt(2, 9);
        if (ctx.LiquidityBuySlot && ctx.Cash >= ctx.CurrentPrice * quantity)
        {
            var price = Money(ctx.CurrentPrice * (1m - spread));
            if (price > 0) return BuyLimit(ctx, price, quantity);
        }
        if (ctx.AvailableShares > 0)
        {
            var qty = Math.Min(quantity, ctx.AvailableShares);
            var price = Money(ctx.CurrentPrice * (1m + spread));
            if (qty > 0 && price > 0) return new OrderIntent("Sell", "Limit", qty, price);
        }
        if (ctx.Cash >= ctx.CurrentPrice * quantity)
        {
            var price = Money(ctx.CurrentPrice * (1m - spread));
            if (price > 0) return BuyLimit(ctx, price, quantity);
        }
        return null;
    }

    private static OrderIntent? DecideValue(InvestorProfile profile, StrategyContext ctx, PilotRandom rng)
    {
        var cheapThreshold = 0.985m + profile.RiskTone * 0.002m;
        var expensiveThreshold = 1.015m - profile.RiskTone * 0.002m;
        if (ctx.CurrentPrice < ctx.FairValue * cheapThreshold)
            return BuyAggressive(ctx, rng, 0.003m + (decimal)rng.NextDouble() * 0.006m, 2, 12);
        if (ctx.CurrentPrice > ctx.FairValue * expensiveThreshold)
            return SellAggressive(ctx, rng, 0.003m + (decimal)rng.NextDouble() * 0.006m, 2, 12, useMarket: false);
        return null;
    }

    private static OrderIntent? DecideMomentum(InvestorProfile profile, StrategyContext ctx, PilotRandom rng)
    {
        var signal = ctx.Trend + 0.5m * ctx.NewsSentiment;
        var threshold = 0.05m + profile.RiskTone * 0.006m;
        if (signal > threshold)
            return BuyAggressive(ctx, rng, 0.008m + (decimal)rng.NextDouble() * 0.018m, 1, 10);
        if (signal < -threshold)
            return SellAggressive(ctx, rng, 0.008m + (decimal)rng.NextDouble() * 0.018m, 1, 10, useMarket: true);
        return null;
    }

    private static OrderIntent? DecideContrarian(InvestorProfile profile, StrategyContext ctx, PilotRandom rng)
    {
        var signal = -(ctx.Trend + 0.5m * ctx.NewsSentiment);
        var threshold = 0.06m + profile.RiskTone * 0.006m;
        if (signal > threshold)
            return BuyAggressive(ctx, rng, 0.004m + (decimal)rng.NextDouble() * 0.010m, 1, 9);
        if (signal < -threshold)
            return SellAggressive(ctx, rng, 0.004m + (decimal)rng.NextDouble() * 0.010m, 1, 9, useMarket: true);
        return null;
    }

    private static OrderIntent? DecideNoise(InvestorProfile profile, StrategyContext ctx, PilotRandom rng)
    {
        var buyChance = 0.5d + (double)ctx.NewsSentiment * 0.25 * (profile.RiskTone / 3.0);
        if (rng.NextDouble() < buyChance)
            return BuyAggressive(ctx, rng, 0.005m + (decimal)rng.NextDouble() * 0.020m, 1, 9);
        var useMarket = rng.NextDouble() < 0.45;
        return SellAggressive(ctx, rng, 0.005m + (decimal)rng.NextDouble() * 0.020m, 1, 9, useMarket);
    }

    private static OrderIntent? DecideLongTerm(InvestorProfile profile, StrategyContext ctx, PilotRandom rng)
    {
        if (rng.NextDouble() > 0.18) return null;
        if (ctx.NewsSentiment > 0.2m)
            return BuyAggressive(ctx, rng, 0.002m + (decimal)rng.NextDouble() * 0.005m, 1, 6);
        if (ctx.NewsSentiment < -0.25m)
            return SellAggressive(ctx, rng, 0.002m + (decimal)rng.NextDouble() * 0.005m, 1, 6, useMarket: false);
        return null;
    }

    private static OrderIntent? BuyAggressive(StrategyContext ctx, PilotRandom rng, decimal offset, int minQty, int maxQty)
    {
        if (ctx.Cash <= 0 || ctx.CurrentPrice <= 0) return null;
        var price = Money(ctx.CurrentPrice * (1m + offset));
        if (price <= 0) return null;
        var maxAffordable = (long)Math.Floor(ctx.Cash / price);
        var wanted = rng.NextInt(minQty, maxQty + 1);
        var qty = Math.Min(wanted, maxAffordable);
        return qty > 0 ? BuyLimit(ctx, price, qty) : null;
    }

    private static OrderIntent? SellAggressive(StrategyContext ctx, PilotRandom rng, decimal offset, int minQty, int maxQty, bool useMarket)
    {
        if (ctx.AvailableShares <= 0 || ctx.CurrentPrice <= 0) return null;
        var wanted = rng.NextInt(minQty, maxQty + 1);
        var qty = Math.Min(wanted, ctx.AvailableShares);
        if (qty <= 0) return null;
        if (useMarket) return new OrderIntent("Sell", "Market", qty, null);
        var price = Money(ctx.CurrentPrice * (1m - offset));
        return price > 0 ? new OrderIntent("Sell", "Limit", qty, price) : null;
    }

    private static OrderIntent? BuyLimit(StrategyContext ctx, decimal price, long qty)
    {
        if (ctx.Cash < price * qty) qty = (long)Math.Floor(ctx.Cash / price);
        return qty > 0 ? new OrderIntent("Buy", "Limit", qty, price) : null;
    }

    private static decimal Money(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);
}
