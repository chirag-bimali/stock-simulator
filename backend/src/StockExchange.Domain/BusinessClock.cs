using System.Threading;

namespace StockExchange.Domain;

/// <summary>
/// Opt-in business clock for historical simulations. Outside a scope it returns real UTC and
/// leaves the normal signup bonus and bot-holding behaviour enabled, so the live app is unchanged.
/// Scopes flow through async calls and are intended for a single deterministic writer; no system
/// clock is ever changed.
/// </summary>
public static class BusinessClock
{
    private sealed record Frame(DateTime UtcNow, bool SignupBonusEnabled, bool BotHoldingsEnabled,
        int? PasswordWorkFactor);

    private static readonly AsyncLocal<Frame?> Current = new();

    public static DateTime UtcNow => Current.Value?.UtcNow ?? DateTime.UtcNow;

    public static bool SignupBonusEnabled => Current.Value?.SignupBonusEnabled ?? true;

    public static bool BotHoldingsEnabled => Current.Value?.BotHoldingsEnabled ?? true;

    public static int? PasswordWorkFactor => Current.Value?.PasswordWorkFactor;

    public static IDisposable Enter(DateTime utcNow, bool signupBonus = true, bool botHoldings = true,
        int? passwordWorkFactor = null)
    {
        var utc = utcNow.Kind switch
        {
            DateTimeKind.Utc => utcNow,
            DateTimeKind.Local => utcNow.ToUniversalTime(),
            _ => DateTime.SpecifyKind(utcNow, DateTimeKind.Utc)
        };

        var previous = Current.Value;
        Current.Value = new Frame(utc, signupBonus, botHoldings, passwordWorkFactor);
        return new Scope(previous);
    }

    private sealed class Scope(Frame? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Current.Value = previous;
        }
    }
}
