using Microsoft.EntityFrameworkCore;
using StockExchange.Application.Contracts;
using StockExchange.Domain.Entities;

namespace StockExchange.Application;

/// <summary>
/// The database, seen from the application layer.
/// Only the tables/collections the app actually uses are listed here.
/// </summary>
public interface IAppDatabase
{
    DbSet<User> Users { get; }
    DbSet<Stock> Stocks { get; }
    DbSet<Order> Orders { get; }
    DbSet<Trade> Trades { get; }
    DbSet<Holding> Holdings { get; }
    DbSet<Ipo> Ipos { get; }
    DbSet<IpoApplication> IpoApplications { get; }
    DbSet<LedgerEntry> LedgerEntries { get; }
    DbSet<Deposit> Deposits { get; }
    DbSet<PaymentAttempt> PaymentAttempts { get; }
    DbSet<PaymentSettlement> PaymentSettlements { get; }
    DbSet<BankTransferRequest> BankTransferRequests { get; }
    DbSet<StrategyParticipant> StrategyParticipants { get; }
    DbSet<ExpansionIpo> ExpansionIpos { get; }
    DbSet<ExpansionControl> ExpansionControls { get; }
    DbSet<WatchlistItem> WatchlistItems { get; }
    DbSet<PricePoint> PricePoints { get; }
    DbSet<NewsItem> NewsItems { get; }
    DbSet<Setting> Settings { get; }

    Task<List<CandleView>> ReadCandlesAsync(int stockId, TimeSpan interval, DateTime since, DateTime through);

    Task<List<CandleView>> ReadCandleHistoryAsync(int stockId, TimeSpan interval, DateTime startUtc, DateTime endUtc);

    Task<T> InTransactionAsync<T>(Func<Task<T>> work);
    Task LockOrderBookAsync(int stockId);
    Task LockWalletAsync(int userId);
    Task LockPaymentAttemptAsync(int paymentAttemptId);
    Task LockExpansionStrategyAsync();

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}
