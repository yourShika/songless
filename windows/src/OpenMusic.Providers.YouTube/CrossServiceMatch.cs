using System.Globalization;
using System.Text;
using OpenMusic.Core;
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

    /// <summary>How well <paramref name="candidate"/> stands for <paramref name="target"/>. Title and an artist must
    /// agree; length breaks ties.</summary>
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
        return score;
    }

    public static Track? Best(IEnumerable<Track> candidates, Track target, double lengthSlack, int minimum = 6) =>
        candidates.Select(c => (c, Score(c, target, lengthSlack))).Where(p => p.Item2 >= minimum)
            .OrderByDescending(p => p.Item2).Select(p => p.c).FirstOrDefault();
}

public sealed partial class YouTubeMusicProvider
{
    /// <summary>
    /// The YouTube Music copy of a song from another service, shown with the original's title and cover. Null when
    /// nothing matches well enough (title and artist must agree). The copy carries <c>Extra["substituteFor"]</c> (the
    /// original's id) and <c>Extra["substituteFrom"]</c> (its service), so Now Playing can say where it came from.
    /// </summary>
    /// <param name="throwOffline">Throws when nothing was found because the connection failed, instead of null.</param>
    public async Task<Track?> MatchSongAsync(Track track, CancellationToken ct = default, bool throwOffline = false)
    {
        var query = string.Join(' ', new[] { track.Artists.FirstOrDefault()?.Name, track.Title }.Where(s => !string.IsNullOrEmpty(s)));
        Track? found = null;
        ProviderException? offline = null;
        try
        {
            var results = await Client.SearchAsync(query, SearchScope.Songs, ct).ConfigureAwait(false);
            found = SongMatcher.Best(results.Tracks.Where(t => t.IsPlayable), track, 10);
        }
        catch (ProviderException e)
        {
            if (e.Kind == ProviderErrorKind.Network) offline = e;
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
                if (e.Kind == ProviderErrorKind.Network) offline = e;
            }
        }
        if (found is null) return throwOffline && offline is not null ? throw offline : null;
        var extra = WebLinks.SharedAs(track, new Dictionary<string, string>(found.Extra) { ["substituteFor"] = track.Id, ["substituteFrom"] = track.Provider.RawValue() });
        return new Track
        {
            ProviderID = found.ProviderID, Provider = ProviderId.YouTubeMusic, Title = track.Title,
            Artists = found.Artists.Count == 0 ? track.Artists.Select(a => new ArtistRef(null, a.Name)).ToList() : found.Artists,
            Album = found.Album, Duration = found.Duration ?? track.Duration, Artwork = track.Artwork ?? found.Artwork,
            IsExplicit = track.IsExplicit, IsPlayable = true, Extra = extra,
        };
    }
}
