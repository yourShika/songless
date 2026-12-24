using System.Diagnostics.CodeAnalysis;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Provider;
using Microsoft.Win32.SafeHandles;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using Songless.Droid.Playback;
using Songless.Mobile.App;
using Songless.Mobile.Design;
using AndroidUri = Android.Net.Uri;

namespace Songless.Droid;

/// <summary>The listener's own music: folders and files through Android's picker, whose right to read stays, and the phone's
/// music list. Always for reading only.</summary>
public sealed partial class AndroidPlatform
{
    private ContentResolver Resolver => _context.ContentResolver!;

    // MARK: Choosing

    public override bool HasMusicList => true;

    private static string MusicPermission => OperatingSystem.IsAndroidVersionAtLeast(33) ? Android.Manifest.Permission.ReadMediaAudio : Android.Manifest.Permission.ReadExternalStorage;

    public override bool MayReadMusicList => _context.CheckSelfPermission(MusicPermission) == Permission.Granted;

    public override Task<bool> AskForMusicListAsync() => MainActivity.Current is { } activity ? activity.AskAsync(MusicPermission) : Task.FromResult(false);

    public override void OpenAppSettings() =>
        Start(new Intent(Settings.ActionApplicationDetailsSettings, AndroidUri.FromParts("package", _context.PackageName, null)));

    /// <summary>Android keeps this many lasting rights for an app, and silently drops the oldest for one more.</summary>
    private static int MostRights => OperatingSystem.IsAndroidVersionAtLeast(30) ? 512 : 128;

    public override async Task<OwnRoot?> PickMusicFolderAsync()
    {
        if (MainActivity.Current is not { } activity) return null;
        var answer = await activity.PickAsync(new Intent(Intent.ActionOpenDocumentTree).AddFlags(ActivityFlags.GrantPersistableUriPermission | ActivityFlags.GrantReadUriPermission));
        if (answer?.Data is not { } tree) return null;
        return await Task.Run(() =>
        {
            Keep(tree);
            var folder = DocumentsContract.BuildDocumentUriUsingTree(tree, DocumentsContract.GetTreeDocumentId(tree))!;
            return new OwnRoot(Guid.NewGuid().ToString("N"), OwnRoot.Folder, NameOf(folder) ?? "?", tree.ToString()!);
        });
    }

    public override async Task<IReadOnlyList<OwnRoot>> PickMusicFilesAsync()
    {
        if (MainActivity.Current is not { } activity) return [];
        // Some file apps know Ogg and FLAC only as "some file": what isn't music is said afterwards.
        var ask = new Intent(Intent.ActionOpenDocument).AddCategory(Intent.CategoryOpenable)!.SetType("*/*")!
            .PutExtra(Intent.ExtraMimeTypes, ["audio/*", "application/ogg", "application/x-flac", "video/mp4", "video/webm"])!.PutExtra(Intent.ExtraAllowMultiple, true)!
            .AddFlags(ActivityFlags.GrantPersistableUriPermission | ActivityFlags.GrantReadUriPermission);
        if (await activity.PickAsync(ask) is not { } answer) return [];
        var chosen = new List<AndroidUri>();
        if (answer.ClipData is { } clip)
            for (var i = 0; i < clip.ItemCount; i++)
                if (clip.GetItemAt(i)?.Uri is { } one) chosen.Add(one);
        if (chosen.Count == 0 && answer.Data is { } single) chosen.Add(single);
        return await Task.Run(() =>
        {
            var roots = new List<OwnRoot>();
            foreach (var file in chosen.DistinctBy(u => u.ToString()))
            {
                try { Keep(file); }
                // Not taken in at all: it would be gone with the next start.
                catch (Java.Lang.Exception e) { Mobile.Design.Log.Info("own files: a right to read wasn't given (" + e.GetType().Name + ")"); }
                roots.Add(new OwnRoot(Guid.NewGuid().ToString("N"), OwnRoot.File, NameOf(file) ?? "?", file.ToString()!));
            }
            return (IReadOnlyList<OwnRoot>)roots;
        });
    }

    private void Keep(AndroidUri address)
    {
        if (Resolver.PersistedUriPermissions.Count >= MostRights && !Resolver.PersistedUriPermissions.Any(p => p.Uri?.Equals(address) == true))
            throw new Java.Lang.IllegalStateException("no more lasting rights");
        Resolver.TakePersistableUriPermission(address, ActivityFlags.GrantReadUriPermission);
    }

