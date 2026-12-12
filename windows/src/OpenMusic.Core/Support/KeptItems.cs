namespace OpenMusic.Core.Support;

/// <summary>
/// What services answered, kept by key with its age, and which answers are due again: a page opened again shows what's
/// kept and asks anew behind it once that is older than <see cref="MaxAge"/>, or gone (forgotten after a change, or never
/// there because the service failed). Not thread-safe.
/// </summary>
public sealed class KeptItems(Func<DateTimeOffset>? clock = null)
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(20);
    /// <summary>A service that failed isn't asked again at every visit: not before this.</summary>
    public static readonly TimeSpan MissRest = TimeSpan.FromMinutes(2);

    private readonly Func<DateTimeOffset> _clock = clock ?? (() => DateTimeOffset.UtcNow);
    private readonly Dictionary<string, (object Item, DateTimeOffset At)> _items = [];
    private readonly Dictionary<string, DateTimeOffset> _missed = [];

    public bool TryGet<T>(string key, out T value)
    {
        if (_items.TryGetValue(key, out var hit) && hit.Item is T item)
        {
            value = item;
            return true;
        }
        value = default!;
        return false;
    }

    public void Set(string key, object value)
    {
        _items[key] = (value, _clock());
        _missed.Remove(key);
    }

    /// <summary>What's kept under <paramref name="key"/> was compared with the service and is current.</summary>
    public void Touch(string key)
    {
        if (_items.TryGetValue(key, out var kept)) _items[key] = (kept.Item, _clock());
    }

    /// <summary>The service was asked for <paramref name="key"/> and failed.</summary>
    public void NoteMissed(string key) => _missed[key] = _clock();

    /// <summary>Something is kept under <paramref name="key"/>, loaded more than <see cref="MaxAge"/> ago.</summary>
    public bool IsStale(string key) => _items.TryGetValue(key, out var kept) && _clock() - kept.At > MaxAge;

    /// <summary>Nothing is kept under <paramref name="key"/>, and its service didn't just fail (<see cref="NoteMissed"/>).</summary>
    public bool IsMissing(string key) => !_items.ContainsKey(key) && !(_missed.TryGetValue(key, out var at) && _clock() - at < MissRest);

    public void Remove(string key) => RemoveWhere(k => k == key);

    public void RemoveWhere(Func<string, bool> match)
    {
        foreach (var key in _items.Keys.Where(match).ToList()) _items.Remove(key);
        foreach (var key in _missed.Keys.Where(match).ToList()) _missed.Remove(key);
    }

    public void Clear()
    {
        _items.Clear();
        _missed.Clear();
    }

    /// <summary>Everything kept counts as loaded long ago (the app's self-test).</summary>
    public void AgeAll()
    {
        foreach (var (key, kept) in _items.ToList()) _items[key] = (kept.Item, _clock() - MaxAge - MaxAge);
    }
}
