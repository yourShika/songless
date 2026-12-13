using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Songless.Mobile.PlayerViews;

namespace Songless.Mobile.App;

/// <summary>Keep Screen On: while music plays, the screen stays on for the chosen minutes after the last touch, then Android
/// dims it and turns it off after its own time. With Now Playing open it stays on, the listener is watching (ScreenKeeper.swift).
/// Apart from that, shown lyrics keep it on, and Auto Mode when wanted.</summary>
public sealed class ScreenKeeper
{
    public const int Always = -1;
    public static readonly int[] Choices = [0, 5, 10, 15, 30, 60, Always];
    /// <summary>A song change or a short stop isn't the music ending.</summary>
    private static readonly TimeSpan PauseGrace = TimeSpan.FromSeconds(30);

    private readonly AppModel _model;
    private readonly DispatcherTimer _again;
    private DateTime _touched = DateTime.UtcNow, _played = DateTime.MinValue;
    private bool _on;

    public ScreenKeeper(AppModel model)
    {
        _model = model;
        _again = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => Update());
        _again.Stop();
        model.Player.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(OpenMusic.Core.PlayerController.IsPlaying)) Update(); };
    }

    /// <summary>Notes each touch without taking it.</summary>
    public void Watch(Shell shell) => shell.AddHandler(InputElement.PointerPressedEvent, (_, _) =>
    {
        _touched = DateTime.UtcNow;
        if (!_on) Update();
    }, RoutingStrategies.Tunnel, handledEventsToo: true);

    /// <summary>The setting, the music or Now Playing changed.</summary>
    public void Update()
    {
        _again.Stop();
        var (now, minutes) = (DateTime.UtcNow, _model.Auto.IsShown && _model.Settings.AutoModeKeepsScreenOn ? Always : _model.Settings.KeepScreenOnMinutes);
        if (_model.Player.IsPlaying) _played = now;
        var player = Shell.Current?.NowPlaying;
        var on = player is { IsShown: true } && (player.Mode == PlayerMode.Lyrics || player.IsSideways) && _model.Settings.KeepScreenOnWithLyrics;
        if (!on && minutes != 0 && now - _played < PauseGrace)
        {
            var left = minutes < 0 || player is { IsShown: true } ? TimeSpan.MaxValue : _touched.AddMinutes(minutes) - now;
            on = left > TimeSpan.Zero;
            // Looked at again when the minutes are over, or the music has been quiet for long enough.
            var next = _model.Player.IsPlaying ? left : _played + PauseGrace - now < left ? _played + PauseGrace - now : left;
            if (on && next < TimeSpan.MaxValue) { _again.Interval = next + TimeSpan.FromSeconds(1); _again.Start(); }
        }
        if (on == _on) return;
        _on = on;
        Platform.Current.KeepScreenOn(on);
    }
}
