using Avalonia.Controls;
using Avalonia.Platform.Storage;
using OpenMusic.Core.Library;

namespace Songless.Mobile.App;

/// <summary>A file of a folder the listener chose, as the folder lists it: nothing was opened for this.</summary>
/// <param name="Path">As <see cref="OwnPlace.Path"/>.</param>
/// <param name="Name">With its ending.</param>
/// <param name="Folder">What tells its folder from the others of the root; empty: the root itself.</param>
/// <param name="FolderName">The folder's own name.</param>
public sealed record OwnEntry(string Path, string Name, string Folder, string FolderName, long Size, long Changed, bool IsCloud = false);

/// <summary>What a root holds now.</summary>
/// <param name="IsReachable">False: nothing is known about its files (a card that is out, a right that was taken back).</param>
/// <param name="Beside">Pictures and lyrics that lie beside the music.</param>
/// <param name="IsAway">Whether a file known from before lies where nobody can look now, though the rest of the root is there.</param>
public sealed record OwnListing(bool IsReachable, IReadOnlyList<OwnEntry> Files, IReadOnlyList<OwnEntry> Beside, Func<string, bool>? IsAway = null)
{
    public static OwnListing Nothing { get; } = new(false, [], []);

    private static readonly HashSet<string> Covers = new(StringComparer.OrdinalIgnoreCase) { "cover", "folder", "front" };

    /// <summary>cover.jpg and its kind, or lyrics.</summary>
    public static bool IsBeside(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".lrc" => true,
        ".jpg" or ".jpeg" or ".png" => Covers.Contains(Path.GetFileNameWithoutExtension(name)),
        _ => false,
    };
}

/// <summary>The listener's own music files. Here they lie in plain folders (a PC, and the made-up ones of a demo); Android has
/// its own addresses for them (AndroidPlatform.Own.cs). Files are only ever opened for reading.</summary>
public partial class Platform
{
    // MARK: Choosing

    /// <summary>The phone keeps a list of its music that can be read with one permission.</summary>
    public virtual bool HasMusicList => false;
    /// <summary>That permission is there.</summary>
    public virtual bool MayReadMusicList => false;
    /// <summary>Android asks the listener for it.</summary>
    public virtual Task<bool> AskForMusicListAsync() => Task.FromResult(false);
    /// <summary>Songless's page in the system's settings.</summary>
    public virtual void OpenAppSettings() { }

    /// <summary>The phone's folder picker; the right to read it stays. Null: nothing was chosen.</summary>
    public virtual async Task<OwnRoot?> PickMusicFolderAsync()
    {
        if (TopLevel.GetTopLevel(Shell.Current)?.StorageProvider is not { CanPickFolder: true } storage) return null;
        var chosen = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions());
        return chosen.FirstOrDefault()?.TryGetLocalPath() is { } path ? FolderAt(path) : null;
    }

    /// <summary>The phone's file picker, for several songs.</summary>
    public virtual async Task<IReadOnlyList<OwnRoot>> PickMusicFilesAsync()
    {
        if (TopLevel.GetTopLevel(Shell.Current)?.StorageProvider is not { CanOpen: true } storage) return [];
        var chosen = await storage.OpenFilePickerAsync(new FilePickerOpenOptions { AllowMultiple = true });
        return [.. chosen.Select(f => f.TryGetLocalPath()).OfType<string>().Select(FileAt)];
    }

    public static OwnRoot FolderAt(string path) => new(Guid.NewGuid().ToString("N"), OwnRoot.Folder, Path.GetFileName(Path.TrimEndingDirectorySeparator(path)), path);
    public static OwnRoot FileAt(string path) => new(Guid.NewGuid().ToString("N"), OwnRoot.File, Path.GetFileName(path), path);

    /// <summary>The root was taken out: the right to read it isn't needed any more.</summary>
    public virtual void LetGo(OwnRoot root) { }

    // MARK: Reading, never on the UI thread

    /// <summary>Lists a root's music without opening any of it.</summary>
    public virtual OwnListing ListOwn(OwnRoot root, CancellationToken ct)
    {
        if (root.Key is not { } key) return OwnListing.Nothing;
        try
        {
            if (root.Kind == OwnRoot.File)
            {
                var file = new FileInfo(key);
                // Its folder is there and it isn't: that is what a deleted file looks like.
                if (!file.Exists) return Directory.Exists(file.DirectoryName) ? new OwnListing(true, [], []) : OwnListing.Nothing;
                return new OwnListing(true, [Entry("", file, "", "")], []);
            }
            if (!Directory.Exists(key)) return OwnListing.Nothing;
            var (files, beside) = (new List<OwnEntry>(), new List<OwnEntry>());
            var open = new Stack<string>([key]);
            while (open.TryPop(out var folder))
            {
                ct.ThrowIfCancellationRequested();
                var place = Path.GetRelativePath(key, folder).Replace('\\', '/') is var relative && relative != "." ? relative : "";
                foreach (var file in new DirectoryInfo(folder).EnumerateFiles())
                {
                    var into = OwnScan.IsMusic(file.Name) ? files : OwnListing.IsBeside(file.Name) ? beside : null;
                    into?.Add(Entry(place.Length == 0 ? file.Name : place + "/" + file.Name, file, place, Path.GetFileName(folder)));
                }
                foreach (var inside in Directory.EnumerateDirectories(folder))
                    if (!File.GetAttributes(inside).HasFlag(FileAttributes.ReparsePoint)) open.Push(inside);
            }
            return new OwnListing(true, files, beside);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return OwnListing.Nothing;
        }

        static OwnEntry Entry(string path, FileInfo file, string folder, string folderName) =>
            new(path, file.Name, folder, folderName, file.Length, new DateTimeOffset(file.LastWriteTimeUtc).ToUnixTimeSeconds());
    }

    /// <summary>The file, for reading and seeking. Not there: <see cref="FileNotFoundException"/> or
    /// <see cref="DirectoryNotFoundException"/>; not allowed: <see cref="UnauthorizedAccessException"/>.</summary>
    public virtual Stream OpenOwn(OwnRoot root, string path) =>
        new FileStream(PathOf(root, path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.RandomAccess);

    /// <summary>What the player opens.</summary>
    public virtual Uri OwnAddress(OwnRoot root, string path) => new(PathOf(root, path));

    protected static string PathOf(OwnRoot root, string path) =>
        path.Length == 0 ? root.Key! : Path.Combine(root.Key!, path.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Whether this phone can play the file: a second of its sound is decoded.</summary>
    /// <param name="format">As <see cref="OwnSong.Format"/>.</param>
    public virtual Task<bool> CanPlayAsync(Uri address, string format, CancellationToken ct) => Task.FromResult(true);
}
