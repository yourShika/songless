#if DEBUG
namespace OpenMusic.App.Services;

/// <summary>The self-test's commands for backups, playlist files and imports (demo runs, no file pickers):
/// <c>autobackup &lt;folder&gt;|off|run</c> switches the weekly backup on into a folder, off, or makes one now;
/// <c>songless-save &lt;file&gt;</c> writes the first Songless playlist as a .songless file, <c>songless-open &lt;file&gt;</c>
/// opens one.</summary>
internal static class SelfTestImports
{
    public static async Task<bool> Run(string command, string arg)
    {
        switch (command)
        {
            case "autobackup":
                if (arg == "off") AutoBackup.TurnOff();
                else if (arg == "run") await AutoBackup.RunAsync();
                else await AutoBackup.TurnOnAsync(arg);
                Log.Info($"selftest: autobackup problem {AutoBackup.Problem ?? "none"}, last {AutoBackup.Last:O}");
                return true;
            case "songless-save":
                // The first Songless playlist with a transition of its own, saved as a file.
                if (App.Services.Mixes.All.FirstOrDefault() is { } mix)
                {
                    var flow = App.Services.Flow;
                    flow.SetFlow(true, mix.Context);
                    if (mix.Tracks.Count > 1) flow.SetTransition(new OpenMusic.Core.TransitionChoice { Style = OpenMusic.Core.TransitionStyle.Echo, Beats = 4 }, mix.Tracks[0].Id, mix.Tracks[1].Id);
                    await PlaylistTransfer.SaveSonglessAsync(arg, mix.Title, mix.Tracks, mix);
                }
                return true;
            case "songless-open":
                _ = SonglessFiles.OpenAsync(arg);
                return true;
            case "song-list":
                // "song-list" alone, or with a picture to read.
                _ = SongListImport.ShowAsync(arg.Length == 0 ? null : arg.Split('|'));
                return true;
            case "history-import":
                // "history-import" alone, or with files to read.
                _ = HistoryImport.ShowAsync(arg.Length == 0 ? null : arg.Split('|'));
                return true;
            default:
                return false;
        }
    }
}
#endif
