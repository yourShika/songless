using Songless.Hub.Engine;

namespace Songless.Hub.Accounts;

/// <summary>
/// The limits on guessing the password (PROTOCOL.md section 4a). In memory, and each door by itself: tries from the internet
/// never block signing in at home. Not thread-safe: <see cref="HubEngine"/> calls it under its lock.
/// </summary>
internal sealed class SignInLimiter
{
    public const int FreePerName = 5;
    public const int InternetFailures = 60;
    public const int FailuresPerSource = 20;
    public const int MaxRemembered = 1_000;
    private const int MaxKeyLength = 64;
    private static readonly long Window = (long)TimeSpan.FromMinutes(10).TotalMilliseconds;
    private static readonly long Forgotten = (long)TimeSpan.FromHours(24).TotalMilliseconds;

    private sealed class Failures
    {
        public int Count { get; set; }
        public long Last { get; set; }
    }

    /// <summary>A try that counts as failed until it is known not to be.</summary>
    internal sealed record Try(HubDoor Door, string Source, string Name, long At, long Before);

    private readonly Dictionary<(HubDoor Door, string Name), Failures> _names = [];
    private readonly Dictionary<string, List<long>> _sources = new(StringComparer.Ordinal);
    private readonly List<long> _internet = [];

    /// <summary>Counts a try as failed before the password is looked at, so that several at once can't slip past. Returns how
    /// long to wait instead (ms) when it isn't allowed; then nothing was counted.</summary>
    public long? Begin(HubDoor door, string source, string name, long now, out Try? started)
    {
        started = null;
        name = Key(name);
        Sweep(now);
        if (door == HubDoor.Internet && _internet.Count >= InternetFailures) return _internet[^InternetFailures] + Window - now;
        var tries = _sources.GetValueOrDefault(source);
        if (door == HubDoor.Home && tries?.Count >= FailuresPerSource)
            return tries[^FailuresPerSource] + Window - now;
        _names.TryGetValue((door, name), out var known);
        if (known is not null && known.Last + Wait(known.Count) is var until && until > now) return until - now;

        started = new Try(door, source, name, now, known?.Last ?? 0);
        if (known is null)
        {
            if (_names.Keys.Count(k => k.Door == door) >= MaxRemembered) _names.Remove(_names.Where(n => n.Key.Door == door).MinBy(n => n.Value.Last).Key);
            _names[(door, name)] = known = new Failures();
        }
        known.Count++;
        known.Last = now;
        if (door == HubDoor.Internet) _internet.Add(now);
        else
        {
            if (tries is null)
            {
                if (_sources.Count >= MaxRemembered) _sources.Remove(_sources.MinBy(s => s.Value[^1]).Key);
                _sources[source] = tries = [];
            }
            tries.Add(now);
        }
        return null;
    }

    /// <summary>The password was right: the name's failures are forgotten.</summary>
    public void Succeeded(Try started)
    {
        Uncount(started);
        _names.Remove((started.Door, started.Name));
    }

    /// <summary>No password was looked at: as if the try had never been.</summary>
    public void TakeBack(Try started)
    {
        Uncount(started);
        if (!_names.TryGetValue((started.Door, started.Name), out var known)) return;
        if (--known.Count <= 0) _names.Remove((started.Door, started.Name));
        else if (known.Last == started.At && started.Before > 0) known.Last = started.Before;
    }

    private void Uncount(Try started)
    {
        if (started.Door == HubDoor.Internet) _internet.Remove(started.At);
        else if (_sources.TryGetValue(started.Source, out var tries) && tries.Remove(started.At) && tries.Count == 0) _sources.Remove(started.Source);
    }

    /// <summary><c>user unlock</c>. The counts that aren't a name's go too: they may be what keeps the owner out.</summary>
    public void Unlock(string name)
    {
        name = Key(name);
        _names.Remove((HubDoor.Home, name));
        _names.Remove((HubDoor.Internet, name));
        _sources.Clear();
        _internet.Clear();
    }

    public void Sweep(long now)
    {
        foreach (var (key, known) in _names.Where(n => n.Value.Last + Forgotten <= now).ToList()) _names.Remove(key);
        foreach (var (source, tries) in _sources.ToList())
        {
            tries.RemoveAll(at => at + Window <= now);
            if (tries.Count == 0) _sources.Remove(source);
        }
        _internet.RemoveAll(at => at + Window <= now);
    }

    /// <summary>Tests: failures counted for a name.</summary>
    internal int CountOf(HubDoor door, string name) => _names.TryGetValue((door, Key(name)), out var known) ? known.Count : 0;

    /// <summary>How long after its last failure a name has to wait (ms): nothing for the first five, then 30 s, doubled each time
    /// up to 15 minutes.</summary>
    internal static long Wait(int failures) => failures < FreePerName ? 0
        : failures >= FreePerName + 5 ? 15 * 60_000
        : 30_000L << (failures - FreePerName);

    private static string Key(string name) => name.Length <= MaxKeyLength ? name : name[..MaxKeyLength];
}
