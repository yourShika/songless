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
    /// <param name="isGuessed">The names come from the file's name.</param>
    public static OwnAnswer Answer(IReadOnlyList<Track> candidates, Track song, string? isrc = null, bool isGuessed = false)
    {
        var best = Compare(candidates, song, isrc);
        // A file's name often has ae for ä: both sides are spelled so then.
        if (best.Kind != OwnAnswerKind.Sure && (Spelled(song) ?? (HasSpelling(song) ? song : null)) is { } own)
        {
            var other = Compare([.. candidates.Select(c => Spelled(c) ?? c)], own, isrc);
            if (other.Kind == OwnAnswerKind.Sure || best.Kind == OwnAnswerKind.None)
                best = other with { Song = other.Song is { } found ? AsFound(found) : null, Maybe = [.. other.Maybe.Select(AsFound)] };
        }
        // "Title - Artist" is as likely a name as the other way round: only the listener can tell.
        if (best.Kind == OwnAnswerKind.None && isGuessed && song.Artists is [{ Name: var name }] && name.Trim().Length > 0)
        {
            var other = Compare(candidates, song with { Title = name, Artists = [new ArtistRef(null, song.Title)] }, null);
            IReadOnlyList<Track> maybe = other.Song is { } found ? [found] : other.Maybe;
            if (maybe.Count > 0) best = new OwnAnswer(OwnAnswerKind.Unsure, null, maybe);
        }
        return best;

        Track AsFound(Track spelled) => candidates.First(c => c.Id == spelled.Id);
    }

    private static readonly (string Letter, string Plain)[] Spellings = [("ä", "ae"), ("ö", "oe"), ("ü", "ue"), ("Ä", "Ae"), ("Ö", "Oe"), ("Ü", "Ue"), ("ß", "ss")];

    private static bool HasSpelling(Track song) => song.Artists.Select(a => a.Name).Append(song.Title)
        .Any(n => new[] { "ae", "oe", "ue" }.Any(s => n.Contains(s, StringComparison.OrdinalIgnoreCase)));

    /// <summary>Title and artists with ae, oe and ue; null: nothing to change.</summary>
    private static Track? Spelled(Track track)
    {
        static string Plain(string text) => Spellings.Aggregate(text.Normalize(), (t, s) => t.Replace(s.Letter, s.Plain, StringComparison.Ordinal));
        var changed = track with { Title = Plain(track.Title), Artists = [.. track.Artists.Select(a => a with { Name = Plain(a.Name) })] };
        return changed.Title == track.Title && changed.Artists.Select(a => a.Name).SequenceEqual(track.Artists.Select(a => a.Name)) ? null : changed;
    }

    /// <summary>Only the album says that a recording is live ("Live at …", "… Unplugged").</summary>
    private static bool IsLiveAlbum(Track track)
    {
        var words = SongMatching.Words(SongMatching.Fold(track.Album?.Title ?? ""));
        return words.Count > 0 && (words[0] is "live" or "unplugged" || words[^1] is "live" or "unplugged");
    }

    private static OwnAnswer Compare(IReadOnlyList<Track> candidates, Track song, string? isrc)
    {
        var (ranked, confidence) = SongMatching.Rank(candidates, song);
        if (song.Artists.Any(a => a.Name.Trim().Length > 0))
        {
            if (Code(isrc) is { } code && candidates.FirstOrDefault(c => c.IsPlayable && Code(c.Extra.GetValueOrDefault("isrc")) == code && IsAsLong(c, song)) is { } same)
                return new OwnAnswer(OwnAnswerKind.Sure, same, []);
            if (confidence == SongMatching.Confidence.Confident && IsAsLong(ranked[0].Track, song) && SongMatching.IsSameName(ranked[0].Track, song)
                && (IsLiveAlbum(ranked[0].Track) == IsLiveAlbum(song) || SongMatching.Parts(song.Title).Versions.Contains(SongMatching.Version.Live)))
                return new OwnAnswer(OwnAnswerKind.Sure, ranked[0].Track, []);
        }
        var maybe = ranked.Where(c => c.Score.Value >= SongMatching.CandidateScore).Take(MaxMaybe).Select(c => c.Track).ToList();
        return new OwnAnswer(maybe.Count > 0 ? OwnAnswerKind.Unsure : OwnAnswerKind.None, null, maybe);
    }

    /// <summary>Asks the services in turn until one is sure.</summary>
    /// <param name="services">The ones that can be asked now, each with its search. An error or a refusal is no answer.</param>
    /// <param name="isGuessed">As <see cref="Answer"/>.</param>
    public static async Task<OwnAnswer> AskAsync(Track song, string? isrc, IEnumerable<(ProviderId Service, Func<string, CancellationToken, Task<IReadOnlyList<Track>>> Search)> services,
        bool isGuessed = false, CancellationToken ct = default)
    {
        var (asked, failed) = (0, false);
        var maybe = new List<Track>();
        foreach (var (_, search) in services.OrderBy(s => Order.Index().First(o => o.Item == s.Service).Index).ToList())
        {
            asked++;
            try
            {
                var answer = Answer(await search(SongMatching.Query(song), ct).ConfigureAwait(false), song, isrc, isGuessed);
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
