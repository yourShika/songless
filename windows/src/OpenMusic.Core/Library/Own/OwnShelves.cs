using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using OpenMusic.Core.Support;

namespace OpenMusic.Core.Library;

/// <summary>What Your Files is sorted by.</summary>
public enum OwnSort { Added, Title, Artist, Album }

/// <summary>An album among the listener's files, its songs in their order.</summary>
/// <param name="Key">The same for as long as the files say the same; tells no folder.</param>
/// <param name="Artist">Empty when the files name nobody.</param>
public sealed record OwnAlbum(string Key, string Title, string Artist, int? Year, IReadOnlyList<OwnSong> Songs);

/// <summary>An artist among the listener's files.</summary>
public sealed record OwnArtist(string Key, string Name, IReadOnlyList<OwnSong> Songs);

/// <summary>The listener's files as Your Files lists them: songs in an order, albums and artists. Windows and Android; only
/// works on what it is given, so it may run on any thread.</summary>
public static class OwnShelves
{
    /// <summary>The songs in the order picked; those that lack the name go last. Of one moment, an album stays in its order.</summary>
    public static IReadOnlyList<OwnSong> Sorted(IEnumerable<OwnSong> songs, OwnSort sort, CultureInfo culture)
    {
        var text = StringComparer.Create(culture, CompareOptions.IgnoreCase);
        var all = songs.ToList();
        return sort switch
        {
            OwnSort.Title => [.. all.OrderBy(s => s.ShownTitle, text)],
            OwnSort.Artist => [.. InAlbumOrder(all.OrderBy(s => First(s).Length == 0).ThenBy(First, text).ThenBy(s => s.Album ?? "", text))],
            OwnSort.Album => [.. InAlbumOrder(all.OrderBy(s => string.IsNullOrEmpty(s.Album)).ThenBy(s => s.Album ?? "", text))],
            _ => [.. InAlbumOrder(all.OrderByDescending(s => s.Added).ThenBy(s => s.Album ?? "", StringComparer.Ordinal))],
        };

        static string First(OwnSong song) => song.ShownArtists.Count > 0 ? song.ShownArtists[0] : "";
        IOrderedEnumerable<OwnSong> InAlbumOrder(IOrderedEnumerable<OwnSong> ordered) => ordered.ThenBy(s => DiscOf(s)).ThenBy(s => s.Number ?? int.MaxValue).ThenBy(s => s.ShownTitle, text);
    }

    /// <summary>The albums by name. One belongs together by its name and album artist; without one by its name and folder, so
    /// that a compilation is one album and the "Greatest Hits" of two bands are two. Where nothing tells the folder, by its name and
    /// the song's artist. Port: Sources/SonglessLogic/Own/OwnShelves.swift; both run Fixtures/own-albums.json.</summary>
    /// <param name="folderOf">The folder of a song whose place doesn't tell it (Android's music list); null or empty: not known.</param>
    public static IReadOnlyList<OwnAlbum> Albums(IEnumerable<OwnSong> songs, CultureInfo culture, Func<OwnSong, string?>? folderOf = null)
    {
        var groups = new Dictionary<string, List<OwnSong>>(StringComparer.Ordinal);
        var folds = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var song in songs)
        {
            if (string.IsNullOrWhiteSpace(song.Album)) continue;
            var whose = song.AlbumArtist is { Length: > 0 } artist ? "by " + Fold(artist)
                : FolderOf(song, folderOf) is { } folder ? "in " + folder : "by " + Fold(song.ShownArtists.FirstOrDefault() ?? "");
            Of(groups, $"{Fold(song.Album)}\n{whose}").Add(song);
        }
        // All by one artist: the same album as in another folder, and as with that album artist.
        var albums = new Dictionary<string, List<OwnSong>>(StringComparer.Ordinal);
        foreach (var (key, group) in groups)
        {
            var artists = group.Select(s => Fold(s.ShownArtists.FirstOrDefault() ?? "")).Distinct(StringComparer.Ordinal).Take(2).ToList();
            Of(albums, group[0].AlbumArtist is not { Length: > 0 } && artists is [{ Length: > 0 } one] ? $"{Fold(group[0].Album!)}\nby {one}" : key).AddRange(group);
        }
        var text = StringComparer.Create(culture, CompareOptions.IgnoreCase);
        return [.. albums.Select(a => new OwnAlbum(Short(a.Key), a.Value[0].Album!, ArtistOf(a.Value), a.Value.Select(s => s.Year).Max(),
                [.. a.Value.OrderBy(s => DiscOf(s)).ThenBy(s => s.Number ?? int.MaxValue).ThenBy(s => s.ShownTitle, text)]))
            .OrderBy(a => a.Title, text).ThenBy(a => a.Artist, text)];

