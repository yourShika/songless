using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenMusic.Core.Library;

// Port of Sources/SonglessLogic/SmartLibrary.swift; both run the same cases (SmartLibraryTests). What smart playlists
// choose from: everything this PC knows about the listener's songs, put together. Nothing is asked anywhere.

/// <summary>When songs were new to Songless: in a playlist, among the liked songs or downloaded. Only this PC's, in a small
/// file. The services don't say it, so it is the day a song was first seen; what was there at the first look has no date,
/// or the day its playlist was made.</summary>
public sealed class SongDates
{
    /// <summary>Unix seconds by song id; 0: there before, nobody knows since when.</summary>
    [JsonInclude] [JsonPropertyName("added")] public Dictionary<string, long> Added { get; private set; } = [];
    /// <summary>The lists looked at before ("liked:spotify:…", "mix:…"): in a new one nothing counts as new.</summary>
    [JsonInclude] [JsonPropertyName("lists")] public HashSet<string> Lists { get; private set; } = [];

    /// <param name="since">For a list seen the first time, when it was made (Unix seconds), as far as that is known.</param>
    /// <returns>Whether something is new.</returns>
    public bool Look(string list, IEnumerable<string> ids, long now, long? since = null)
    {
        var first = Lists.Add(list);
        var changed = first;
        foreach (var id in ids) changed |= Added.TryAdd(id, first ? since ?? 0 : now);
        return changed;
    }

    /// <summary>Forgets songs that are in no list anymore, once there are many.</summary>
    public void Forget(IReadOnlySet<string> except, int over = 30_000)
    {
        if (Added.Count > over) Added = Added.Where(a => except.Contains(a.Key)).ToDictionary();
    }

    /// <summary>Null: not known.</summary>
    public long? Date(string id) => Added.TryGetValue(id, out var at) && at > 0 ? at : null;

    public SongDates Copy() => new() { Added = new(Added), Lists = [.. Lists] };

    public string ToJson() => JsonSerializer.Serialize(this);

    /// <summary>A damaged file starts over.</summary>
    public static SongDates FromJson(string? json)
    {
        try
        {
            return json is null ? new() : JsonSerializer.Deserialize<SongDates>(json) is { Added: not null, Lists: not null } dates ? dates : new();
        }
        catch (JsonException)
        {
            return new();
        }
    }
}

public static class SmartLibrary
{
    /// <summary>Why the rules are looked at.</summary>
    public enum Look
    {
        Opened,
        Edited,
        Background,
    }

    /// <summary>Whether what the rules found goes into the playlist. One device keeps a playlist up to date (the one that
    /// filled it last), others only when their listener opens it; nobody writes what is there already, so two devices never
    /// answer each other.</summary>
    /// <param name="here">The playlist's songs now.</param>
    /// <param name="isWhole">Everything the rules ask about is known (the liked songs were read).</param>
    /// <param name="mine">The <see cref="SmartRules.Filled"/> this device wrote last.</param>
    public static bool Writes(SmartRules rules, IReadOnlyList<string> found, IReadOnlyList<string> here, bool isWhole, long? mine, Look look)
    {
        if (!rules.IsUnderstood || found.SequenceEqual(here)) return false;
        if (look == Look.Edited) return true;
        var isKeeper = mine is not null && rules.Filled == mine;
        if (look == Look.Background && !isKeeper) return false;
        // A device that knows nothing yet (new, or without the plays) doesn't empty what another one found.
        return isWhole && (isKeeper || found.Count > 0);
    }

    /// <summary>The tempo a song is found by: its end's, which Flow measures longer, else its start's.</summary>
    public static double? Tempo(FlowInfo? info) => info?.Tail is { IsTrusted: true } tail ? tail.Bpm : info?.Intro is { IsTrusted: true } intro ? intro.Bpm : null;

    private sealed class Facts(Track track)
    {
        public readonly Track Track = track;
        public readonly List<long> Plays = [];
        public bool Liked, Downloaded;
        public long? Added;
    }

    /// <summary>Every song once, by its id, with what is known about it.</summary>
    /// <param name="plays">The play log with the imported histories, as Stats counts them.</param>
    /// <param name="lists">The songs of the listener's own playlists (not of smart ones: they would feed themselves).</param>
    /// <param name="downloads">With when they were saved, Unix seconds.</param>
    public static List<SmartSong> Songs(IEnumerable<PlayLog.Play> plays, IEnumerable<Track> liked, IEnumerable<Track> lists, IEnumerable<(Track Track, long Date)> downloads,
        SongDates dates, Func<string, double?> bpm)
    {
        var songs = new List<Facts>();
        var places = new Dictionary<string, Facts>(StringComparer.Ordinal);
        // The song as a list has it, before the one from a play (a play keeps less).
        foreach (var track in liked) Of(track).Liked = true;
        foreach (var track in lists) Of(track);
        foreach (var (track, date) in downloads)
        {
            var song = Of(track);
            song.Downloaded = true;
            if (date > 0) song.Added = Math.Min(song.Added ?? date, date);
        }
        foreach (var play in plays) Of(Chosen(play.Track)).Plays.Add(play.Second);
        return
        [
            .. songs.Select(s =>
            {
                // The log is in its order; an import comes before it.
                for (var i = 1; i < s.Plays.Count; i++)
                    if (s.Plays[i - 1] > s.Plays[i])
                    {
                        s.Plays.Sort();
                        break;
                    }
                return new SmartSong(s.Track, s.Plays, s.Liked, s.Downloaded, s.Added, bpm(s.Track.Id));
            }),
        ];

        Facts Of(Track track)
        {
            var id = track.Id;
            if (places.TryGetValue(id, out var facts)) return facts;
            places[id] = facts = new Facts(track) { Added = dates.Date(id) };
            songs.Add(facts);
            return facts;
        }
    }

    /// <summary>The song the listener chose: a stand-in's original (Swift: <c>Track.chosen</c>). The stand-in's artist and
    /// album links are its own service's, so they are left out.</summary>
    public static Track Chosen(Track track)
    {
        if (track.Extra.GetValueOrDefault("substituteFor") is not { } id || id.IndexOf(':', StringComparison.Ordinal) is not (> 0 and var colon)
            || ProviderIdExtensions.Parse(id[..colon]) is not { } service) return track;
        var own = service == track.Provider;
        return new Track
        {
            ProviderID = id[(colon + 1)..], Provider = service, Title = track.Title, Duration = track.Duration, Artwork = track.Artwork, IsExplicit = track.IsExplicit,
            Artists = own ? track.Artists : [.. track.Artists.Select(a => new ArtistRef { Name = a.Name })],
            Album = own || track.Album is null ? track.Album : new AlbumRef { Title = track.Album.Title },
        };
    }
}
