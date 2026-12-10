using System.Security.Cryptography;
using System.Text;
using Songless.Hub.Protocol;

namespace Songless.Hub.Pairing;

internal readonly record struct RedeemOutcome(bool Ok, string? ErrorCode, long? RetryAfterMs);

/// <summary>
/// One-time pairing codes and the limits on guessing them. Not thread-safe: <see cref="HubEngine"/> calls it under its lock.
/// <list type="bullet">
/// <item>A code is 8 random digits, valid for <see cref="Lifetime"/>, usable once. At most <see cref="MaxActiveCodes"/> at a time.</item>
/// <item>Every wrong attempt counts against every active code; a code that collected <see cref="FailuresPerCode"/> is
/// withdrawn. Guessing one code therefore succeeds with probability ≤ 10 / 10^8.</item>
/// <item>One source (IP address) may fail <see cref="FailuresPerSource"/> times per minute; after that it gets
/// <c>rateLimited</c> without its code being looked at.</item>
/// <item>More than <see cref="GlobalFailures"/> failures in 10 minutes from anywhere lock pairing for 10 minutes.</item>
/// </list>
/// </summary>
internal sealed class PairingManager
{
    public const int MaxActiveCodes = 5;
    public const int FailuresPerCode = 10;
    public const int FailuresPerSource = 5;
    public const int GlobalFailures = 30;
    private static readonly long SourceWindowMs = (long)TimeSpan.FromMinutes(1).TotalMilliseconds;
    private static readonly long GlobalWindowMs = (long)TimeSpan.FromMinutes(10).TotalMilliseconds;

    private sealed class ActiveCode(string code, long expiresAt)
    {
        public string Code { get; } = code;
        public long ExpiresAt { get; } = expiresAt;
        public int Failures { get; set; }
    }

    private readonly List<ActiveCode> _codes = [];
    private readonly Dictionary<string, Queue<long>> _sourceFailures = new(StringComparer.Ordinal);
    private readonly Queue<long> _globalFailures = new();
    private long _lockedUntil;

    public TimeSpan Lifetime { get; }

    /// <summary>Raised (under the engine's lock) when a code is withdrawn after too many wrong attempts.</summary>
    public event Action<string>? CodeWithdrawn;

    public PairingManager(TimeSpan lifetime) => Lifetime = lifetime;

    public bool HasActiveCode(long now) => _codes.Any(c => c.ExpiresAt > now);

    public (string Code, long ExpiresAt) Create(long now)
    {
        Purge(now);
        if (_codes.Count >= MaxActiveCodes) _codes.RemoveAt(0);
        string code;
        do code = RandomNumberGenerator.GetInt32(0, 100_000_000).ToString("D8", System.Globalization.CultureInfo.InvariantCulture);
        while (_codes.Any(c => c.Code == code));
        var expiresAt = now + (long)Lifetime.TotalMilliseconds;
        _codes.Add(new ActiveCode(code, expiresAt));
        return (code, expiresAt);
    }

    public RedeemOutcome Redeem(string rawCode, string source, long now)
    {
        Purge(now);
        if (_lockedUntil > now) return new(false, ErrorCodes.RateLimited, _lockedUntil - now);
        if (_sourceFailures.TryGetValue(source, out var failures) && failures.Count >= FailuresPerSource)
            return new(false, ErrorCodes.RateLimited, failures.Peek() + SourceWindowMs - now);

        var code = PairingCodes.Normalize(rawCode);
        ActiveCode? match = null;
        if (PairingCodes.IsWellFormed(code))
        {
            var given = Encoding.ASCII.GetBytes(code);
            foreach (var candidate in _codes)
                if (CryptographicOperations.FixedTimeEquals(given, Encoding.ASCII.GetBytes(candidate.Code)))
                    match = candidate;
        }
        if (match is not null)
        {
            _codes.Remove(match);
            return new(true, null, null);
        }

        // A wrong attempt.
        if (failures is null) _sourceFailures[source] = failures = new Queue<long>();
        failures.Enqueue(now);
        _globalFailures.Enqueue(now);
        if (_globalFailures.Count > GlobalFailures)
        {
            _lockedUntil = now + GlobalWindowMs;
            _globalFailures.Clear();
        }
        foreach (var active in _codes.ToList())
        {
            if (++active.Failures < FailuresPerCode) continue;
            _codes.Remove(active);
            CodeWithdrawn?.Invoke(active.Code);
        }
        return new(false, ErrorCodes.InvalidCode, null);
    }

    private void Purge(long now)
    {
        _codes.RemoveAll(c => c.ExpiresAt <= now);
        foreach (var (source, queue) in _sourceFailures.ToList())
        {
            while (queue.Count > 0 && queue.Peek() + SourceWindowMs <= now) queue.Dequeue();
            if (queue.Count == 0) _sourceFailures.Remove(source);
        }
        while (_globalFailures.Count > 0 && _globalFailures.Peek() + GlobalWindowMs <= now) _globalFailures.Dequeue();
    }

    /// <summary>For the sweep: drop expired codes and old counters.</summary>
    public void Sweep(long now) => Purge(now);
}
