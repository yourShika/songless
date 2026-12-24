using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenMusic.Core.Library;

// Port of Sources/SonglessLogic/Own/OwnSong.swift; both run Fixtures/own-files.json (docs/own-files.md, "own-files.json").

/// <summary>How a file stands. One this version doesn't know reads as <see cref="Ok"/>.</summary>
public enum OwnState { Ok, Missing, Damaged, Protected, Unsupported }

/// <summary>Why a file isn't among the songs. One this version doesn't know reads as <see cref="Unsupported"/>, which can be
/// tried again.</summary>
public enum OwnRefusal { Protected, Damaged, Unsupported, NoAccess, Cloud }

/// <summary>Where songs come from: a folder, a single file, Android's music list. Never leaves the device.</summary>
/// <param name="Kind"><see cref="Folder"/>, <see cref="File"/>, <see cref="LibraryList"/>, or one of the iPhone's
/// (<c>copies</c>, <c>documents</c>); others stay as they are.</param>
/// <param name="Key">The path, or the folder's address on Android.</param>
public sealed record OwnRoot(string Id, string Kind, string Name, string? Key = null)
{
    public const string Folder = "folder";
    public const string File = "file";
    public const string LibraryList = "library";
}

/// <summary>A file: where it is and what tells that it changed. Never leaves the device.</summary>
/// <param name="Path">From the root on, with "/"; empty when the root is the file; on Android its <c>content://</c> address.</param>
/// <param name="Changed">Unix seconds.</param>
public sealed record OwnPlace(string Root, string Path, long Size, long Changed)
{
    internal (string, string) Key => (Root, Path);

    /// <summary>The file's name; null when the path doesn't tell (then the root's name does).</summary>
    internal string? FileName
    {
        get
        {
            if (Path.Length == 0) return null;
            var text = Path.StartsWith("content:", StringComparison.OrdinalIgnoreCase) ? Uri.UnescapeDataString(Path) : Path;
            var name = text[(text.LastIndexOf('/') + 1)..];
            // Android's list numbers its files; a number isn't a name.
            return ReferenceEquals(text, Path) || name.Contains('.') ? name : null;
        }
    }
}

/// <summary>Title and artists the listener took from the match; they go before the file's.</summary>
public sealed record OwnNamesTaken(string Title, IReadOnlyList<string> Artists);

/// <summary>Which song of a service a file is.</summary>
/// <param name="Song">Null: none, on purpose.</param>
/// <param name="At">Unix seconds.</param>
public sealed record OwnMatch(Track? Song, bool ByHand, long At);

/// <summary>A suggestion under To Check, kept so that nobody is asked again for it.</summary>
/// <param name="Song"><c>&lt;service&gt;:&lt;id&gt;</c>.</param>
public sealed record OwnSuggestion(string Song, string Title, IReadOnlyList<string> Artists, double? Seconds = null, string? Art = null)
{
    public static OwnSuggestion Of(Track track) =>
        new(track.Id, track.Title, [.. track.Artists.Select(a => a.Name)], track.Duration, track.Artwork?.WebUrl(600)?.ToString());

    /// <summary>The service's song again, to choose it; null for a service this version doesn't know.</summary>
    public Track? Track => Song.IndexOf(':') is > 0 and var colon && ProviderIdExtensions.ParseService(Song[..colon]) is { } service && Song.Length > colon + 1
        ? new Track
        {
            Provider = service, ProviderID = Song[(colon + 1)..], Title = Title, Artists = [.. Artists.Select(a => new ArtistRef(null, a))], Duration = Seconds,
            Artwork = Uri.TryCreate(Art, UriKind.Absolute, out var art) && OwnCover.IsWeb(art) ? Artwork.FromUrl(art) : null,
        }
        : null;
}

/// <summary>A file that was refused, so that it isn't read again at every check.</summary>
public sealed record OwnRefused(OwnPlace Place, OwnRefusal Why);

