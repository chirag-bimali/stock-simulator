using Microsoft.EntityFrameworkCore;
using StockExchange.Application.Contracts;
using StockExchange.Domain.Entities;
using StockExchange.Domain.Enums;

namespace StockExchange.Application.Services;

/// <summary>Admin-only tasks: manage stocks and users, see overall numbers, market settings.</summary>
public class AdminService
{
    public const string CurrencyKey = "Currency";
    public const string CurrencySymbolKey = "CurrencySymbol";
    private readonly IAppDatabase _db;

    public AdminService(IAppDatabase db)
    {
        _db = db;
    }

    public async Task<StockView> CreateStockAsync(CreateStockRequest request)
    {
        var symbol = Input.RequiredText(request.Symbol, "Symbol").ToUpperInvariant();
        var name = Input.RequiredText(request.CompanyName, "Company name");
        var sector = Input.RequiredText(request.Sector, "Sector");
        var price = Input.PositiveAmount(request.OpeningPrice, "Opening price");
        var shares = Input.PositiveWholeNumber(request.TotalShares, "Total shares");

        if (await _db.Stocks.AnyAsync(s => s.Symbol == symbol))
            throw new AppProblem($"A stock with the symbol {symbol} already exists.");

        var stock = new Stock
        {
            Symbol = symbol,
            CompanyName = name,
            Sector = sector,
            CurrentPrice = price,
            PreviousClose = price,
            TotalShares = shares,
            IsActive = true,
            ListedAt = DateTime.UtcNow
        };
        _db.Stocks.Add(stock);
        await _db.SaveChangesAsync();

        // Give the bots a starting slice so they can trade this new stock too.
        await BotHoldings.GiveBotsSharesAsync(_db, stock);

        _db.NewsItems.Add(new NewsItem { Headline = $"{name} ({symbol}) started trading at {price:N2}.", CreatedAt = DateTime.UtcNow });
        await _db.SaveChangesAsync();

        return new StockView(stock.Id, stock.Symbol, stock.CompanyName, stock.Sector,
            stock.CurrentPrice, stock.PreviousClose, 0, stock.TotalShares, 0);
    }

    public async Task<List<UserView>> GetUsersAsync()
    {
        return await _db.Users
            .OrderBy(u => u.Id)
            .Select(u => new UserView(u.Id, u.FullName, u.Email, u.Role.ToString(), u.WalletBalance, u.JoinedAt, u.IsBot, u.IsAutomated))
            .ToListAsync();
    }

    public Task<UserView> MarkAutomatedAsync(int userId) => _db.InTransactionAsync(async () =>
    {
        await _db.LockWalletAsync(userId);
        var user = await _db.Users.SingleOrDefaultAsync(u => u.Id == userId) ?? throw new AppProblem("User not found.", 404);
        if (user.Role != UserRole.Investor || user.IsBot)
            throw new AppProblem("Only a dedicated investor account can be marked automated.");
        if (await _db.PaymentAttempts.AnyAsync(a => a.UserId == userId && a.Status == PaymentAttemptStatus.Pending))
            throw new AppProblem("Resolve pending checkouts before marking this account automated.", 409);
        user.IsAutomated = true;
        await _db.SaveChangesAsync();
        return new UserView(user.Id, user.FullName, user.Email, user.Role.ToString(), user.WalletBalance, user.JoinedAt, user.IsBot, user.IsAutomated);
    });

    public Task<UserView> ChangeUserRoleAsync(int userId, UpdateUserRoleRequest request) => _db.InTransactionAsync(async () =>
    {
        await _db.LockWalletAsync(userId);
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId)
                   ?? throw new AppProblem("User not found.", 404);

        if (!Enum.TryParse<UserRole>(request.Role, true, out var role))
            throw new AppProblem("Role must be Admin, Officer or Investor.");

        if (user.Role == UserRole.Admin && role != UserRole.Admin)
            throw new AppProblem("The admin account cannot lose its admin role.");
        if (user.IsAutomated && role != UserRole.Investor)
            throw new AppProblem("An automated account must remain an investor.");

        user.Role = role;
        await _db.SaveChangesAsync();
        return new UserView(user.Id, user.FullName, user.Email, user.Role.ToString(), user.WalletBalance, user.JoinedAt, user.IsBot, user.IsAutomated);
    });

    public async Task<DashboardStats> GetStatsAsync()
    {
        var today = DateTime.UtcNow.Date;
        var tradesToday = await _db.Trades.Where(t => t.TradedAt >= today).ToListAsync();

        return new DashboardStats(
            await _db.Users.CountAsync(u => !u.IsBot),
            await _db.Users.CountAsync(u => u.Role == UserRole.Investor && !u.IsBot),
            await _db.Stocks.CountAsync(s => s.IsActive),
            await _db.Ipos.CountAsync(i => i.Status == IpoStatus.Open),
            tradesToday.Count,
            tradesToday.Count,
            tradesToday.Sum(t => t.TotalValue),
            await _db.Orders.CountAsync(o => o.Status == OrderStatus.Open || o.Status == OrderStatus.PartiallyFilled));
    }

    /// <summary>Every order in the market, newest first, for the admin dashboard.</summary>
    public async Task<List<OrderView>> GetAllOrdersAsync()
    {
        var orders = await _db.Orders.OrderByDescending(o => o.CreatedAt).Take(200).ToListAsync();
        var symbols = (await _db.Stocks.ToListAsync()).ToDictionary(s => s.Id, s => s.Symbol);
        return orders.Select(o => TradingService.ToView(o, symbols.GetValueOrDefault(o.StockId, ""))).ToList();
    }

    /// <summary>Every trade in the market, newest first, for the admin dashboard.</summary>
    public async Task<List<TradeView>> GetAllTradesAsync()
    {
        var trades = await _db.Trades.OrderByDescending(t => t.TradedAt).Take(200).ToListAsync();
        var symbols = (await _db.Stocks.ToListAsync()).ToDictionary(s => s.Id, s => s.Symbol);
        var names = (await _db.Users.ToListAsync()).ToDictionary(u => u.Id, u => u.FullName);
        return trades.Select(t => new TradeView(t.Id, t.StockId, symbols.GetValueOrDefault(t.StockId, ""),
            t.Quantity, t.Price, t.TotalValue,
            names.GetValueOrDefault(t.BuyerId, "Unknown"), names.GetValueOrDefault(t.SellerId, "Unknown"),
            t.TradedAt)).ToList();
    }

    public async Task<string> GetCurrencyAsync()
    {
        var setting = await _db.Settings.FirstOrDefaultAsync(s => s.Key == CurrencyKey);
        return setting?.Value ?? "NPR";
    }

    public async Task<string> GetCurrencySymbolAsync()
    {
        var setting = await _db.Settings.FirstOrDefaultAsync(s => s.Key == CurrencySymbolKey);
        return setting?.Value ?? "Rs.";
    }

    public async Task SetCurrencyAsync(string code, string symbol)
    {
        var cleanCode = Input.RequiredText(code, "Currency code").ToUpperInvariant();
        var cleanSymbol = Input.RequiredText(symbol, "Currency symbol");
        await UpsertSettingAsync(CurrencyKey, cleanCode);
        await UpsertSettingAsync(CurrencySymbolKey, cleanSymbol);
        await _db.SaveChangesAsync();
    }

    private async Task UpsertSettingAsync(string key, string value)
    {
        var setting = await _db.Settings.FirstOrDefaultAsync(s => s.Key == key);
        if (setting == null) _db.Settings.Add(new Setting { Key = key, Value = value });
        else setting.Value = value;
    }
}
