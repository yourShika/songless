using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenMusic.Core.Support;

namespace OpenMusic.Core.Library;

/// <summary>Why a <c>.songless</c> file can't be opened.</summary>
public enum SharedPlaylistError
{
    TooLarge,
    /// <summary>Not JSON, or JSON of something else.</summary>
    NotAPlaylist,
    /// <summary>Made by a later Songless that writes it differently.</summary>
    NewerVersion,
    NoSongs,
}

public sealed class SharedPlaylistException(SharedPlaylistError reason) : Exception(reason.ToString())
{
    public SharedPlaylistError Reason => reason;
}

/// <summary>
/// A Songless playlist as a file to give away (<c>.songless</c>): its name, words, cover and songs, and the transitions
/// made for them. Never audio, never an account: the songs still play through each listener's own services.
/// <para>A received file is somebody else's: <see cref="Read(byte[])"/> takes only what a playlist needs, within limits,
/// and leaves out what it can't use instead of passing it on. What opening one changes is up to the app, which shows it
/// first.</para>
/// Port of Sources/SonglessLogic/SharedPlaylist.swift, with the same cases (Fixtures/songless-file.json);
/// docs/songless-file.md describes the format.
/// </summary>
public sealed record SharedPlaylist
{
    public const string FileExtension = ".songless";
    public const string Marker = "playlist";
    public const int CurrentVersion = 1;

    public const int MaxBytes = 24 * 1024 * 1024;
    public const int MaxSongs = 10_000;
    /// <summary>What the app keeps of transitions for two songs, and so the most taken from a file.</summary>
    public const int MaxTransitions = TransitionLedger.MaxPairs;
    private const int MaxCoverBytes = 3 * 1024 * 1024;
    private const int MaxTextLength = 500;
    private const int MaxAboutLength = 5000;

    /// <summary>The playlist's id where it was made: opening the file again (or on the device it came from) finds it.</summary>
    public required Guid Id { get; init; }
    public required string Title { get; init; }
    public string? About { get; init; }
    public byte[]? Cover { get; init; }
    /// <summary>It plays with Flow.</summary>
    public bool Flow { get; init; }
    public required IReadOnlyList<Track> Tracks { get; init; }
    /// <summary>The transitions between its songs, by pair key ("a&gt;b").</summary>
    public IReadOnlyDictionary<string, TransitionChoice> Transitions { get; init; } = new Dictionary<string, TransitionChoice>();
    /// <summary>Songs in the file that can't be used (a service this version doesn't know, no name, beyond the limit).</summary>
    public int Skipped { get; init; }
    /// <summary>Making one: the listener's own files that aren't in it, since no service's song is known for them.</summary>
    public int NotIncluded { get; init; }
    /// <summary>Making one: transitions made with one of the listener's own files aren't in it. Their places belong to another
    /// recording than the service's.</summary>
    public bool TransitionsLeftOut { get; init; }

    // MARK: Making one

    /// <summary><paramref name="mix"/> with the transitions between its songs: what was made in the editor for two of them,
    /// and, for neighbours, what was picked for the first one whatever comes next. That one is written for the pair, so it
    /// changes nothing for the song in the receiver's other playlists.</summary>
    /// <param name="matchOf">The service's song one of the listener's own files stands for (<see cref="OwnShare.Shared"/>): it is
    /// in the file instead. Files without one are left out and counted.</param>
    public static SharedPlaylist Of(Mix mix, FlowSettings flow, Func<Track, Track?>? matchOf = null)
    {
        var songs = mix.Tracks.Take(MaxSongs).Select(Clean).OfType<Track>().ToList();
        var (tracks, between) = (songs, Between(songs, null));
        var (notIncluded, leftOut) = (0, false);
        if (mix.Tracks.Any(s => s.IsOwn))
        {
            leftOut = between.Keys.Any(k => Pair(k) is var (a, b) && (IsOwnId(a) || IsOwnId(b)));
            tracks = [];
            var (standIns, there) = (new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal));
            // (the songs as they are: cleaned, they don't say any more what they are matched to)
            foreach (var song in mix.Tracks)
            {
                var match = song.IsOwn && matchOf?.Invoke(song) is { IsOwn: false } known ? Clean(known) : null;
                if (song.IsOwn && match is null) notIncluded++;
                if ((song.IsOwn ? match : Clean(song)) is not { } track) continue;
                // Once, where it is first.
                if (!there.Add(track.Id) && (song.IsOwn || standIns.Contains(track.Id))) continue;
                if (song.IsOwn) standIns.Add(track.Id);
                if (tracks.Count < MaxSongs) tracks.Add(track);
            }
            between = Between(tracks, standIns);
        }
        return new SharedPlaylist
        {
            Id = mix.Id, Title = mix.Title, About = mix.About, Cover = mix.Cover, Flow = flow.IsFlowOn(mix.Context), Tracks = tracks, Transitions = between,
            NotIncluded = notIncluded, TransitionsLeftOut = leftOut,
        };

