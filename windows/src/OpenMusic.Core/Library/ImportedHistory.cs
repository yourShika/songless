using System.Buffers;
using System.Text;
using System.Text.Json;
using OpenMusic.Core.Support;

namespace OpenMusic.Core.Library;

// Port of Sources/SonglessLogic/ImportedHistory.swift. Both join an import with the play log the same way:
// Fixtures/imported-history.json.

/// <summary>A song in an imported listening history.</summary>
public sealed record ImportedSong
{
    public const string IdPrefix = "import:";

    public ImportedSong(ProviderId provider, string? trackId, string title, string artist, string? album)
    {
        Provider = provider;
        TrackId = trackId;
        Title = Short(title);
        Artist = Short(artist);
        Album = string.IsNullOrEmpty(album) ? null : Short(album);
    }

    public ProviderId Provider { get; }
    /// <summary>The id on its service; Spotify's account data only names title and artist.</summary>
    public string? TrackId { get; }
    public string Title { get; }
    public string Artist { get; }
    public string? Album { get; }

    private static string Short(string text) => Encoding.UTF8.GetByteCount(text) <= 500 ? text : text[..Math.Min(200, text.Length)];

    /// <summary>The same for the same song by name.</summary>
    internal string Key => KeyOf(Provider, Title, Artist);

    internal static string KeyOf(ProviderId provider, string title, string artist) =>
        provider.RawValue() + "|" + artist.ToLowerInvariant() + "|" + title.ToLowerInvariant();

    /// <summary>The song as the statistics show it. One without an id can't be played, only looked up.</summary>
    public Track ToTrack()
    {
        var byName = (Artist + "|" + Title).ToLowerInvariant();
        return new Track
        {
            ProviderID = TrackId ?? IdPrefix + byName[..Math.Min(200, byName.Length)], Provider = Provider, Title = Title, Artists = [new ArtistRef(null, Artist)],
            Album = Album is null ? null : new AlbumRef(null, Album), IsPlayable = TrackId is not null,
            Artwork = Provider == ProviderId.YouTubeMusic && TrackId is { } id
                ? new Artwork([new ArtworkImage(new Uri($"https://i.ytimg.com/vi/{id}/mqdefault.jpg"), 320, 180), new ArtworkImage(new Uri($"https://i.ytimg.com/vi/{id}/hqdefault.jpg"), 480, 360)])
                : null,
        };
    }

    /// <summary>Whether a track is a song of an imported listening history that has only a name.</summary>
    public static bool IsNameOnly(Track track) => track.ProviderID.StartsWith(IdPrefix, StringComparison.Ordinal);
}

/// <param name="Song">The song's place in <see cref="ImportedHistory.Songs"/>.</param>
/// <param name="Start">Unix seconds.</param>
public readonly record struct ImportedPlay(int Song, long Start, int Seconds);

/// <summary>
/// Plays from another service's listening history, kept apart from the play log: they count in Stats and Recap on this
/// device, can be taken out again all at once, and never go to the hub on their own. Written small (hundreds of thousands
/// of plays): <c>{"id","added","name","songs":[["spotify","&lt;id or empty&gt;","&lt;title&gt;","&lt;artist&gt;","&lt;album&gt;"]],
/// "plays":[song, start, seconds, …]}</c>, the same on the iPhone.
/// </summary>
public sealed record ImportedHistory
{
    public required Guid Id { get; init; }
    /// <summary>When it was imported, in Unix seconds.</summary>
    public required long Added { get; init; }
    /// <summary>The file it came from.</summary>
    public string Name { get; init; } = "";
    public required IReadOnlyList<ImportedSong> Songs { get; init; }
    /// <summary>Oldest first.</summary>
    public required IReadOnlyList<ImportedPlay> Plays { get; init; }

    public DateTimeOffset? First => Plays.Count == 0 ? null : DateTimeOffset.FromUnixTimeSeconds(Plays[0].Start);
    public DateTimeOffset? Last => Plays.Count == 0 ? null : DateTimeOffset.FromUnixTimeSeconds(Plays[^1].Start);
    public long Minutes => Plays.Sum(p => (long)p.Seconds) / 60;
    public int Artists => Songs.Select(s => s.Artist.ToLowerInvariant()).Distinct().Count();
    /// <summary>The services it came from, in the app's order.</summary>
    public IReadOnlyList<ProviderId> Services => [.. ProviderIdExtensions.Every.Where(p => Songs.Any(s => s.Provider == p))];

    // MARK: Together with the play log

