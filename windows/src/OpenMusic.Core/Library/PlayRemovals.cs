using System.Globalization;
using System.Text.Json.Nodes;

namespace OpenMusic.Core.Library;

/// <summary>
/// Plays taken out of the statistics on purpose, so neither the hub nor a History that still has the song brings them
/// back: single ones (Remove from History) and everything up to a moment (Clear › History and Statistics). Saved beside
/// the play log (<c>play-log-removed.json</c>, times as Unix seconds) and passed on through the hub. Port of
/// Sources/SonglessLogic/PlayRemovals.swift, with the same cases (Fixtures/play-removals.json).
/// <para>Each play has a version: when it played, or when it was put back (<see cref="PlayLog.Play.Restored"/>). It counts
/// only when that is later than every removal of it.</para>
/// </summary>
public sealed class PlayRemovals
{
    /// <param name="Song">The song's id (<c>&lt;provider&gt;:&lt;id&gt;</c>).</param>
    /// <param name="At">When it played, Unix seconds.</param>
    /// <param name="Removed">When the play was removed, Unix seconds.</param>
    /// <param name="Synced">On the hub already.</param>
    public sealed record Removal(string Song, long At, long Removed, bool Synced = false)
    {
        /// <summary>The play's id, the same on every device.</summary>
        public string Id => string.Create(CultureInfo.InvariantCulture, $"{Song}@{At}");
    }

    /// <summary>A clock that is ahead by more than this (seconds) doesn't count.</summary>
    private const long Slack = 60;
    /// <summary>Removals are kept this long (seconds): History could still hold the song.</summary>
    private const long KeepFor = 366 * 86_400;
    private static readonly long Window = (long)PlayLog.SamePlay.TotalSeconds;

    private readonly List<Removal> _removed = [];
    private bool _clearedSynced;

    public IReadOnlyList<Removal> Removed => _removed;
    /// <summary>Every play with a version up to this (Unix seconds) is gone.</summary>
    public long? Cleared { get; private set; }

    public bool IsEmpty => _removed.Count == 0 && Cleared is null;

    /// <summary>Whether a play counts.</summary>
    public bool Accepts(string song, long at, long version) =>
        !(version <= Cleared) && !_removed.Any(r => r.Song == song && Math.Abs(r.At - at) < Window && r.Removed >= version);

    public bool Accepts(PlayLog.Play play) => IsEmpty || Accepts(play.Track.Id, play.Second, play.Version);

    /// <summary>The plays that count, of a whole log.</summary>
    public List<PlayLog.Play> Accepted(IEnumerable<PlayLog.Play> plays)
    {
        if (IsEmpty) return [.. plays];
        var songs = _removed.ToLookup(r => r.Song, StringComparer.Ordinal);
        return [.. plays.Where(p => !(p.Version <= Cleared) && !songs[p.Track.Id].Any(r => Math.Abs(r.At - p.Second) < Window && r.Removed >= p.Version))];
    }

    // MARK: Here

    /// <summary><paramref name="plays"/> were removed here.</summary>
    public void Remove(IEnumerable<PlayLog.Play> plays, DateTimeOffset now)
    {
        foreach (var play in plays) Note(new Removal(play.Track.Id, play.Second, Math.Max(now.ToUnixTimeSeconds(), play.Version)));
        Trim(now);
    }

    /// <summary>Everything was cleared here; <paramref name="plays"/> is what was in the log.</summary>
    public void Clear(IReadOnlyList<PlayLog.Play> plays, DateTimeOffset now)
    {
        var seconds = now.ToUnixTimeSeconds();
        // A play just put back is a second ahead. One dated far ahead (a wrong clock) goes on its own, so the plays to come
        // aren't taken for old ones.
        var before = plays.Select(p => p.Version).Where(v => v <= seconds + Slack).Append(seconds).Max();
        Cleared = Math.Max(Cleared ?? 0, before);
        _clearedSynced = false;
        _removed.RemoveAll(r => r.Removed <= before);
        Remove(plays.Where(p => p.Version > before), now);
    }

    /// <summary><paramref name="play"/> put back (Undo, a restored backup): its version is later than its removal. Unchanged
    /// when it wasn't removed.</summary>
    public PlayLog.Play Restoring(PlayLog.Play play, DateTimeOffset now)
    {
        if (Accepts(play)) return play;
        var last = _removed.Where(r => r.Song == play.Track.Id && Math.Abs(r.At - play.Second) < Window).Select(r => r.Removed).Append(Cleared ?? 0).Max();
        return play with { Restored = DateTimeOffset.FromUnixTimeSeconds(Math.Max(now.ToUnixTimeSeconds(), last + 1)), Synced = null };
    }

    // MARK: From the hub

    /// <summary>Another device removed the play <paramref name="id"/> (<c>&lt;song&gt;@&lt;unix seconds&gt;</c>) at
    /// <paramref name="time"/>. Returns the plays of <paramref name="log"/> that go: the same play can have another id here
    /// (heard a few seconds apart), and then that one's removal is passed on too.</summary>
    public List<PlayLog.Play> ApplyRemoval(string id, long time, IEnumerable<PlayLog.Play> log, DateTimeOffset now)
    {
        if (Parse(id) is not var (song, at)) return [];
        Note(new Removal(song, at, time, Synced: true));
        var gone = log.Where(p => p.Track.Id == song && Math.Abs(p.Second - at) < Window && p.Version <= time).ToList();
        foreach (var play in gone.Where(p => p.Id != id)) Note(new Removal(song, play.Second, time));
        Trim(now);
        return gone;
    }