/// <summary>What this device knows about a song from the listener's files. Never on the hub, never in a backup; the song
/// itself is <see cref="OwnSong.Track"/>.</summary>
public sealed record OwnSong
{
    /// <summary><c>local:&lt;40 hex digits&gt;</c>, from the sound the file had when it came in.</summary>
    public required string Id { get; init; }
    /// <summary>What the sound is now. Another one than in <see cref="Id"/> only after the tags of an Ogg, WMA or WebM were
    /// edited.</summary>
    public required string Print { get; init; }
    public string Title { get; init; } = "";
    public IReadOnlyList<string> Artists { get; init; } = [];
    public string? Album { get; init; }
    public string? AlbumArtist { get; init; }
    public int? Number { get; init; }
    public int? Disc { get; init; }
    public int? Year { get; init; }
    public string? Isrc { get; init; }
    public double Seconds { get; init; }
    /// <summary>As <see cref="OwnFacts.Format"/>.</summary>
    public string Format { get; init; } = "";
    public int? Kbps { get; init; }
    public int? SampleRate { get; init; }
    public int? Channels { get; init; }
    /// <summary>LUFS, measured at the first play.</summary>
    public double? Loudness { get; init; }
    /// <summary>The picture's file in <c>own-covers</c>.</summary>
    public string? Cover { get; init; }
    /// <summary>Where the lyrics are: <see cref="Embedded"/>, <see cref="Beside"/>, or who had them.</summary>
    public string? Text { get; init; }
    /// <summary>Unix seconds.</summary>
    public long Added { get; init; }
    public OwnState State { get; init; }
    /// <summary>Title or artist come from the file's name.</summary>
    public bool IsGuessed { get; init; }
    public OwnNamesTaken? Names { get; init; }
    public OwnMatch? Link { get; init; }
    /// <summary>When it was last looked for without a sure answer (Unix seconds).</summary>
    public long? Looked { get; init; }
    public IReadOnlyList<OwnSuggestion> Maybe { get; init; } = [];
    /// <summary>When LRCLIB last had no lyrics (Unix seconds).</summary>
    public long? TextLooked { get; init; }
    public IReadOnlyList<OwnPlace> Places { get; init; } = [];

    public const string Embedded = "embedded";
    public const string Beside = "file";
    public const string IdPrefix = "local:";

    /// <summary>The song's id without <c>local:</c>.</summary>
    public string Key => Id[IdPrefix.Length..];

    /// <summary>It can be played from here. (A folder that can't be reached now isn't known here: the app adds that.)</summary>
    public bool IsHere => State == OwnState.Ok && Places.Count > 0;

    /// <summary>Lossless formats go before all others.</summary>
    public bool IsLossless => Format is "flac" or "alac" or "wav" or "aiff";

    /// <summary>What the song is called, wherever it is shown.</summary>
    public string ShownTitle => Names?.Title ?? Title;
    public IReadOnlyList<string> ShownArtists => Names?.Artists ?? Artists;

    /// <summary>The song as playlists, the queue and the hub hold it: nothing in it tells where the file is.</summary>
    public Track Track => new()
    {
        Provider = ProviderId.Local, ProviderID = Key, Title = ShownTitle, Artists = [.. ShownArtists.Select(a => new ArtistRef(null, a))],
        Album = Album is null ? null : new AlbumRef(null, Album), TrackNumber = Number, Duration = Seconds > 0 ? Seconds : null,
        Artwork = OwnCover.Of(Key, Link?.Song?.Artwork?.Images),
        Extra = Link?.Song is { } match ? new Dictionary<string, string> { [OwnShare.LinkKey] = match.Id } : new Dictionary<string, string>(),
    };

    /// <summary>The song with what the file says now. The names a listener took, the match and everything looked up
    /// stay.</summary>
    public OwnSong With(OwnFacts facts, OwnNames.Guess guess)
    {
        var tags = facts.Tags;
        var guessedArtist = tags.Artists.Count == 0 && guess.Artist is not null;
        return this with
        {
            Title = tags.Title ?? guess.Title, Artists = guessedArtist ? [guess.Artist!] : tags.Artists, Album = tags.Album, AlbumArtist = tags.AlbumArtist,
            Number = tags.Track ?? guess.Track, Disc = tags.Disc ?? guess.Disc, Year = tags.Year, Isrc = tags.Isrc, IsGuessed = tags.Title is null || guessedArtist,
            Seconds = facts.Seconds, Format = facts.Format, Kbps = Said(facts.Kbps), SampleRate = Said(facts.SampleRate), Channels = Said(facts.Channels),
            Text = tags.Text is not null || tags.TimedText is not null ? Text == Beside ? Text : Embedded : Text == Embedded ? null : Text,
        };
        static int? Said(int value) => value > 0 ? value : null;
    }

