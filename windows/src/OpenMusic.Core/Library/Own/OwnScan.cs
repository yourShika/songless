namespace OpenMusic.Core.Library;

// Port of Sources/SonglessLogic/Own/OwnScan.swift; both run Fixtures/own-scan.json (docs/own-files.md, "Checking folders").

/// <summary>A file as its folder lists it, without opening it.</summary>
/// <param name="IsCloud">Only a placeholder is here: opening it would download it.</param>
public sealed record OwnListed(string Path, long Size, long Changed, bool IsCloud = false);

/// <summary>What a root listed. One that can't be reached says nothing about its songs.</summary>
public sealed record OwnFound(string Root, bool IsReachable, IReadOnlyList<OwnListed> Files);

/// <summary>What a check has to do.</summary>
/// <param name="Read">To be opened, in the order found.</param>
/// <param name="Gone">Places of songs that aren't there any more.</param>
/// <param name="Missing">Songs that have no place left that is there or may be.</param>
/// <param name="Back">Missing songs whose file is there as it was.</param>
/// <param name="Unreachable">Roots that couldn't be looked at.</param>
/// <param name="Cloud">New files that are only in the cloud.</param>
/// <param name="Left">Refused files that aren't there any more.</param>
public sealed record OwnPlan(IReadOnlyList<OwnPlace> Read, IReadOnlyList<OwnPlace> Gone, IReadOnlyList<string> Missing, IReadOnlyList<string> Back,
    IReadOnlyList<string> Unreachable, IReadOnlyList<OwnPlace> Cloud, IReadOnlyList<OwnPlace> Left);

/// <summary>What became of a file that was read.</summary>
public enum OwnOutcome
{
    /// <summary>A song that is there already, at one more place or with other tags.</summary>
    Known,
    /// <summary>The tags of an Ogg, Opus, WMA, WebM or MKA were edited: the same song with a new print.</summary>
    Edited,
    New,
    /// <summary>The listener removed it from Songless.</summary>
    Hidden,
    /// <summary>There are <see cref="OwnLibrary.MaxSongs"/> already.</summary>
    Full,
}

/// <summary>Checking folders, as calculation only: nothing here opens a file.</summary>
public static class OwnScan
{
    public static IReadOnlySet<string> Endings { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "mp3", "m4a", "m4b", "mp4", "m4p", "aac", "flac", "wav", "wave", "aif", "aiff", "aifc", "ogg", "oga", "opus", "wma", "webm", "weba", "mka", "aa", "aax",
    };

    /// <summary>Whether a file's ending is one of music.</summary>
    public static bool IsMusic(string name) => name.LastIndexOf('.') is >= 0 and var dot && Endings.Contains(name[(dot + 1)..]);

    /// <param name="again">The listener pressed Check Now or Try Again: what they may have fixed is read once more.</param>
    /// <param name="isMusic">Whether a listed file counts. Without it its ending decides (on Android the address has none).</param>
    public static OwnPlan Plan(OwnSongs songs, IEnumerable<OwnFound> found, bool again = false, Func<OwnListed, bool>? isMusic = null)
    {
        isMusic ??= file => IsMusic(file.Path);
        var (read, cloud, unreachable) = (new List<OwnPlace>(), new List<OwnPlace>(), new List<string>());
        var looked = new HashSet<string>(StringComparer.Ordinal);
        var there = new HashSet<(string, string)>();
        var same = new HashSet<(string, string)>();
        foreach (var root in found)
        {
            if (!root.IsReachable)
            {
                unreachable.Add(root.Root);
                continue;
            }
            looked.Add(root.Root);
            foreach (var file in root.Files)
            {
                var place = new OwnPlace(root.Root, file.Path, file.Size, file.Changed);
                if (!there.Add(place.Key)) continue;
                var song = songs.At(place);
                var refused = song is null ? songs.RefusedAt(place) : null;
                // The root that is a single file has no path: the listener chose it.
                if (song is null && refused is null && file.Path.Length > 0 && !isMusic(file)) continue;
                var known = song?.Places.First(p => p.Key == place.Key) ?? refused?.Place;
                if (known == place)
                {
                    same.Add(place.Key);
                    var fixable = refused?.Why is OwnRefusal.Unsupported or OwnRefusal.NoAccess or OwnRefusal.Cloud || song?.State is OwnState.Unsupported or OwnState.Damaged;
                    if (again && fixable && !file.IsCloud) read.Add(place);
                }
                else if (!file.IsCloud) read.Add(place);
                else if (song is null) cloud.Add(place);
            }
        }
        var (gone, missing, back) = (new List<OwnPlace>(), new List<string>(), new List<string>());
        foreach (var song in songs.All)
        {
            var left = false;
            foreach (var place in song.Places)
                if (looked.Contains(place.Root) && !there.Contains(place.Key)) gone.Add(place);
                else left = true;
            if (song.State == OwnState.Missing)
            {
                if (song.Places.Any(p => same.Contains(p.Key))) back.Add(song.Id);
            }
            else if (!left && song.Places.Count > 0) missing.Add(song.Id);
        }
        return new OwnPlan(read, gone, missing, back, unreachable, cloud,
            [.. songs.Refused.Select(r => r.Place).Where(p => looked.Contains(p.Root) && !there.Contains(p.Key))]);
    }