    public override void LetGo(OwnRoot root)
    {
        if (root.Key?.StartsWith("content:", StringComparison.Ordinal) != true) return;
        try { Resolver.ReleasePersistableUriPermission(AndroidUri.Parse(root.Key)!, ActivityFlags.GrantReadUriPermission); }
        catch (Java.Lang.Exception) { } // It had none any more.
    }

    private string? NameOf(AndroidUri document)
    {
        try
        {
            using var about = Resolver.Query(document, [IOpenableColumns.DisplayName], null, null, null);
            return about?.MoveToFirst() == true ? about.GetString(0) : null;
        }
        catch (Java.Lang.Exception)
        {
            return null;
        }
    }

    // MARK: Reading

    public override OwnListing ListOwn(OwnRoot root, CancellationToken ct)
    {
        try
        {
            return root.Kind == OwnRoot.LibraryList ? MusicList()
                : root.Key?.StartsWith("content:", StringComparison.Ordinal) != true ? base.ListOwn(root, ct)
                : root.Kind == OwnRoot.File ? OneFile(AndroidUri.Parse(root.Key)!) : Tree(AndroidUri.Parse(root.Key)!, ct);
        }
        catch (Java.Lang.Exception e)
        {
            // A card that is out, a right that was taken back, a provider that is gone: nothing is known about the files.
            Mobile.Design.Log.Info($"own files: a {root.Kind} can't be reached ({e.GetType().Name})");
            return OwnListing.Nothing;
        }
    }

    private OwnListing OneFile(AndroidUri file)
    {
        if (!Resolver.PersistedUriPermissions.Any(p => p.Uri?.Equals(file) == true)) return OwnListing.Nothing;
        try
        {
            using var about = Resolver.Query(file, [IOpenableColumns.DisplayName, IOpenableColumns.Size, DocumentsContract.Document.ColumnLastModified], null, null, null);
            if (about is null) return OwnListing.Nothing;
            return about.MoveToFirst() ? new OwnListing(true, [new OwnEntry("", about.GetString(0) ?? "", "", "", about.GetLong(1), about.GetLong(2) / 1000)], []) : new OwnListing(true, [], []);
        }
        // This is how the phone's own storage says that a file was deleted.
        catch (Exception e) when (IsGone(e))
        {
            return IsStorage(file) ? new OwnListing(true, [], []) : OwnListing.Nothing;
        }
    }

    private static bool IsGone(Exception e) => e is Java.IO.FileNotFoundException or FileNotFoundException
        || e is Java.Lang.IllegalArgumentException && e.Message.Contains("FileNotFound", StringComparison.Ordinal);

    /// <summary>The phone's own storage, whose first part is always there: only for it a file that isn't found is deleted.</summary>
    private static bool IsStorage(AndroidUri file) => file.Authority == "com.android.externalstorage.documents"
        && DocumentsContract.GetDocumentId(file)?.StartsWith("primary:", StringComparison.Ordinal) == true;

    private OwnListing Tree(AndroidUri tree, CancellationToken ct)
    {
        var (files, beside) = (new List<OwnEntry>(), new List<OwnEntry>());
        var open = new Stack<(string Id, string Place, string Name)>([(DocumentsContract.GetTreeDocumentId(tree)!, "", "")]);
        string[] columns = [DocumentsContract.Document.ColumnDocumentId, DocumentsContract.Document.ColumnDisplayName, DocumentsContract.Document.ColumnMimeType,
            DocumentsContract.Document.ColumnSize, DocumentsContract.Document.ColumnLastModified];
        while (open.TryPop(out var folder))
        {
            ct.ThrowIfCancellationRequested();
            using var list = Resolver.Query(DocumentsContract.BuildChildDocumentsUriUsingTree(tree, folder.Id)!, columns, null, null, null);
            // Half a list would make the rest look deleted.
            if (list is null) return OwnListing.Nothing;
            while (list.MoveToNext())
            {
                if (list.GetString(0) is not { } id) continue;
                var name = list.GetString(1) ?? "";
                if (list.GetString(2) == DocumentsContract.Document.MimeTypeDir)
                {
                    open.Push((id, folder.Place.Length == 0 ? name : folder.Place + "/" + name, name));
                    continue;
                }
                if ((OwnScan.IsMusic(name) ? files : OwnListing.IsBeside(name) ? beside : null) is not { } into) continue;
                into.Add(new OwnEntry(DocumentsContract.BuildDocumentUriUsingTree(tree, id)!.ToString()!, name, folder.Place, folder.Name, list.GetLong(3), list.GetLong(4) / 1000));
            }
        }
        // A card that is out lists nothing on some phones, without an error.
        if (files.Count == 0 && beside.Count == 0 && NameOf(DocumentsContract.BuildDocumentUriUsingTree(tree, DocumentsContract.GetTreeDocumentId(tree))!) is null) return OwnListing.Nothing;
        return new OwnListing(true, files, beside);
    }

