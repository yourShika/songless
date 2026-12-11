using System.Text.Json;
using System.Text.Json.Serialization;
using OpenMusic.Core.Support;

namespace OpenMusic.Core.Library;

// Port of iOS/OpenMusic/Stats/PlayLog.swift (each play: PlayRecord in Sources/SonglessLogic/PlayRecord.swift). The
// file is what the iPhone writes (JSONEncoder defaults: `at` as seconds since 2001), so the two can be compared or
// moved by hand.

/// <summary>
/// Every play, kept for statistics and the yearly Recap: History keeps only the last songs, one entry each; this keeps
/// them all. Plays from other devices come in through the Songless Hub. A null path keeps everything in memory (demo
/// runs, tests). Single-threaded: use from the UI thread.
/// </summary>
public sealed class PlayLog
{
    /// <summary>One play.</summary>
    public sealed record Play
    {
        [JsonPropertyName("track")] public required Track Track { get; init; }
        [JsonPropertyName("at")] [JsonConverter(typeof(SwiftDateConverter))] public DateTimeOffset At { get; init; }
        /// <summary>About how long it played: the song's length, at most 10 minutes; 3 minutes when unknown.</summary>
        [JsonPropertyName("seconds")] public double Seconds { get; init; }
        /// <summary>On the hub already (sent from here, or heard from there).</summary>
        [JsonPropertyName("synced")] public bool? Synced { get; init; }

        /// <summary>The same on every device: <c>&lt;provider&gt;:&lt;id&gt;@&lt;unix seconds&gt;</c>.</summary>
        [JsonIgnore] public string Id => $"{Track.Id}@{At.ToUnixTimeSeconds()}";
    }

    /// <summary>Plays of the same song closer together than this are the same play (heard twice, or from two devices).</summary>
    public static readonly TimeSpan SamePlay = TimeSpan.FromSeconds(90);

    private readonly string? _path;
    private readonly TimeSpan _saveDelay;
    private readonly Lock _fileLock = new();
    private List<Play> _plays = [];
    /// <summary>Play times per track id, for the duplicate rule.</summary>
    private Dictionary<string, List<DateTimeOffset>> _byTrack = [];
    private long _version;
    private long _written;
    private bool _saveScheduled;
    /// <summary>The first version written after plays were taken out on purpose: that write also replaces the .bak, so
    /// it doesn't keep them (under <see cref="_fileLock"/>).</summary>
    private long _backUpFrom = long.MaxValue;

    /// <param name="path">play-log.json, or null for memory only.</param>
    /// <param name="saveDelay">Changes in a row are written together this long after the first (on the caller's
    /// context, written on the thread pool); zero writes at once. <see cref="Flush"/> writes what is pending.</param>
    public PlayLog(string? path, TimeSpan saveDelay = default)
    {
        _path = path;
        _saveDelay = saveDelay;
        if (path is null) return;
        // A damaged file is set aside and the last good version (play-log.json.bak) read instead; a play that can't be
        // read is left out and the rest kept. Nothing is written over unseen (JsonFileStore).
        _file = JsonFileStore<List<Play>>.Lenient(path, Decode);
        if (_file.Load() is { } saved) Reset(saved.OrderBy(p => p.At));
        // Partly read: what was read is written back at once (the file as it was is kept aside), so the next start reads
        // a clean file instead of copying it aside and telling again.
        if (Problem is { PartlyRead: true, SavesBlocked: false }) Write([.. _plays], ++_version);
    }

    private readonly JsonFileStore<List<Play>>? _file;

    /// <summary>What went wrong reading play-log.json at launch, for a notice. Null when it read fine or there was none.</summary>
    public JsonFileProblem? Problem => _file?.Problem;

    /// <summary>Why the saved file couldn't be read in full, for the log.</summary>
    public string? LoadError => Problem?.Error;

