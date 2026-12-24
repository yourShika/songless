using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using OpenMusic.Core.Support;

namespace OpenMusic.Core.Library;

/// <summary>
/// The audio of YouTube Music songs that were played (Swift: <c>PlayedSongs</c>, same rules). A song heard again comes
/// from here: YouTube isn't asked for it, so it blocks this network less often, and it also plays while it does. Holds
/// up to <see cref="Limit"/>; the songs not heard for the longest time make room. Not a download: it may go at any time.
/// Thread-safe.
/// </summary>
public sealed class PlayedSongs
{
    /// <summary>One song. <paramref name="Duration"/> and <paramref name="LoudnessDb"/> as its stream had them.</summary>
    public sealed record Entry(string Id, string File, long Bytes, double? Duration, double? LoudnessDb, DateTimeOffset Used);

    /// <summary>What a fetch saved into the folder.</summary>
    public readonly record struct Fetched(string File, long Bytes, double? Duration, double? LoudnessDb);

    public const long Megabyte = 1_000_000;
    /// <summary>The limits offered, in megabytes; 0: nothing is kept.</summary>
    public static readonly IReadOnlyList<int> Limits = [0, 500, 1000, 2000, 5000];
    public const int DefaultLimit = 1000;
    /// <summary>A long set isn't kept: it would push out a dozen songs.</summary>
    public const double LongestSong = 15 * 60;
    /// <summary>This much stays free on the disk.</summary>
    public const long Reserve = 1000 * Megabyte;
    /// <summary>A song that couldn't be fetched isn't tried again for this long.</summary>
    public static readonly TimeSpan Rest = TimeSpan.FromMinutes(30);
    private const string IndexName = "played.json";

    private readonly Lock _lock = new();
    private readonly Dictionary<string, Entry> _songs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _failed = new(StringComparer.Ordinal);
    private readonly HashSet<string> _running = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _turn = new(1, 1);
    private readonly Func<DateTimeOffset> _now;
    private readonly Func<string, long?> _free;
    private long _limit;

    public string Folder { get; }
    public Action<string>? Log { get; set; }
    /// <summary>A song came or went (any thread).</summary>
    public event Action? Changed;

    public PlayedSongs(string folder, long limit, Func<DateTimeOffset>? clock = null, Func<string, long?>? freeSpace = null)
    {
        Folder = folder;
        _limit = Math.Max(0, limit);
        _now = clock ?? (() => DateTimeOffset.UtcNow);
        _free = freeSpace ?? FreeSpace;
        foreach (var entry in Read(Path.Combine(folder, IndexName)))
            if (File.Exists(Path.Combine(folder, entry.File))) _songs[entry.Id] = entry;
        Sweep();
        lock (_lock) Trim(0, null);
    }

    /// <summary>Bytes to hold at most; 0 keeps nothing and empties it.</summary>
    public long Limit
    {
        get { lock (_lock) return _limit; }
        set
        {
            bool changed;
            lock (_lock)
            {
                _limit = Math.Max(0, value);
                changed = Trim(0, null);
                if (changed) Write();
            }
            if (changed) Changed?.Invoke();
        }
    }

    public int Count { get { lock (_lock) return _songs.Count; } }
    public long TotalBytes { get { lock (_lock) return _songs.Values.Sum(s => s.Bytes); } }
    public bool Has(Track track) { lock (_lock) return _songs.ContainsKey(track.Id); }

    /// <summary>The kept audio of a song as a stream, or null. It counts as heard now.</summary>
    public PlayableStream? StreamOf(Track track)
    {
        SettleOne(track.Id);
        Entry? entry;
        string path;
        lock (_lock)
        {
            if (!_songs.TryGetValue(track.Id, out entry)) return null;
            path = Path.Combine(Folder, entry.File);
            if (!File.Exists(path))
            {
                _songs.Remove(track.Id);
                Write();
                return null;
            }
            // Asked several times per song (opened, measured): written once a minute at most.
            var now = _now();
            if (now - entry.Used > TimeSpan.FromMinutes(1))
            {
                _songs[track.Id] = entry with { Used = now };
                Write();
            }
        }
        return new PlayableStream(new Uri(path)) { Duration = entry.Duration, LoudnessDb = entry.LoudnessDb, MimeType = MimeOf(entry.File) };
    }

    /// <summary>Has every kept file looked at once (<paramref name="settle"/> makes it playable in its place, or says no): one it
    /// refuses goes, and the song is fetched again. A song asked for before its turn is looked at there and then
    /// (<see cref="StreamOf"/>). A file in use, or one that can't be read now, is left for the next time. Returns at once;
    /// the task is over when all were looked at.</summary>
    public Task Settle(Func<string, bool> settle)
    {
        List<string> all;
        lock (_lock)
        {
            all = [.. _songs.Keys];
            (_settle, _unsettled) = (settle, [.. all]);
        }
        return Task.Run(() =>
        {
            foreach (var id in all) SettleOne(id);
        });
    }