    /// <summary>What Android itself found, without ringtones, alarms, recordings and everything under half a minute.</summary>
    private OwnListing MusicList()
    {
        if (!MayReadMusicList) return OwnListing.Nothing;
        var files = new List<OwnEntry>();
        string[] volumes = OperatingSystem.IsAndroidVersionAtLeast(29) ? [.. MediaStore.GetExternalVolumeNames(_context)] : ["external"];
        foreach (var volume in volumes)
        {
            var list = MediaStore.Audio.Media.GetContentUri(volume)!;
            var place = OperatingSystem.IsAndroidVersionAtLeast(29) ? "relative_path" : "_data";
            var what = "is_music != 0 AND duration >= 30000 AND is_ringtone = 0 AND is_alarm = 0 AND is_notification = 0"
                + (OperatingSystem.IsAndroidVersionAtLeast(31) ? " AND is_recording = 0" : "");
            using var songs = Resolver.Query(list, ["_id", "_display_name", "_size", "date_modified", place], what, null, null);
            if (songs is null) return OwnListing.Nothing;
            while (songs.MoveToNext())
            {
                var name = songs.GetString(1) ?? "";
                if (!OwnScan.IsMusic(name)) continue;
                var folder = songs.GetString(4) ?? "";
                if (place == "_data") folder = Path.GetDirectoryName(folder)?.Replace("/storage/emulated/0", "", StringComparison.Ordinal) ?? "";
                folder = folder.Trim('/');
                // "Music" and "Download" aren't albums.
                files.Add(new OwnEntry(ContentUris.WithAppendedId(list, songs.GetLong(0)).ToString()!, name, folder.Contains('/') ? folder : "", folder[(folder.LastIndexOf('/') + 1)..],
                    songs.GetLong(2), songs.GetLong(3)));
            }
        }
        return new OwnListing(true, files, [], path => !volumes.Any(v => path.StartsWith($"content://media/{v}/", StringComparison.Ordinal)));
    }

    public override Stream OpenOwn(OwnRoot root, string path)
    {
        if (OwnAddress(root, path) is not { Scheme: "content" } address) return base.OpenOwn(root, path);
        try
        {
            using var file = Resolver.OpenFileDescriptor(AndroidUri.Parse(address.OriginalString)!, "r") ?? throw new FileNotFoundException("no file");
            var stream = new FileStream(new SafeFileHandle(file.DetachFd(), ownsHandle: true), FileAccess.Read, 1);
            if (stream.CanSeek) return stream;
            stream.Dispose();
            throw new UnauthorizedAccessException("the provider only streams it");
        }
        catch (Exception e) when (IsGone(e) && e is not FileNotFoundException)
        {
            throw new FileNotFoundException("no file");
        }
        catch (Java.Lang.Exception e)
        {
            // Not its message: it has the file's name.
            throw e is Java.Lang.SecurityException ? new UnauthorizedAccessException("not allowed") : new DirectoryNotFoundException(e.GetType().Name);
        }
    }

    public override Uri OwnAddress(OwnRoot root, string path)
    {
        var address = path.Length == 0 ? root.Key! : path;
        return address.StartsWith("content:", StringComparison.Ordinal) ? new Uri(address, new UriCreationOptions { DangerousDisablePathAndQueryCanonicalization = true }) : base.OwnAddress(root, path);
    }

    /// <summary>The demo measures made-up sounds, but the listener's own files as they are.</summary>
    private sealed class DemoMeasures(IStreamResolver demo, IStreamResolver streams) : IStreamResolver
    {
        public Task<PlayableStream> ResolveStreamAsync(Track track, bool forceRefresh, CancellationToken ct) => (track.IsOwn ? streams : demo).ResolveStreamAsync(track, forceRefresh, ct);
    }

    public override Task<bool> CanPlayAsync(Uri address, string format, CancellationToken ct) => Task.Run(() => SongAudio.CanPlay(address, format, ct), ct);
}
