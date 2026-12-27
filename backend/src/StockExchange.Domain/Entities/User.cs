namespace StockExchange.Domain.Entities;

/// <summary>One person using the simulator. Every person has a role and a wallet.</summary>
public class User
{
    public int Id { get; set; }
    public string FullName { get; set; } = "";
    public string Email { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public Enums.UserRole Role { get; set; }

    /// <summary>True for the simulated traders that keep the market moving.</summary>
    public bool IsBot { get; set; }
    public bool IsAutomated { get; set; } // Dedicated external worker; never a built-in trading strategy.

    /// <summary>How a bot trades: "MarketMaker", "Momentum", "Contrarian" or "Noise".</summary>
    public string BotStyle { get; set; } = "";

    /// <summary>Cash the user can spend right now. Starts at the signup bonus and grows with deposits.</summary>
    public decimal WalletBalance { get; set; }

    public DateTime JoinedAt { get; set; } = BusinessClock.UtcNow;
}
