using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenMusic.Core.Support;

namespace OpenMusic.Core.Library;

/// <summary>A song saved for offline listening (the iPhone's <c>DownloadedSong</c>).</summary>
public sealed record DownloadedSong
{
    /// <summary>The song as the listener chose it (a Spotify, YouTube Music or SoundCloud track).</summary>
    public required Track Track { get; init; }
    /// <summary>The YouTube Music copy whose audio was saved, when the song's own service can't be saved (Spotify) or only
    /// previews it (SoundCloud Go+). Null when the audio is the song's own.</summary>
    public Track? Source { get; init; }
    /// <summary>File name in the Downloads folder.</summary>
    public required string File { get; init; }
    public long Bytes { get; init; }
    public DateTimeOffset Date { get; init; }
    public double? Duration { get; init; }
    /// <summary>The Canvas clip saved with it (a file in the Downloads folder; iOS <c>canvasFile</c>).</summary>
    public string? CanvasFile { get; init; }
    /// <summary>The loudness its stream had (<see cref="PlayableStream.LoudnessDb"/>, iOS <c>loudnessDB</c>), so Sound Check
    /// works with the file too. Null in older downloads.</summary>
    public double? LoudnessDb { get; init; }
    /// <summary>The kind of the listener's device the file came from over the hub (<c>pc</c>, <c>iphone</c>); null when it was
    /// downloaded from its service (iOS <c>fromDevice</c>).</summary>
    public string? FromDevice { get; init; }

    public string Id => Track.Id;

    /// <summary>The id of the recording in the file: the copy's, else the song's own.</summary>
    public string AudioId => (Source ?? Track).Id;

    /// <summary>The id of the audio that plays for a song, with its download if there is one (Swift:
    /// <c>DownloadedSong.audioID(of:download:)</c>). Null for Spotify's own, which never plays here.</summary>
    public static string? AudioIdOf(Track track, DownloadedSong? download) =>
        (download is null ? track : download.Source ?? download.Track) is { Provider: not ProviderId.Spotify } audio ? audio.Id : null;

    /// <summary>Whether the saved audio makes way for <paramref name="chosen"/>, the version the listener picked for the song since:
    /// with a connection that one streams, without one the saved audio plays (Swift: <c>makesWay(for:online:)</c>).</summary>
    public bool MakesWayFor(Track? chosen, bool online) => online && chosen is not null && chosen.Id != AudioId;

    /// <summary>What a song that is asked for is kept as: a stand-in as the song it stands in for, with the copy that plays now
    /// as its audio (iOS <c>DownloadCenter.original(of:)</c>). Any other song is itself.</summary>
    public static (Track Song, Track? Source) Parts(Track asked)
    {
        if (!asked.Extra.ContainsKey("substituteFor")) return (asked, null);
        var song = SmartDownloads.Chosen(asked);
        // The service it stands in for isn't known here.
        if (song.Id != DownloadStore.SongId(asked)) return (asked, null);
        if (song.Id == asked.Id) return (song, null);
        var copy = WebLinks.AsItself(asked);
        return (song, copy with { Extra = copy.Extra.Where(e => e.Key != "downloaded").ToDictionary(e => e.Key, e => e.Value) });
    }

    /// <summary>Kept as the song it stands in for. Windows saved some under the copy's own id, where nothing found them.</summary>
    internal DownloadedSong UnderItsSong()
    {
        var (song, copy) = Parts(Track);
        return ReferenceEquals(song, Track) ? this : this with { Track = song, Source = Source ?? copy };
    }

    /// <summary>Whether the file holds another recording than the song: an 8D edit saved for it by an older version. A copy
    /// whose own title wasn't kept counts as the right one.</summary>
    internal bool IsAnotherVersion => Source is { } copy && (copy.Extra.ContainsKey("substituteTitle") || copy.Title != Track.Title)
        && !StandInRules.IsSameRecording(copy, Track);

    /// <summary>The track that plays it: the song itself, or its YouTube Music copy marked as standing in for it.</summary>
    public Track PlayableTrack
    {
        get
        {
            if (Source is not { } stand) return Track;
            var extra = WebLinks.SharedAs(Track, new Dictionary<string, string>(stand.Extra)
            {
                ["substituteFor"] = Track.Id,
                ["substituteFrom"] = Track.Provider.RawValue(),
                ["downloaded"] = "1",
            });
            // Now Playing's version mark reads the copy's own title. The song's own there: older versions didn't keep it.
            if (stand.Title != Track.Title) extra.TryAdd("substituteTitle", stand.Title);
            return stand with { Title = Track.Title, Artwork = Track.Artwork ?? stand.Artwork, Extra = extra };
        }
    }
}

