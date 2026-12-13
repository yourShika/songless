using Songless.Hub.Protocol;

namespace Songless.Hub.Party;

/// <summary>
/// The guests' searches on their way to the host's app, which asks the music service with its own account: at most twenty
/// a minute for the whole party, the same words are asked once in half an hour, and once at a time.
/// </summary>
public sealed class PartySearch
{
    public const int MaxResults = 20;
    public const int PerMinute = 20;
    private const int MaxKept = 200;
    private static readonly TimeSpan KeptFor = TimeSpan.FromMinutes(30), Limit = TimeSpan.FromSeconds(20);

    private readonly Lock _gate = new();
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<Track>>> _find;
    private readonly TimeProvider _time;
    private readonly Dictionary<string, (Task<IReadOnlyList<Track>> Found, long At)> _kept = new(StringComparer.Ordinal);
    private readonly PartyRoom.Bucket _all;

    /// <param name="find">The host's search, songs only. It throws when it can't.</param>
    /// <param name="time">The clock (tests).</param>
    public PartySearch(Func<string, CancellationToken, Task<IReadOnlyList<Track>>> find, TimeProvider? time = null)
    {
        _find = find;
        _time = time ?? TimeProvider.System;
        _all = new PartyRoom.Bucket(PerMinute, PerMinute / 60_000.0, Now);
    }

    private long Now => _time.GetUtcNow().ToUnixTimeMilliseconds();

    /// <summary>The words as they are asked and kept: one line, one space between them. Null: too short or too long.</summary>
    public static string? Clean(string? query)
    {
        if (query is null || query.Length > 4 * PartyRoom.MaxQuery) return null;
        var words = new string(query.Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var clean = string.Join(' ', words);
        return clean.Length is >= PartyRoom.MinQuery and <= PartyRoom.MaxQuery ? clean : null;
    }

    public async Task<IReadOnlyList<Track>> FindAsync(string query)
    {
        var key = query.ToLowerInvariant();
        Task<IReadOnlyList<Track>> found;
        lock (_gate)
        {
            var now = Now;
            if (_kept.TryGetValue(key, out var kept) && now - kept.At < KeptFor.TotalMilliseconds)
            {
                found = kept.Found;
            }
            else
            {
                if (!_all.Take(now)) throw new PartyRefusedException(PartyRefusals.Slow);
                found = AskAsync(query);
                _kept[key] = (found, now);
                if (_kept.Count > MaxKept) _kept.Remove(_kept.MinBy(k => k.Value.At).Key);
            }
        }
        try
        {
            return await found.ConfigureAwait(false);
        }
        catch (Exception e)
        {
            // Not kept: the next guest who looks for it asks again.
            lock (_gate)
                if (_kept.TryGetValue(key, out var kept) && kept.Found == found) _kept.Remove(key);
            if (e is PartyRefusedException) throw;
            throw new PartyRefusedException(PartyRefusals.Search);
        }
    }

    private async Task<IReadOnlyList<Track>> AskAsync(string query)
    {
        await Task.Yield();
        using var late = new CancellationTokenSource(Limit);
        var found = await _find(query, late.Token).WaitAsync(Limit).ConfigureAwait(false);
        return found.Take(MaxResults).ToList();
    }

    public void Clear()
    {
        lock (_gate) _kept.Clear();
    }
}
