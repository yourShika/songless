using System.Text.Json;
using System.Text.Json.Nodes;
using OpenMusic.Core.Support;

namespace OpenMusic.Core.Library;

// Port of Sources/SonglessLogic/Own/OwnLibrary.swift; both run Fixtures/own-files.json and own-search.json.

/// <summary>A file that was read: what it says, and what it is called.</summary>
/// <param name="Print">Null when <see cref="OwnFacts.Problem"/> says why the file can't be a song.</param>
public sealed record OwnFile(OwnPlace Place, OwnFacts Facts, string? Print, OwnNames.Guess Names)
{
    /// <summary>Reads a file. Never throws for what is in it; an <see cref="IOException"/> while reading is the caller's.</summary>
    /// <param name="fileName">With its ending: Android's addresses don't have it.</param>
    /// <param name="others">The other music files in its folder (<see cref="OwnNames.Of"/>).</param>
    public static OwnFile Read(OwnBytes bytes, OwnPlace place, string fileName, IEnumerable<string> others)
    {
        var facts = OwnFacts.Read(bytes, Path.GetExtension(fileName));
        var print = facts.Problem is null ? OwnPrint.Of(bytes, facts.Sound) : null;
        if (facts.Problem is null && print is null) facts = facts with { Problem = OwnProblem.Damaged };
        return new OwnFile(place, facts, print, OwnNames.Of(fileName, others));
    }
}

/// <summary>Where a song's picture comes from: a file in <c>own-covers</c>, or an address on the web.</summary>
public sealed record OwnPictureSource(string? File, Uri? Web);

/// <summary>
/// The listener's own files on this device (<c>own-files.json</c>, docs/own-files.md): the folders, what is known about each
/// song, what was removed and refused. Saved a moment after a change, off the UI thread. It never touches a file of the
/// listener's; opening them is the apps' part.
/// Single-threaded: use from the UI thread, like the other stores.
/// </summary>
public sealed class OwnLibrary
{
    /// <summary>Beyond that nothing is pushed out: new files are <see cref="OwnOutcome.Full"/>, and the app says so.</summary>
    public const int MaxSongs = 20_000;
    private const int Version = 1;

    private sealed record Saved(IReadOnlyList<OwnRoot> Roots, IReadOnlyList<OwnSong> Songs, IReadOnlyList<string> Hidden, IReadOnlyList<OwnRefused> Refused);

    private readonly JsonFileStore<Saved>? _file;
    private readonly TimeSpan _saveDelay;
    private readonly Func<long> _now;
    private readonly Lock _writing = new();
    private readonly OwnSongs _songs = new();
    private readonly List<OwnRoot> _roots = [];
    /// <summary>What a song is found by, folded: its title, and everything.</summary>
    private readonly Dictionary<string, (string Title, string All)> _texts = new(StringComparer.Ordinal);
    private Dictionary<string, List<string>>? _albums;
    private long _version;
    private long _written;
    private bool _saveScheduled;

