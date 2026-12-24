using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace OpenMusic.Core.Support;

/// <summary>
/// Finds SoundCloud's copy of a song YouTube Music can't play (age-restricted, removed, or the network is behind
/// YouTube's bot check), from title, artists and length alone (Swift: <c>SoundCloudStandIn</c>, same rules). A candidate
/// must play in full (no Go+ preview, not blocked or protected), run within 10 s of the song, be the same kind of
/// recording, and be a sure match by fields or by an upload's words.
/// </summary>
public static partial class SoundCloudStandIn
{
    public const double MaxLengthDifference = 10;
    public const int OwnUploadBonus = 10;
    /// <summary>Track.Extra key for SoundCloud's policy ("SNIP": a Go+ preview, "BLOCK": blocked here).</summary>
    public const string PolicyKey = "policy";

    public static string Query(Track song) =>
        string.Join(' ', new[] { song.Artists.FirstOrDefault()?.Name, BareTitle(song.Title) }.Where(s => !string.IsNullOrEmpty(s)));

    /// <summary>The song as listed, and, when its title is an upload's "Artist - Title", the song as that artist's.</summary>
    public static List<Track> Variants(Track song)
    {
        var output = new List<Track> { song };
        var parts = song.Title.Split(" - ");
        // "Song - Sped Up" is no song by "Song".
        if (parts.Length >= 2 && !SongMatching.IsNote(string.Join(" - ", parts.Skip(1))))
        {
            var artist = BareTitle(parts[0]).Trim();
            var title = CleanUploadTitle(string.Join(" - ", parts.Skip(1)));
            if (artist.Length > 0 && title.Length > 0) output.Add(song with { Artists = [new ArtistRef(null, artist)], Title = title });
        }
        return output;
    }

    /// <summary>The searches to try, in order: artist and title, the artist from the title, then the title alone.</summary>
    public static List<string> Queries(Track song)
    {
        var variants = Variants(song);
        var output = new List<string>();
        foreach (var q in variants.Select(Query).Concat(variants.Select(v => BareTitle(v.Title))))
        {
            var t = q.Trim();
            if (t.Length >= 2 && !output.Any(o => string.Equals(o, t, StringComparison.OrdinalIgnoreCase))) output.Add(t);
        }
        return output;
    }

    [GeneratedRegex(@"\s*[(\[][^)\]]*(official|music video|lyric|audio|visuali[sz]er|video|amv)[^)\]]*[)\]]", RegexOptions.IgnoreCase)]
    private static partial Regex UploadExtras();

    [GeneratedRegex(@"\s*[(\[]\s*(feat\.?|ft\.?|featuring|with)\s[^)\]]*[)\]]", RegexOptions.IgnoreCase)]
    private static partial Regex Featuring();

    /// <summary>An upload title's song part: no "| channel stuff", no "(Official Music Video)", no quotes.</summary>
    public static string CleanUploadTitle(string title)
    {
        var t = title;
        if (t.IndexOf(" | ", StringComparison.Ordinal) is var bar and >= 0) t = t[..bar];
        t = UploadExtras().Replace(t, "");
        t = t.Trim('"', '\'', '“', '”', '„', ' ');
        return BareTitle(t);
    }

