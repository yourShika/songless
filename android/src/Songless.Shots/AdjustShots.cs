using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using OpenMusic.Core;
using Songless.Mobile.App;
using Songless.Mobile.PlayerViews;

/// <summary>A song's own tempo, start and end, and its transitions.</summary>
internal static class AdjustShots
{
    public static void Run(Action<string, double, Action> take, Action<double> wait, AppModel model, Shell shell, Window window)
    {
        void Tap(double x, double y)
        {
            window.MouseDown(new Point(x, y), MouseButton.Left);
            window.MouseUp(new Point(x, y), MouseButton.Left);
        }
        var player = model.Player;
        take("player-menu", 0.8, () => { shell.NowPlaying.ShowAtOnce(PlayerMode.Artwork); wait(0.5); Tap(374, 68); });
        shell.CloseOverlays(); wait(0.4);
        take("tempo", 1, () => { player.SetTempo(new SongTempo(1.25)); model.ShowSheet(new TempoSheet()); });
        shell.CloseOverlays(); wait(0.4);
        take("tempo-player", 0.6, () => { });
        player.ResetTempo();
        take("trim", 0.8, () => { if (player.Current is { } t) { player.SetTrim(t, SongTrim.Of(12, 150)); TrimEditing.Set(t); } });
        take("trim-drag", 0.4, () =>
        {
            var y = shell.NowPlaying.Bounds.Height - 300;
            foreach (var bar in Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(shell.NowPlaying).OfType<SongBar>())
                y = bar.TranslatePoint(new Point(0, -4), window)?.Y ?? y;
            var x = 24 + (412 - 48) * 150 / (player.Duration ?? 200);
            window.MouseDown(new Point(x, y), MouseButton.Left);
            for (var i = 1; i < 8; i++) window.MouseMove(new Point(x + i * 5, y), RawInputModifiers.LeftMouseButton);
        });
        window.MouseUp(new Point(300, 600), MouseButton.Left);
        take("trim-marks", 0.6, () => TrimEditing.Set(null));
        if (player.Current is { } now) player.SetTrim(now, SongTrim.None);
    }
}