/// <summary>
/// Songs saved for offline listening: the files in <c>&lt;data&gt;\Downloads</c> and an index of them
/// (<c>downloads.json</c>). The player's stream resolver asks it first, so a downloaded song plays from disk, online or
/// not. Thread-safe; <see cref="Changed"/> is raised on the thread that changed it.
/// </summary>
public sealed class DownloadStore
{
    public const string IndexFileName = "downloads.json";

    private readonly Lock _lock = new();
    private readonly Dictionary<string, DownloadedSong> _songs = [];
    private readonly string _index;

    public string Folder { get; }

    /// <summary>Any song was saved or removed.</summary>
    public event Action? Changed;

    /// <summary>What went wrong reading the index at launch (damaged and set aside, partly read, taken from the
    /// <c>.bak</c>), for a notice. The files stay either way. Null when it read fine or there was none.</summary>
    public JsonFileProblem? Problem => _file.Problem;

    /// <summary>Why the index couldn't be read in full, for the log.</summary>
    public string? LoadError => Problem?.Error;

    /// <summary>The songs the index named under their copy's id until now: downloaded by the listener, also where Smart
    /// Downloads didn't find them and saved them again.</summary>
    public IReadOnlyList<string> Repaired => _repaired;
    private readonly List<string> _repaired = [];
    /// <summary>The songs whose file holds another version, found when the index was read.</summary>
    private readonly HashSet<string> _anotherVersion = [];
    private readonly Func<string, Track?>? _chosen;

    private readonly JsonFileStore<List<DownloadedSong>> _file;

    /// <summary>How long changes to the index are gathered before it is written; null: each is written at once.</summary>
    private readonly TimeSpan? _gathers;
    private readonly Lock _disk = new();
    private bool _unwritten, _writeDue;
    private readonly ListedDownloads _listed = new();

    /// <summary>The gathered index couldn't be written. It is tried again with the next change and by <see cref="Flush"/>.</summary>
    public event Action<Exception>? WriteFailed;

