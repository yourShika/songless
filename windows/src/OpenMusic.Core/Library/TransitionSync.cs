using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace OpenMusic.Core.Library;

// Port of Sources/SonglessLogic/Flow/TransitionSync.swift (TransitionLedger): Flow's transitions on the Songless Hub,
// hub/PROTOCOL.md section 7a, collection "transition". Same rules; Fixtures/swift/transition-sync.json is both tests'.

/// <summary>What the PC keeps of its transitions for the hub (settings.json <c>transitionSync</c>): when each one last
/// changed here and when each one was reset (Unix ms, by record id).</summary>
public sealed class TransitionSyncState
{
    [JsonPropertyName("changes")] public Dictionary<string, long> Changes { get; set; } = new(StringComparer.Ordinal);
    [JsonPropertyName("removals")] public Dictionary<string, long> Removals { get; set; } = new(StringComparer.Ordinal);
    /// <summary>The transitions beside it are kept by an app that knows their places, and were read from a hub as such. An
    /// app from before writes them all without the places, and drops this: <see cref="LibrarySync.NeedsEverything"/> then.</summary>
    [JsonPropertyName("places")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool HasPlaces { get; set; }
    /// <summary>The same for the next song's tempo, which came later.</summary>
    [JsonPropertyName("tempo")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool HasTempo { get; set; }
}

/// <summary>A transition picked for one song (how it goes into whatever comes next) or made in the editor for one pair.</summary>
public enum TransitionKind
{
    Song,
    Pair,
}

/// <summary>What <see cref="TransitionLedger.Receive"/> asks the settings to do: set a transition, or reset it
/// (<paramref name="Choice"/> null).</summary>
public sealed record TransitionOutcome(TransitionKind Kind, string Key, TransitionChoice? Choice);

/// <summary>
/// Flow's transitions on the Songless Hub: when each one last changed on this PC, the ones reset to the default (kept as
/// removals, so the other devices reset them too), and the newest-wins rule for another device's records.
/// <para>The ledger doesn't hold the transitions (<see cref="FlowSettings"/> does). It compares what it saw last with
/// what is there now (<see cref="Observe(FlowSettings)"/>, after every change), so every way a transition changes counts
/// (the menu, the editor, a restored backup), and a record from another device is taken as seen before it reaches the
/// settings (<see cref="Apply"/>), so it never goes back out as a change made here.</para>
/// Single-threaded: use from the UI thread, like the settings.
/// </summary>
public sealed class TransitionLedger
{
    public const string Collection = "transition";
    /// <summary>FlowSettings' caps: past them the oldest is pushed out to make room (not a reset, so not sent as one).</summary>
    public const int MaxSongs = 2000;
    public const int MaxPairs = 5000;
    /// <summary>Removals kept at most; past it the oldest are forgotten.</summary>
    public const int MaxRemovals = 7000;
    /// <summary>The time a transition saved before the ledger existed gets: older than any change anyone made since, so a
    /// device that already has a newer one keeps it, and the first device to send one wins over another's from before.</summary>
    public const long LegacyStamp = 1000;
    /// <summary>The hub refuses longer ids (and the whole put with them).</summary>
    public const int MaxIdLength = 256;

    private readonly Func<long> _now;
    private Dictionary<string, TransitionChoice>? _seenSongs;
    private Dictionary<string, TransitionChoice>? _seenPairs;
    /// <summary>Something here is to be sent once more, whole (<see cref="Receive"/>).</summary>
    private bool _isWhole;
    // Keys another device's records brought in since the last look (taken as seen, so the look can't tell they are new;
    // the cap may have pushed others out to make room for them).
    private readonly HashSet<string> _arrivedSongs = new(StringComparer.Ordinal);
    private readonly HashSet<string> _arrivedPairs = new(StringComparer.Ordinal);

    /// <param name="state">What was saved (changed in place, so saving it saves the ledger); null starts empty.</param>
    /// <param name="now">The clock, Unix ms.</param>
    public TransitionLedger(TransitionSyncState? state = null, Func<long>? now = null)
    {
        State = state ?? new TransitionSyncState();
        State.Changes ??= new(StringComparer.Ordinal);
        State.Removals ??= new(StringComparer.Ordinal);
        _now = now ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    }

    public TransitionSyncState State { get; }

    /// <summary>When each transition here last changed (Unix ms), by record id.</summary>
    public IReadOnlyDictionary<string, long> Changes => State.Changes;

    /// <summary>When each transition was reset to the default (Unix ms), by record id.</summary>
    public IReadOnlyDictionary<string, long> Removals => State.Removals;

    /// <summary>A transition was changed or reset here (to send).</summary>
    public event Action? LocalChanged;

    /// <summary>A record's id: <c>song:&lt;song id&gt;</c> or <c>pair:&lt;song id&gt;&gt;&lt;song id&gt;</c>.</summary>
    public static string Id(TransitionKind kind, string key) => (kind == TransitionKind.Song ? "song:" : "pair:") + key;

    /// <summary>The kind and key of a record's id; null for one this version doesn't know.</summary>
    public static (TransitionKind Kind, string Key)? Parse(string id)
    {
        var colon = id.IndexOf(':', StringComparison.Ordinal);
        if (colon < 0 || colon == id.Length - 1) return null;
        TransitionKind? kind = id[..colon] switch { "song" => TransitionKind.Song, "pair" => TransitionKind.Pair, _ => null };
        return kind is { } k ? (k, id[(colon + 1)..]) : null;
    }

    /// <summary>Whether another device's record replaces what this device has: <paramref name="changed"/> is when the
    /// transition here last changed, <paramref name="removed"/> when it was reset here (at most one is set). The hub's own
    /// rule: the later one wins, and on a tie a removal wins; between two transitions made at the same moment the hub kept
    /// the one it got first, which is the one it sends, so that one is taken too.</summary>
    public static bool Takes(long updatedAt, bool deleted, long? changed, long? removed)
    {
        _ = deleted; // the same rule either way (kept so the call reads like the record)
        if (changed is { } c) return updatedAt >= c;
        if (removed is { } r) return updatedAt > r;
        return true;
    }

    /// <summary>Whether the ledger knows of this record id (for pruning what a hub was known to have).</summary>
    public bool Tracks(string id) => State.Changes.ContainsKey(id) || State.Removals.ContainsKey(id);

    // MARK: This PC's changes

    /// <summary>Looks at <paramref name="flow"/>'s transitions as they are now (see the other overload).</summary>
    public bool Observe(FlowSettings flow) => Observe(flow.Transitions, flow.PairTransitions, _now());

    /// <summary>Looks at the transitions as they are now. The first look of a run stamps the ones without a time with
    /// <see cref="LegacyStamp"/>; later looks stamp what changed since with <paramref name="now"/> (later than its last
    /// time, so it beats what this device had) and keep a removal for each one reset. One pushed out by the cap only loses
    /// its time. Returns whether anything changed here that should go to the hub (and raises <see cref="LocalChanged"/>).</summary>
    public bool Observe(IReadOnlyDictionary<string, TransitionChoice> songs, IReadOnlyDictionary<string, TransitionChoice> pairs, long now)
    {
        bool send;
        if (_seenSongs is not { } oldSongs || _seenPairs is not { } oldPairs) send = FirstLook(songs, pairs, now);
        else
        {
            var a = Compare(TransitionKind.Song, oldSongs, songs, _arrivedSongs, MaxSongs, now);
            var b = Compare(TransitionKind.Pair, oldPairs, pairs, _arrivedPairs, MaxPairs, now);
            TrimRemovals();
            send = a || b;
        }
        _seenSongs = new Dictionary<string, TransitionChoice>(songs, StringComparer.Ordinal);
        _seenPairs = new Dictionary<string, TransitionChoice>(pairs, StringComparer.Ordinal);
        _arrivedSongs.Clear();
        _arrivedPairs.Clear();
        if (send) LocalChanged?.Invoke();
        return send;
    }

    private bool FirstLook(IReadOnlyDictionary<string, TransitionChoice> songs, IReadOnlyDictionary<string, TransitionChoice> pairs, long now)
    {
        var send = false;
        foreach (var (kind, values) in new[] { (TransitionKind.Song, songs), (TransitionKind.Pair, pairs) })
        {
            foreach (var key in values.Keys)
            {
                var id = Id(kind, key);
                if (State.Changes.ContainsKey(id)) continue;
                // Set again while nothing watched, after a reset: a change of now. Otherwise saved before the ledger.
                State.Changes[id] = State.Removals.Remove(id, out var removed) ? Math.Max(now, removed + 1) : LegacyStamp;
                send = true;
            }
        }
        // Times of transitions that aren't there any more (gone while nothing watched): dropped, not sent as resets.
        foreach (var id in State.Changes.Keys.ToList())
        {
            if (Parse(id) is not { } p || !(p.Kind == TransitionKind.Song ? songs : pairs).ContainsKey(p.Key)) State.Changes.Remove(id);
        }
        TrimRemovals();
        return send;
    }

    private bool Compare(TransitionKind kind, Dictionary<string, TransitionChoice> old, IReadOnlyDictionary<string, TransitionChoice> now,
        HashSet<string> arrived, int cap, long time)
    {
        // The cap pushes the oldest out only to make room for one that came in (set here, or another device's): at the cap
        // with one new. Without one, what went was reset, also while the list is over the cap (a restored backup joins
        // without it, and a reset there pushes nothing out).
        var madeRoom = now.Count >= cap && (now.Keys.Any(k => !old.ContainsKey(k)) || arrived.Any(now.ContainsKey));
        var send = false;
        foreach (var (key, choice) in now)
        {
            if (old.TryGetValue(key, out var was) && (ReferenceEquals(was, choice) || was.Equals(choice))) continue;
            Stamp(Id(kind, key), time);
            send = true;
        }
        foreach (var key in old.Keys)
        {
            if (now.ContainsKey(key)) continue;
            var id = Id(kind, key);
            State.Changes.Remove(id, out var last);
            // At the cap one came in and the oldest went: the other devices keep theirs.
            if (madeRoom) continue;
            State.Removals[id] = Math.Max(time, last + 1);
            send = true;
        }
        return send;
    }

    private void Stamp(string id, long now)
    {
        State.Removals.Remove(id, out var removed);
        var last = Math.Max(State.Changes.GetValueOrDefault(id), removed);
        State.Changes[id] = Math.Max(now, last + 1);
    }

    private void TrimRemovals()
    {
        if (State.Removals.Count <= MaxRemovals) return;
        var oldest = State.Removals.OrderBy(p => p.Value).ThenBy(p => p.Key, StringComparer.Ordinal).Take(State.Removals.Count - MaxRemovals).ToList();
        foreach (var (id, _) in oldest) State.Removals.Remove(id);
    }

    // MARK: Another device's changes

    /// <summary>Another device's record (<paramref name="choice"/> null when it is a reset, or when its data couldn't be
    /// read). Returns what to do to the settings when it is newer than what this device has (<see cref="Takes"/>), and
    /// takes it as seen, so the change it makes isn't sent back; null when it is older, unreadable or of a kind this
    /// version doesn't know. Removals past <see cref="MaxRemovals"/> are forgotten at the next look.</summary>
    public TransitionOutcome? Receive(string id, long updatedAt, bool deleted, TransitionChoice? choice)
    {
        if (Parse(id) is not { } p || updatedAt <= 0 || (!deleted && choice is null)) return null;
        long? changed = State.Changes.TryGetValue(id, out var c) ? c : null;
        long? removed = State.Removals.TryGetValue(id, out var r) ? r : null;
        if (!Takes(updatedAt, deleted, changed, removed)) return null;
        var seen = p.Kind == TransitionKind.Song ? _seenSongs : _seenPairs;
        var arrived = p.Kind == TransitionKind.Song ? _arrivedSongs : _arrivedPairs;
        // The same change as it came back from an app that dropped its tempo, places or exact length (to a hub that was started
        // again, or to another one): what is here stays, just newer, so the others get it whole again.
        if (!deleted && updatedAt == changed && seen?.GetValueOrDefault(p.Key) is { } mine && mine.IsLeftBy(choice!))
        {
            State.Changes[id] = updatedAt + 1;
            _isWhole = true;
            return null;
        }
        if (deleted)
        {
            State.Changes.Remove(id);
            State.Removals[id] = updatedAt;
            seen?.Remove(p.Key);
            arrived.Remove(p.Key);
            return new(p.Kind, p.Key, null);
        }
        State.Removals.Remove(id);
        State.Changes[id] = updatedAt;
        if (seen is not null)
        {
            if (!seen.ContainsKey(p.Key)) arrived.Add(p.Key);
            seen[p.Key] = choice!;
        }
        return new(p.Kind, p.Key, choice);
    }

    /// <summary>Another device's records into <paramref name="flow"/> (records of other collections are skipped): the
    /// newer ones set or reset its transitions, the caps push out the oldest others, and <see cref="FlowSettings.Changed"/>
    /// runs once (the app saves). Returns how many changed something.</summary>
    public int Apply(FlowSettings flow, IEnumerable<SharedRecord> records)
    {
        // A change here not looked at yet is stamped first, so a record can't take its place unseen.
        Observe(flow);
        int applied = 0, taken = 0, songs = flow.Transitions.Count, pairs = flow.PairTransitions.Count;
        var touched = new HashSet<string>(StringComparer.Ordinal);
        foreach (var record in records)
        {
            if (record.Collection != Collection) continue;
            var choice = record.Deleted ? null : SharedRecords.TransitionFrom(record.Data);
            if (Receive(record.Id, record.UpdatedAt, record.Deleted, choice) is not { } outcome) continue;
            taken++;
            var values = outcome.Kind == TransitionKind.Song ? flow.Transitions : flow.PairTransitions;
            if (outcome.Choice is null)
            {
                if (values.Remove(outcome.Key)) applied++;
            }
            else if (!values.TryGetValue(outcome.Key, out var had) || !had.Equals(outcome.Choice))
            {
                values[outcome.Key] = outcome.Choice;
                touched.Add(Id(outcome.Kind, outcome.Key));
                applied++;
            }
        }
        var send = _isWhole;
        _isWhole = false;
        // Even a record taken without changing a transition (a removal of one not here, the same one again) changed the
        // times, so the settings are saved.
        if (taken == 0 && !send) return 0;
        // Only to make room: a list a restored backup left over the cap doesn't shrink here.
        Trim(flow.Transitions, TransitionKind.Song, Math.Max(MaxSongs, songs), touched);
        Trim(flow.PairTransitions, TransitionKind.Pair, Math.Max(MaxPairs, pairs), touched);
        // What the caps pushed out only loses its time here.
        Observe(flow);
        flow.Changed?.Invoke();
        if (send) LocalChanged?.Invoke();
        return applied;
    }

    /// <summary>Over the cap: the oldest go first (as FlowSettings does), the ones that just came in last.</summary>
    private static void Trim(Dictionary<string, TransitionChoice> values, TransitionKind kind, int cap, HashSet<string> keep)
    {
        if (values.Count <= cap) return;
        foreach (var key in values.Keys.Where(k => !keep.Contains(Id(kind, k))).Take(values.Count - cap).ToList()) values.Remove(key);
        foreach (var key in values.Keys.Take(values.Count - cap).ToList()) values.Remove(key);
    }

    // MARK: Sending

    /// <summary>The transitions changed or reset here (or taken from another hub) since this hub had them:
    /// <paramref name="known"/> is the time of each one the hub has from here or sent here. Oldest change first; ids the hub
    /// would refuse are left out.</summary>
    public IReadOnlyList<SharedRecord> Pending(IReadOnlyDictionary<string, long> known, FlowSettings flow)
    {
        var records = new List<SharedRecord>();
        foreach (var (id, at) in State.Changes)
        {
            if (at <= known.GetValueOrDefault(id) || id.Length > MaxIdLength || Parse(id) is not { } p) continue;
            var values = p.Kind == TransitionKind.Song ? flow.Transitions : flow.PairTransitions;
            if (values.TryGetValue(p.Key, out var choice) && choice is not null) records.Add(SharedRecords.ForTransition(id, at, choice));
        }
        foreach (var (id, at) in State.Removals)
        {
            if (at <= known.GetValueOrDefault(id) || id.Length > MaxIdLength) continue;
            records.Add(SharedRecords.TransitionRemoval(id, at));
        }
        return [.. records.OrderBy(r => r.UpdatedAt).ThenBy(r => r.Id, StringComparer.Ordinal)];
    }
}