    /// <summary>"Song (feat. X)", "Song [with X]", "Song feat. X" → "Song". Version words stay.</summary>
    public static string BareTitle(string title)
    {
        var t = Featuring().Replace(title, "");
        foreach (var marker in new[] { " feat. ", " feat ", " ft. ", " ft " })
            if (t.IndexOf(marker, StringComparison.OrdinalIgnoreCase) is var at and >= 0) t = t[..at];
        return string.Join(' ', t.Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>Why a search result can't stand in, or null when it plays in full here.</summary>
    public static string? Unplayable(Track candidate)
    {
        var policy = candidate.Extra.GetValueOrDefault(PolicyKey);
        if (policy == "SNIP") return "Go+ preview";
        if (policy == "BLOCK") return "blocked here";
        if (candidate.Extra.GetValueOrDefault("protected") == "1") return "protected";
        if (!candidate.IsPlayable) return "not streamable";
        return null;
    }

    public sealed record Match(Track Track, int Score, string How);

    /// <summary>How surely <paramref name="candidate"/> is <paramref name="song"/>, or null when it isn't.</summary>
    public static Match? ScoreOf(Track candidate, Track song)
    {
        if (Unplayable(candidate) is not null) return null;
        if (!StandInRules.IsSameRecording(candidate, song)) return null;
        var bare = song with { Title = BareTitle(song.Title) };
        var upload = new SongMatching.Upload(candidate);
        if (!upload.Versions.SetEquals(new SongMatching.Upload(bare).Versions)) return null;
        Match? best = null;
        var fields = SongMatching.ScoreOf(candidate, bare);
        if (fields.Value >= SongMatching.ConfidentScore && fields.TitleMatches && fields.ArtistMatches && fields.VersionDifference.Count == 0)
            best = new Match(candidate, fields.Value, "fields");
        if (upload.ScoreOf(bare) is { } words && words >= SongMatching.Upload.SureScore && words > (best?.Score ?? 0))
            best = new Match(candidate, words, "upload");
        // The artist's own upload beats a fan's re-upload of the same song.
        if (best is not null && candidate.Artists.LastOrDefault(x => x.Id is not null) is { } uploader
            && OwnName(uploader.Name).Length > 0 && song.Artists.Any(x => OwnName(x.Name) == OwnName(uploader.Name)))
            best = best with { Score = best.Score + OwnUploadBonus, How = best.How + ", own upload" };
        return best;
    }

    /// <summary>The surest candidate (the closer length on a tie), or null.</summary>
    public static Match? Best(IEnumerable<Track> candidates, Track song)
    {
        double Gap(Match m) => m.Track.Duration is { } a && song.Duration is { } b ? Math.Abs(a - b) : MaxLengthDifference;
        var variants = Variants(song);
        return candidates
            .Select(c => variants.Select(v => ScoreOf(c, v)).Where(m => m is not null).MaxBy(m => m!.Score))
            .Where(m => m is not null)
            .OrderByDescending(m => m!.Score).ThenBy(m => Gap(m!))
            .FirstOrDefault();
    }

    /// <summary>The SoundCloud track as the song it stands in for, marked with <c>substituteFor</c>/<c>substituteFrom</c>.</summary>
    public static Track Mark(Track hit, Track song)
    {
        // Copy Link and Share pass on the original.
        var extra = WebLinks.SharedAs(song, new Dictionary<string, string>(hit.Extra)
        {
            ["substituteFor"] = song.Id,
            ["substituteFrom"] = song.Provider.RawValue(),
            ["substituteTitle"] = hit.Title,
        });
        // Where older versions of the app look for it.
        if (extra.TryGetValue("webURL", out var page)) extra["url"] = page;
        var uploader = hit.Artists.LastOrDefault(a => a.Id is not null);
        var artists = song.Artists.Select(a => uploader is not null && OwnName(a.Name).Length > 0 && OwnName(uploader.Name) == OwnName(a.Name)
            ? uploader : new ArtistRef(null, a.Name)).ToList();
        return new Track
        {
            ProviderID = hit.ProviderID, Provider = ProviderId.SoundCloud, Title = song.Title, Artists = artists,
            Album = song.Album is { } album ? new AlbumRef(null, album.Title) : null, Duration = hit.Duration ?? song.Duration,
            Artwork = song.Artwork ?? hit.Artwork, IsExplicit = song.IsExplicit, IsPlayable = true, Extra = extra,
        };
    }

    /// <summary>A name as letters and digits only: "⚬ RAZEGOD ✝︎" is "razegod".</summary>
    public static string OwnName(string s) => new(SongMatching.Fold(s).Where(char.IsLetterOrDigit).ToArray());

    /// <summary>SoundCloud's copy of <paramref name="song"/>, marked as standing in for it; null when SoundCloud has none
    /// that plays in full, or the search failed. A copy is remembered a week, "none" half an hour (a failed search
    /// isn't).</summary>
    /// <param name="refused">Ids of copies that turned out not to play.</param>
    public static async Task<Track?> FindAsync(IMusicProvider soundCloud, Track song, Memory memory, Action<string>? log = null, CancellationToken ct = default,
        bool throwFailed = false, IReadOnlySet<string>? refused = null)
    {
        if (memory.Remembered(song.Id) is { } known && !(known.Track is { } old && refused?.Contains(old.Id) == true))
        {
            log?.Invoke($"soundcloud: stand-in {(known.Track is null ? "none, remembered" : "remembered")}");
            return known.Track is { } t ? Mark(t, song) : null;
        }
        Exception? failure = null;
        var seen = 0;
        var queries = Queries(song);
        foreach (var query in queries)
        {
            IReadOnlyList<Track> results;
            try
            {
                results = (await soundCloud.SearchAsync(query, SearchScope.Songs, ct).ConfigureAwait(false)).Tracks;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log?.Invoke($"soundcloud: stand-in search failed: {e.Message}");
                failure ??= e;
                continue;
            }
            seen += results.Count;
            if (Best(results.Where(t => refused?.Contains(t.Id) != true), song) is { } match)
            {
                memory.Remember(match.Track, song.Id);
                log?.Invoke($"soundcloud: stand-in found ({match.Track.ProviderID}), score {match.Score} by {match.How}");
                return Mark(match.Track, song);
            }
        }
        if (failure is null) memory.Remember(null, song.Id);
        log?.Invoke($"soundcloud: no stand-in after {queries.Count} searches, {seen} results");
        if (throwFailed && failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
        return null;
    }

    /// <summary>How long "no copy" holds, in either direction: long enough that a song looked for ahead isn't looked for again
    /// at its turn.</summary>
    public static readonly TimeSpan NoneLifetime = TimeSpan.FromMinutes(30);

    /// <summary>The memory's file. Its number goes up with the rules (<see cref="StandInRules"/>), so that copies found by
    /// older ones are looked for again.</summary>
    public const string MemoryFile = "soundcloud-standins-3.json";
    private static readonly string[] OldMemoryFiles = ["soundcloud-standins.json", "soundcloud-standins-2.json"];

    /// <summary>The memory in the app's data folder; files of older rules are deleted.</summary>
    public static Memory MemoryIn(string folder)
    {
        foreach (var old in OldMemoryFiles)
        {
            try
            {
                File.Delete(Path.Combine(folder, old));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
        return new Memory(Path.Combine(folder, MemoryFile));
    }

    /// <summary>Song id → its SoundCloud copy, a week each (iOS <c>soundcloud.standIns.v3</c>), in a JSON file (null path: in
    /// memory only); that a song has none only <see cref="NoneLifetime"/>, and never in the file. Thread-safe.</summary>
    public sealed class Memory(string? path, Func<DateTimeOffset>? clock = null)
    {
        public static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);
        public const int MaxEntries = 500;
        private readonly Func<DateTimeOffset> _now = clock ?? (() => DateTimeOffset.UtcNow);
        private readonly Lock _lock = new();
        private Dictionary<string, (Track? Track, DateTimeOffset Date)>? _entries;
        private readonly Dictionary<string, DateTimeOffset> _none = new(StringComparer.Ordinal);

        public sealed record Entry(Track? Track);

        /// <summary>Null: not looked up lately. An entry with a null track: known to have no copy.</summary>
        public Entry? Remembered(string songId)
        {
            lock (_lock)
            {
                if (_none.TryGetValue(songId, out var since) && _now() - since < NoneLifetime) return new Entry(null);
                var all = Load();
                if (!all.TryGetValue(songId, out var e) || _now() - e.Date >= Lifetime) return null;
                return new Entry(e.Track);
            }
        }

        public void Remember(Track? track, string songId)
        {
            lock (_lock)
            {
                var all = Load();
                var now = _now();
                if (track is null)
                {
                    foreach (var old in _none.Where(p => now - p.Value >= NoneLifetime).Select(p => p.Key).ToList()) _none.Remove(old);
                    _none[songId] = now;
                    if (all.Remove(songId)) Save(all);
                    return;
                }
                _none.Remove(songId);
                all[songId] = (track, now);
                if (all.Count > MaxEntries)
                {
                    foreach (var key in all.Where(p => now - p.Value.Date >= Lifetime).Select(p => p.Key).ToList()) all.Remove(key);
                    foreach (var key in all.OrderBy(p => p.Value.Date).Take(all.Count - MaxEntries).Select(p => p.Key).ToList()) all.Remove(key);
                }
                Save(all);
            }
        }

        /// <summary>Forgets that <paramref name="songId"/> (null: any song) has no copy.</summary>
        public void ForgetNone(string? songId = null)
        {
            lock (_lock)
            {
                if (songId is null) _none.Clear();
                else _none.Remove(songId);
            }
        }

        private Dictionary<string, (Track? Track, DateTimeOffset Date)> Load()
        {
            if (_entries is not null) return _entries;
            _entries = [];
            if (path is null || !File.Exists(path)) return _entries;
            try
            {
                if (JsonNode.Parse(File.ReadAllText(path)) is JsonObject root)
                    foreach (var (key, node) in root)
                    {
                        if (node is not JsonObject o || o["date"]?.GetValue<double>() is not { } seconds) continue;
                        var track = o["track"] is JsonObject t ? OpenMusicJson.Deserialize(t.ToJsonString(), OpenMusicJsonContext.Default.Track) : null;
                        _entries[key] = (track, DateTimeOffset.FromUnixTimeMilliseconds((long)(seconds * 1000)));
                    }
            }
            catch (Exception e) when (e is IOException or JsonException or InvalidOperationException or UnauthorizedAccessException or FormatException)
            {
            }
            return _entries;
        }

        private void Save(Dictionary<string, (Track? Track, DateTimeOffset Date)> all)
        {
            if (path is null) return;
            var root = new JsonObject();
            foreach (var (key, (track, date)) in all)
            {
                var o = new JsonObject { ["date"] = date.ToUnixTimeMilliseconds() / 1000.0 };
                if (track is not null) o["track"] = JsonNode.Parse(OpenMusicJson.Serialize(track, OpenMusicJsonContext.Default.Track));
                root[key] = o;
            }
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var temp = path + ".tmp";
                File.WriteAllText(temp, root.ToJsonString());
                File.Move(temp, path, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