        string Fold(string name) => folds.TryGetValue(name, out var known) ? known : folds[name] = SongMatching.Fold(name.Trim());
    }

    /// <summary>Everyone a song names, by name.</summary>
    public static IReadOnlyList<OwnArtist> Artists(IEnumerable<OwnSong> songs, CultureInfo culture)
    {
        var groups = new Dictionary<string, List<OwnSong>>(StringComparer.Ordinal);
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        var folds = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var song in songs)
            foreach (var name in song.ShownArtists)
            {
                if (string.IsNullOrWhiteSpace(name)) continue;
                var key = folds.TryGetValue(name, out var known) ? known : folds[name] = SongMatching.Fold(name.Trim());
                names.TryAdd(key, name.Trim());
                if (Of(groups, key) is var group && (group.Count == 0 || group[^1].Id != song.Id)) group.Add(song);
            }
        var text = StringComparer.Create(culture, CompareOptions.IgnoreCase);
        return [.. groups.Select(g => new OwnArtist(Short(g.Key), names[g.Key], Sorted(g.Value, OwnSort.Album, culture))).OrderBy(a => a.Name, text)];
    }

    private static List<OwnSong> Of(Dictionary<string, List<OwnSong>> groups, string key) => groups.TryGetValue(key, out var group) ? group : groups[key] = [];

    private static string ArtistOf(IReadOnlyList<OwnSong> songs)
    {
        if (songs.Select(s => s.AlbumArtist).FirstOrDefault(a => !string.IsNullOrWhiteSpace(a)) is { } named) return named;
        var artists = songs.Select(s => s.ShownArtists.FirstOrDefault()).OfType<string>().Where(a => a.Length > 0).DistinctBy(SongMatching.Fold).Take(4).ToList();
        return artists.Count > 3 ? string.Join(", ", artists.Take(3)) + ", …" : string.Join(", ", artists);
    }

    /// <summary>The disc as the file says, else as its folder is called.</summary>
    private static int DiscOf(OwnSong song)
    {
        if (song.Disc is { } disc) return disc;
        if (song.Places.Count == 0 || song.Places[0].Path is var path && path.LastIndexOf('/') is var slash && slash <= 0) return 1;
        var folder = path[..slash];
        return OwnNames.DiscOf(folder[(folder.LastIndexOf('/') + 1)..]) ?? 1;
    }

    /// <summary>Where the song's first file is; the discs of one album are in it, not beside it. Null: its place doesn't tell.</summary>
    private static string? FolderOf(OwnSong song, Func<OwnSong, string?>? folderOf)
    {
        // A single file is a folder of its own, but songs added one by one may still be one album.
        if (song.Places.Count == 0 || song.Places[0].Path.Length == 0) return "";
        var (root, path) = (song.Places[0].Root, song.Places[0].Path);
        if (path.StartsWith("content:", StringComparison.OrdinalIgnoreCase))
        {
            // An address of Android's: one of the phone's storage ends with the file's path, others with a number.
            var document = path.LastIndexOf("/document/", StringComparison.Ordinal) is >= 0 and var at ? Uri.UnescapeDataString(path[(at + 10)..]) : "";
            path = document.Contains('/') ? document : folderOf?.Invoke(song) is { Length: > 0 } known ? known + "/" : "";
            if (path.Length == 0) return null;
        }
        var folder = path.LastIndexOf('/') is >= 0 and var slash ? path[..slash] : "";
        return $"{root}/{(OwnNames.IsDisc(folder[(folder.LastIndexOf('/') + 1)..]) ? folder[..Math.Max(0, folder.LastIndexOf('/'))] : folder)}";
    }

    /// <summary>What a list played from says it is: never the names, and never a folder.</summary>
    private static string Short(string key) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16];
}
