using Microsoft.EntityFrameworkCore;
using StockExchange.Application;
using StockExchange.Application.Contracts;
using StockExchange.Domain.Entities;

namespace StockExchange.Infrastructure;

/// <summary>The real database connection. It is an Entity Framework Core context.</summary>
public class AppDbContext : DbContext, IAppDatabase
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<User> Users => Set<User>();
    public DbSet<Stock> Stocks => Set<Stock>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<Trade> Trades => Set<Trade>();
    public DbSet<Holding> Holdings => Set<Holding>();
    public DbSet<Ipo> Ipos => Set<Ipo>();
    public DbSet<IpoApplication> IpoApplications => Set<IpoApplication>();
    public DbSet<LedgerEntry> LedgerEntries => Set<LedgerEntry>();
    public DbSet<Deposit> Deposits => Set<Deposit>();
    public DbSet<PaymentAttempt> PaymentAttempts => Set<PaymentAttempt>();
    public DbSet<PaymentSettlement> PaymentSettlements => Set<PaymentSettlement>();
    public DbSet<BankTransferRequest> BankTransferRequests => Set<BankTransferRequest>();
    public DbSet<StrategyParticipant> StrategyParticipants => Set<StrategyParticipant>();
    public DbSet<ExpansionIpo> ExpansionIpos => Set<ExpansionIpo>();
    public DbSet<ExpansionControl> ExpansionControls => Set<ExpansionControl>();
    public DbSet<WatchlistItem> WatchlistItems => Set<WatchlistItem>();
    public DbSet<PricePoint> PricePoints => Set<PricePoint>();
    public DbSet<NewsItem> NewsItems => Set<NewsItem>();
    public DbSet<Setting> Settings => Set<Setting>();

    // Two-part advisory key: order-book namespace, then stock ID.
    public Task LockOrderBookAsync(int stockId) =>
        Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(1, {stockId})");

    public async Task LockWalletAsync(int userId) =>
        await Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(2, {userId})");

    public async Task LockPaymentAttemptAsync(int paymentAttemptId) =>
        await Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(3, {paymentAttemptId})");

    public Task LockExpansionStrategyAsync() =>
        Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(5, 1)");

    public async Task<T> InTransactionAsync<T>(Func<Task<T>> work)
    {
        // Joining an outer checkpoint transaction keeps placement atomic with the pilot checkpoint.
        if (Database.CurrentTransaction != null)
            return await work();

        await using var transaction = await Database.BeginTransactionAsync();
        try
        {
            var result = await work();
            await transaction.CommitAsync();
            return result;
        }
        catch
        {
            // Disposal rolls back SQL, but not EF's pending changes or accepted first save.
            ChangeTracker.Clear();
            throw;
        }
    }

    public Task<List<CandleView>> ReadCandlesAsync(int stockId, TimeSpan interval, DateTime since, DateTime through) =>
        Database.SqlQuery<CandleView>($"""
            WITH bucketed AS (
                SELECT date_bin({interval}, "TradedAt", timestamptz 'epoch') AS bucket,
                       "Price", "Quantity", "TradedAt", "Id"
                FROM "Trades"
                WHERE "StockId" = {stockId} AND "TradedAt" >= {since} AND "TradedAt" <= {through}
            ), ranked AS (
                SELECT *, row_number() OVER (PARTITION BY bucket ORDER BY "TradedAt", "Id") AS first_rank,
                          row_number() OVER (PARTITION BY bucket ORDER BY "TradedAt" DESC, "Id" DESC) AS last_rank
                FROM bucketed
            )
            SELECT bucket AS "StartedAt", max("Price") FILTER (WHERE first_rank = 1) AS "Open",
                   max("Price") AS "High", min("Price") AS "Low",
                   max("Price") FILTER (WHERE last_rank = 1) AS "Close", sum("Quantity")::bigint AS "Volume"
            FROM ranked GROUP BY bucket ORDER BY bucket
            """).ToListAsync();

    public Task<List<CandleView>> ReadCandleHistoryAsync(int stockId, TimeSpan interval, DateTime startUtc, DateTime endUtc) =>
        Database.SqlQuery<CandleView>($"""
            WITH bucketed AS (
                SELECT date_bin({interval}, "TradedAt", timestamptz 'epoch') AS bucket,
                       "Price", "Quantity", "TradedAt", "Id"
                FROM "Trades"
                WHERE "StockId" = {stockId} AND "TradedAt" >= {startUtc} AND "TradedAt" < {endUtc}
            ), ranked AS (
                SELECT *, row_number() OVER (PARTITION BY bucket ORDER BY "TradedAt", "Id") AS first_rank,
                          row_number() OVER (PARTITION BY bucket ORDER BY "TradedAt" DESC, "Id" DESC) AS last_rank
                FROM bucketed
            )
            SELECT bucket AS "StartedAt", max("Price") FILTER (WHERE first_rank = 1) AS "Open",
                   max("Price") AS "High", min("Price") AS "Low",
                   max("Price") FILTER (WHERE last_rank = 1) AS "Close", sum("Quantity")::bigint AS "Volume"
            FROM ranked GROUP BY bucket ORDER BY bucket
            """).ToListAsync();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        // Unique fields prevent accidental duplicates.
        builder.Entity<User>().HasIndex(u => u.Email).IsUnique();
        builder.Entity<User>().Property(u => u.IsAutomated).HasDefaultValue(false);
        builder.Entity<Stock>().HasIndex(s => s.Symbol).IsUnique();
        builder.Entity<Setting>().HasKey(s => s.Key);
        builder.Entity<WatchlistItem>().HasIndex(w => new { w.UserId, w.StockId }).IsUnique();
        builder.Entity<Holding>().HasIndex(h => new { h.UserId, h.StockId }).IsUnique();
        builder.Entity<PaymentAttempt>().Property(p => p.OrderId).HasMaxLength(80);
        builder.Entity<PaymentAttempt>().Property(p => p.ProviderReference).HasMaxLength(128);
        builder.Entity<PaymentAttempt>().Property(p => p.ProviderTransactionId).HasMaxLength(128);
        builder.Entity<PaymentAttempt>().HasIndex(p => new { p.Provider, p.OrderId }).IsUnique();
        builder.Entity<PaymentAttempt>().HasIndex(p => new { p.Provider, p.ProviderReference }).IsUnique();
        builder.Entity<PaymentSettlement>().Property(p => p.ProviderTransactionId).HasMaxLength(128);
        builder.Entity<PaymentSettlement>().HasIndex(p => p.PaymentAttemptId).IsUnique();
        builder.Entity<PaymentSettlement>().HasIndex(p => new { p.Provider, p.ProviderTransactionId }).IsUnique();
        builder.Entity<BankTransferRequest>().Property(r => r.IdempotencyKey).HasMaxLength(128);
        builder.Entity<StrategyParticipant>().Property(p => p.StrategyStyle).HasMaxLength(40);
        builder.Entity<BankTransferRequest>().HasIndex(r => new { r.UserId, r.IdempotencyKey }).IsUnique();
        builder.Entity<BankTransferRequest>().HasIndex(r => r.DepositId).IsUnique();
        builder.Entity<StrategyParticipant>().HasIndex(p => p.UserId).IsUnique();
        builder.Entity<StrategyParticipant>().HasIndex(p => p.RosterIndex).IsUnique();
        builder.Entity<ExpansionIpo>().Property(p => p.Symbol).HasMaxLength(12);
        builder.Entity<ExpansionIpo>().HasIndex(p => p.IpoId).IsUnique();
        builder.Entity<ExpansionIpo>().HasIndex(p => p.Symbol).IsUnique();
        builder.Entity<ExpansionIpo>().HasIndex(p => p.StockId).IsUnique();
        builder.Entity<Order>().HasIndex(o => o.StrategyParticipantId);

        // Money must be exact: decimal(18, 4) holds up to 18 digits with 4 after the point.
        foreach (var property in builder.Model.GetEntityTypes()
                     .SelectMany(t => t.GetProperties())
                     .Where(p => p.ClrType == typeof(decimal) || p.ClrType == typeof(decimal?)))
        {
            property.SetColumnType("numeric(18,4)");
        }
    }
}
