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

    /// <summary>Versions that only tell the cut (a radio edit, an extended mix): the length decides whether it is the same
    /// recording, and a copy named the same way only ranks a little higher.</summary>
    private static readonly HashSet<SongMatching.Version> Cuts = [SongMatching.Version.RadioEdit, SongMatching.Version.Extended];

    /// <summary>How well <paramref name="candidate"/> stands for <paramref name="target"/>; 0 when it can't. Title and an
    /// artist must agree, length breaks ties, and another recording (live, remix, acoustic, instrumental, …) never stands
    /// in: the listener chooses one of those themselves (<see cref="StandInChoices"/>). Swift: <c>StandInMatch</c>; both run
    /// Fixtures/stand-in-matches.json.</summary>
    public static int Score(Track candidate, Track target, double lengthSlack)
    {
        var want = Normalize(target.Title);
        var have = Normalize(candidate.Title);
        if (want.Length == 0 || have.Length == 0) return 0;
        int score;
        if (have == want) score = 4;
        else if (have.Contains(want, StringComparison.Ordinal) || want.Contains(have, StringComparison.Ordinal)) score = 2;
        else return 0;
        var artists = target.Artists.Select(a => Normalize(a.Name)).Where(a => a.Length > 0).ToList();
        var line = Normalize(candidate.ArtistLine + " " + candidate.Title);
        if (artists.Any(a => line.Contains(a, StringComparison.Ordinal))) score += 3;
        else if (artists.Count > 0) return 0;
        if (candidate.Duration is { } x && target.Duration is { } y)
        {
            var diff = Math.Abs(x - y);
            score += diff <= 3 ? 2 : diff <= lengthSlack ? 1 : -3;
        }
        var difference = VersionDifference(candidate, target);
        if (!difference.IsSubsetOf(Cuts)) return 0;
        if (difference.Count > 0) score -= 1;
        return score;
    }

    /// <summary>The same name, or one inside the other with at least half its letters ("Song" in "Song 2011", not in
    /// "Other Song").</summary>
    private static bool SameName(string a, string b)
    {
        if (a.Length == 0 || b.Length == 0) return false;
        if (a == b) return true;
        if (!a.Contains(b, StringComparison.Ordinal) && !b.Contains(a, StringComparison.Ordinal)) return false;
        return (double)Math.Min(a.Length, b.Length) / Math.Max(a.Length, b.Length) >= 0.5;
    }

    /// <summary>Versions one of the two titles has and the other doesn't.</summary>
    public static HashSet<SongMatching.Version> VersionDifference(Track candidate, Track target)
    {
        var difference = new HashSet<SongMatching.Version>(SongMatching.Parts(candidate.Title).Versions);
        difference.SymmetricExceptWith(SongMatching.Parts(target.Title).Versions);
        return difference;
    }

    public static Track? Best(IEnumerable<Track> candidates, Track target, double lengthSlack, int minimum = 6) =>
        candidates.Select(c => (c, Score(c, target, lengthSlack))).Where(p => p.Item2 >= minimum)
            .OrderByDescending(p => p.Item2).Select(p => p.c).FirstOrDefault();

    /// <summary>The copies the listener may choose from (Now Playing's version picker): every one with the song's name and
    /// an artist of it, whatever recording it is, of the same kind first, then by how close the length is.</summary>
    public static List<Track> Choices(IEnumerable<Track> candidates, Track target)
    {
        var want = SongMatching.Parts(target.Title);
        var artists = target.Artists.Select(a => Normalize(a.Name)).Where(a => a.Length > 0).ToList();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return [.. candidates.Where(candidate =>
            {
                if (!candidate.IsPlayable || !seen.Add(candidate.Id)) return false;
                var have = SongMatching.Parts(candidate.Title);
                if (!SameName(have.Base, want.Base)) return false;
                var line = Normalize(candidate.ArtistLine + " " + candidate.Title);
                return artists.Count == 0 || artists.Any(a => line.Contains(a, StringComparison.Ordinal));
            })
            .Select((t, i) => (t, i, Kind: VersionDifference(t, target).Except(Cuts).Count(),
                Length: t.Duration is { } a && target.Duration is { } b ? Math.Abs(a - b) : 60))
            .OrderBy(x => x.Kind).ThenBy(x => x.Length).ThenBy(x => x.i).Select(x => x.t)];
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
    public async Task<Track?> MatchSongAsync(Track track, CancellationToken ct = default, bool throwOffline = false, bool throwFailed = false)
    {
        // The copy the listener chose for this song (Now Playing's version picker): no search.
        if (StandInChoices?.Choice(track.Id) is { } chosen) return StandIns.StandIn(chosen, track);
        var query = string.Join(' ', new[] { track.Artists.FirstOrDefault()?.Name, track.Title }.Where(s => !string.IsNullOrEmpty(s)));
        Track? found = null;
        ProviderException? failure = null;
        try
        {
            var results = await Client.SearchAsync(query, SearchScope.Songs, ct).ConfigureAwait(false);
            found = SongMatcher.Best(results.Tracks.Where(t => t.IsPlayable), track, 10);
        }
        catch (ProviderException e)
        {
            if (throwFailed || e.Kind == ProviderErrorKind.Network) failure = e;
        }
        if (found is null)
        {
            try
            {
                // Not on YouTube Music as a song (smaller artists often aren't): the uploaded video of it, same length.
                var videos = await Client.SearchVideosAsync(query, ct).ConfigureAwait(false);
                found = SongMatcher.Best(videos.Where(t => t.IsPlayable), track, 15, minimum: 5);
            }
            catch (ProviderException e)
            {
                if (throwFailed || e.Kind == ProviderErrorKind.Network) failure = e;
            }
        }
        if (found is null) return (throwOffline || throwFailed) && failure is not null ? throw failure : null;
        return StandIns.StandIn(found, track);
    }

    /// <summary>The copies the listener chose for songs, consulted before searching (set by the app).</summary>
    public StandInChoices? StandInChoices { get; set; }

    /// <summary>The copies on YouTube Music that may stand in for the song <paramref name="playing"/> stands in for,
    /// whatever recording they are (Now Playing's version picker): the same recording first. One search for songs, and one
    /// for videos when that found fewer than two (Swift <c>standInVersions(for:)</c>).</summary>
    public async Task<List<Track>> StandInVersionsAsync(Track playing, CancellationToken ct = default)
    {
        var query = string.Join(' ', new[] { playing.Artists.FirstOrDefault()?.Name, playing.Title }.Where(s => !string.IsNullOrEmpty(s)));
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