        Dictionary<string, TransitionChoice> Between(List<Track> list, HashSet<string>? standIns)
        {
            var all = new Dictionary<string, TransitionChoice>(StringComparer.Ordinal);
            for (var i = 0; i + 1 < list.Count; i++)
                if (flow.Transitions.TryGetValue(list[i].Id, out var own) && standIns?.Contains(list[i].Id) != true && standIns?.Contains(list[i + 1].Id) != true)
                    all[$"{list[i].Id}>{list[i + 1].Id}"] = own.WithoutPlaces();
            var ids = songs.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var (key, choice) in flow.PairTransitions)
                if (Pair(key) is var (a, b) && ids.Contains(a) && ids.Contains(b) && (standIns is null || !IsOwnId(a) && !IsOwnId(b))) all[key] = choice;
            return all;
        }
        static bool IsOwnId(string id) => id.StartsWith(OwnSong.IdPrefix, StringComparison.Ordinal);
    }

    private static (string, string)? Pair(string key) =>
        key.Split('>') is [{ Length: > 0 } a, { Length: > 0 } b] ? (a, b) : null;

    public byte[] Encode(DateTimeOffset created)
    {
        var tracks = new JsonArray();
        foreach (var track in Tracks) tracks.Add(JsonNode.Parse(OpenMusicJson.Serialize(track, OpenMusicJsonContext.Default.Track)));
        var transitions = new JsonObject();
        foreach (var (key, choice) in Transitions.OrderBy(p => p.Key, StringComparer.Ordinal))
            transitions[key] = JsonSerializer.SerializeToNode(choice, FlowJsonContext.Default.TransitionChoice);
        var root = new JsonObject();
        if (About is { Length: > 0 }) root["about"] = About;
        if (Cover is { Length: > 0 }) root["cover"] = Convert.ToBase64String(Cover);
        root["created"] = MixStore.Iso(created);
        root["flow"] = Flow;
        root["id"] = Id.ToString().ToUpperInvariant();
        root["songless"] = Marker;
        root["title"] = Title;
        root["tracks"] = tracks;
        root["transitions"] = transitions;
        root["version"] = CurrentVersion;
        return Encoding.UTF8.GetBytes(root.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
    }

    // MARK: Reading one

    /// <summary>Reads a file by its path: one that is too large isn't loaded at all.</summary>
    public static SharedPlaylist Open(string path) =>
        new FileInfo(path) is { Exists: true, Length: > MaxBytes } ? throw new SharedPlaylistException(SharedPlaylistError.TooLarge) : Read(File.ReadAllBytes(path));

    /// <exception cref="SharedPlaylistException">It can't be used at all; single songs that can't are left out.</exception>
    public static SharedPlaylist Read(byte[] data)
    {
        if (data.Length > MaxBytes) throw new SharedPlaylistException(SharedPlaylistError.TooLarge);
        JsonObject? root = null;
        try
        {
            var start = data.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }) ? 3 : 0;
            root = JsonNode.Parse(data.AsSpan(start)) as JsonObject;
            // The object's keys are only looked at on first use; a key given twice is refused then.
            _ = root?.Count;
        }
        catch (Exception e) when (IsDamage(e))
        {
            root = null;
        }
        if (root is null || Text(root, "songless") != Marker) throw new SharedPlaylistException(SharedPlaylistError.NotAPlaylist);
        if (root["version"] is JsonValue v && v.TryGetValue<int>(out var version) && version > CurrentVersion) throw new SharedPlaylistException(SharedPlaylistError.NewerVersion);
        var entries = root["tracks"] as JsonArray ?? [];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var tracks = entries.Take(MaxSongs).Select(ReadTrack).OfType<Track>().Where(t => seen.Add(t.Id)).ToList();
        if (tracks.Count == 0) throw new SharedPlaylistException(SharedPlaylistError.NoSongs);
        var transitions = new Dictionary<string, TransitionChoice>(StringComparer.Ordinal);
        try
        {
            foreach (var (key, node) in root["transitions"] as JsonObject ?? [])
                if (node is not null && Pair(key) is var (a, b) && seen.Contains(a) && seen.Contains(b) && ReadChoice(node) is { } choice) transitions[key] = choice;
        }
        catch (Exception e) when (IsDamage(e))
        {
            // A pair given twice, or a name that is no text: the songs still come.
        }
        if (transitions.Count > MaxTransitions)
            transitions = InOrder(transitions, tracks).Take(MaxTransitions).ToDictionary(StringComparer.Ordinal);
        var title = Clean(Text(root, "title") ?? "", MaxTextLength);
        var about = Clean(Text(root, "about") ?? "", MaxAboutLength, lines: true);
        return new SharedPlaylist
        {
            Id = Guid.TryParseExact(Text(root, "id"), "D", out var id) ? id : Guid.NewGuid(),
            Title = title.Length == 0 ? "Playlist" : title,
            About = about.Length == 0 ? null : about,
            Cover = ReadCover(Text(root, "cover")),
            Flow = root["flow"] is JsonValue f && f.TryGetValue<bool>(out var flow) && flow,
            Tracks = tracks,
            Transitions = transitions,
            Skipped = entries.Count - tracks.Count,
        };
    }

    /// <summary>What JsonNode throws for a file that isn't what it should be: half a character ("\ud800") or bytes that
    /// aren't UTF-8 only show when a text is read, and not as a JsonException.</summary>
    private static bool IsDamage(Exception e) => e is JsonException or InvalidOperationException or ArgumentException or NotSupportedException or FormatException;

    private static string? Text(JsonObject root, string key)
    {
        try
        {
            return root[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
        }
        catch (Exception e) when (IsDamage(e))
        {
            return null;
        }
    }

    /// <summary>The transitions as the playlist goes: first the ones between neighbours, then the others.</summary>
    private static IEnumerable<KeyValuePair<string, TransitionChoice>> InOrder(IEnumerable<KeyValuePair<string, TransitionChoice>> transitions, IReadOnlyList<Track> tracks)
    {
        var places = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < tracks.Count; i++) places.TryAdd(tracks[i].Id, i);
        return transitions.Select(t => (Transition: t, Places: Pair(t.Key) is var (a, b) && places.TryGetValue(a, out var from) && places.TryGetValue(b, out var to) ? (from, to) : (-1, -1)))
            .Where(t => t.Places.Item1 >= 0)
            .OrderBy(t => t.Places.Item2 == t.Places.Item1 + 1 ? 0 : 1).ThenBy(t => t.Places.Item1).ThenBy(t => t.Places.Item2)
            .Select(t => t.Transition);
    }

    /// <summary>The file's transitions to take beside the listener's <paramref name="own"/>. The listener's for the same two
    /// songs stay unless the playlist is <paramref name="replaced"/> on purpose, and no other one goes to make room: with
    /// <paramref name="limit"/> of them there, new ones stay out.</summary>
    public IReadOnlyDictionary<string, TransitionChoice> TransitionsBeside(IReadOnlyDictionary<string, TransitionChoice> own, bool replaced, int limit = MaxTransitions)
    {
        var room = Math.Max(0, limit - own.Count);
        var taken = new Dictionary<string, TransitionChoice>(StringComparer.Ordinal);
        foreach (var (key, choice) in InOrder(Transitions, Tracks))
        {
            if (own.ContainsKey(key))
            {
                if (replaced) taken[key] = choice;
            }
            else if (room > 0)
            {
                taken[key] = choice;
                room--;
            }
        }
        return taken;
    }

    private static Track? ReadTrack(JsonNode? node)
    {
        try
        {
            // The four the iPhone's decoder wants too (a Track is written with all of them).
            if (node is not JsonObject o || o["artists"] is not JsonArray || o["isExplicit"] is null || o["isPlayable"] is null || o["extra"] is not JsonObject) return null;
            // Somebody else's own file is nothing here: Songless never writes one.
            return OpenMusicJson.Deserialize(o.ToJsonString(), OpenMusicJsonContext.Default.Track) is { IsOwn: false } track ? Clean(track) : null;
        }
        catch (Exception e) when (IsDamage(e))
        {
            return null;
        }
    }

    private static TransitionChoice? ReadChoice(JsonNode node)
    {
        try
        {
            // (the length as it stands in the file: read as a choice, one nobody can pick becomes an automatic one)
            if (node is not JsonObject o || o["style"] is null || o["beats"] is not JsonValue v || !v.TryGetValue<int>(out var beats)) return null;
            return o.Deserialize(FlowJsonContext.Default.TransitionChoice) is { } c && TransitionChoice.LengthOptions.Contains(beats)
                && Math.Abs((long)c.OutShift) <= 64 && Math.Abs((long)c.InShift) <= 64 ? c : null;
        }
        catch (Exception e) when (IsDamage(e))
        {
            return null;
        }
    }

    /// <summary>JPEG or PNG by its first bytes.</summary>
    private static byte[]? ReadCover(string? text)
    {
        if (text is null || text.Length > MaxCoverBytes * 4L / 3 + 4) return null;
        var bytes = new byte[text.Length * 3 / 4 + 3];
        if (!Convert.TryFromBase64String(text, bytes, out var count) || count > MaxCoverBytes || count < 4) return null;
        var data = bytes[..count];
        return data is [0xFF, 0xD8, 0xFF, ..] or [0x89, 0x50, 0x4E, 0x47, ..] ? data : null;
    }

    // MARK: Cleaning

    /// <summary>A song with only what shows and plays it, the same for a file that goes out (nothing of the account's: no
    /// playlist places, no likes) and one that comes in. Null when it can't be played or named.</summary>
    internal static Track? Clean(Track track)
    {
        var title = Clean(track.Title ?? "", MaxTextLength);
        if (title.Length == 0 || !IsId(track.ProviderID)) return null;
        var images = track.Artwork?.Images.Where(i => i?.Url is { } url && IsAddress(url, CoverHosts)).Take(8).ToList();
        var album = track.Album is { Title: { } albumTitle } && Clean(albumTitle, MaxTextLength) is { Length: > 0 } name
            ? new AlbumRef(IsId(track.Album.Id) ? track.Album.Id : null, name) : null;
        return new Track
        {
            ProviderID = track.ProviderID,
            Provider = track.Provider,
            Title = title,
            Artists = [.. track.Artists.Take(30).Where(a => a?.Name is not null).Select(a => new ArtistRef(IsId(a.Id) ? a.Id : null, Clean(a.Name, MaxTextLength))).Where(a => a.Name.Length > 0)],
            Album = album,
            Duration = track.Duration is > 0 and <= 86_400 ? track.Duration : null,
            Artwork = images is { Count: > 0 } ? new Artwork(images) : null,
            IsExplicit = track.IsExplicit,
            IsPlayable = track.IsPlayable,
            TrackNumber = track.TrackNumber is >= 1 and <= 10_000 ? track.TrackNumber : null,
            Extra = track.Extra.TryGetValue("webURL", out var page) && Uri.TryCreate(page, UriKind.Absolute, out var link) && IsAddress(link, PageHosts)
                ? new Dictionary<string, string> { ["webURL"] = page } : new Dictionary<string, string>(),
        };
    }

    /// <summary>One line (or several) without control and direction characters, at most <paramref name="max"/> characters.</summary>
    internal static string Clean(string text, int max, bool lines = false, bool tabs = false)
    {
        var b = new StringBuilder();
        // Nothing of a text that long shows anyway; the rest isn't looked at.
        foreach (var c in text.EnumerateRunes().Take(max * 8))
        {
            if (c.Value is '\n' or '\r' or '\t') b.Append(lines && c.Value == '\n' || tabs && c.Value == '\t' ? (char)c.Value : ' ');
            else if (!Rune.IsControl(c) && c.Value is not (>= 0x202A and <= 0x202E or >= 0x2066 and <= 0x2069)) b.Append(c.ToString());
        }
        var clean = b.ToString().Trim();
        var elements = new StringInfo(clean);
        return clean.Length <= max || elements.LengthInTextElements <= max ? clean : elements.SubstringByTextElements(0, max);
    }

    /// <summary>The services' ids are letters, digits and a few marks; anything else would end up in a request's address.</summary>
    private static bool IsId(string? id) =>
        id is { Length: >= 1 and <= 200 } && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or ':' or '.');

    /// <summary>Covers only from where the services keep them: an address anywhere else would tell its owner who opened
    /// the file.</summary>
    private static readonly string[] CoverHosts = ["ytimg.com", "googleusercontent.com", "ggpht.com", "scdn.co", "spotifycdn.com", "sndcdn.com"];
    private static readonly string[] PageHosts = ["youtube.com", "spotify.com", "soundcloud.com"];

    private static bool IsAddress(Uri url, string[] hosts) =>
        url.IsAbsoluteUri && url.Scheme == Uri.UriSchemeHttps && url.UserInfo.Length == 0 && url.IsDefaultPort && url.OriginalString.Length <= 1000
        && hosts.Any(h => url.Host.Equals(h, StringComparison.OrdinalIgnoreCase) || url.Host.EndsWith("." + h, StringComparison.OrdinalIgnoreCase));
}
