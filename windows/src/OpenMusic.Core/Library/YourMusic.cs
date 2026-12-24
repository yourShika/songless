using System.Globalization;
using System.Text;

namespace OpenMusic.Core.Library;

// Port of iOS/OpenMusic/Pages/YourMusicSearch.swift (the matching and the order of the results; the app fetches the
// services' saved things and hands them in).

/// <summary>Search › Your Music: the query in what is already the listener's: Songless playlists and their songs,
/// downloads, liked songs and saved albums, artists and playlists on each service, and everything played.</summary>
public sealed record YourMusicResults
{
    public IReadOnlyList<Mix> Mixes { get; init; } = [];
    public IReadOnlyList<Track> Tracks { get; init; } = [];
    /// <summary>Saved playlists, albums and artists of the services.</summary>
    public IReadOnlyList<MediaItem> Items { get; init; } = [];
    public bool IsEmpty => Mixes.Count == 0 && Tracks.Count == 0 && Items.Count == 0;

    /// <summary>At most this many songs.</summary>
    public const int MaxTracks = 200;

    /// <summary>The query's words, folded (case and accents ignored).</summary>
    public static IReadOnlyList<string> Words(string query) =>
        Fold(query).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Every word appears in the text (case and accents ignored).</summary>
    public static bool Matches(IReadOnlyList<string> words, string? text)
    {
        if (words.Count == 0) return false;
        var folded = Fold(text ?? "");
        return words.All(w => folded.Contains(w, StringComparison.Ordinal));
    }

    /// <summary>Lowercase without accents: "Beyoncé" and "beyonce" are the same, "Łódź" is "lodz".</summary>
    public static string Fold(string text)
    {
        var decomposed = Whole(text).Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            // Letters Unicode doesn't decompose, folded as Foundation's diacritic-insensitive comparison does.
            builder.Append(c switch
            {
                'ł' or 'Ł' => "l",
                'ø' or 'Ø' => "o",
                'đ' or 'Đ' => "d",
                'ß' => "ss",
                'æ' or 'Æ' => "ae",
                'œ' or 'Œ' => "oe",
                _ => char.ToLowerInvariant(c).ToString(),
            });
        }
        return builder.ToString().Normalize(NormalizationForm.FormC);
    }

    /// <summary>A text that can be normalized: half a character (a broken tag, a file's name) becomes the sign for that, as it does
    /// in Swift by itself.</summary>
    internal static string Whole(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) i++;
            else if (char.IsSurrogate(text[i]) || text[i] == '\uFFFE')
                return string.Concat(text.EnumerateRunes().Select(r => r.Value == 0xFFFE ? "\uFFFD" : r.ToString()));
        }
        return text;
    }

    /// <summary>The text a song is found by: title, artists and album.</summary>
    public static string Text(Track track) => $"{track.Title} {track.ArtistLine} {track.Album?.Title}";

    /// <summary>
    /// Songs come in this order: the Songless playlists' songs, then the listener's own files, then downloads, then the services' saved songs (liked
    /// songs, in the order the services list them), then everything played, most played first; each song once.
    /// </summary>
    /// <param name="saved">Each signed-in service's first page of liked songs, playlists, albums and artists.</param>
    /// <param name="downloads">Downloaded songs, when this device keeps any.</param>
    /// <param name="own">What <see cref="OwnLibrary.Search"/> found for the query: it looks at more than is said here.</param>
    public static YourMusicResults Search(string query, IEnumerable<Mix> mixes, IReadOnlyList<PlayLog.Play> plays,
        IEnumerable<PlayedTrack> recentlyPlayed, IEnumerable<MediaItem> saved, IEnumerable<Track>? downloads = null, IEnumerable<Track>? own = null)
    {
        var words = Words(query);
        if (words.Count == 0) return new YourMusicResults();
        var mixList = mixes.ToList();
        var tracks = new List<Track>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Add(IEnumerable<Track> list)
        {
            foreach (var t in list)
                if (Matches(words, Text(t)) && seen.Add(t.Id)) tracks.Add(t);
        }
        Add(mixList.SelectMany(m => m.Tracks));
        tracks.AddRange((own ?? []).Where(t => seen.Add(t.Id)));
        if (downloads is not null) Add(downloads);
        var items = new List<MediaItem>();
        foreach (var item in saved)
        {
            switch (item)
            {
                case MediaItem.TrackItem t: Add([t.Track]); break;
                case MediaItem.PlaylistItem p when Matches(words, $"{p.Playlist.Title} {p.Playlist.Owner}"): items.Add(item); break;
                case MediaItem.AlbumItem a when Matches(words, $"{a.Album.Title} {a.Album.ArtistLine}"): items.Add(item); break;
                case MediaItem.ArtistItem a when Matches(words, a.Artist.Name): items.Add(item); break;
            }
        }
        // Everything played, most played first (History's songs count too, with no plays).
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var byId = new Dictionary<string, Track>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var play in plays)
        {
            counts[play.Track.Id] = counts.GetValueOrDefault(play.Track.Id) + 1;
            if (!byId.ContainsKey(play.Track.Id)) order.Add(play.Track.Id);
            byId[play.Track.Id] = play.Track;
        }
        foreach (var played in recentlyPlayed)
        {
            if (byId.ContainsKey(played.Track.Id)) continue;
            byId[played.Track.Id] = played.Track;
            order.Add(played.Track.Id);
        }
        Add(order.OrderByDescending(id => counts.GetValueOrDefault(id)).Select(id => byId[id]));
        return new YourMusicResults
        {
            Mixes = mixList.Where(m => Matches(words, m.Title)).ToList(),
            Tracks = tracks.Count > MaxTracks ? tracks[..MaxTracks] : tracks,
            Items = items,
        };
    }
}
