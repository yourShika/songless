using System.Text;

namespace OpenMusic.LocalApi;

/// <summary>
/// Text and cover files for OBS ("Read from file" and an image source): song.txt, title.txt, artist.txt, album.txt and
/// cover.png. Each is written beside and moved over, so OBS never reads half a file. With nothing playing they are empty
/// and the cover is see-through, so OBS shows nothing instead of complaining about a missing file.
/// </summary>
public sealed class ObsFiles(string folder)
{
    /// <summary>One see-through pixel.</summary>
    public static byte[] NoCover { get; } = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAAC0lEQVR42mNgAAIAAAUAAen63NgAAAAASUVORK5CYII=");

    public const string CoverFile = "cover.png";
    private const int Tries = 6;

    public string Folder { get; } = folder;

    public static IReadOnlyDictionary<string, string> TextsFor(LocalTrack? track) => new Dictionary<string, string>
    {
        ["song.txt"] = track is null ? "" : track.Artist.Length > 0 ? $"{track.Title} – {track.Artist}" : track.Title,
        ["title.txt"] = track?.Title ?? "",
        ["artist.txt"] = track?.Artist ?? "",
        ["album.txt"] = track?.Album ?? "",
    };

    public void WriteTexts(LocalTrack? track)
    {
        Directory.CreateDirectory(Folder);
        foreach (var (name, text) in TextsFor(track)) Write(name, Encoding.UTF8.GetBytes(text));
    }

    public void WriteCover(byte[]? png)
    {
        Directory.CreateDirectory(Folder);
        Write(CoverFile, png ?? NoCover);
    }

    /// <summary>Quitting or switched off: nothing plays any more. Only files that are there are emptied.</summary>
    public void Clear()
    {
        foreach (var name in TextsFor(null).Keys.Where(n => File.Exists(Path.Combine(Folder, n)))) Write(name, []);
        if (File.Exists(Path.Combine(Folder, CoverFile))) Write(CoverFile, NoCover);
    }

    private void Write(string name, byte[] data)
    {
        var path = Path.Combine(Folder, name);
        var draft = path + ".new";
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.WriteAllBytes(draft, data);
                File.Move(draft, path, overwrite: true);
                return;
            }
            catch (Exception e) when (attempt < Tries && e is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(30 * attempt); // OBS is reading it right now
            }
        }
    }
}
