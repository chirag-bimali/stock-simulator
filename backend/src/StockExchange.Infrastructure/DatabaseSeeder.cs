using Microsoft.EntityFrameworkCore;
using StockExchange.Domain.Entities;
using StockExchange.Domain.Enums;

namespace StockExchange.Infrastructure;

/// <summary>Fills the database the first time the app runs so there is something to play with.</summary>
public static class DatabaseSeeder
{
    private static readonly (string Name, string Email, string Password, UserRole Role, decimal Balance)[] DemoUsers =
    [
        ("System Admin", "admin@exchange.test", "admin123", UserRole.Admin, 0),
        ("Exchange Officer", "officer@exchange.test", "officer123", UserRole.Officer, 0),
        ("Himalaya Power Ltd (Company)", "company@exchange.test", "company123", UserRole.Company, 0),
        ("Aarav Sharma", "investor@exchange.test", "investor123", UserRole.Investor, 100_000m),
        ("Sita Gurung", "sita@exchange.test", "investor123", UserRole.Investor, 100_000m)
    ];

    private static string RequireAdminPassword(string? password)
    {
        if (string.IsNullOrWhiteSpace(password) || password.Length < 16 || System.Text.Encoding.UTF8.GetByteCount(password) > 72)
            throw new InvalidOperationException("Set Bootstrap__AdminPassword to a private password of at least 16 characters and at most 72 UTF-8 bytes.");
        return password;
    }

    // On an existing exchange, preserve identities, holdings and any passwords already changed.
    public static async Task CheckDemoPasswordsAsync(AppDbContext db, bool rotate, string? adminPassword)
    {
        var emails = DemoUsers.Select(demo => demo.Email).ToArray();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var users = await db.Users.Where(user => emails.Contains(user.Email)).ToListAsync();
        foreach (var user in users)
        {
            var demo = DemoUsers.Single(entry => entry.Email == user.Email);
            if (!BCrypt.Net.BCrypt.Verify(demo.Password, user.PasswordHash)) continue;
            if (!rotate)
                throw new InvalidOperationException("Known demo credentials are still active. Run the --secure-demo-accounts maintenance command before serving.");
            var replacement = demo.Role == UserRole.Admin && user.Role == UserRole.Admin
                ? RequireAdminPassword(adminPassword) : Guid.NewGuid().ToString("N");
            var hash = BCrypt.Net.BCrypt.HashPassword(replacement);
            await db.Users.Where(row => row.Id == user.Id && row.PasswordHash == user.PasswordHash)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.PasswordHash, hash));
        }
        await transaction.CommitAsync();
    }

    public static async Task SeedAsync(AppDbContext db, bool development, string? adminPassword)
    {
        if (await db.Stocks.AnyAsync()) return;   // already set up

        foreach (var demo in DemoUsers.Where(entry => development || entry.Role == UserRole.Admin))
        {
            var password = development ? demo.Password : RequireAdminPassword(adminPassword);
            db.Users.Add(new User { FullName = demo.Name, Email = demo.Email, Role = demo.Role,
                PasswordHash = BCrypt.Net.BCrypt.HashPassword(password), WalletBalance = demo.Balance });
        }

        // ---- The bots that keep the market moving ----
        // They are ordinary investor accounts with a big wallet; the bot trader places their orders.
        db.Users.AddRange(
            new User { FullName = "Market Maker Bot", Email = "maker@bots.test", PasswordHash = BCrypt.Net.BCrypt.HashPassword("bot-" + Guid.NewGuid()), Role = UserRole.Investor, WalletBalance = 500_000_000m, IsBot = true, BotStyle = "MarketMaker" },
            new User { FullName = "Momentum Bot", Email = "momentum@bots.test", PasswordHash = BCrypt.Net.BCrypt.HashPassword("bot-" + Guid.NewGuid()), Role = UserRole.Investor, WalletBalance = 100_000_000m, IsBot = true, BotStyle = "Momentum" },
            new User { FullName = "Contrarian Bot", Email = "contrarian@bots.test", PasswordHash = BCrypt.Net.BCrypt.HashPassword("bot-" + Guid.NewGuid()), Role = UserRole.Investor, WalletBalance = 100_000_000m, IsBot = true, BotStyle = "Contrarian" },
            new User { FullName = "Noise Trader Bot", Email = "noise@bots.test", PasswordHash = BCrypt.Net.BCrypt.HashPassword("bot-" + Guid.NewGuid()), Role = UserRole.Investor, WalletBalance = 100_000_000m, IsBot = true, BotStyle = "Noise" }
        );

        // ---- A few companies already listed ----
        var stocks = new[]
        {
            new Stock { Symbol = "NHPC", CompanyName = "Nepal Hydro Power", Sector = "Energy", CurrentPrice = 245.50m, PreviousClose = 241.00m, TotalShares = 5_000_000 },
            new Stock { Symbol = "NTC", CompanyName = "Nepal Telecom", Sector = "Telecom", CurrentPrice = 612.00m, PreviousClose = 618.50m, TotalShares = 4_000_000 },
            new Stock { Symbol = "NABIL", CompanyName = "Nabil Bank", Sector = "Banking", CurrentPrice = 485.00m, PreviousClose = 480.00m, TotalShares = 3_000_000 },
            new Stock { Symbol = "HIDCL", CompanyName = "Hydroelectricity Investment", Sector = "Finance", CurrentPrice = 198.00m, PreviousClose = 199.50m, TotalShares = 2_500_000 },
            new Stock { Symbol = "SHIVM", CompanyName = "Shivam Cements", Sector = "Manufacturing", CurrentPrice = 340.00m, PreviousClose = 336.00m, TotalShares = 1_800_000 }
        };
        db.Stocks.AddRange(stocks);
        db.Settings.AddRange(
            new Setting { Key = "Currency", Value = "NPR" },
            new Setting { Key = "CurrencySymbol", Value = "Rs." }
        );

        // ---- Welcome news ----
        db.NewsItems.AddRange(
            new NewsItem { Headline = "NEPSE-style exchange simulator is open for business.", CreatedAt = DateTime.UtcNow },
            new NewsItem { Headline = "New investors get Rs. 100,000 virtual cash to practise with.", CreatedAt = DateTime.UtcNow }
        );

        await db.SaveChangesAsync();

        // ---- Give the bots shares so they can sell ----
        var bots = db.Users.Where(u => u.IsBot).ToList();
        foreach (var stock in stocks)
        {
            foreach (var bot in bots)
            {
                db.Holdings.Add(new Holding
                {
                    UserId = bot.Id,
                    StockId = stock.Id,
                    Quantity = 50_000,
                    AverageBuyPrice = stock.PreviousClose
                });
            }
        }

        // ---- Starting price history: a wobbly walk for each stock, one point every 30 seconds ----
        // This gives the candlestick chart 80 candles to show from the very first screen.
        var now = DateTime.UtcNow;
        foreach (var stock in stocks)
        {
            var random = new Random(stock.Id * 17 + 3);
            var price = stock.PreviousClose;
            const int points = 80;

            for (var i = points; i >= 0; i--)
            {
                // Pull gently towards the current price, with a little random wobble.
                var gap = (stock.CurrentPrice - price) / Math.Max(i, 1);
                var wobble = price * (decimal)((random.NextDouble() - 0.5) * 0.004);
                price = Math.Max(1m, Math.Round(price + gap * 0.5m + wobble, 2));

                db.PricePoints.Add(new PricePoint
                {
                    StockId = stock.Id,
                    Price = price,
                    RecordedAt = now.AddSeconds(-i * 30)
                });
            }
        }

        await db.SaveChangesAsync();
    }
}