    /// <param name="gathers">Many songs may come at once, and the whole index is written each time: with this it is written
    /// once for all changes of that time, off the caller's thread. Whoever sets it calls <see cref="Flush"/> before the app
    /// closes.</param>
    /// <param name="chosen">The copy the listener chose for a song, by the song's id (<see cref="StandInChoices.Choice"/>): a
    /// file with it holds what was asked for, whatever version it is.</param>
    public DownloadStore(string folder, TimeSpan? gathers = null, Func<string, Track?>? chosen = null)
    {
        Folder = folder;
        _chosen = chosen;
        _gathers = gathers;
        _index = Path.Combine(folder, IndexFileName);
        _file = JsonFileStore<List<DownloadedSong>>.Lenient(_index, bytes =>
        {
            var songs = DecodeLenient(System.Text.Encoding.UTF8.GetString(bytes), out var skipped);
            return ([.. songs], skipped);
        });
        foreach (var read in _file.Load() ?? [])
        {
            if (!System.IO.File.Exists(Path.Combine(folder, read.File))) continue;
            var song = read.UnderItsSong();
            if (!ReferenceEquals(song, read)) _repaired.Add(song.Id);
            // Saved under both ids: the later one, which may have written over the other's file.
            if (_songs.GetValueOrDefault(song.Id) is { } other && other.Date > song.Date) continue;
            _songs[song.Id] = song;
        }
        foreach (var song in _songs.Values) Check(song);
        _listed.Wrote(_songs.Values);
        // Partly read: what was read is written back at once (the index as it was is kept aside), so the next start reads
        // a clean file instead of copying it aside and telling again. Songs under another id are written back, too.
        if (Problem is { PartlyRead: true, SavesBlocked: false } || _repaired.Count > 0 && Problem is not { SavesBlocked: true })
        {
            try
            {
                WriteLocked();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>The id a download is kept under: a stand-in's original song, else the song itself. What plays for a file of the
    /// listener's is kept as the file's match: own files are never downloaded.</summary>
    public static string SongId(Track track) => !track.IsOwn && OwnShare.IsOwnOrFor(track) ? track.Extra.GetValueOrDefault(OwnShare.LinkKey) ?? track.Id
        : track.Extra.GetValueOrDefault("substituteFor") ?? track.Id;

    /// <summary>Newest first.</summary>
    public IReadOnlyList<DownloadedSong> All
    {
        get
        {
            lock (_lock) return [.. _songs.Values.OrderByDescending(s => s.Date)];
        }
    }

    public int Count
    {
        get
        {
            lock (_lock) return _songs.Count;
        }
    }

    public long TotalBytes
    {
        get
        {
            lock (_lock) return _songs.Values.Sum(s => s.Bytes);
        }
    }

    public DownloadedSong? Get(string songId)
    {
        lock (_lock) return _songs.GetValueOrDefault(songId);
    }

    /// <summary>Whether a saved song's file holds another version of it. It isn't played and doesn't count as downloaded, and
    /// it stays until the song is downloaded again (<see cref="Save"/>) or removed.</summary>
    public bool HoldsAnotherVersion(string songId)
    {
        lock (_lock) return _anotherVersion.Contains(songId);
    }

    private void Check(DownloadedSong song)
    {
        if (song.IsAnotherVersion && _chosen?.Invoke(song.Id)?.Id != song.AudioId) _anotherVersion.Add(song.Id);
    }

    private DownloadedSong? Playable(Track track)
    {
        lock (_lock) return SongId(track) is var id && !_anotherVersion.Contains(id) ? _songs.GetValueOrDefault(id) : null;
    }

    public bool IsDownloaded(Track track) => Playable(track) is not null;

    /// <summary>The saved file that plays <paramref name="track"/> (the song, or a stand-in for it), if it's still there.</summary>
    public string? PlayableFile(Track track)
    {
        if (Playable(track) is not { } song) return null;
        var path = PathOf(song);
        return System.IO.File.Exists(path) ? path : null;
    }

    public string PathOf(DownloadedSong song) => Path.Combine(Folder, song.File);

    /// <summary>"youtubeMusic_abc123.m4a": the song's id, safe as a file name.</summary>
    public static string FileName(string songId, string extension)
    {
        var safe = new string(songId.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());
        return safe + "." + extension.TrimStart('.');
    }

    /// <summary>The saved Canvas clip of <paramref name="track"/> (the song, or a stand-in for it), if it's still there.</summary>
    public string? CanvasPath(Track track)
    {
        if (Get(SongId(track)) is not { CanvasFile: { } canvas }) return null;
        var path = Path.Combine(Folder, canvas);
        return System.IO.File.Exists(path) ? path : null;
    }

    /// <summary>Adds (or replaces) a saved song; its file must already be in <see cref="Folder"/>.</summary>
    public void Save(DownloadedSong song)
    {
        song = song.UnderItsSong();
        lock (_lock)
        {
            _songs[song.Id] = song;
            _anotherVersion.Remove(song.Id);
            KeepLocked();
        }
        Changed?.Invoke();
    }

    /// <summary>The saved songs the index on the disk lacks (it couldn't be written), oldest first, without
    /// <paramref name="besides"/>.</summary>
    public IReadOnlyList<DownloadedSong> Unlisted(IReadOnlySet<string> besides)
    {
        lock (_lock) return _listed.Missing(_songs.Values, besides);
    }

    /// <summary>Takes in songs that were saved but missed the index (<see cref="DownloadLine"/>), when their files are there in
    /// full. Before anybody listens: <see cref="Changed"/> stays quiet.</summary>
    public void Adopt(IEnumerable<DownloadedSong> songs)
    {
        lock (_lock)
        {
            var any = false;
            foreach (var song in songs.Select(s => s.UnderItsSong()))
            {
                if (_songs.ContainsKey(song.Id) || new FileInfo(PathOf(song)) is not { Exists: true, Length: > 0 and var bytes } || bytes != song.Bytes) continue;
                _songs[song.Id] = song;
                Check(song);
                any = true;
            }
            if (any) KeepLocked();
        }
    }

    /// <summary>How loud these songs were measured to be, for those that are still there and whose file is the one that was
    /// measured. Nothing that is shown changes, so <see cref="Changed"/> stays quiet.</summary>
    public void SetLoudness(IEnumerable<(DownloadedSong Song, double Db)> measured)
    {
        lock (_lock)
        {
            var any = false;
            foreach (var (song, db) in measured)
            {
                if (_songs.GetValueOrDefault(song.Id) is not { LoudnessDb: null } here || here.File != song.File || here.Date != song.Date) continue;
                _songs[here.Id] = here with { LoudnessDb = db };
                any = true;
            }
            if (any) KeepLocked();
        }
    }

    /// <summary>Removes a saved song and its file. False when it wasn't saved.</summary>
    public bool Remove(string songId)
    {
        DownloadedSong? song;
        lock (_lock)
        {
            if (!_songs.Remove(songId, out song)) return false;
            _anotherVersion.Remove(songId);
            KeepLocked();
        }
        TryDelete(PathOf(song));
        if (song.CanvasFile is { } canvas) TryDelete(Path.Combine(Folder, canvas));
        Changed?.Invoke();
        return true;
    }

    public void RemoveAll()
    {
        List<DownloadedSong> songs;
        lock (_lock)
        {
            songs = [.. _songs.Values];
            _songs.Clear();
            _anotherVersion.Clear();
            KeepLocked();
        }
        foreach (var song in songs)
        {
            TryDelete(PathOf(song));
            if (song.CanvasFile is { } canvas) TryDelete(Path.Combine(Folder, canvas));
        }
        Changed?.Invoke();
    }

    private static void TryDelete(string path)
    {
        try
        {
            System.IO.File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private void WriteLocked()
    {
        if (Write(_songs.Values)) _listed.Wrote(_songs.Values);
    }

    /// <summary>False when the file is left alone until the next start (<see cref="JsonFileStore{T}.SavesBlocked"/>).</summary>
    private bool Write(IEnumerable<DownloadedSong> songs) => _file.Save(System.Text.Encoding.UTF8.GetBytes(Encode(songs.OrderBy(s => s.Date))));

    /// <summary>The index changed: written now, or with everything else that changes in the next moment.</summary>
    private void KeepLocked()
    {
        if (_gathers is not { } gathers)
        {
            WriteLocked();
            return;
        }
        _unwritten = true;
        if (_writeDue) return;
        _writeDue = true;
        _ = WriteLaterAsync(gathers);
    }

    private async Task WriteLaterAsync(TimeSpan gathers)
    {
        await Task.Delay(gathers).ConfigureAwait(false);
        lock (_lock) _writeDue = false;
        try
        {
            Flush();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            WriteFailed?.Invoke(e);
        }
    }

    /// <summary>Writes what was gathered and isn't on the disk yet. Any thread. Throws <see cref="IOException"/> or
    /// <see cref="UnauthorizedAccessException"/> when the disk refuses; it stays unwritten then.</summary>
    public void Flush()
    {
        lock (_disk)
        {
            List<DownloadedSong> songs;
            lock (_lock)
            {
                if (!_unwritten) return;
                _unwritten = false;
                songs = [.. _songs.Values];
            }
            try
            {
                if (!Write(songs)) return;
                lock (_lock) _listed.Wrote(songs);
            }
            catch (Exception)
            {
                lock (_lock) _unwritten = true;
                throw;
            }
        }
    }

    public static string Encode(IEnumerable<DownloadedSong> songs) => Nodes(songs).ToJsonString(MixStore.Indented);

    internal static JsonArray Nodes(IEnumerable<DownloadedSong> songs)
    {
        var array = new JsonArray();
        foreach (var s in songs)
        {
            var node = new JsonObject
            {
                ["track"] = JsonNode.Parse(OpenMusicJson.Serialize(s.Track, OpenMusicJsonContext.Default.Track)),
                ["file"] = s.File,
                ["bytes"] = s.Bytes,
                ["date"] = s.Date.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            };
            if (s.Source is { } source) node["source"] = JsonNode.Parse(OpenMusicJson.Serialize(source, OpenMusicJsonContext.Default.Track));
            if (s.Duration is { } d) node["duration"] = d;
            if (s.CanvasFile is { } canvas) node["canvasFile"] = canvas;
            if (s.LoudnessDb is { } loudness && double.IsFinite(loudness)) node["loudnessDB"] = loudness;
            if (s.FromDevice is { } device) node["fromDevice"] = device;
            array.Add((JsonNode)node);
        }
        return array;
    }

    public static IReadOnlyList<DownloadedSong> Decode(string json)
    {
        var list = new List<DownloadedSong>();
        if (JsonNode.Parse(json) is not JsonArray array) return list;
        foreach (var node in array.OfType<JsonObject>())
            if (SongFrom(node) is { } song) list.Add(song);
        return list;
    }

    /// <summary><see cref="Decode"/>, but an entry that can't be read is left out and counted instead of failing the
    /// whole index. Throws when the file isn't a list at all.</summary>
    public static IReadOnlyList<DownloadedSong> DecodeLenient(string json, out int skipped) =>
        FromNodes(JsonNode.Parse(json) as JsonArray ?? throw new JsonException("not a list of downloads"), out skipped);

    internal static IReadOnlyList<DownloadedSong> FromNodes(JsonArray array, out int skipped)
    {
        var list = new List<DownloadedSong>();
        skipped = 0;
        foreach (var entry in array)
        {
            try
            {
                if (entry is JsonObject node && SongFrom(node) is { } song && QueueStore.IsWellFormed(song.Track)) list.Add(song);
                else skipped++;
            }
            catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException or NotSupportedException)
            {
                skipped++;
            }
        }
        return list;
    }

    /// <summary>Anything else would lead out of the Downloads folder, and removing the song would delete what is there. (On
    /// Android only two characters are invalid: the others are named.)</summary>
    private static bool IsPlainName(string name) =>
        name is not ("" or "." or "..") && name.IndexOfAny(['/', '\\', ':', '\0']) < 0 && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    private static DownloadedSong? SongFrom(JsonObject node)
    {
        if (node["track"] is not JsonObject t || node["file"]?.GetValue<string>() is not { } file || !IsPlainName(file)) return null;
        var track = OpenMusicJson.Deserialize(t.ToJsonString(), OpenMusicJsonContext.Default.Track);
        if (track is null) return null;
        var source = node["source"] is JsonObject s ? OpenMusicJson.Deserialize(s.ToJsonString(), OpenMusicJsonContext.Default.Track) : null;
        return new DownloadedSong
        {
            Track = track,
            Source = source,
            File = file,
            Bytes = node["bytes"]?.GetValue<long>() ?? 0,
            Date = MixStore.ParseIso(node["date"]),
            Duration = node["duration"]?.GetValue<double>(),
            CanvasFile = node["canvasFile"]?.GetValue<string>() is { } canvas && IsPlainName(canvas) ? canvas : null,
            LoudnessDb = node["loudnessDB"]?.GetValue<double>(),
            FromDevice = node["fromDevice"]?.GetValue<string>(),
        };
    }
}

/// <summary>
/// The songs waiting to be downloaded, in order, a few at a time (the iPhone's <c>DownloadCenter</c> bookkeeping,
/// without the network). A YouTube "confirm you're not a bot" answer isn't the song's fault: it goes back in line and
/// everything waits <see cref="BotPause"/>, since every further request would make it worse and the player needs
/// YouTube too. A network failure isn't either: the song is tried again up to <see cref="NetworkTries"/> times, and
/// everything waits a moment first. Not thread-safe: the app drives it from the UI thread.
/// </summary>
public sealed class DownloadQueue(Func<DateTimeOffset>? clock = null)
{
    public static readonly TimeSpan BotPause = YouTubeBotCheck.Pause;
    public const int MaxRunning = 2;
    /// <summary>How often a song is started in all while the network fails it.</summary>
    public const int NetworkTries = 3;

    public enum Outcome
    {
        /// <summary>The song failed and left the queue.</summary>
        Failed,
        /// <summary>YouTube asked for a bot check: the song waits, and so does everything else.</summary>
        Paused,
        /// <summary>The network failed it: the song is first in line again, and everything waits until <see cref="RetryAt"/>.</summary>
        Retrying,
    }

    /// <param name="Asked">The song as it was asked for, maybe a stand-in. The waiting songs are kept as this, so the copy
    /// (<see cref="Source"/>) is still known after a restart.</param>
    public sealed record Job(Track Asked)
    {
        public string Id { get; } = DownloadStore.SongId(Asked);

        /// <summary>The song it is saved as.</summary>
        public Track Track { get; } = DownloadedSong.Parts(Asked).Song;

        /// <summary>The copy that played when a stand-in was asked for: its audio is saved, not one looked for anew.</summary>
        public Track? Source { get; } = DownloadedSong.Parts(Asked).Source;

        /// <summary>Asked for on its own, with nothing else waiting or running: only such a song gets its Canvas with
        /// the download (many at once would each cost a search and a player request).</summary>
        public bool Single { get; init; }

        /// <summary>Saved by itself (<see cref="SmartDownloads"/>): behind whatever the listener asks for, and when it fails
        /// it is simply left out.</summary>
        public bool Smart { get; init; }

        /// <summary>Its place in line: lower ones go first.</summary>
        internal long Place { get; init; }
    }

    private readonly Func<DateTimeOffset> _clock = clock ?? (() => DateTimeOffset.UtcNow);
    private readonly List<Job> _waiting = [];
    /// <summary>The places (<see cref="Job.Place"/>) given last, at the front of the line and at its end.</summary>
    private long _front, _back;
    private readonly Dictionary<string, Job> _running = [];
    private readonly Dictionary<string, string> _failed = [];
    private readonly HashSet<string> _unplayable = [];
    private readonly Dictionary<string, int> _networkFailures = [];

    /// <summary>After a network failure nothing starts before this (a few seconds, longer each time).</summary>
    public DateTimeOffset? RetryAt { get; private set; }

    /// <summary>Downloads wait until then (a bot check); null when they don't.</summary>
    public DateTimeOffset? PausedUntil { get; private set; }

    public IReadOnlyList<Job> Waiting => _waiting;
    public IReadOnlyCollection<Job> Running => _running.Values;
    /// <summary>Songs that failed, with why (cleared when they're asked for again).</summary>
    public IReadOnlyDictionary<string, string> Failed => _failed;
    /// <summary>The ones of <see cref="Failed"/> whose song itself was the reason (<see cref="IsAboutSong"/>).</summary>
    public IEnumerable<KeyValuePair<string, string>> Unplayable => _failed.Where(f => _unplayable.Contains(f.Key));

    public bool IsQueued(string songId) => _running.ContainsKey(songId) || _waiting.Any(j => j.Id == songId);

    /// <summary>All songs running or waiting: for whoever asks about a whole list of songs.</summary>
    public HashSet<string> QueuedIds => new(_running.Keys.Concat(_waiting.Select(j => j.Id)), StringComparer.Ordinal);

    /// <summary>Puts songs in line; ones already waiting, running, or for which <paramref name="skip"/> says so
    /// (downloaded) are left out. Returns how many were added.</summary>
    public int Enqueue(IEnumerable<Track> tracks, Func<Track, bool>? skip = null)
    {
        var idle = _waiting.All(j => j.Smart) && _running.Values.All(j => j.Smart);
        var added = 0;
        var last = -1;
        foreach (var track in tracks)
        {
            var job = new Job(track);
            if (job.Id != job.Track.Id) continue; // stands in for a song of a service this app doesn't know
            if (Claim(job.Id))
            {
                added++;
                continue;
            }
            if (IsQueued(job.Id) || skip?.Invoke(track) == true) continue;
            _failed.Remove(job.Id);
            var behind = _waiting.FindIndex(j => j.Smart);
            _waiting.Insert(last = behind < 0 ? _waiting.Count : behind, job with { Place = ++_back });
            added++;
        }
        // One song into an empty queue: downloaded on its own (decided now, so the last song of a batch isn't).
        if (added == 1 && idle && last >= 0) _waiting[last] = _waiting[last] with { Single = true };
        return added;
    }

    /// <summary>Puts a song in line that is saved by itself (<see cref="Job.Smart"/>), unless it's there already.</summary>
    public bool EnqueueSmart(Track track)
    {
        var job = new Job(track) { Smart = true, Place = long.MaxValue }; // behind all others
        if (IsQueued(job.Id)) return false;
        _waiting.Add(job);
        return true;
    }

    /// <summary>The song waiting or running that is saved by itself.</summary>
    public Job? Smart => _running.Values.Concat(_waiting).FirstOrDefault(j => j.Smart);

    public bool IsSmart(string songId) => Smart?.Id == songId;

    /// <summary>The listener wants the song that was being saved by itself: it's a download like any other from now on.</summary>
    private bool Claim(string songId)
    {
        if (_running.TryGetValue(songId, out var running) && running.Smart)
        {
            _running[songId] = running with { Smart = false, Place = ++_back };
            return true;
        }
        var at = _waiting.FindIndex(j => j.Smart && j.Id == songId);
        if (at >= 0) _waiting[at] = _waiting[at] with { Smart = false, Place = ++_back };
        return at >= 0;
    }

    /// <summary>The next song to start, if one may start now (fewer than <see cref="MaxRunning"/> running, no bot pause).</summary>
    public Job? TakeNext()
    {
        if (PausedUntil is { } until)
        {
            if (_clock() < until) return null;
            PausedUntil = null;
        }
        if (RetryAt is { } retry)
        {
            if (_clock() < retry) return null;
            RetryAt = null;
        }
        if (_running.Count >= MaxRunning || _waiting.Count == 0) return null;
        var job = _waiting[0];
        _waiting.RemoveAt(0);
        _running[job.Id] = job;
        return job;
    }

    /// <summary>The first waiting song <paramref name="which"/> says yes to, started although a pause runs (it comes from
    /// another device, not from YouTube). <see cref="PutBack"/> when that didn't work out.</summary>
    public Job? TakeWaiting(Func<Job, bool> which)
    {
        if (_running.Count >= MaxRunning || _waiting.FindIndex(j => which(j)) is not (>= 0 and var at)) return null;
        var job = _waiting[at];
        _waiting.RemoveAt(at);
        return _running[job.Id] = job;
    }

    /// <summary>A song <see cref="TakeWaiting"/> started waits again, where it was in line.</summary>
    public void PutBack(Job job)
    {
        if (!_running.Remove(job.Id)) return;
        var at = _waiting.FindIndex(j => j.Place > job.Place);
        _waiting.Insert(at < 0 ? _waiting.Count : at, job);
    }

    /// <summary>It goes next.</summary>
    private void PutFirst(Job job) => _waiting.Insert(0, job with { Place = --_front });

    public void Complete(string songId)
    {
        _running.Remove(songId);
        _networkFailures.Remove(songId);
    }

    /// <summary>The connection is back: waiting songs start at once, each with all its tries.</summary>
    public void NetworkIsBack()
    {
        RetryAt = null;
        _networkFailures.Clear();
    }

    /// <summary>Takes a waiting or running song out of line (running: the caller cancels its transfer).</summary>
    public bool Cancel(string songId)
    {
        _networkFailures.Remove(songId);
        return _running.Remove(songId) | _waiting.RemoveAll(j => j.Id == songId) > 0;
    }

    public void CancelAll()
    {
        _waiting.Clear();
        _running.Clear();
        _networkFailures.Clear();
        RetryAt = null;
    }

    /// <summary>The pause a bot check began before the app was closed goes on (never longer than a new one would).</summary>
    public void PauseUntil(DateTimeOffset until)
    {
        var now = _clock();
        if (until > now) PausedUntil = until < now + BotPause ? until : now + BotPause;
    }

    public void DismissFailure(string songId) => _failed.Remove(songId);

    /// <summary>A song that couldn't be saved lately isn't tried now (<see cref="DownloadRests"/>): it counts as failed all the
    /// same. False when it is in line.</summary>
    public bool LeaveOut(string songId, string message)
    {
        if (IsQueued(songId)) return false;
        if (_failed.TryAdd(songId, message)) _unplayable.Add(songId);
        return true;
    }

    /// <summary>A running song failed with <paramref name="message"/>. <paramref name="network"/>: because of the
    /// connection (<see cref="IsNetworkFailure"/>). <paramref name="aboutSong"/>: because of the song
    /// (<see cref="IsAboutSong"/>).</summary>
    public Outcome Fail(string songId, string message, bool network = false, bool aboutSong = false)
    {
        if (!_running.Remove(songId, out var job)) job = null;
        if (IsBotCheck(message))
        {
            YouTubeBotCheck.Note(message);
            if (job is { Smart: false }) PutFirst(job);
            PausedUntil ??= _clock() + BotPause;
            return Outcome.Paused;
        }
        if (network && job is not null)
        {
            var failures = _networkFailures[songId] = _networkFailures.GetValueOrDefault(songId) + 1;
            if (failures < NetworkTries)
            {
                if (job.Smart) _waiting.Add(job);
                else PutFirst(job);
                RetryAt = _clock() + TimeSpan.FromSeconds(failures == 1 ? 5 : 30);
                return Outcome.Retrying;
            }
        }
        _networkFailures.Remove(songId);
        if (job is not { Smart: true }) _failed[songId] = message;
        if (aboutSong && !network) _unplayable.Add(songId);
        else _unplayable.Remove(songId);
        return Outcome.Failed;
    }

    /// <summary>Whether <paramref name="error"/> says the song can't be played: it is gone, or the service refuses it. A lost
    /// connection, a full disk and a server in trouble say nothing about the song.</summary>
    public static bool IsAboutSong(Exception error) =>
        error is ProviderException { Kind: ProviderErrorKind.NotFound or ProviderErrorKind.Unplayable } e && !IsBotCheck(e.Message);

    public static bool IsBotCheck(string message) => message.Contains("not a bot", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether <paramref name="error"/> comes from the connection (no answer, a cut transfer, a timeout, a server
    /// in trouble) and may go away by itself, rather than from the song or the disk.</summary>
    public static bool IsNetworkFailure(Exception error) => error switch
    {
        ProviderException { Kind: ProviderErrorKind.Network } => true,
        ProviderException { Kind: ProviderErrorKind.Server, StatusCode: >= 500 } => true,
        ProviderException => false,
        HttpRequestException { StatusCode: { } status } => (int)status is 408 or >= 500,
        HttpRequestException or TimeoutException or OperationCanceledException or System.Net.Sockets.SocketException or HttpIOException => true,
        _ => error.InnerException is { } inner && IsNetworkFailure(inner),
    };

    /// <summary>For a PC that is offline: whether that may be why the song failed, whatever <paramref name="error"/> says.
    /// Not for a full or write-protected disk, nor for a song YouTube refused before the connection went.</summary>
    public static bool MayBeOffline(Exception error) => error switch
    {
        _ when error.HResult == unchecked((int)0x80070070) => false,
        UnauthorizedAccessException or FileNotFoundException => false,
        ProviderException { Kind: ProviderErrorKind.Unplayable } e => YouTubeRefusals.From(e.Detail ?? "") is null,
        _ => true,
    };
}

/// <summary>
/// The songs waiting or downloading, in <c>downloads-queue.json</c> in the Downloads folder, so closing the app (or a
/// power cut) in the middle of a big playlist doesn't lose the rest: they go back in line at the next start. A bot-check
/// pause is kept with them: a restart doesn't ask YouTube any sooner. Saved songs the index lacks are named, too
/// (<see cref="DownloadLine"/>). The file is gone when nothing waits. Not thread-safe.
/// </summary>
public sealed class DownloadQueueFile
{
    public const string FileName = "downloads-queue.json";

    private readonly string _path;
    private readonly JsonFileStore<Saved> _file;

    /// <param name="Songs">The songs that were still waiting, in order.</param>
    /// <param name="PausedUntil">Downloads wait for YouTube until then.</param>
    public sealed record Saved(IReadOnlyList<Track> Songs, DateTimeOffset? PausedUntil = null)
    {
        /// <summary>The ones of <see cref="Songs"/> that were saved already, but not in the index yet.</summary>
        public IReadOnlyList<DownloadedSong> Here { get; init; } = [];
    }

    public DownloadQueueFile(string folder)
    {
        _path = Path.Combine(folder, FileName);
        _file = JsonFileStore<Saved>.Lenient(_path, bytes =>
        {
            if (JsonNode.Parse(bytes) is not JsonObject root || root["songs"] is not JsonArray array) throw new JsonException("not a list of songs");
            var songs = new List<Track>();
            foreach (var entry in array)
            {
                try
                {
                    if (entry is JsonObject node && OpenMusicJson.Deserialize(node.ToJsonString(), OpenMusicJsonContext.Default.Track) is { } track
                        && QueueStore.IsWellFormed(track)) songs.Add(track);
                }
                catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException or NotSupportedException)
                {
                }
            }
            // A song that can't be read is only left out: it can be downloaded again by hand.
            return (new Saved(songs, DateTimeOffset.TryParse(root["pausedUntil"]?.ToString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var until) ? until : null)
            {
                Here = root["saved"] is JsonArray here ? DownloadStore.FromNodes(here, out _) : [],
            }, 0);
        });
    }

    /// <summary>What was saved last. No songs when none waited or the file can't be read.</summary>
    public Saved Load()
    {
        try
        {
            return (File.Exists(_path) ? _file.Load() : null) ?? new Saved([]);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new Saved([]);
        }
    }

    /// <summary>Throws <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> when the disk refuses.</summary>
    /// <param name="here">Saved songs the index lacks. They are among the waiting ones, too, for when their files are gone.</param>
    public void Save(IReadOnlyList<Track> songs, DateTimeOffset? pausedUntil = null, IReadOnlyList<DownloadedSong>? here = null)
    {
        here ??= [];
        if (songs.Count + here.Count == 0)
        {
            // Nothing was ever downloaded.
            if (!Directory.Exists(Path.GetDirectoryName(_path))) return;
            File.Delete(_path);
            File.Delete(JsonFileStore<Saved>.BackupPathOf(_path));
            return;
        }
        var array = new JsonArray();
        foreach (var song in here.Select(s => s.Track).Concat(songs)) array.Add(JsonNode.Parse(OpenMusicJson.Serialize(song, OpenMusicJsonContext.Default.Track)));
        var root = new JsonObject { ["songs"] = array };
        if (here.Count > 0) root["saved"] = DownloadStore.Nodes(here);
        if (pausedUntil is { } until) root["pausedUntil"] = until.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        _file.Save(System.Text.Encoding.UTF8.GetBytes(root.ToJsonString()));
    }
}