    /// <summary>The file's plays; one that can't be read (or has no song) is left out and counted. Throws when the file
    /// isn't a list of plays at all.</summary>
    internal static (List<Play> Plays, int Skipped) Decode(byte[] bytes)
    {
        try
        {
            var all = OpenMusicJson.Deserialize(bytes, OpenMusicJsonContext.Default.ListPlay) ?? throw new JsonException("no plays");
            var good = all.Where(p => p is not null && QueueStore.IsWellFormed(p.Track)).ToList();
            return (good, all.Count - good.Count);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or NotSupportedException)
        {
            // One bad play fails the whole list: read them one by one instead.
        }
        using var document = JsonDocument.Parse(bytes);
        if (document.RootElement.ValueKind != JsonValueKind.Array) throw new JsonException("not a list of plays");
        var info = (System.Text.Json.Serialization.Metadata.JsonTypeInfo<Play>)OpenMusicJsonContext.Default.GetTypeInfo(typeof(Play))!;
        var plays = new List<Play>();
        var skipped = 0;
        foreach (var element in document.RootElement.EnumerateArray())
        {
            try
            {
                if (element.Deserialize(info) is { } play && QueueStore.IsWellFormed(play.Track)) plays.Add(play);
                else skipped++;
            }
            catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException or NotSupportedException)
            {
                skipped++;
            }
        }
        return (plays, skipped);
    }

    /// <summary>Oldest first.</summary>
    public IReadOnlyList<Play> Plays => _plays;

    public bool IsEmpty => _plays.Count == 0;

    /// <summary>Raised after every change.</summary>
    public event Action? Changed;

    /// <summary>Raised after plays were added here (not from another device): the hub sends them on.</summary>
    public event Action? LocalChanged;

    /// <summary>Plays not on the hub yet, oldest first.</summary>
    public IReadOnlyList<Play> Unsynced => [.. _plays.Where(p => p.Synced != true)];

    public void Record(PlayedTrack played) => Merge([played]);

    /// <summary>Adds plays not in the log yet (the same song within 90 s of one already there is the same play).</summary>
    public void Merge(IEnumerable<PlayedTrack> played)
    {
        var added = false;
        foreach (var p in played)
        {
            if (Has(p.Track.Id, p.PlayedAt)) continue;
            var extra = p.Track.Extra.Where(e => e.Key == "substituteFor").ToDictionary(e => e.Key, e => e.Value);
            var track = p.Track with { Extra = extra };
            var seconds = Math.Min(600, track.Duration is > 0 and var d ? d : 180);
            Insert(new Play { Track = track, At = p.PlayedAt, Seconds = seconds });
            added = true;
        }
        if (!added) return;
        Save();
        LocalChanged?.Invoke();
    }

    /// <summary>Plays from another device (already on the hub).</summary>
    public void MergeRemote(IEnumerable<Play> remote)
    {
        var added = false;
        foreach (var play in remote)
        {
            if (Has(play.Track.Id, play.At)) continue;
            Insert(play with { Synced = true });
            added = true;
        }
        if (added) Save();
    }

    /// <summary>Plays from a restored backup: the ones not here yet join (the same rule as <see cref="Merge"/>), as
    /// they were, and count as not on the hub yet (it keeps one record per play, so sending one it has changes nothing).
    /// Returns how many joined.</summary>
    public int Restore(IEnumerable<Play> plays)
    {
        var added = 0;
        foreach (var play in plays)
        {
            if (Has(play.Track.Id, play.At)) continue;
            Insert(play with { Synced = null });
            added++;
        }
        if (added == 0) return 0;
        Save();
        LocalChanged?.Invoke();
        return added;
    }

    public void MarkSynced(IEnumerable<string> ids)
    {
        var set = ids.ToHashSet(StringComparer.Ordinal);
        if (set.Count == 0) return;
        var changed = false;
        for (var i = 0; i < _plays.Count; i++)
        {
            if (_plays[i].Synced == true || !set.Contains(_plays[i].Id)) continue;
            _plays[i] = _plays[i] with { Synced = true };
            changed = true;
        }
        if (changed) Save();
    }

    /// <summary>History's Remove and Clear: the same plays leave the statistics (here only).</summary>
    public void Forget(IEnumerable<PlayedTrack> played)
    {
        var list = played.ToList();
        var before = _plays.Count;
        var kept = _plays.Where(play => !list.Any(p => p.Track.Id == play.Track.Id && (p.PlayedAt - play.At).Duration() < SamePlay)).ToList();
        if (kept.Count == before) return;
        Reset(kept);
        SaveRemoving();
    }

    public void ForgetAll()
    {
        if (_plays.Count == 0) return;
        Reset([]);
        SaveRemoving();
    }

    /// <summary>Plays were taken out on purpose: the write also replaces play-log.json.bak, so a damaged file later can't
    /// bring them back from there.</summary>
    private void SaveRemoving()
    {
        lock (_fileLock) _backUpFrom = _version + 1;
        Save();
    }

    /// <summary>Writes pending changes now (at exit).</summary>
    public void Flush()
    {
        if (_path is null || Interlocked.Read(ref _written) == _version) return;
        Write([.. _plays], _version);
    }

    private bool Has(string trackId, DateTimeOffset at) =>
        _byTrack.TryGetValue(trackId, out var times) && times.Any(t => (t - at).Duration() < SamePlay);

    private void Insert(Play play)
    {
        // After every play at or before it (binary search for the upper bound).
        int lo = 0, hi = _plays.Count;
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            if (_plays[mid].At <= play.At) lo = mid + 1;
            else hi = mid;
        }
        _plays.Insert(lo, play);
        Index(play);
    }

    private void Reset(IEnumerable<Play> plays)
    {
        _plays = [.. plays];
        _byTrack = [];
        foreach (var play in _plays) Index(play);
    }

    private void Index(Play play)
    {
        if (!_byTrack.TryGetValue(play.Track.Id, out var times)) _byTrack[play.Track.Id] = times = [];
        times.Add(play.At);
    }

    private void Save()
    {
        _version++;
        Changed?.Invoke();
        if (_path is null) return;
        if (_saveDelay <= TimeSpan.Zero)
        {
            Flush();
            return;
        }
        if (_saveScheduled) return;
        _saveScheduled = true;
        _ = SaveLaterAsync();
    }

    private async Task SaveLaterAsync()
    {
        // Resumes on the caller's context (the UI thread in the app), where the list may be read.
        await Task.Delay(_saveDelay);
        _saveScheduled = false;
        if (Interlocked.Read(ref _written) == _version) return;
        var snapshot = _plays.ToList();
        var version = _version;
        await Task.Run(() => Write(snapshot, version));
    }

    private void Write(List<Play> snapshot, long version)
    {
        lock (_fileLock)
        {
            if (version <= Interlocked.Read(ref _written)) return;
            try
            {
                var backUp = version >= _backUpFrom;
                _file!.Save(OpenMusicJson.SerializeToUtf8(snapshot, OpenMusicJsonContext.Default.ListPlay), alsoAsBackup: backUp);
                if (backUp) _backUpFrom = long.MaxValue;
                Interlocked.Exchange(ref _written, version);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                SaveError?.Invoke(e.Message);
            }
        }
    }

    /// <summary>A save failed (disk full, no access); may be raised on a thread-pool thread.</summary>
    public event Action<string>? SaveError;
}