    /// <param name="path">own-files.json, or null for memory only.</param>
    /// <param name="saveDelay">Changes in a row are written together this long after the first (2 s); zero writes at once.</param>
    /// <param name="now">Unix seconds.</param>
    public OwnLibrary(string? path, TimeSpan? saveDelay = null, Func<long>? now = null)
    {
        _saveDelay = saveDelay ?? TimeSpan.FromSeconds(2);
        _now = now ?? (() => DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        if (path is null) return;
        _file = JsonFileStore<Saved>.Lenient(path, bytes =>
        {
            var read = Decode(bytes);
            Skipped = read.Item2;
            return read;
        });
        if (_file.Load() is { } saved) Take(saved);
        // What was read in part, or from the last good version, is written back, so the next start doesn't tell again.
        if (Problem is { SavesBlocked: false }) Save();
    }

    /// <summary>What went wrong reading the file at launch, for a notice.</summary>
    public JsonFileProblem? Problem => _file?.Problem;
    /// <summary>How many entries of the file couldn't be read.</summary>
    internal int Skipped { get; private set; }

    /// <summary>Songs, folders or refused files changed.</summary>
    public event Action? Changed;

    /// <summary>A save failed (disk full, no access); may be raised on a thread-pool thread.</summary>
    public event Action<string>? SaveError;

    public IReadOnlyList<OwnRoot> Roots => _roots;
    public IReadOnlyCollection<OwnRefused> Refused => _songs.Refused;

    /// <summary>Every entry in its order, also hidden songs and those without a place.</summary>
    public IReadOnlyList<OwnSong> All => _songs.All;

    /// <summary>The songs Your Files shows: not the hidden ones, and none whose folder was taken out. Missing ones are among
    /// them.</summary>
    public IEnumerable<OwnSong> Shown => _songs.All.Where(IsShown);

    /// <summary>The songs under Hidden.</summary>
    public IEnumerable<OwnSong> Hidden => _songs.All.Where(s => _songs.IsHidden(s.Id));

    public bool IsHidden(string id) => _songs.IsHidden(id);
    private bool IsShown(OwnSong song) => song.Places.Count > 0 && !_songs.IsHidden(song.Id);

    /// <summary>What is known about a song (its <see cref="Track.Id"/>); null: this device never had it.</summary>
    public OwnSong? Song(string id) => _songs.Find(id);

    /// <summary>The song as playlists and the queue hold it.</summary>
    public Track? Track(string id) => Song(id)?.Track;

    // MARK: Folders

    public void AddRoot(OwnRoot root)
    {
        if (_roots.FindIndex(r => r.Id == root.Id) is >= 0 and var at) _roots[at] = root;
        else _roots.Add(root);
        Save();
    }

    /// <summary>Takes a folder out (<see cref="OwnScan.Remove"/>). The files stay as they are.</summary>
    public void RemoveRoot(string id)
    {
        OwnScan.Remove(_songs, id);
        _roots.RemoveAll(r => r.Id == id);
        Save();
    }

    /// <summary>At launch, when all folders are known: a file that was still being read while its folder was taken out left its
    /// song in no folder, where nothing would ever look for it.</summary>
    public void DropLost()
    {
        if (OwnScan.Keep(_songs, _roots.Select(r => r.Id).ToHashSet(StringComparer.Ordinal))) Save();
    }

    // MARK: Checking

    /// <summary>What a check has to do (<see cref="OwnScan.Plan"/>). Songs whose file is back are back at once, and files only in
    /// the cloud are on the list of refused ones. Each file in <see cref="OwnPlan.Read"/> goes through <see cref="Add"/> or
    /// <see cref="Refuse"/>, then <see cref="Settle"/>.</summary>
    public OwnPlan Check(IEnumerable<OwnFound> found, bool again = false, Func<OwnListed, bool>? isMusic = null)
    {
        var plan = OwnScan.Plan(_songs, found, again, isMusic);
        foreach (var id in plan.Back) _songs.Put(_songs.Find(id)! with { State = OwnState.Ok });
        foreach (var place in plan.Cloud) _songs.Refuse(new OwnRefused(place, OwnRefusal.Cloud));
        foreach (var place in plan.Left) _songs.Forget(place);
        if (plan.Back.Count + plan.Cloud.Count + plan.Left.Count > 0) Save();
        return plan;
    }

    /// <summary>The end of a check: what is gone leaves its songs.</summary>
    public void Settle(OwnPlan plan)
    {
        if (plan.Gone.Count == 0) return;
        OwnScan.Settle(_songs, plan.Gone);
        Save();
    }

    /// <summary>Takes in a file that was read. One that can't be a song goes on the list of refused ones.</summary>
    /// <param name="byHand">The listener added exactly this file.</param>
    /// <returns>What became of it and the song's id; null: it was refused.</returns>
    public (OwnOutcome Outcome, string Id)? Add(OwnFile file, bool byHand = false)
    {
        if (file.Facts.Problem is { } problem || file.Print is null)
        {
            Refuse(file.Place, file.Facts.Problem switch
            {
                OwnProblem.Protected => OwnRefusal.Protected,
                OwnProblem.Unsupported => OwnRefusal.Unsupported,
                _ => OwnRefusal.Damaged,
            });
            return null;
        }
        // A copy's tags count only when nothing better is here.
        var had = _songs.ByPrint(file.Print) ?? _songs.Find(OwnSong.IdPrefix + file.Print);
        var isMain = had is null or { IsHere: false } || had.Places[0].Key == file.Place.Key;
        var (outcome, id) = OwnScan.Join(_songs, file.Place, file.Print, file.Facts.Format, file.Facts.Seconds, file.Facts.Tags.Title, byHand);
        if (outcome != OwnOutcome.Full && isMain)
        {
            var song = _songs.Find(id)!.With(file.Facts, file.Names);
            _songs.Put(outcome == OwnOutcome.New ? song with { Added = _now() } : song);
            _texts.Remove(id);
        }
        Save();
        return (outcome, id);
    }

    /// <summary>A file that can't be a song, or not now. A song that had only this file is told by its state.</summary>
    public void Refuse(OwnPlace place, OwnRefusal why)
    {
        if (_songs.At(place) is not { } song) _songs.Refuse(new OwnRefused(place, why));
        // It may well be the same file still: nothing is known about it.
        else if (why is OwnRefusal.NoAccess or OwnRefusal.Cloud) return;
        else if (song.Places.Count > 1)
        {
            OwnScan.Leave(_songs, song, place);
            _songs.Refuse(new OwnRefused(place, why));
        }
        else
        {
            var state = why switch { OwnRefusal.Protected => OwnState.Protected, OwnRefusal.Unsupported => OwnState.Unsupported, _ => OwnState.Damaged };
            _songs.Put(song with { Places = [place], State = state });
        }
        Save();
    }

    /// <summary>Folders whose files name no album: the folder is the album then (<see cref="OwnNames.Album"/>).</summary>
    /// <param name="folder">The folder's name.</param>
    /// <param name="isRoot">The folder the listener chose itself.</param>
    /// <param name="songs">The ids of the songs directly in it.</param>
    public void NameAlbum(string folder, bool isRoot, IReadOnlyCollection<string> songs)
    {
        var there = songs.Select(_songs.Find).OfType<OwnSong>().ToList();
        if (OwnNames.Album(folder, isRoot, []) is not { } album || there.Any(s => s.Album is { } other && other != album)) return;
        var changed = there.Where(s => s.Album is null).ToList();
        if (changed.Count == 0) return;
        foreach (var song in changed)
        {
            _songs.Put(song with { Album = album });
            _texts.Remove(song.Id);
        }
        Save();
    }

    // MARK: One song

    /// <summary>Remove from Songless: the song isn't shown any more. Its file stays as it is.</summary>
    public void Hide(IEnumerable<string> ids) => Each(ids, _songs.Hide);

    /// <summary>Shows hidden songs again.</summary>
    public void Show(IEnumerable<string> ids) => Each(ids, _songs.Show);

    private void Each(IEnumerable<string> ids, Func<string, bool> change)
    {
        var changed = false;
        foreach (var id in ids) changed |= change(id);
        if (changed) Save();
    }

    public void SetState(string id, OwnState state) => Change(id, s => s with { State = state });
    public void SetLoudness(string id, double? loudness) => Change(id, s => s with { Loudness = loudness });
    /// <param name="cover">The picture's file in <c>own-covers</c>.</param>
    public void SetCover(string id, string? cover) => Change(id, s => s with { Cover = cover });
    /// <summary>Where the lyrics are now; null: nowhere.</summary>
    public void SetText(string id, string? text) => Change(id, s => s with { Text = text, TextLooked = text is null ? s.TextLooked : null });
    /// <summary>LRCLIB had nothing.</summary>
    public void SetTextLooked(string id) => Change(id, s => s with { TextLooked = _now() });

    /// <summary>Title and artists as the match has them; null: the file's again.</summary>
    public void SetNames(string id, OwnNamesTaken? names) => Change(id, s => s with { Names = names });

    /// <summary>The match; null: none, and it may be looked for again. What was only suggested goes.</summary>
    public void SetLink(string id, OwnMatch? link) => Change(id, s => s with { Link = link, Looked = null, Maybe = [] });

    /// <summary>Every service answered and none was sure (<see cref="OwnMatching"/>). Without <paramref name="isAnswered"/> one
    /// didn't: the suggestions are kept, and it is asked again the next time.</summary>
    public void SetLooked(string id, IReadOnlyList<Track> maybe, bool isAnswered = true) =>
        Change(id, s => s with { Looked = isAnswered ? _now() : s.Looked, Maybe = [.. maybe.Take(OwnMatching.MaxMaybe).Select(OwnSuggestion.Of)] });

    private void Change(string id, Func<OwnSong, OwnSong> change)
    {
        if (_songs.Find(id) is not { } song || change(song) is var changed && changed == song) return;
        _songs.Put(changed);
        _texts.Remove(id);
        Save();
    }

    // MARK: Pictures

    /// <summary>The picture of a song: its file's own, else its match's, else that of another song of the album. Null: a
    /// placeholder.</summary>
    public OwnPictureSource? Picture(string id)
    {
        if (Song(id) is not { } song) return null;
        if (Own(song) is { } own) return own;
        if (OwnMatching.AlbumKey(song) is not { } album) return null;
        if (_albums is null)
        {
            _albums = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var other in _songs.All)
                if (OwnMatching.AlbumKey(other) is { } key && Own(other) is not null)
                    if (_albums.TryGetValue(key, out var list)) list.Add(other.Id);
                    else _albums[key] = [other.Id];
        }
        return _albums.GetValueOrDefault(album)?.Select(Song).OfType<OwnSong>().Select(Own).FirstOrDefault(p => p is not null);
        static OwnPictureSource? Own(OwnSong song) => song.Cover is { } file ? new OwnPictureSource(file, null)
            : song.Link?.Song?.Artwork?.WebUrl(600) is { } web ? new OwnPictureSource(null, web) : null;
    }

