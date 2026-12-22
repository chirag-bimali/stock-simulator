if (args.Length != 1 || !Path.IsPathFullyQualified(args[0]) || !Directory.Exists(args[0]))
    throw new ArgumentException("Use run.sh to pass the private PostgreSQL socket directory.");

var host = args[0];
var failures = new List<string>();

async Task Run(string name, Func<string, Task> test)
{
    try
    {
        await test(host);
        Console.WriteLine("PASS: " + name);
    }
    catch (Exception ex)
    {
        failures.Add($"{name}: {ex}");
        Console.WriteLine("FAIL: " + name + " :: " + ex.Message);
    }
}

await Run("auth-registration-role-protection", PromotionSafetyTests.AuthRegistrationAndRoleProtectionAsync);
await Run("pilot-scope-registration-regression", PromotionSafetyTests.PilotScopeRegistrationRegressionAsync);
await Run("admin-and-leaderboard-exclusions", PromotionSafetyTests.AdminAndLeaderboardExclusionsAsync);
await Run("filter-before-limits", PromotionSafetyTests.FilterBeforeLimitsAsync);
await Run("bot-trader-hgen-exclusion", PromotionSafetyTests.BotExclusionAsync);
await Run("hgen-rollover-no-bots", PromotionSafetyTests.HgenRolloverNoBotsAsync);
await Run("hgen-rollover-only-active-listing", PromotionSafetyTests.HgenRolloverOnlyActiveListingAsync);
await Run("normal-trading-mixed-fill-executed-history", PromotionSafetyTests.NormalTradingMixedFillAndExecutedOnlyHistoryAsync);
await Run("full-679-deep-daily-candles", PromotionSafetyTests.Full679DeepDailyCandlesAsync);
await Run("price-history-deterministic-ties", PromotionSafetyTests.PriceHistoryDeterministicTiesAsync);

if (failures.Count > 0)
{
    Console.Error.WriteLine(string.Join("\n", failures));
    Environment.Exit(1);
}
Console.WriteLine("ALL PASS");
