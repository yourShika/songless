using System.Globalization;
using System.Text;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;

namespace OpenMusic.Providers.YouTube;

/// <summary>Finds a song's YouTube Music copy from title, artists and length alone (Swift: <c>SongMatcher</c>).</summary>
public static class SongMatcher
{
    private static readonly string[] Markers = [" - official", " feat. ", " feat ", " ft. ", " ft ", " - remaster", " - live"];

    /// <summary>Lowercased, accents folded, without bracketed extras ("(Official Video)", "[Remastered]", "(feat. …)") and
    /// punctuation.</summary>
    public static string Normalize(string text)
    {
        var d = text.Normalize(NormalizationForm.FormD);
        var b = new StringBuilder(d.Length);
        foreach (var c in d)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) b.Append(c);
        var s = b.ToString().Normalize(NormalizationForm.FormC).ToLowerInvariant().Replace('ł', 'l');
        foreach (var (open, close) in new[] { ('(', ')'), ('[', ']') })
            while (s.IndexOf(open) is var a and >= 0 && s.IndexOf(close, a) is var z and >= 0) s = s.Remove(a, z - a + 1);
        foreach (var marker in Markers)
            if (s.IndexOf(marker, StringComparison.Ordinal) is var at and >= 0) s = s[..at];
        var kept = new string(s.Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray());
        return string.Join(' ', kept.Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>The hit that is the same recording as <paramref name="target"/> (<see cref="StandInRules"/>), or null.</summary>
    /// <param name="lengthSlack">Seconds a hit that doesn't say whether it is a song or a video may differ in length.</param>
    /// <param name="minimum">Below 6 a song without any artist (from a playlist file) takes an exact title.</param>
    public static Track? Best(IEnumerable<Track> candidates, Track target, double lengthSlack, int minimum = 6)
    {
        var hits = candidates.ToList();
        if (StandInRules.Best(hits, target, lengthSlack) is { } best) return best;
        if (minimum >= 6 || target.Artists.Any(a => Normalize(a.Name).Length > 0)) return null;
        var want = Normalize(target.Title);
        double Gap(Track t) => t.Duration is { } a && target.Duration is { } b ? Math.Abs(a - b) : 0;
        return hits.Where(t => want.Length > 0 && Normalize(t.Title) == want && Gap(t) <= lengthSlack && StandInRules.IsSameKind(t, target)).OrderBy(Gap).FirstOrDefault();
    }

    /// <summary>The copies the listener may choose from (Now Playing's version picker): every one with the song's name and
    /// an artist of it, whatever recording it is, of the same kind first, then by how close the length is.</summary>
    public static List<Track> Choices(IEnumerable<Track> candidates, Track target)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return [.. candidates.Where(c => c.IsPlayable && seen.Add(c.Id) && StandInRules.MayBeChosen(c, target))
            .Select((t, i) => (t, i, Kind: StandInRules.VersionsApart(t, target),
                Length: t.Duration is { } a && target.Duration is { } b ? Math.Abs(a - b) : 60))
            .OrderBy(x => x.Kind).ThenBy(x => x.Length).ThenBy(x => x.i).Select(x => x.t)];
    }
}

/// <summary>Songs with no copy on YouTube Music, for a while and in memory only: the player asks ahead and again when the
/// song's turn comes.</summary>
internal sealed class NoCopies(Func<DateTimeOffset>? clock = null)
{
    private readonly Func<DateTimeOffset> _now = clock ?? (() => DateTimeOffset.UtcNow);
    private readonly Dictionary<string, DateTimeOffset> _songs = new(StringComparer.Ordinal);

    public bool Has(string song)
    {
        lock (_songs) return _songs.TryGetValue(song, out var since) && _now() - since < SoundCloudStandIn.NoneLifetime;
    }

    public void Add(string song)
    {
        lock (_songs)
        {
            foreach (var old in _songs.Where(s => _now() - s.Value >= SoundCloudStandIn.NoneLifetime).Select(s => s.Key).ToList()) _songs.Remove(old);
            _songs[song] = _now();
        }
    }

    /// <summary>Null: all.</summary>
    public void Forget(string? song)
    {
        lock (_songs)
        {
            if (song is null) _songs.Clear();
            else _songs.Remove(song);
        }
    }
}

