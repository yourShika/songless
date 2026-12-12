using System.Globalization;
using System.Text.Json.Serialization;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;

namespace OpenMusic.Core.Suggestions;

/// <summary>Something an artist brought out, as a service lists it: an album, EP or single, or on SoundCloud a song.</summary>
/// <param name="Date">The day it came out (<c>2026-03-14</c>), or as much as the service says: the year, or nothing.</param>
public sealed record ArtistRelease(MediaItem Item, string? Date = null)
{
    /// <summary>An album with the day its service names, else its year.</summary>
    public static ArtistRelease Of(Album album) =>
        new(MediaItem.Of(album), album.Extra.GetValueOrDefault("releaseDate") ?? album.Year?.ToString(CultureInfo.InvariantCulture));
}

/// <summary>
/// "New Releases" of the artists the listener hears and follows: which artists are asked today and what of their answer is
/// new. Kept on this device only (<c>release-radar.json</c>). An artist's first answer only says what is already out: new is
/// what wasn't there the last time, and what came out in the last weeks where the service names the day. Port of
/// Sources/SonglessLogic/ReleaseRadar.swift, the same rules.
/// </summary>
public sealed partial class ReleaseRadar
{
    /// <summary>Artists asked a day, each with one or two small requests, minutes apart.</summary>
    public const int PerDay = 24;
    /// <summary>Artists followed this way at most: every one gets its turn within a few days.</summary>
    public const int ArtistLimit = 120;
    /// <summary>A release stays in the list this many days.</summary>
    public const int KeptDays = 90;
    /// <summary>At an artist's first answer, what came out within this many days is new.</summary>
    private const int RecentDays = 45;
    private const int PlaysNeeded = 3;

    public sealed record Artist(string Name, ProviderId Provider, string Id)
    {
        [JsonIgnore] internal string Key => $"{Provider.RawValue()}:{Id}";
    }

    /// <param name="Artist">The artist it was found at.</param>
    /// <param name="Day">When it came out; the day it was found where the service names no day.</param>
    public sealed record Release(MediaItem Item, string Artist, string Day);

    /// <param name="Known">What the artist had out, by <see cref="MediaItem.Id"/>; null until they answered once.</param>
    public sealed record AskedArtist(string Day, IReadOnlyList<string>? Known);

    /// <summary>A release as it is saved: one of the two.</summary>
    public sealed record SavedRelease(Album? Album, Track? Track, string Artist, string Day);

    /// <summary>What is saved.</summary>
    public sealed record State
    {
        public IReadOnlyDictionary<string, AskedArtist> Asked { get; init; } = new Dictionary<string, AskedArtist>();
        public string? Today { get; init; }
        public int Count { get; init; }
        public string? YouTubeStopped { get; init; }
        public string? DoneOn { get; init; }
        public IReadOnlyList<string>? Untold { get; init; }
        public string? ToldOn { get; init; }
        public IReadOnlyList<SavedRelease> Releases { get; init; } = [];
    }