    /// <param name="Plays">The play log and what the imports add to it, oldest first.</param>
    /// <param name="Added">How many plays each import adds: the others are there already.</param>
    public sealed record Joined(IReadOnlyList<PlayLog.Play> Plays, IReadOnlyDictionary<Guid, int> Added);

    /// <summary>The plays of <paramref name="log"/> (oldest first) and of <paramref name="imports"/> as one log: a play
    /// that is in both (the same song, its time within 90 seconds of when the imported one played) counts once, as the log
    /// has it. Plays taken out of the statistics stay out, and so do imports from before everything was cleared.</summary>
    public static Joined Join(IReadOnlyList<PlayLog.Play> log, IEnumerable<ImportedHistory> imports, PlayRemovals? removals = null)
    {
        var window = (long)PlayLog.SamePlay.TotalSeconds;
        var added = new Dictionary<Guid, int>();
        // Songs by id and by name get one number, so a song is the same with either.
        var numbers = new Dictionary<string, int>(StringComparer.Ordinal);
        var tracks = new List<Track?>();
        var own = new List<List<long>>();
        int Number(string? id, string key)
        {
            if ((id is not null && numbers.TryGetValue(id, out var known)) || numbers.TryGetValue(key, out known))
            {
                if (id is not null) numbers.TryAdd(id, known);
                numbers.TryAdd(key, known);
                return known;
            }
            var fresh = tracks.Count;
            if (id is not null) numbers[id] = fresh;
            numbers[key] = fresh;
            tracks.Add(null);
            own.Add([]);
            return fresh;
        }
        var byId = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var play in log)
        {
            var id = play.Track.Id;
            if (!byId.TryGetValue(id, out var n))
            {
                byId[id] = n = Number(id, ImportedSong.KeyOf(play.Track.Provider, play.Track.Title, play.Track.Artists.FirstOrDefault()?.Name ?? ""));
                tracks[n] ??= play.Track;
            }
            own[n].Add(play.Second);
        }
        var gone = (removals?.Removed ?? []).ToLookup(r => r.Song, StringComparer.Ordinal);
        var taken = new List<List<long>>();
        var all = new List<(int Song, long Start, int Seconds)>();
        foreach (var history in imports.OrderBy(h => h.Added).ThenBy(h => h.Id.ToString("D"), StringComparer.Ordinal))
        {
            added[history.Id] = 0;
            if (removals?.Cleared is { } cleared && history.Added <= cleared) continue;
            var songs = new int[history.Songs.Count];
            for (var i = 0; i < songs.Length; i++)
            {
                var song = history.Songs[i];
                var n = songs[i] = Number(song.TrackId is null ? null : song.Provider.RawValue() + ":" + song.TrackId, song.Key);
                // The log's song has the cover and the length; else one that can be played.
                if (tracks[n] is null || (ImportedSong.IsNameOnly(tracks[n]!) && song.TrackId is not null)) tracks[n] = song.ToTrack();
            }
            while (taken.Count < tracks.Count) taken.Add([]);
            var removed = songs.Select(n => gone[tracks[n]!.Id].ToList()).ToArray();
            var here = new Dictionary<int, List<long>>();
            var count = 0;
            foreach (var play in history.Plays)
            {
                if (play.Song < 0 || play.Song >= songs.Length) continue;
                var n = songs[play.Song];
                if (HasTime(own[n], play.Start - window, play.Start + play.Seconds + window)) continue;
                if (HasTime(taken[n], play.Start - window + 1, play.Start + window - 1)) continue;
                if (removed[play.Song].Any(r => Math.Abs(r.At - play.Start) < window)) continue;
                all.Add((n, play.Start, play.Seconds));
                if (!here.TryGetValue(n, out var times)) here[n] = times = [];
                times.Add(play.Start);
                count++;
            }
            foreach (var (n, times) in here)
            {
                taken[n].AddRange(times);
                taken[n].Sort();
            }
            added[history.Id] = count;
        }
        if (all.Count == 0) return new Joined(log, added);
        // An earlier import's song without an id may have been named by a later one: tracks has the best one now.
        var plays = all.Select(p => new PlayLog.Play { Track = tracks[p.Song]!, At = DateTimeOffset.FromUnixTimeSeconds(p.Start), Seconds = p.Seconds }).OrderBy(p => p.At).ToList();
        return new Joined(PlayLog.MergeByTime(log, plays), added);
    }

    /// <summary>Whether one of <paramref name="times"/> (ascending) is in the stretch.</summary>
    private static bool HasTime(List<long> times, long from, long to)
    {
        int low = 0, high = times.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (times[middle] < from) low = middle + 1;
            else high = middle;
        }
        return low < times.Count && times[low] <= to;
    }

    // MARK: Saving

    internal void Write(Utf8JsonWriter writer)
    {
        writer.WriteStartObject();
        writer.WriteNumber("added", Added);
        writer.WriteString("id", Id.ToString("D").ToUpperInvariant());
        writer.WriteString("name", Name);
        writer.WriteStartArray("plays");
        foreach (var play in Plays)
        {
            writer.WriteNumberValue(play.Song);
            writer.WriteNumberValue(play.Start);
            writer.WriteNumberValue(play.Seconds);
        }
        writer.WriteEndArray();
        writer.WriteStartArray("songs");
        foreach (var song in Songs)
        {
            writer.WriteStartArray();
            writer.WriteStringValue(song.Provider.RawValue());
            writer.WriteStringValue(song.TrackId ?? "");
            writer.WriteStringValue(song.Title);
            writer.WriteStringValue(song.Artist);
            writer.WriteStringValue(song.Album ?? "");
            writer.WriteEndArray();
        }
        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    /// <summary>Null when it isn't an import this version can read.</summary>
    internal static ImportedHistory? Read(JsonElement json)
    {
        try
        {
            return ReadAll(json);
        }
        catch (InvalidOperationException)
        {
            // A name with half a character in it.
            return null;
        }
    }

    /// <summary>The times a date can have. A file with others is damaged.</summary>
    private const long Earliest = -61_999_999_999, Latest = 249_999_999_999;

    private static ImportedHistory? ReadAll(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object
            || !json.TryGetProperty("id", out var idJson) || idJson.ValueKind != JsonValueKind.String || !Guid.TryParse(idJson.GetString(), out var id)
            || !json.TryGetProperty("added", out var addedJson) || addedJson.ValueKind != JsonValueKind.Number || !addedJson.TryGetInt64(out var added)
            || !json.TryGetProperty("songs", out var songsJson) || songsJson.ValueKind != JsonValueKind.Array
            || !json.TryGetProperty("plays", out var playsJson) || playsJson.ValueKind != JsonValueKind.Array) return null;
        var songs = new List<ImportedSong>(songsJson.GetArrayLength());
        foreach (var song in songsJson.EnumerateArray())
        {
            if (song.ValueKind != JsonValueKind.Array || song.GetArrayLength() < 4 || song.EnumerateArray().Any(v => v.ValueKind != JsonValueKind.String)) return null;
            if (ProviderIdExtensions.Parse(song[0].GetString()!) is not { } provider) return null;
            songs.Add(new ImportedSong(provider, song[1].GetString() is { Length: > 0 } track ? track : null, song[2].GetString()!, song[3].GetString()!,
                song.GetArrayLength() > 4 ? song[4].GetString() : null));
        }
        var plays = new List<ImportedPlay>(playsJson.GetArrayLength() / 3);
        var triple = new long[3];
        var at = 0;
        foreach (var number in playsJson.EnumerateArray())
        {
            if (number.ValueKind != JsonValueKind.Number || !number.TryGetInt64(out triple[at])) return null;
            if (++at < 3) continue;
            at = 0;
            if (triple[0] >= 0 && triple[0] < songs.Count && triple[1] is >= Earliest and <= Latest && triple[2] is >= 0 and <= 600)
                plays.Add(new ImportedPlay((int)triple[0], triple[1], (int)triple[2]));
        }
        return new ImportedHistory
        {
            Id = id, Added = Math.Clamp(added, Earliest, Latest), Name = json.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String ? name.GetString()! : "",
            Songs = songs, Plays = [.. plays.OrderBy(p => p.Start)],
        };
    }
}

/// <summary>What <c>play-imports.json</c> holds, and a backup's <c>playImports</c>: the list of imports.</summary>
public static class ImportedHistories
{
    public static byte[] Encode(IEnumerable<ImportedHistory> imports)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = OpenMusicJson.Encoder }))
        {
            writer.WriteStartObject();
            writer.WriteStartArray("imports");
            foreach (var history in imports) history.Write(writer);
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>The imports and how many couldn't be read. Throws when it isn't a list of imports at all.</summary>
    public static (List<ImportedHistory> Imports, int Skipped) Decode(ReadOnlyMemory<byte> bytes)
    {
        using var document = JsonDocument.Parse(bytes);
        if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("imports", out var list) || list.ValueKind != JsonValueKind.Array)
            throw new JsonException("not a list of imports");
        var all = list.EnumerateArray().Select(ImportedHistory.Read).ToList();
        var good = all.OfType<ImportedHistory>().ToList();
        return (good, all.Count - good.Count);
    }
}
