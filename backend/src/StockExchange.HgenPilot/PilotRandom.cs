using System.Security.Cryptography;
using System.Text;

namespace StockExchange.HgenPilot;

/// <summary>Counter-free deterministic RNG keyed by plan seed and logical action.</summary>
public sealed class PilotRandom
{
    private ulong _state;

    public PilotRandom(string key)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        _state = BitConverter.ToUInt64(hash, 0);
        if (_state == 0) _state = 0x9E3779B97F4A7C15UL;
    }

    public static PilotRandom For(int seed, string label) => new(FormattableString.Invariant($"{seed}:{label}"));

    private ulong NextUInt64()
    {
        _state += 0x9E3779B97F4A7C15UL;
        var z = _state;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    public int NextInt(int minInclusive, int maxExclusive)
    {
        if (maxExclusive <= minInclusive)
            throw new ArgumentOutOfRangeException(nameof(maxExclusive));
        var range = (ulong)((long)maxExclusive - minInclusive);
        return (int)(minInclusive + (long)(NextUInt64() % range));
    }

    public double NextDouble() => (NextUInt64() >> 11) * (1.0 / 9007199254740992.0);
}