    // MARK: Search

    /// <summary>The songs with every word of the text in title, artists, album and album artist together (a guessed song's also in
    /// the file's name): first those with every word in their title, each the last added first.</summary>
    public IReadOnlyList<OwnSong> Search(string text)
    {
        var words = YourMusicResults.Words(text);
        if (words.Count == 0) return [];
        var hits = new List<(OwnSong Song, bool InTitle, int At)>();
        for (var at = 0; at < _songs.Count; at++)
        {
            var song = _songs.All[at];
            if (!IsShown(song)) continue;
            var (title, all) = Texts(song);
            if (words.All(w => all.Contains(w, StringComparison.Ordinal))) hits.Add((song, words.All(w => title.Contains(w, StringComparison.Ordinal)), at));
        }
        return [.. hits.OrderByDescending(h => h.InTitle).ThenByDescending(h => h.Song.Added).ThenByDescending(h => h.At).Select(h => h.Song)];
    }

    private (string Title, string All) Texts(OwnSong song)
    {
        if (_texts.TryGetValue(song.Id, out var known)) return known;
        var title = YourMusicResults.Fold(song.ShownTitle);
        var files = song.IsGuessed ? song.Places.Select(p => p.FileName ?? _roots.FirstOrDefault(r => r.Id == p.Root)?.Name) : [];
        var all = string.Join('\n', [song.ShownTitle, .. song.ShownArtists, song.Album, song.AlbumArtist, .. files]);
        return _texts[song.Id] = (title, YourMusicResults.Fold(all));
    }