    // MARK: The file

    /// <summary>Null: it can't be read. <paramref name="skipped"/> counts the places left out of one that can.</summary>
    internal static OwnSong? From(JsonNode? node, ref int skipped)
    {
        if (node is not JsonObject o || TextOf(o["id"]) is not { } id || !id.StartsWith(IdPrefix, StringComparison.Ordinal) || id.Length == IdPrefix.Length
            || TextOf(o["title"]) is not { } title || (o["artists"] is { } names ? Texts(names) : []) is not { } artists) return null;
        var places = new List<OwnPlace>();
        foreach (var entry in o["places"] as JsonArray ?? [])
            if (PlaceFrom(entry) is { } place) places.Add(place);
            else skipped++;
        return new OwnSong
        {
            Id = id, Print = TextOf(o["print"]) ?? id[IdPrefix.Length..], Title = title, Artists = artists, Album = TextOf(o["album"]), AlbumArtist = TextOf(o["albumArtist"]),
            Number = Int(o["track"]), Disc = Int(o["disc"]), Year = Int(o["year"]), Isrc = TextOf(o["isrc"]), Seconds = Double(o["seconds"]) ?? 0,
            Format = TextOf(o["format"]) ?? "", Kbps = Int(o["kbps"]), SampleRate = Int(o["sampleRate"]), Channels = Int(o["channels"]), Loudness = Double(o["loudness"]),
            Cover = TextOf(o["cover"]), Text = TextOf(o["text"]), Added = SharedRecords.Long(o["added"]) ?? 0, State = StateFrom(TextOf(o["state"])),
            IsGuessed = o["guessed"] is JsonValue g && g.TryGetValue<bool>(out var guessed) && guessed,
            Names = o["names"] is JsonObject n && TextOf(n["title"]) is { } taken ? new OwnNamesTaken(taken, Texts(n["artists"]) ?? []) : null,
            Link = LinkFrom(o["link"]), Looked = SharedRecords.Long(o["looked"]), TextLooked = SharedRecords.Long(o["textLooked"]),
            Maybe = [.. (o["maybe"] as JsonArray ?? []).Select(SuggestionFrom).OfType<OwnSuggestion>()], Places = places,
        };
    }

    internal static OwnPlace? PlaceFrom(JsonNode? node) =>
        node is JsonObject o && TextOf(o["root"]) is { } root && TextOf(o["path"]) is { } path
            ? new OwnPlace(root, path, SharedRecords.Long(o["size"]) ?? 0, SharedRecords.Long(o["changed"]) ?? 0) : null;

    private static OwnMatch? LinkFrom(JsonNode? node)
    {
        if (node is not JsonObject o) return null;
        var (byHand, at) = (TextOf(o["by"]) == "hand", SharedRecords.Long(o["at"]) ?? 0);
        if (o["none"] is JsonValue v && v.TryGetValue<bool>(out var none) && none) return new OwnMatch(null, byHand, at);
        return SharedRecords.TrackFrom(o["track"]) is { IsOwn: false } song ? new OwnMatch(song, byHand, at) : null;
    }

    private static OwnSuggestion? SuggestionFrom(JsonNode? node) =>
        node is JsonObject o && TextOf(o["song"]) is { } song && TextOf(o["title"]) is { } title
            ? new OwnSuggestion(song, title, Texts(o["artists"]) ?? [], Double(o["seconds"]), TextOf(o["art"])) : null;

    private static OwnState StateFrom(string? text) => text switch
    {
        "missing" => OwnState.Missing,
        "damaged" => OwnState.Damaged,
        "protected" => OwnState.Protected,
        "unsupported" => OwnState.Unsupported,
        _ => OwnState.Ok,
    };

