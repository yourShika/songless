#if DEBUG
using System.Globalization;
using OpenMusic.App.Controls;
using OpenMusic.App.Interop;
using Windows.System;

namespace OpenMusic.App.Services;

/// <summary>
/// The self-test's commands for the window's own features. <c>pane-width &lt;px&gt;|reset</c> is dragging the right pane's
/// edge (<c>pane-width</c> alone logs how wide it is). <c>palette [words]</c> opens the command palette and types,
/// <c>palette-key up|down|enter|ctrl-enter|alt-enter|esc</c> is a key in it; <c>list-key next|queue|playlist</c> is
/// Ctrl+Enter, Alt+Enter or Ctrl+Shift+P in the list on screen. <c>hotkey &lt;action&gt;</c> is a global hotkey;
/// <c>overlay &lt;file.png&gt;</c> shows the song overlay off every screen and saves what it looks like.
/// </summary>
internal static class SelfTestWindow
{
    public static Task<bool> Run(string command, string arg)
    {
        var shell = ShellPage.Current;
        switch (command)
        {
            case "pane-width":
                if (arg == "reset") shell.ResetPaneWidth();
                else if (arg.Length > 0) shell.ResizePane(double.Parse(arg, CultureInfo.InvariantCulture), done: true);
                Log.Info($"selftest: pane is {shell.PaneWidthNow:0} wide, chosen {App.Services.Settings.Values.PaneWidth?.ToString("0", CultureInfo.InvariantCulture) ?? "none"}");
                break;
            case "palette":
                if (!shell.IsPaletteOpen) shell.TogglePalette();
                shell.Palette!.Type(arg);
                Log.Info($"selftest: palette {shell.Palette.State}");
                break;
            case "palette-key":
            {
                var key = arg switch
                {
                    "up" => VirtualKey.Up, "down" => VirtualKey.Down, "pagedown" => VirtualKey.PageDown, "esc" => VirtualKey.Escape, _ => VirtualKey.Enter,
                };
                var open = shell.Palette!.IsOpen;
                shell.Palette.Press(key, ctrl: arg == "ctrl-enter", alt: arg == "alt-enter");
                Log.Info($"selftest: palette {(open ? "was open" : "was closed")}, now {(shell.IsPaletteOpen ? shell.Palette.State : "closed")}");
                break;
            }
            case "list-key":
            {
                var list = ListHelpers.Descendant<TrackList>(shell)!;
                var took = list.HandleListKey(arg == "playlist" ? VirtualKey.P : VirtualKey.Enter, ctrl: arg is "next" or "playlist", shift: arg == "playlist", alt: arg == "queue");
                Log.Info($"selftest: list key {arg} {(took ? "done" : "not taken")}; next up {string.Join(" | ", App.Services.Player.UpNext.Take(3).Select(e => e.Track.Title))} … {App.Services.Player.UpNext.LastOrDefault()?.Track.Title}");
                break;
            }
            case "hotkey":
                GlobalHotkeys.Run(Enum.Parse<OpenMusic.Core.Support.HotkeyAction>(arg, ignoreCase: true));
                Log.Info($"selftest: hotkey {arg}: at {App.Services.Player.CurrentTime:0}, shuffle {App.Services.Player.Shuffle}, mini player {(App.MainWindow!.MiniPlayer is null ? "closed" : "open")}");
                break;
            case "notify-click":
            {
                // "notify-click next", "notify-click like": a button on the notification about the song playing now.
                var player = App.Services.Player;
                var before = player.Current!;
                SongNotifier.Current!.TestClick(Enum.Parse<OpenMusic.Core.Support.NotificationAction>(arg, ignoreCase: true));
                Log.Info($"selftest: notification {arg}: {before.Title} -> {player.Current?.Title}, liked {LikedSongs.IsLiked(before)} / {App.Services.PlayerViewModel.IsLiked}");
                break;
            }
            case "overlay": return OverlayAsync(arg);
            default: return Task.FromResult(false);
        }
        return Task.FromResult(true);
    }

    private static async Task<bool> OverlayAsync(string file)
    {
        var (handle, card) = await SongOverlayHost.Current!.ShowOffScreenAsync();
        Log.Info($"selftest: overlay at {Desktop.Frame(handle)}, untouchable {Desktop.IsUntouchable(handle)}, shown {Desktop.IsShown(handle)}, front window kept {Desktop.Front()?.Handle != handle}");
        foreach (var screen in Desktop.Screens()) Log.Info($"selftest: screen {screen}");
        Log.Info($"selftest: overlay area {SongOverlayHost.Current.TestArea()}, notification state {Desktop.NotificationState()}");
        await Snapshotter.Save(card, Path.GetFullPath(file), (int)card.ActualWidth, (int)card.ActualHeight, Microsoft.UI.Xaml.ElementTheme.Dark);
        return true;
    }
}
#endif