    private Dictionary<string, AskedArtist> _asked = new(StringComparer.Ordinal);
    /// <summary>The day <see cref="_count"/> is about.</summary>
    private string? _today;
    /// <summary>Artists asked today.</summary>
    private int _count;
    /// <summary>The day YouTube asked for a check: it isn't asked again that day.</summary>
    private string? _youTubeStopped;
    /// <summary>The day everyone due was asked: nothing is loaded to find that out again.</summary>
    private string? _doneOn;
    /// <summary>What no notification told of yet, by <see cref="MediaItem.Id"/>.</summary>
    private List<string> _untold = [];
    /// <summary>The day of the last notification.</summary>
    private string? _toldOn;
    private List<Release> _releases = [];

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonSerializable(typeof(State))]
    public sealed partial class Json : JsonSerializerContext;

    public ReleaseRadar(State? saved = null)
    {
        if (saved is null) return;
        _asked = new Dictionary<string, AskedArtist>(saved.Asked, StringComparer.Ordinal);
        (_today, _count, _youTubeStopped, _doneOn) = (saved.Today, saved.Count, saved.YouTubeStopped, saved.DoneOn);
        (_untold, _toldOn) = ([.. saved.Untold ?? []], saved.ToldOn);
        _releases = Unique(saved.Releases.Select(r => (r.Album is { } album ? MediaItem.Of(album) : r.Track is { } track ? MediaItem.Of(track) : null) is { } item
            ? new Release(item, r.Artist, r.Day) : null).OfType<Release>());
    }

    public State Save() => new()
    {
        Asked = new Dictionary<string, AskedArtist>(_asked), Today = _today, Count = _count, YouTubeStopped = _youTubeStopped, DoneOn = _doneOn,
        Untold = _untold.Count > 0 ? _untold.ToList() : null, ToldOn = _toldOn,
        Releases = _releases.Select(r => new SavedRelease((r.Item as MediaItem.AlbumItem)?.Album, (r.Item as MediaItem.TrackItem)?.Track, r.Artist, r.Day)).ToList(),
    };

    /// <summary>The artists worth asking about, most heard first, then those only followed. One that the listener blocked
    /// isn't.</summary>
    public static List<Artist> Artists(IEnumerable<PlayLog.Play> plays, IEnumerable<Artist> followed, DateTimeOffset now, SuggestionBlocks? blocks = null)
    {
        blocks ??= SuggestionBlocks.None;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var heard = plays.Where(p => now - p.At < TimeSpan.FromDays(365) && p.Track.Artists.Count > 0)
            .GroupBy(p => SuggestionBlocks.ArtistKey(p.Track.Artists[0].Name), StringComparer.Ordinal)
            .Where(g => g.Key is not null && g.Count() >= PlaysNeeded)
            .OrderByDescending(g => g.Count()).ThenByDescending(g => g.Max(p => p.At)).ThenBy(g => g.Key, StringComparer.Ordinal);
        var artists = new List<Artist>();
        foreach (var group in heard)
        {
            // On the service they are heard on most.
            var page = group.Where(p => !string.IsNullOrEmpty(p.Track.Artists[0].Id))
                .GroupBy(p => new Artist(p.Track.Artists[0].Name, p.Track.Provider, p.Track.Artists[0].Id!))
                .OrderByDescending(g => g.Count()).ThenBy(g => g.Key.Key, StringComparer.Ordinal).FirstOrDefault()?.Key;
            if (page is not null && !blocks.BlocksArtist(page.Name) && seen.Add(group.Key!)) artists.Add(page);
        }
        foreach (var artist in followed)
            if (SuggestionBlocks.ArtistKey(artist.Name) is { } key && !blocks.BlocksArtist(artist.Name) && seen.Add(key)) artists.Add(artist);
        return artists.Take(ArtistLimit).ToList();
    }

    /// <summary>Whom to ask today, in order: first those never asked, then those asked longest ago; none twice a day.</summary>
    public List<Artist> Due(IEnumerable<Artist> artists, string day)
    {
        var left = PerDay - (_today == day ? _count : 0);
        if (left <= 0) return [];
        string Last(Artist artist) => _asked.GetValueOrDefault(artist.Key)?.Day ?? "";
        return artists.Where(a => string.CompareOrdinal(Last(a), day) < 0 && !(a.Provider == ProviderId.YouTubeMusic && _youTubeStopped == day))
            .OrderBy(Last, StringComparer.Ordinal).Take(left).ToList();
    }

    /// <summary>YouTube asked for a check: it is left alone until tomorrow.</summary>
    public void StopYouTube(string day) => _youTubeStopped = day;

    /// <summary>The day's artists were all asked.</summary>
    public void Finish(string day) => _doneOn = day;

    public bool IsDone(string day) => _doneOn == day;

    /// <summary>An artist couldn't be asked (gone, no connection): it counts as asked today, so the others get their
    /// turn.</summary>
    public void Missed(Artist artist, string day)
    {
        CountOne(day);
        _asked[artist.Key] = new AskedArtist(day, _asked.GetValueOrDefault(artist.Key)?.Known);
    }

    /// <summary>Takes in what an artist has out. Returns what is new.</summary>
    public IReadOnlyList<Release> Learn(IReadOnlyList<ArtistRelease> found, Artist artist, string day)
    {
        CountOne(day);
        var answered = _asked.GetValueOrDefault(artist.Key)?.Known;
        var before = answered ?? [];
        var known = before.ToHashSet(StringComparer.Ordinal);
        var fresh = new List<Release>();
        foreach (var release in found)
        {
            if (known.Contains(release.Item.Id) || !IsNew(release, answered is null, day)) continue;
            var date = DayText.Number(release.Date) is null ? day : release.Date![..10];
            var one = new Release(release.Item, artist.Name, string.CompareOrdinal(date, day) < 0 ? date : day);
            if (!_releases.Concat(fresh).Any(r => IsSame(r, one))) fresh.Add(one);
        }
        // What is announced for later is new when its day has come.
        _asked[artist.Key] = new AskedArtist(day, found.Where(r => r.Date is not { } date || Age(date, day) >= -1).Select(r => r.Item.Id).Concat(before).Distinct(StringComparer.Ordinal).Take(200).ToList());
        _untold.AddRange(fresh.Select(r => r.Item.Id));
        _releases = [.. Unique(fresh.Concat(_releases)).Where(r => Age(r.Day, day) <= KeptDays).OrderByDescending(r => r.Day, StringComparer.Ordinal).ThenBy(r => r.Artist, StringComparer.Ordinal)];
        return fresh;
    }

    /// <summary>What to show, newest first: nothing of an artist the listener doesn't want suggested.</summary>
    public List<Release> Shown(string day, SuggestionBlocks? blocks = null)
    {
        blocks ??= SuggestionBlocks.None;
        return _releases.Where(r => Age(r.Day, day) <= KeptDays && !blocks.BlocksArtist(r.Artist)
            && !(r.Item is MediaItem.TrackItem { Track: var track } && blocks.Blocks(track))).ToList();
    }

    /// <summary>Something was found that no notification told of.</summary>
    public bool HasUntold => _untold.Count > 0;

    /// <summary>What a notification says now: everything found since the last one, newest first. Once a day at most; what
    /// comes later that day waits for the next one.</summary>
    public List<Release> Tell(string day, SuggestionBlocks? blocks = null)
    {
        if (_untold.Count == 0 || _toldOn == day) return [];
        var fresh = Shown(day, blocks).Where(r => _untold.Contains(r.Item.Id)).ToList();
        _untold = [];
        if (fresh.Count > 0) _toldOn = day;
        return fresh;
    }

    /// <summary>The notification is off: what was found so far isn't told when it is turned on.</summary>
    public void KeepQuiet() => _untold = [];

    /// <summary>Forgets the artists the listener doesn't hear any more.</summary>
    public void ForgetOthers(IEnumerable<Artist> artists)
    {
        var keys = artists.Select(a => a.Key).ToHashSet(StringComparer.Ordinal);
        _asked = _asked.Where(a => keys.Contains(a.Key)).ToDictionary(StringComparer.Ordinal);
    }

    private void CountOne(string day)
    {
        if (_today != day) (_today, _count) = (day, 0);
        _count++;
    }

    /// <summary>Not there the last time, and young enough: a service also adds an artist's old records, and shuffles what it
    /// shows.</summary>
    private static bool IsNew(ArtistRelease release, bool first, string day)
    {
        if (DayText.Number(release.Date) is not null)
        {
            var age = Age(release.Date!, day);
            // Tomorrow's is out already: the services' day begins before the one west of them.
            return age >= -1 && age <= (first ? RecentDays : KeptDays);
        }
        if (first || release.Date is not { Length: >= 4 } date || !int.TryParse(date.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out var year)
            || !int.TryParse(day.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out var now)) return false;
        // In January the last days' releases still carry last year.
        return year >= now || (year == now - 1 && day.AsSpan(5).StartsWith("01"));
    }

    private static int Age(string day, string today) => DayText.Number(day) is { } then && DayText.Number(today) is { } now ? now - then : 0;

    /// <summary>The same release: one by two artists found at both, one on two services, or twice in an answer (a deluxe
    /// edition beside the album keeps its name).</summary>
    private static bool IsSame(Release a, Release b)
    {
        if (a.Item.Id == b.Item.Id) return true;
        if (SongMatching.Normalize(a.Item.Title) != SongMatching.Normalize(b.Item.Title)) return false;
        string one = SuggestionBlocks.ArtistKey(a.Artist) ?? "", other = SuggestionBlocks.ArtistKey(b.Artist) ?? "";
        return one == other || ArtistsOf(a.Item).Contains(other) || ArtistsOf(b.Item).Contains(one);
    }

    private static IEnumerable<string> ArtistsOf(MediaItem item) => (item switch
    {
        MediaItem.TrackItem { Track: var track } => track.Artists,
        MediaItem.AlbumItem { Album: var album } => album.Artists,
        _ => [],
    }).Select(a => SuggestionBlocks.ArtistKey(a.Name)).OfType<string>();

    /// <summary>Each once, whatever a file says: lists tell them apart by the item's id.</summary>
    private static List<Release> Unique(IEnumerable<Release> releases) => releases.DistinctBy(r => r.Item.Id, StringComparer.Ordinal).ToList();
}