    private Func<string, bool>? _settle;
    private HashSet<string> _unsettled = [];
    private readonly Lock _settling = new();

    /// <summary>One file at a time. A song stays unsettled until it was looked at, so who asks for it meanwhile waits.</summary>
    private void SettleOne(string id)
    {
        lock (_lock) if (!_unsettled.Contains(id)) return;
        lock (_settling)
        {
            try
            {
                Entry? entry;
                lock (_lock) if (!_unsettled.Contains(id) || !_songs.TryGetValue(id, out entry)) return;
                var path = Path.Combine(Folder, entry.File);
                var plays = _settle!(path);
                lock (_lock)
                {
                    if (!_songs.TryGetValue(id, out var now) || now.File != entry.File) return;
                    if (!plays)
                    {
                        _songs.Remove(id);
                        TryDelete(path);
                    }
                    else if (new FileInfo(path).Length is var bytes && bytes != now.Bytes) _songs[id] = now with { Bytes = bytes };
                    else return;
                    Write();
                }
                if (plays) return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
            finally
            {
                lock (_lock) _unsettled.Remove(id);
            }
        }
        Log?.Invoke("played songs: one couldn't be played and is gone");
        Changed?.Invoke();
    }

    /// <summary>A kept song's file for another device, by the song's id. It doesn't count as heard.</summary>
    public (string Path, Entry Entry)? Giving(string id)
    {
        lock (_lock)
            return _songs.TryGetValue(id, out var entry) && Path.Combine(Folder, entry.File) is var path && File.Exists(path) ? (path, entry) : null;
    }

    /// <summary>Whether the song is worth fetching now: YouTube's, not too long, not here, and not just failed.</summary>
    public bool Wants(Track track)
    {
        if (track.Provider != ProviderId.YouTubeMusic || track.Duration is > LongestSong) return false;
        lock (_lock)
        {
            return _limit > 0 && !_songs.ContainsKey(track.Id) && !_running.Contains(track.Id)
                && !(_failed.TryGetValue(track.Id, out var at) && _now() - at < Rest);
        }
    }

    /// <summary>Fetches the song (<paramref name="fetch"/> saves a file into <see cref="Folder"/>), one at a time. False
    /// when it wasn't wanted or couldn't be had.</summary>
    /// <param name="waits">False: beside the one that is being fetched (it comes from somewhere else).</param>
    public async Task<bool> KeepAsync(Track track, Func<CancellationToken, Task<Fetched>> fetch, bool waits = true, CancellationToken ct = default)
    {
        if (!Wants(track)) return false;
        lock (_lock) if (!_running.Add(track.Id)) return false;
        try
        {
            if (waits) await _turn.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (_free(Folder) is { } free && free < Reserve) return false;
                Directory.CreateDirectory(Folder);
                var got = await fetch(ct).ConfigureAwait(false);
                lock (_lock)
                {
                    if (got.Bytes <= 0 || got.Bytes > _limit)
                    {
                        // Too big, or turned off meanwhile. (Without a file: nobody had it, and it may be tried another way.)
                        if (got.File is { Length: > 0 } file) TryDelete(Path.Combine(Folder, file));
                        return false;
                    }
                    Trim(got.Bytes, null);
                    _songs[track.Id] = new Entry(track.Id, got.File, got.Bytes, got.Duration ?? track.Duration, got.LoudnessDb, _now());
                    Write();
                }
                Log?.Invoke($"played songs: kept one, {got.Bytes / 1000} kB, {Count} songs");
            }
            finally
            {
                if (waits) _turn.Release();
            }
        }
        catch (Exception e)
        {
            if (e is OperationCanceledException && ct.IsCancellationRequested) return false;
            lock (_lock)
            {
                if (_failed.Count > 300) _failed.Clear();
                _failed[track.Id] = _now();
            }
            Log?.Invoke($"played songs: couldn't keep one ({e.GetType().Name})");
            return false;
        }
        finally
        {
            lock (_lock) _running.Remove(track.Id);
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>A kept file didn't play: it goes, and the song streams. Also when it went already while it was open (made room
    /// for others, or refused by <see cref="Settle"/>). False when <paramref name="file"/> was never kept here, or is
    /// another song's.</summary>
    public bool Drop(Track track, Uri file)
    {
        if (!file.IsFile) return false;
        var path = Path.GetFullPath(file.LocalPath);
        lock (_lock)
        {
            bool Is(Entry kept) => string.Equals(Path.GetFullPath(Path.Combine(Folder, kept.File)), path, StringComparison.OrdinalIgnoreCase);
            if (!_songs.TryGetValue(track.Id, out var entry) || !Is(entry))
                return string.Equals(Path.GetDirectoryName(path), Path.GetFullPath(Folder), StringComparison.OrdinalIgnoreCase) && !_songs.Values.Any(Is);
            _songs.Remove(track.Id);
            _failed[track.Id] = _now();
            TryDelete(Path.Combine(Folder, entry.File));
            Write();
        }
        Log?.Invoke("played songs: one couldn't be played and is gone");
        Changed?.Invoke();
        return true;
    }

    public void Clear()
    {
        lock (_lock)
        {
            foreach (var entry in _songs.Values) TryDelete(Path.Combine(Folder, entry.File));
            _songs.Clear();
            _failed.Clear();
            Write();
        }
        Changed?.Invoke();
    }

    /// <summary>Makes room for <paramref name="coming"/> bytes, the longest unheard first. Under the lock.</summary>
    private bool Trim(long coming, string? spare)
    {
        var total = _songs.Values.Sum(s => s.Bytes) + coming;
        if (total <= _limit) return false;
        foreach (var entry in _songs.Values.Where(s => s.Id != spare).OrderBy(s => s.Used).ThenBy(s => s.Id, StringComparer.Ordinal).ToList())
        {
            if (total <= _limit) break;
            _songs.Remove(entry.Id);
            TryDelete(Path.Combine(Folder, entry.File));
            total -= entry.Bytes;
        }
        return true;
    }

    /// <summary>Files nothing lists any more: a fetch the app was closed in, one that was still playing when it went.</summary>
    private void Sweep()
    {
        try
        {
            if (!Directory.Exists(Folder)) return;
            var known = _songs.Values.Select(s => s.File).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var file in Directory.GetFiles(Folder))
                if (Path.GetFileName(file) is { } name && !name.StartsWith(IndexName, StringComparison.OrdinalIgnoreCase) && !known.Contains(name)) TryDelete(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static List<Entry> Read(string path)
    {
        var entries = new List<Entry>();
        try
        {
            if (!File.Exists(path) || JsonNode.Parse(File.ReadAllText(path)) is not JsonArray array) return entries;
            foreach (var node in array.OfType<JsonObject>())
            {
                if (node["id"]?.GetValue<string>() is not { Length: > 0 } id || node["file"]?.GetValue<string>() is not { Length: > 0 } file
                    || Path.GetFileName(file) != file) continue;
                entries.Add(new Entry(id, file, node["bytes"]?.GetValue<long>() ?? 0, node["duration"]?.GetValue<double>(), node["loudnessDB"]?.GetValue<double>(),
                    DateTimeOffset.FromUnixTimeSeconds(node["used"]?.GetValue<long>() ?? 0)));
            }
        }
        // It only costs asking YouTube again.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException or FormatException or ArgumentException) { }
        return entries;
    }

    private void Write()
    {
        var array = new JsonArray();
        foreach (var s in _songs.Values.OrderBy(s => s.Used))
        {
            var node = new JsonObject { ["id"] = s.Id, ["file"] = s.File, ["bytes"] = s.Bytes, ["used"] = s.Used.ToUnixTimeSeconds() };
            if (s.Duration is { } d && double.IsFinite(d)) node["duration"] = d;
            if (s.LoudnessDb is { } l && double.IsFinite(l)) node["loudnessDB"] = l;
            array.Add((JsonNode)node);
        }
        try
        {
            Directory.CreateDirectory(Folder);
            var path = Path.Combine(Folder, IndexName);
            File.WriteAllText(path + ".tmp", array.ToJsonString(), Encoding.UTF8);
            File.Move(path + ".tmp", path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log?.Invoke($"played songs: couldn't save the list ({e.GetType().Name})");
        }
    }

    private static string MimeOf(string file) => Path.GetExtension(file).ToLowerInvariant() switch
    {
        ".mp3" => "audio/mpeg", ".webm" => "audio/webm", ".ogg" => "audio/ogg", ".wav" => "audio/wav", _ => "audio/mp4",
    };

    private static long? FreeSpace(string folder)
    {
        try { return new DriveInfo(Path.GetFullPath(folder)).AvailableFreeSpace; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    private static void TryDelete(string path)
    {
        // One that plays right now stays until the next start (Sweep).
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>"Off", "500 MB", "2 GB".</summary>
    public static string Label(int megabytes, string off) => megabytes == 0 ? off
        : megabytes < 1000 ? $"{megabytes} MB" : (megabytes / 1000.0).ToString("0.#", CultureInfo.CurrentCulture) + " GB";
}
