using System.Text;
using OpenMusic.Core;

namespace OpenMusic.LocalApi;

/// <summary>
/// Text and cover files for OBS ("Read from file" and an image source): song.txt, title.txt, artist.txt, album.txt and
/// cover.png. Each is written beside and moved over, so OBS never reads half a file. With nothing playing they are empty
/// and the cover is see-through, so OBS shows nothing instead of complaining about a missing file.
/// Files of these names that Songless didn't write are never touched: a folder with such files is refused.
/// </summary>
public sealed class ObsFiles(string folder)
{
    /// <summary>One see-through pixel.</summary>
    public static byte[] NoCover { get; } = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAAC0lEQVR42mNgAAIAAAUAAen63NgAAAAASUVORK5CYII=");

    public const string CoverFile = "cover.png";
    /// <summary>Marks a folder whose files are Songless's own.</summary>
    public const string MarkFile = ".songless";
    private const int Tries = 6;
    private bool _own;

    public string Folder { get; } = folder;

    /// <summary>Where the files go when the listener chooses a folder: one of their own inside it, as it may hold a
    /// cover.png or title.txt already.</summary>
    public static string FolderIn(string chosen) => Path.Combine(chosen, ProductInfo.Name);

    public static IReadOnlyDictionary<string, string> TextsFor(LocalTrack? track) => new Dictionary<string, string>
    {
        ["song.txt"] = track is null ? "" : track.Artist.Length > 0 ? $"{track.Title} – {track.Artist}" : track.Title,
        ["title.txt"] = track?.Title ?? "",
        ["artist.txt"] = track?.Artist ?? "",
        ["album.txt"] = track?.Album ?? "",
    };

    public void WriteTexts(LocalTrack? track)
    {
        Claim();
        foreach (var (name, text) in TextsFor(track)) Write(name, Encoding.UTF8.GetBytes(text));
    }

    public void WriteCover(byte[]? png)
    {
        Claim();
        Write(CoverFile, png ?? NoCover);
    }

    /// <summary>Quitting or switched off: nothing plays any more. Only files that are there, and Songless's, are emptied.</summary>
    public void Clear()
    {
        if (!_own && !File.Exists(Path.Combine(Folder, MarkFile))) return;
        foreach (var name in TextsFor(null).Keys.Where(n => File.Exists(Path.Combine(Folder, n)))) Write(name, []);
        if (File.Exists(Path.Combine(Folder, CoverFile))) Write(CoverFile, NoCover);
    }

    /// <summary>Before the first write: the folder is Songless's already, or none of its files would be lost.</summary>
    /// <exception cref="IOException">It holds files of these names that aren't Songless's.</exception>
    private void Claim()
    {
        Directory.CreateDirectory(Folder);
        if (_own) return;
        var mark = Path.Combine(Folder, MarkFile);
        if (!File.Exists(mark))
        {
            if (TextsFor(null).Keys.Append(CoverFile).Any(HoldsSomething)) throw new IOException("The folder has files of its own with these names.");
            File.WriteAllText(mark, "");
        }
        _own = true;
    }

    /// <summary>There, and neither empty nor the see-through cover.</summary>
    private bool HoldsSomething(string name)
    {
        var file = new FileInfo(Path.Combine(Folder, name));
        return file is { Exists: true, Length: > 0 } && !(name == CoverFile && file.Length == NoCover.Length && File.ReadAllBytes(file.FullName).AsSpan().SequenceEqual(NoCover));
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
