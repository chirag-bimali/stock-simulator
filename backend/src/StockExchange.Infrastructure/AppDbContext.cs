using Microsoft.EntityFrameworkCore;
using StockExchange.Application;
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
    public DbSet<WatchlistItem> WatchlistItems => Set<WatchlistItem>();
    public DbSet<PricePoint> PricePoints => Set<PricePoint>();
    public DbSet<NewsItem> NewsItems => Set<NewsItem>();
    public DbSet<Setting> Settings => Set<Setting>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        // Unique fields prevent accidental duplicates.
        builder.Entity<User>().HasIndex(u => u.Email).IsUnique();
        builder.Entity<Stock>().HasIndex(s => s.Symbol).IsUnique();
        builder.Entity<Setting>().HasKey(s => s.Key);
        builder.Entity<WatchlistItem>().HasIndex(w => new { w.UserId, w.StockId }).IsUnique();
        builder.Entity<Holding>().HasIndex(h => new { h.UserId, h.StockId }).IsUnique();

        // Money must be exact: decimal(18, 4) holds up to 18 digits with 4 after the point.
        foreach (var property in builder.Model.GetEntityTypes()
                     .SelectMany(t => t.GetProperties())
                     .Where(p => p.ClrType == typeof(decimal) || p.ClrType == typeof(decimal?)))
        {
            property.SetColumnType("numeric(18,4)");
        }
    }
}