    /// <summary>Another device cleared everything up to <paramref name="before"/>. Returns the plays of
    /// <paramref name="log"/> that go.</summary>
    public List<PlayLog.Play> ApplyClear(long before, IEnumerable<PlayLog.Play> log, DateTimeOffset now)
    {
        // A clock that is ahead there must not swallow the plays to come here.
        var limit = Math.Min(before, now.ToUnixTimeSeconds() + Slack);
        if (limit <= (Cleared ?? 0)) return [];
        Cleared = limit;
        _clearedSynced = true;
        _removed.RemoveAll(r => r.Removed <= limit);
        var gone = log.Where(p => p.Version <= before).ToList();
        // Plays already here with a time ahead are that clock's: they go one by one.
        foreach (var play in gone.Where(p => p.Version > limit)) Note(new Removal(play.Track.Id, play.Second, play.Version));
        return gone;
    }

    // MARK: To the hub

    /// <summary>Removals the hub hasn't got, the oldest first.</summary>
    public IReadOnlyList<Removal> Unsynced => [.. _removed.Where(r => !r.Synced)];
    /// <summary>The clear the hub hasn't got.</summary>
    public long? UnsyncedClear => _clearedSynced ? null : Cleared;

    /// <summary>The hub has the removal of this play (the one made at <paramref name="removed"/>). Whether that was news.</summary>
    public bool MarkSynced(string id, long removed)
    {
        var i = _removed.FindIndex(r => r.Removed == removed && !r.Synced && r.Id == id);
        if (i < 0) return false;
        _removed[i] = _removed[i] with { Synced = true };
        return true;
    }

    public bool MarkClearSynced(long before)
    {
        if (Cleared != before || _clearedSynced) return false;
        _clearedSynced = true;
        return true;
    }

    /// <summary>The hub's library was started again: what it hasn't got waits to be sent once more. Whether that is
    /// anything.</summary>
    /// <param name="has">The time (Unix seconds) of the hub's record with this id, null when it has none.</param>
    public bool HubStartedOver(Func<string, long?> has)
    {
        var changed = false;
        for (var i = 0; i < _removed.Count; i++)
        {
            if (!_removed[i].Synced || has(_removed[i].Id) >= _removed[i].Removed) continue;
            _removed[i] = _removed[i] with { Synced = false };
            changed = true;
        }
        if (!_clearedSynced || has(SharedRecords.PlaysClearedId) >= Cleared) return changed;
        _clearedSynced = false;
        return true;
    }

    // MARK: Private

    private void Note(Removal removal)
    {
        var i = _removed.FindIndex(r => r.At == removal.At && r.Song == removal.Song);
        if (i >= 0)
        {
            if (_removed[i].Removed >= removal.Removed)
            {
                if (removal.Synced && _removed[i].Removed == removal.Removed) _removed[i] = _removed[i] with { Synced = true };
                return;
            }
            _removed.RemoveAt(i);
        }
        _removed.Add(removal);
    }

    private void Trim(DateTimeOffset now) => _removed.RemoveAll(r => r.Removed < now.ToUnixTimeSeconds() - KeepFor);

    internal static (string Song, long At)? Parse(string id)
    {
        var mark = id.LastIndexOf('@');
        return mark > 0 && long.TryParse(id.AsSpan(mark + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var at) ? (id[..mark], at) : null;
    }

    // MARK: JSON (the iPhone's shape)

    /// <summary>As it is now, for work on another thread.</summary>
    internal PlayRemovals Copy() => From(ToNode());

    internal JsonObject ToNode()
    {
        var removed = new JsonArray();
        foreach (var r in _removed)
        {
            var node = new JsonObject { ["song"] = r.Song, ["at"] = r.At, ["removed"] = r.Removed };
            if (r.Synced) node["synced"] = true;
            removed.Add((JsonNode)node);
        }
        var root = new JsonObject { ["removed"] = removed };
        if (Cleared is { } cleared)
        {
            root["cleared"] = cleared;
            if (_clearedSynced) root["clearedSynced"] = true;
        }
        return root;
    }

    internal static PlayRemovals From(JsonNode? data)
    {
        var removals = new PlayRemovals();
        if (data is not JsonObject root) return removals;
        if (root["removed"] is JsonArray list)
        {
            foreach (var node in list.OfType<JsonObject>())
            {
                if (SharedRecords.String(node["song"]) is { } song && SharedRecords.Long(node["at"]) is { } at && SharedRecords.Long(node["removed"]) is { } removed)
                    removals._removed.Add(new Removal(song, at, removed, IsTrue(node["synced"])));
            }
        }
        removals.Cleared = SharedRecords.Long(root["cleared"]);
        removals._clearedSynced = IsTrue(root["clearedSynced"]);
        return removals;

        static bool IsTrue(JsonNode? node) => node is JsonValue v && v.TryGetValue<bool>(out var on) && on;
    }
}