public sealed partial class YouTubeMusicProvider
{
    /// <summary>
    /// The YouTube Music copy of a song from another service, shown with the original's title and cover. Null when
    /// nothing matches well enough (title and artist must agree). The copy carries <c>Extra["substituteFor"]</c> (the
    /// original's id) and <c>Extra["substituteFrom"]</c> (its service), so Now Playing can say where it came from.
    /// </summary>
    /// <param name="throwOffline">Throws when nothing was found because the connection failed, instead of null.</param>
    /// <param name="throwFailed">Also when YouTube answered with an error: that isn't "no copy" either (Swift:
    /// <c>findSong</c>).</param>
    /// <param name="refused">Ids of copies that turned out not to play or to be another recording.</param>
    public async Task<Track?> MatchSongAsync(Track track, CancellationToken ct = default, bool throwOffline = false, bool throwFailed = false,
        IReadOnlySet<string>? refused = null)
    {
        // The copy the listener chose for this song (Now Playing's version picker): no search. One that didn't play isn't it.
        if (StandInChoices?.Choice(track.Id, refused) is { } chosen) return StandIns.StandIn(chosen, track);
        if (_noCopies.Has(track.Id)) return null;
        var queries = StandInRules.Queries(track);
        if (queries.Count == 0) return null;
        // While YouTube asks for its bot check no copy from there would play: that isn't "no copy", and nothing is asked.
        if (YouTubeBotCheck.IsPaused) return throwOffline || throwFailed ? throw ProviderException.Unplayable(YouTubeBotCheck.QuietMessage) : null;
        Track? found = null;
        ProviderException? failure = null;
        var leftOut = false;
        async Task Look(Func<Task<IReadOnlyList<Track>>> search, double slack)
        {
            if (found is not null) return;
            // It began between two of the searches: the others aren't sent.
            if (YouTubeBotCheck.IsPaused)
            {
                failure ??= ProviderException.Unplayable(YouTubeBotCheck.QuietMessage);
                return;
            }
            try
            {
                var hits = (await search().ConfigureAwait(false)).Where(t => t.IsPlayable).ToList();
                found = SongMatcher.Best(hits.Where(t => refused?.Contains(t.Id) != true), track, slack);
                leftOut |= found is null && SongMatcher.Best(hits.Where(t => refused?.Contains(t.Id) == true), track, slack) is not null;
            }
            catch (ProviderException e)
            {
                YouTubeBotCheck.Note(e.Detail);
                failure ??= e;
            }
        }
        // At most three searches: the songs by the best words, by the second best, and the uploaded videos (smaller artists
        // often aren't there as songs).
        foreach (var query in queries.Take(2))
            await Look(async () => (await Client.SearchAsync(query, SearchScope.Songs, ct).ConfigureAwait(false)).Tracks, StandInRules.LengthSlack).ConfigureAwait(false);
        await Look(() => Client.SearchVideosAsync(queries[0], ct), StandInRules.VideoSlack).ConfigureAwait(false);
        if (found is not null) return StandIns.StandIn(found, track);
        if (failure is null)
        {
            // (One that didn't play may do so later: that isn't "no copy". Copies refused for other songs say nothing here.)
            if (!leftOut) _noCopies.Add(track.Id);
            return null;
        }
        return throwFailed || (throwOffline && failure.Kind == ProviderErrorKind.Network) ? throw failure : null;
    }

    private readonly NoCopies _noCopies = new();

    /// <summary>Forgets that <paramref name="song"/> (null: any song) has no copy here: the listener asks for it again, or
    /// where songs come from changed.</summary>
    public void ForgetNoCopy(string? song = null) => _noCopies.Forget(song);

    /// <summary>The copies the listener chose for songs, consulted before searching (set by the app).</summary>
    public StandInChoices? StandInChoices { get; set; }

    /// <summary>The copies on YouTube Music that may stand in for the song <paramref name="playing"/> stands in for,
    /// whatever recording they are (Now Playing's version picker): the same recording first. One search for songs, and one
    /// for videos when that found fewer than two (Swift <c>standInVersions(for:)</c>).</summary>
    /// <param name="playing">The song, or a copy of it when nothing else is known (<see cref="PlayerController.SongFor"/>).</param>
    public async Task<List<Track>> StandInVersionsAsync(Track playing, CancellationToken ct = default)
    {
        // The song counts, not the copy that plays: that may be somebody's 8D edit.
        playing = StandIns.SongOf(playing) ?? playing;
        if (StandInRules.Queries(playing).FirstOrDefault() is not { } query) return [];
        var results = await Client.SearchAsync(query, SearchScope.Songs, ct).ConfigureAwait(false);
        var found = SongMatcher.Choices(results.Tracks, playing);
        if (found.Count < 2)
        {
            try
            {
                found = SongMatcher.Choices([.. found, .. await Client.SearchVideosAsync(query, ct).ConfigureAwait(false)], playing);
            }
            catch (ProviderException) { }
        }
        return found;
    }
}
