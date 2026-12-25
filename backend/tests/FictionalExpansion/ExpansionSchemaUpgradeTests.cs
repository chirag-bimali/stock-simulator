using Microsoft.EntityFrameworkCore;
using StockExchange.Infrastructure;

internal static class ExpansionSchemaUpgradeTests
{
    internal static async Task RunAsync(DbContextOptions<AppDbContext> options)
    {
        await using var db = new AppDbContext(options);
        var userCount = await db.Users.CountAsync();
        var stockCount = await db.Stocks.CountAsync();
        var orderCount = await db.Orders.CountAsync();
        var walletTotal = await db.Users.SumAsync(user => user.WalletBalance);
        var stockPrices = await db.Stocks.OrderBy(stock => stock.Id)
            .Select(stock => new { stock.Id, stock.Symbol, stock.CurrentPrice, stock.PreviousClose, stock.TotalShares })
            .ToListAsync();

        // Model a pre-expansion database while retaining all unrelated legacy/rehearsal data.
        await db.Database.ExecuteSqlRawAsync("""
            DROP TABLE IF EXISTS "BankTransferRequests";
            DROP TABLE IF EXISTS "StrategyParticipants";
            DROP TABLE IF EXISTS "ExpansionIpos";
            DROP TABLE IF EXISTS "ExpansionControls";
            ALTER TABLE "Orders" DROP COLUMN IF EXISTS "StrategyParticipantId";
            """);
        await BotExpansionSchemaUpgrade.EnsureCreatedAsync(db);
        await BotExpansionSchemaUpgrade.EnsureCreatedAsync(db);
        db.ChangeTracker.Clear();

        var schemaColumns = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value"
            FROM information_schema.columns
            WHERE table_schema = current_schema() AND table_name = 'Orders' AND column_name = 'StrategyParticipantId'
            """).SingleAsync();
        var newTables = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value"
            FROM information_schema.tables
            WHERE table_schema = current_schema()
              AND table_name IN ('BankTransferRequests', 'StrategyParticipants', 'ExpansionIpos', 'ExpansionControls')
            """).SingleAsync();
        var pricesAfter = await db.Stocks.OrderBy(stock => stock.Id)
            .Select(stock => new { stock.Id, stock.Symbol, stock.CurrentPrice, stock.PreviousClose, stock.TotalShares })
            .ToListAsync();
        if (schemaColumns != 1 || newTables != 4 || await db.Users.CountAsync() != userCount ||
            await db.Stocks.CountAsync() != stockCount || await db.Orders.CountAsync() != orderCount ||
            await db.Users.SumAsync(user => user.WalletBalance) != walletTotal ||
            !stockPrices.SequenceEqual(pricesAfter))
            throw new Exception("Repeated additive expansion upgrade must preserve legacy user, wallet, stock, and order data.");

        Console.WriteLine("PASS: expansion schema upgrade is additive, idempotent, and preserves existing rehearsal records");
    }
}