    // MARK: The file

    /// <summary>Writes what is pending now (the app closes).</summary>
    public void Flush() => Write(Snapshot(), _version);

    private Saved Snapshot() => new([.. _roots], [.. _songs.All], [.. _songs.Hidden], [.. _songs.Refused]);

    private void Save()
    {
        _version++;
        _albums = null;
        Changed?.Invoke();
        if (_file is null) return;
        if (_saveDelay <= TimeSpan.Zero) Flush();
        else if (!_saveScheduled)
        {
            _saveScheduled = true;
            _ = SaveLaterAsync();
        }
    }

    private async Task SaveLaterAsync()
    {
        // Resumes on the caller's context (the UI thread in the app), where the songs may be read.
        await Task.Delay(_saveDelay);
        _saveScheduled = false;
        if (Interlocked.Read(ref _written) == _version) return;
        var (snapshot, version) = (Snapshot(), _version);
        await Task.Run(() => Write(snapshot, version));
    }

    private void Write(Saved saved, long version)
    {
        if (_file is null) return;
        lock (_writing)
        {
            if (version <= Interlocked.Read(ref _written)) return;
            try
            {
                _file.Save(Encode(saved));
                Interlocked.Exchange(ref _written, version);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                SaveError?.Invoke(e.Message);
            }
        }
    }

