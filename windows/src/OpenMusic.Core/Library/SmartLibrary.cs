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
    [JsonInclude] [JsonPropertyName("added")] public Dictionary<string, long> Added { get; internal set; } = [];
    /// <summary>The lists looked at before ("liked:spotify:…", "mix:…"): in a new one nothing counts as new.</summary>
    [JsonInclude] [JsonPropertyName("lists")] public HashSet<string> Lists { get; internal set; } = [];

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

    public string ToJson() => JsonSerializer.Serialize(this, PlaylistRecordsJson.Default.SongDates);

    /// <summary>A damaged file starts over.</summary>
    public static SongDates FromJson(string? json)
    {
        try
        {
            return (json is null ? null : JsonSerializer.Deserialize(json, PlaylistRecordsJson.Default.SongDates)) ?? new();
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

    /// <summary>What this device knows of the liked songs.</summary>
    public enum Liked
    {
        /// <summary>Every list in full.</summary>
        Whole,
        /// <summary>A list wasn't read to its end yet, or its service was signed out a short while ago.</summary>
        Part,
        /// <summary>No service with liked songs is signed in.</summary>
        None,
    }

    /// <summary>A service that was signed out stands for what is missing this long (seconds); after that, the listener went
    /// without it.</summary>
    public const long SignedOutFor = 30 * 86_400L;
    /// <summary>A playlist whose rules only one device can answer is filled by another one when nobody did for this long
    /// (ms).</summary>
    public const long Forgotten = 14 * 86_400_000L;

    /// <param name="signedIn">For each signed-in service with liked songs, whether its whole list is known.</param>
    /// <param name="signedOut">For each other one whose list was read here before, when (Unix seconds).</param>
    public static Liked LikedKnown(IReadOnlyCollection<bool> signedIn, IEnumerable<long> signedOut, long now) =>
        signedIn.Contains(false) || signedOut.Any(at => now - at < SignedOutFor) ? Liked.Part : signedIn.Count > 0 ? Liked.Whole : Liked.None;

    /// <summary>Whether the liked songs change what the rules find: not when every song has to have been played or
    /// downloaded, and no rule asks for hearts.</summary>
    public static bool NeedsLiked(SmartRules rules) => rules.Rules.Any(r => r.Known == SmartKind.Liked)
        || !(rules.All && rules.Rules.Any(r => r.Known is SmartKind.Played or SmartKind.YearAgo or SmartKind.Downloaded && r.Not != true));

    /// <summary>Whether the rules ask for what only this device knows: its downloads, the day it first saw a song, and the
    /// tempos it measured.</summary>
    public static bool AsksForOwnFacts(SmartRules rules) => rules.KnownOrder is SmartOrder.Newest or SmartOrder.Tempo
        || rules.Rules.Any(r => r.Known is SmartKind.Downloaded or SmartKind.Added or SmartKind.Tempo or SmartKind.Key or SmartKind.Energy);

    /// <summary>This device filled the playlist last.</summary>
    public static bool IsKeeper(SmartRules rules, long? mine) => mine is not null && rules.Filled == mine;

    /// <summary>Another device fills this playlist, and opening it here leaves its songs as they are: the rules ask for what
    /// only that one knows.</summary>
    /// <param name="now">Unix ms.</param>
    public static bool IsFilledElsewhere(SmartRules rules, long? mine, long now) =>
        rules.IsUnderstood && AsksForOwnFacts(rules) && !IsKeeper(rules, mine) && !IsForgotten(rules, now);

    /// <summary>This device fills the playlists whose rules came out of a backup: the times they were filled last become its
    /// own.</summary>
    /// <param name="mine">The <see cref="SmartRules.Filled"/> this device wrote last, by record.</param>
    /// <param name="now">Unix ms.</param>
    /// <returns>Rules that had no time, with one: they have to be written.</returns>
    public static IReadOnlyList<(string Id, SmartRules Rules)> TakeOver(IEnumerable<(string Id, SmartRules Rules)> restored, IDictionary<string, long> mine, long now)
    {
        var undated = new List<(string, SmartRules)>();
        foreach (var (id, rules) in restored)
        {
            mine[id] = rules.Filled ?? now;
            if (rules.Filled is null) undated.Add((id, rules with { Filled = now }));
        }
        return undated;
    }

    private static bool IsForgotten(SmartRules rules, long now) => rules.Filled is not { } filled || now - filled > Forgotten;

    /// <summary>Whether what the rules found goes into the playlist. One device keeps a playlist up to date (the one that
    /// filled it last), others only when their listener opens it; nobody writes what is there already, so two devices never
    /// answer each other, and nobody writes what it can't know.</summary>
    /// <param name="here">The playlist's songs now.</param>
    /// <param name="mine">The <see cref="SmartRules.Filled"/> this device wrote last.</param>
    /// <param name="now">Unix ms.</param>
    public static bool Writes(SmartRules rules, IReadOnlyList<string> found, IReadOnlyList<string> here, Liked liked, long? mine, Look look, long now)
    {
        if (!rules.IsUnderstood || found.SequenceEqual(here)) return false;
        if (look == Look.Edited) return true;
        var needsLiked = NeedsLiked(rules);
        if (needsLiked && liked == Liked.Part) return false;
        // Nobody is signed in: that doesn't mean nothing is liked.
        if (liked == Liked.None && rules.Rules.Any(r => r.Known == SmartKind.Liked)) return false;
        if (IsKeeper(rules, mine)) return true;
        // A device that knows nothing yet (new, or without the plays) doesn't empty what another one found.
        if (look == Look.Background || found.Count == 0) return false;
        // Two devices with different downloads would write over each other every time one is opened.
        var knowsLess = AsksForOwnFacts(rules) || needsLiked && liked == Liked.None;
        return !knowsLess || IsForgotten(rules, now);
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
        SongDates dates, Func<string, double?> bpm, Func<string, (int? Key, double? Energy)>? traits = null)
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
                var (key, energy) = traits?.Invoke(s.Track.Id) ?? (null, null);
                return new SmartSong(s.Track, s.Plays, s.Liked, s.Downloaded, s.Added, bpm(s.Track.Id), key, energy);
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