    /// <summary>Puts a file that was read among the songs.</summary>
    /// <param name="title">The one in its tags; null: none.</param>
    /// <param name="byHand">The listener added exactly this file, so a hidden song comes back.</param>
    /// <returns>What became of it, and the song's id. A new song has only what was given here.</returns>
    public static (OwnOutcome Outcome, string Id) Join(OwnSongs songs, OwnPlace place, string print, string format, double seconds, string? title, bool byHand = false)
    {
        var before = songs.At(place);
        if ((songs.ByPrint(print) ?? songs.Find(OwnSong.IdPrefix + print)) is { } known)
        {
            if (before is not null && before.Id != known.Id) Leave(songs, before, place);
            var places = known.Places.Any(p => p.Key == place.Key) ? known.Places.Select(p => p.Key == place.Key ? place : p) : known.Places.Append(place);
            songs.Put(known with { Places = [.. places], State = OwnState.Ok });
            songs.Forget(place);
            if (!songs.IsHidden(known.Id)) return (OwnOutcome.Known, known.Id);
            if (!byHand) return (OwnOutcome.Hidden, known.Id);
            songs.Show(known.Id);
            return (OwnOutcome.Known, known.Id);
        }
        // Without a title in the tags another file of the same length would take over the match and the playlists.
        if (before is { IsGuessed: false } && IsWhole(format) && title is { Length: > 0 } && before.Title == title && Math.Abs(before.Seconds - seconds) <= 1)
        {
            songs.Put(before with { Print = print, State = OwnState.Ok, Places = [.. before.Places.Select(p => p.Key == place.Key ? place : p)] });
            songs.Forget(place);
            return (OwnOutcome.Edited, before.Id);
        }
        var id = OwnSong.IdPrefix + print;
        if (songs.Count >= OwnLibrary.MaxSongs) return (OwnOutcome.Full, id);
        if (before is not null) Leave(songs, before, place);
        songs.Put(new OwnSong { Id = id, Print = print, Title = title ?? "", Format = format, Seconds = seconds, Places = [place] });
        songs.Forget(place);
        return (OwnOutcome.New, id);
    }

    /// <summary>The formats whose print is the whole file's, tags and all.</summary>
    private static bool IsWhole(string format) => format is "ogg" or "opus" or "wma" or "webm" or "mka";

    /// <summary>After the files were read: the places that are gone leave their songs. A song keeps the last one and is
    /// missing then, so that it comes back by itself.</summary>
    public static void Settle(OwnSongs songs, IEnumerable<OwnPlace> gone)
    {
        foreach (var group in gone.GroupBy(p => songs.At(p)?.Id))
        {
            if (group.Key is null || songs.Find(group.Key) is not { } song) continue;
            var keys = group.Select(p => p.Key).ToHashSet();
            var left = song.Places.Where(p => !keys.Contains(p.Key)).ToList();
            songs.Put(left.Count > 0 ? song with { Places = left } : song with { Places = [song.Places[0]], State = OwnState.Missing });
        }
    }

