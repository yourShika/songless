using OpenMusic.Core.Support;

namespace OpenMusic.Core.Library;

// Port of Sources/SonglessLogic/Own/OwnMatching.swift; both run Fixtures/own-matching.json (docs/own-files.md, "Matching").

public enum OwnAnswerKind
{
    None,
    /// <summary>To Check: the listener decides.</summary>
    Unsure,
    Sure,
    /// <summary>No service could be asked, or one didn't answer and the others had nothing.</summary>
    Failed,
}

/// <summary>What was found for a file.</summary>
/// <param name="Song">With <see cref="OwnAnswerKind.Sure"/>.</param>
/// <param name="Maybe">With <see cref="OwnAnswerKind.Unsure"/>: at most five, the best first.</param>
/// <param name="IsLooked">Every service that could be asked answered and none was sure: the song rests for a month.</param>
public sealed record OwnAnswer(OwnAnswerKind Kind, Track? Song, IReadOnlyList<Track> Maybe, bool IsLooked = false);

/// <summary>Which song of a service one of the listener's files is.</summary>
public static class OwnMatching
{
    public const int MaxMaybe = 5;
    /// <summary>A song nobody was sure of rests that long (seconds).</summary>
    public const long Rest = 30 * 86_400;

    /// <summary>The services in the order they are asked. Spotify only when signed in; the first sure answer ends it.</summary>
    public static IReadOnlyList<ProviderId> Order { get; } = [ProviderId.Spotify, ProviderId.YouTubeMusic, ProviderId.SoundCloud];

    /// <summary>What one service's search results say about a song.</summary>
    /// <param name="isrc">The file's.</param>
    public static OwnAnswer Answer(IReadOnlyList<Track> candidates, Track song, string? isrc = null)
    {
        var (ranked, confidence) = SongMatching.Rank(candidates, song);
        if (song.Artists.Any(a => a.Name.Trim().Length > 0))
        {
            if (Code(isrc) is { } code && candidates.FirstOrDefault(c => c.IsPlayable && Code(c.Extra.GetValueOrDefault("isrc")) == code && IsAsLong(c, song)) is { } same)
                return new OwnAnswer(OwnAnswerKind.Sure, same, []);
            if (confidence == SongMatching.Confidence.Confident && IsAsLong(ranked[0].Track, song)) return new OwnAnswer(OwnAnswerKind.Sure, ranked[0].Track, []);
        }
        var maybe = ranked.Where(c => c.Score.Value >= SongMatching.CandidateScore).Take(MaxMaybe).Select(c => c.Track).ToList();
        return new OwnAnswer(maybe.Count > 0 ? OwnAnswerKind.Unsure : OwnAnswerKind.None, null, maybe);
    }

    /// <summary>Asks the services in turn until one is sure.</summary>
    /// <param name="services">The ones that can be asked now, each with its search. An error or a refusal is no answer.</param>
    public static async Task<OwnAnswer> AskAsync(Track song, string? isrc, IEnumerable<(ProviderId Service, Func<string, CancellationToken, Task<IReadOnlyList<Track>>> Search)> services,
        CancellationToken ct = default)
    {
        var (asked, failed) = (0, false);
        var maybe = new List<Track>();
        foreach (var (_, search) in services.OrderBy(s => Order.Index().First(o => o.Item == s.Service).Index).ToList())
        {
            asked++;
            try
            {
                var answer = Answer(await search(SongMatching.Query(song), ct).ConfigureAwait(false), song, isrc);
                if (answer.Kind == OwnAnswerKind.Sure) return answer;
                maybe.AddRange(answer.Maybe);
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                failed = true;
            }
        }
        var looked = asked > 0 && !failed;
        if (maybe.Count == 0) return new OwnAnswer(looked ? OwnAnswerKind.None : OwnAnswerKind.Failed, null, [], looked);
        return new OwnAnswer(OwnAnswerKind.Unsure, null, [.. maybe.OrderByDescending(m => SongMatching.ScoreByName(m, song).Value).Take(MaxMaybe)], looked);
    }

    private static bool IsAsLong(Track candidate, Track song) =>
        candidate.Duration is > 0 and var a && song.Duration is > 0 and var b && Math.Abs(a - b) <= SameSongs.SameLength;

    private static string? Code(string? isrc) => isrc is null ? null : string.Concat(isrc.Where(char.IsAsciiLetterOrDigit)).ToUpperInvariant() is { Length: > 0 } code ? code : null;

    // MARK: Whom to ask for

    /// <summary>A song may be looked for by itself: its file is here, it has an artist and no match, and wasn't looked for in the
    /// last month. A time ahead comes from a wrong clock and doesn't count.</summary>
    public static bool MayAsk(OwnSong song, long now) => song.Link is null && HasNames(song) && !IsResting(song.Looked, now);

    private static bool HasNames(OwnSong song) => song.IsHere && song.ShownArtists.Any(a => a.Trim().Length > 0);
    private static bool IsResting(long? at, long now) => at is { } then && then <= now && now - then < Rest;

    /// <summary>The first song that may be looked for; null: none.</summary>
    /// <param name="songs"><see cref="OwnLibrary.Shown"/>.</param>
    public static OwnSong? Next(IEnumerable<OwnSong> songs, long now) => songs.FirstOrDefault(s => MayAsk(s, now));

    /// <summary>Get Covers and Lyrics: the songs to look for because of their picture. One an album; none for an album that has a
    /// picture or a match, or one of whose songs was looked for in the last month.</summary>
    public static IReadOnlyList<OwnSong> ForCovers(IEnumerable<OwnSong> songs, long now)
    {
        var groups = new Dictionary<string, List<OwnSong>>(StringComparer.Ordinal);
        var order = new List<List<OwnSong>>();
        foreach (var song in songs)
        {
            if (AlbumKey(song) is not { } key) order.Add([song]);
            else if (groups.TryGetValue(key, out var group)) group.Add(song);
            else order.Add(groups[key] = [song]);
        }
        return [.. order.Where(g => !g.Any(s => s.Cover is not null || s.Link?.Song is not null || IsResting(s.Looked, now)))
            .Select(g => g.FirstOrDefault(s => MayAsk(s, now))).OfType<OwnSong>()];
    }

    /// <summary>Get Covers and Lyrics: the songs LRCLIB is asked for.</summary>
    public static IReadOnlyList<OwnSong> ForLyrics(IEnumerable<OwnSong> songs, long now) =>
        [.. songs.Where(s => s.Text is null && HasNames(s) && !IsResting(s.TextLooked, now))];

    /// <summary>The same album: its name, and its artist (else the song's first). Null without an album.</summary>
    internal static string? AlbumKey(OwnSong song) =>
        song.Album is { Length: > 0 } album ? $"{SongMatching.Fold(album)}\n{SongMatching.Fold(song.AlbumArtist ?? song.Artists.FirstOrDefault() ?? "")}" : null;
}
