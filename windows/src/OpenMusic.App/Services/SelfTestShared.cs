#if DEBUG
using OpenMusic.Core;
using OpenMusic.Core.Library;

namespace OpenMusic.App.Services;

/// <summary>Debug self-test commands for the records every device shares (folders, where playlists stand).</summary>
internal static class SelfTestShared
{
    public static bool Run(string command, string arg)
    {
        var folders = App.Services.Folders;
        switch (command)
        {
            case "folder-new":
                // "folder-new <name>": a folder with the first Songless playlist in it, and a pinned service playlist.
                var folder = folders.Create(arg);
                if (folder is not null && App.Services.Mixes.Sorted.FirstOrDefault() is { } mix) folders.Put(PlaylistRef.Mix(mix.Id), folder.Id);
                folders.SetPinned(PlaylistRef.Service(ProviderId.YouTubeMusic, "PLselftest"), true, "Self-Test");
                goto case "folders";
            case "folder-delete":
                foreach (var one in folders.All.Where(f => f.Name == arg)) folders.Delete(one.Id);
                goto case "folders";
            case "folders":
                Log.Info($"selftest: folders [{string.Join(", ", folders.All.Select(f => $"{f.Name}: {folders.PlaylistsIn(f.Id).Count}"))}], "
                    + $"pinned [{string.Join(", ", folders.Pinned)}]");
                return true;
            default:
                return false;
        }
    }
}
#endif
