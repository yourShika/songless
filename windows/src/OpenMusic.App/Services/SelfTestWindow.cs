#if DEBUG
using System.Globalization;
using OpenMusic.App.Controls;
using Windows.System;

namespace OpenMusic.App.Services;

/// <summary>
/// The self-test's commands for the window's own features. <c>pane-width &lt;px&gt;|reset</c> is dragging the right pane's
/// edge (<c>pane-width</c> alone logs how wide it is). <c>palette [words]</c> opens the command palette and types,
/// <c>palette-key up|down|enter|ctrl-enter|alt-enter|esc</c> is a key in it; <c>list-key next|queue|playlist</c> is
/// Ctrl+Enter, Alt+Enter or Ctrl+Shift+P in the list on screen.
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
            default: return Task.FromResult(false);
        }
        return Task.FromResult(true);
    }
}
#endif