    private void Take(Saved saved)
    {
        _roots.AddRange(saved.Roots);
        foreach (var song in saved.Songs) _songs.Put(song);
        foreach (var id in saved.Hidden) _songs.Hide(id);
        foreach (var refused in saved.Refused) _songs.Refuse(refused);
    }

    /// <summary>The file as text, for tests.</summary>
    internal byte[] Encoded => Encode(Snapshot());

    private static byte[] Encode(Saved saved)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>(1024 + saved.Songs.Count * 512);
        using (var json = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = OpenMusicJson.Encoder }))
        {
            json.WriteStartObject();
            json.WriteStartArray("hidden");
            foreach (var id in saved.Hidden) json.WriteStringValue(id);
            json.WriteEndArray();
            json.WriteStartArray("refused");
            foreach (var refused in saved.Refused) OwnSong.Write(json, refused.Place, Name(refused.Why));
            json.WriteEndArray();
            json.WriteStartArray("roots");
            foreach (var root in saved.Roots)
            {
                json.WriteStartObject();
                json.WriteString("id", root.Id);
                OwnSong.Put(json, "key", root.Key);
                json.WriteString("kind", root.Kind);
                json.WriteString("name", root.Name);
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteStartArray("songs");
            foreach (var song in saved.Songs) song.Write(json);
            json.WriteEndArray();
            json.WriteNumber("version", Version);
            json.WriteEndObject();
        }
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>Entry by entry: one that can't be read costs only itself.</summary>
    private static (Saved, int) Decode(byte[] bytes)
    {
        if (JsonNode.Parse(bytes) is not JsonObject root) throw new JsonException("not an object");
        var skipped = 0;
        var roots = Read(root["roots"], node => node is JsonObject o && OwnSong.TextOf(o["id"]) is { Length: > 0 } id
            ? new OwnRoot(id, OwnSong.TextOf(o["kind"]) ?? OwnRoot.Folder, OwnSong.TextOf(o["name"]) ?? "", OwnSong.TextOf(o["key"])) : null);
        var places = 0;
        var songs = Read(root["songs"], node => OwnSong.From(node, ref places));
        // The same song twice: the first counts.
        skipped += songs.Count;
        songs = [.. songs.DistinctBy(s => s.Id, StringComparer.Ordinal)];
        skipped -= songs.Count;
        var hidden = Read(root["hidden"], OwnSong.TextOf);
        var refused = Read(root["refused"], node => OwnSong.PlaceFrom(node) is { } place ? new OwnRefused(place, OwnSong.TextOf(node!["why"]) switch
        {
            "protected" => OwnRefusal.Protected,
            "damaged" => OwnRefusal.Damaged,
            "noAccess" => OwnRefusal.NoAccess,
            "cloud" => OwnRefusal.Cloud,
            _ => OwnRefusal.Unsupported,
        }) : null);
        return (new Saved(roots, songs, hidden, refused), skipped + places);

        List<T> Read<T>(JsonNode? list, Func<JsonNode?, T?> read) where T : class
        {
            var all = new List<T>();
            foreach (var node in list as JsonArray ?? [])
                if (read(node) is { } entry) all.Add(entry);
                else skipped++;
            return all;
        }
    }

    internal static string Name(OwnRefusal why) => why switch
    {
        OwnRefusal.Protected => "protected",
        OwnRefusal.Damaged => "damaged",
        OwnRefusal.NoAccess => "noAccess",
        OwnRefusal.Cloud => "cloud",
        _ => "unsupported",
    };
}