    internal static string? TextOf(JsonNode? node) => SharedRecords.String(node);

    private static List<string>? Texts(JsonNode? node)
    {
        if (node is not JsonArray list) return null;
        var texts = new List<string>(list.Count);
        foreach (var entry in list)
            if (TextOf(entry) is { } text) texts.Add(text);
            else return null;
        return texts;
    }

    private static int? Int(JsonNode? node) => SharedRecords.Long(node) is >= int.MinValue and <= int.MaxValue and var n ? (int)n : null;
    private static double? Double(JsonNode? node) => node is JsonValue v && v.TryGetValue<double>(out var d) && double.IsFinite(d) ? d : null;

    /// <summary>Keys sorted, what isn't there left out.</summary>
    internal void Write(Utf8JsonWriter json)
    {
        json.WriteStartObject();
        json.WriteNumber("added", Added);
        Put(json, "album", Album);
        Put(json, "albumArtist", AlbumArtist);
        Put(json, "artists", Artists);
        Put(json, "channels", Channels);
        Put(json, "cover", Cover);
        Put(json, "disc", Disc);
        json.WriteString("format", Format);
        if (IsGuessed) json.WriteBoolean("guessed", true);
        json.WriteString("id", Id);
        Put(json, "isrc", Isrc);
        Put(json, "kbps", Kbps);
        if (Link is { } link)
        {
            json.WriteStartObject("link");
            json.WriteNumber("at", link.At);
            json.WriteString("by", link.ByHand ? "hand" : "auto");
            if (link.Song is not { } song) json.WriteBoolean("none", true);
            else
            {
                json.WriteString("song", song.Id);
                json.WritePropertyName("track");
                json.WriteRawValue(SharedLedger.Canonical(SharedRecords.TrackNode(song)) ?? "{}");
            }
            json.WriteEndObject();
        }
        Put(json, "looked", Looked);
        if (Loudness is { } loudness && double.IsFinite(loudness)) json.WriteNumber("loudness", loudness);
        if (Maybe.Count > 0)
        {
            json.WriteStartArray("maybe");
            foreach (var maybe in Maybe)
            {
                json.WriteStartObject();
                Put(json, "art", maybe.Art);
                Put(json, "artists", maybe.Artists);
                if (maybe.Seconds is { } seconds && double.IsFinite(seconds)) json.WriteNumber("seconds", seconds);
                json.WriteString("song", maybe.Song);
                json.WriteString("title", maybe.Title);
                json.WriteEndObject();
            }
            json.WriteEndArray();
        }
        if (Names is { } names)
        {
            json.WriteStartObject("names");
            Put(json, "artists", names.Artists);
            json.WriteString("title", names.Title);
            json.WriteEndObject();
        }
        json.WriteStartArray("places");
        foreach (var place in Places) Write(json, place, null);
        json.WriteEndArray();
        json.WriteString("print", Print);
        Put(json, "sampleRate", SampleRate);
        json.WriteNumber("seconds", double.IsFinite(Seconds) ? Seconds : 0);
        json.WriteString("state", State.ToString().ToLowerInvariant());
        Put(json, "text", Text);
        Put(json, "textLooked", TextLooked);
        json.WriteString("title", Title);
        Put(json, "track", Number);
        Put(json, "year", Year);
        json.WriteEndObject();
    }

    internal static void Write(Utf8JsonWriter json, OwnPlace place, string? why)
    {
        json.WriteStartObject();
        json.WriteNumber("changed", place.Changed);
        json.WriteString("path", place.Path);
        json.WriteString("root", place.Root);
        json.WriteNumber("size", place.Size);
        Put(json, "why", why);
        json.WriteEndObject();
    }

    internal static void Put(Utf8JsonWriter json, string key, string? value)
    {
        if (value is not null) json.WriteString(key, value);
    }

    private static void Put(Utf8JsonWriter json, string key, long? value)
    {
        if (value is { } number) json.WriteNumber(key, number);
    }

    private static void Put(Utf8JsonWriter json, string key, IReadOnlyList<string> values)
    {
        json.WriteStartArray(key);
        foreach (var value in values) json.WriteStringValue(value);
        json.WriteEndArray();
    }
}
