using Android.App;
using Android.Content;
using Android.Provider;
using Avalonia.Threading;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using Songless.Mobile.App;
using Songless.Mobile.Design;

namespace Songless.Droid;

// Playlist files and songless:// links from other apps. A Songless playlist has no type Android knows: file apps and
// messengers hand it over as "some file", so Songless is offered for those, and says so when it is something else.
[IntentFilter([Intent.ActionView], Categories = [Intent.CategoryDefault], DataScheme = "content", DataMimeTypes = ["application/octet-stream", "application/x-songless"], Label = "Songless")]
[IntentFilter([Intent.ActionView], Categories = [Intent.CategoryDefault, Intent.CategoryBrowsable], DataSchemes = ["songless", "openmusic"], Label = "Songless")]
[IntentFilter([Intent.ActionSend], Categories = [Intent.CategoryDefault], Label = "Songless",
    DataMimeTypes = ["application/octet-stream", "audio/x-mpegurl", "audio/mpegurl", "application/x-mpegurl", "application/vnd.apple.mpegurl", "text/csv", "text/comma-separated-values"])]
public sealed partial class MainActivity
{
    /// <summary>A playlist file, a songless:// link or a list of songs. False: it is for someone else here.</summary>
    private static bool TakePlaylist(Intent? intent)
    {
        if (intent is null) return false;
        if (intent.Action == Intent.ActionView && intent.Data is { } address)
        {
            if (address.Scheme == "content") { TakeFile(intent, address); return true; }
            // Pairing links and the like aren't commands.
            if (!Uri.TryCreate(intent.DataString, UriKind.Absolute, out var link) || SonglessCommand.Parse(link) is null) return false;
            intent.SetAction(null);
            Dispatcher.UIThread.Post(() => AppModel.Current?.Open(link), DispatcherPriority.Background);
            return true;
        }
        if (intent.Action != Intent.ActionSend) return false;
#pragma warning disable CA1422, CS0618
        if (intent.GetParcelableExtra(Intent.ExtraStream) is Android.Net.Uri file) { TakeFile(intent, file); return true; }
#pragma warning restore CA1422, CS0618
        // A list of songs from a note. A link to a service is opened as one.
        if (intent.GetStringExtra(Intent.ExtraText) is not { } text || ServiceLink.Find(text) is not null || SongListText.Parse(text, false).Songs.Count < 2) return false;
        intent.SetAction(null);
        Dispatcher.UIThread.Post(() => AppModel.Current?.ImportText(text), DispatcherPriority.Background);
        return true;
    }

    /// <summary>Copies the file off the UI thread (it may lie in a cloud) and opens the copy: the right to read it ends with
    /// this activity.</summary>
    private static async void TakeFile(Intent intent, Android.Net.Uri address)
    {
        intent.SetAction(null);
        if (address.Scheme != "content" || Application.Context.ContentResolver is not { } resolver) return;
        var name = "";
        try
        {
            var path = await Task.Run(async () =>
            {
                using (var about = resolver.Query(address, [IOpenableColumns.DisplayName], null, null, null))
                    if (about?.MoveToFirst() == true) name = about.GetString(0) ?? "";
                name = string.Concat((name.Length > 0 ? name : address.LastPathSegment ?? "playlist").Split([.. Path.GetInvalidFileNameChars(), '/', '\\', ':']));
                if (name.Trim('.', ' ').Length == 0) name = "playlist";
                var folder = Directory.CreateDirectory(Path.Combine(Platform.Current.CacheDirectory, "picked", Guid.NewGuid().ToString("N"))).FullName;
                var copy = Path.Combine(folder, name);
                await using var from = resolver.OpenInputStream(address) ?? throw new IOException("nothing to read");
                await using var to = File.Create(copy);
                var part = new byte[81920];
                // One byte too many is enough to know that it is too large.
                for (long size = 0; size <= SharedPlaylist.MaxBytes; )
                {
                    var read = await from.ReadAsync(part);
                    if (read == 0) break;
                    await to.WriteAsync(part.AsMemory(0, read));
                    size += read;
                }
                return copy;
            });
            Dispatcher.UIThread.Post(() => AppModel.Current?.OpenPlaylistFile(path), DispatcherPriority.Background);
        }
        catch (Exception e)
        {
            Log.Error("a file from another app", e);
            Dispatcher.UIThread.Post(() => AppModel.Current?.Show(L.F("Couldn't read %@.", name.Length > 0 ? name : "?"), "exclamationmark.triangle.fill"), DispatcherPriority.Background);
        }
    }
}
