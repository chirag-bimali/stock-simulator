using Microsoft.EntityFrameworkCore;
using Npgsql;
using StockExchange.Application;
using StockExchange.Application.Contracts;
using StockExchange.Application.Services;
using StockExchange.Domain;
using StockExchange.Domain.Entities;
using StockExchange.Domain.Enums;
using StockExchange.Infrastructure;

if (args.Length != 1 || !Path.IsPathFullyQualified(args[0]) || !Directory.Exists(args[0]))
    throw new ArgumentException("Use run.sh to pass the private PostgreSQL socket directory.");

var host = args[0];
var failures = new List<string>();

async Task Run(string name, Func<string, string, Task> test)
{
    try
    {
        await test(host, name);
        Console.WriteLine("PASS: " + name);
    }
    catch (Exception ex)
    {
        failures.Add($"{name}: {ex}");
        Console.WriteLine("FAIL: " + name + " :: " + ex.Message);
    }
}

await Run("clock-default-and-scope", ClockTests.DefaultAndScopedAsync);
await Run("clock-wallet-ipo-holdings", ClockTests.WalletIpoAndHoldingsAsync);
await Run("clock-trading-market-entity-defaults", ClockTests.TradingMarketAndDefaultsAsync);
await Run("clock-transaction-join", ClockTests.TransactionJoinAsync);
try { await CalendarPlanTests.RunAsync(); Console.WriteLine("PASS: calendar-and-plan"); }
catch (Exception ex) { failures.Add($"calendar-and-plan: {ex}"); Console.WriteLine("FAIL: calendar-and-plan :: " + ex.Message); }
try { await PilotIntegrationTests.RunAsync(host); }
catch (Exception ex) { failures.Add($"pilot-integration: {ex}"); Console.WriteLine("FAIL: pilot-integration :: " + ex.Message); }

if (failures.Count > 0)
{
    Console.Error.WriteLine(string.Join("\n", failures));
    Environment.Exit(1);
}
Console.WriteLine("ALL PASS");