    /// <summary>A folder is taken out: its places and its refused files go. A song without a place isn't shown any more, but its
    /// entry stays, with all that was looked up.</summary>
    public static void Remove(OwnSongs songs, string root)
    {
        foreach (var song in songs.All.Where(s => s.Places.Any(p => p.Root == root)).ToList())
        {
            var left = song.Places.Where(p => p.Root != root).ToList();
            songs.Put(song with { Places = left, State = left.Count > 0 ? song.State : OwnState.Missing });
        }
        foreach (var refused in songs.Refused.Where(r => r.Place.Root == root).ToList()) songs.Forget(refused.Place);
    }

    /// <summary>Places and refused files of folders nobody knows any more go, as if their folder were taken out now.</summary>
    /// <returns>Whether there were any.</returns>
    public static bool Keep(OwnSongs songs, IReadOnlySet<string> roots)
    {
        var lost = songs.All.SelectMany(s => s.Places).Concat(songs.Refused.Select(r => r.Place)).Select(p => p.Root).Where(r => !roots.Contains(r)).Distinct().ToList();
        foreach (var root in lost) Remove(songs, root);
        return lost.Count > 0;
    }

    /// <summary>The place holds something else now. A song that had only this one is missing.</summary>
    internal static void Leave(OwnSongs songs, OwnSong song, OwnPlace place)
    {
        var left = song.Places.Where(p => p.Key != place.Key).ToList();
        songs.Put(song with { Places = left, State = left.Count > 0 ? song.State : OwnState.Missing });
    }
}

/// <summary>The entries of <c>own-files.json</c> in their order, found by id, print and place.</summary>
public sealed class OwnSongs
{
    private readonly List<OwnSong> _all = [];
    private readonly Dictionary<string, int> _byId = new(StringComparer.Ordinal);
    /// <summary>The first song with a print.</summary>
    private readonly Dictionary<string, int> _byPrint = new(StringComparer.Ordinal);
    private readonly Dictionary<(string, string), int> _byPlace = [];
    private readonly Dictionary<(string, string), OwnRefused> _refused = [];
    private readonly HashSet<string> _hidden = new(StringComparer.Ordinal);

    public IReadOnlyList<OwnSong> All => _all;
    public int Count => _all.Count;
    public IReadOnlyCollection<OwnRefused> Refused => _refused.Values;
    public IReadOnlyCollection<string> Hidden => _hidden;

    public OwnSong? Find(string id) => _byId.TryGetValue(id, out var at) ? _all[at] : null;
    public OwnSong? ByPrint(string print) => _byPrint.TryGetValue(print, out var at) ? _all[at] : null;
    public OwnSong? At(OwnPlace place) => _byPlace.TryGetValue(place.Key, out var at) ? _all[at] : null;
    public OwnRefused? RefusedAt(OwnPlace place) => _refused.GetValueOrDefault(place.Key);
    public bool IsHidden(string id) => _hidden.Contains(id);

    /// <summary>Adds a song, or replaces the one with its id. A place that is another song's stays that one's.</summary>
    public void Put(OwnSong song)
    {
        if (_byId.TryGetValue(song.Id, out var at))
        {
            var old = _all[at];
            foreach (var place in old.Places)
                if (_byPlace.TryGetValue(place.Key, out var owner) && owner == at) _byPlace.Remove(place.Key);
            if (old.Print != song.Print && _byPrint.TryGetValue(old.Print, out var first) && first == at)
            {
                _byPrint.Remove(old.Print);
                if (_all.FindIndex(s => s.Id != song.Id && s.Print == old.Print) is >= 0 and var next) _byPrint[old.Print] = next;
            }
        }
        else
        {
            at = _all.Count;
            _all.Add(song);
            _byId[song.Id] = at;
        }
        var mine = song.Places.Where(p => _byPlace.TryAdd(p.Key, at)).ToList();
        _all[at] = mine.Count == song.Places.Count ? song : song with { Places = mine, State = mine.Count > 0 ? song.State : OwnState.Missing };
        _byPrint.TryAdd(song.Print, at);
    }

    public bool Hide(string id) => _hidden.Add(id);
    public bool Show(string id) => _hidden.Remove(id);
    public void Refuse(OwnRefused refused) => _refused[refused.Place.Key] = refused;
    public bool Forget(OwnPlace place) => _refused.Remove(place.Key);
}
