using System.ComponentModel;
using OpenMusic.Core;
using Microsoft.UI.Windowing;

namespace OpenMusic.App.Services;

/// <summary>
/// Keep Screen On (iOS ScreenKeeper.swift, Settings › Now Playing): while Now Playing or full-screen lyrics is open and
/// music plays, the display stays awake (<see cref="Windows.System.Display.DisplayRequest"/>); the listener is watching
/// the lyrics or the Canvas without touching anything. A song change or a short buffer isn't the music stopping: the
/// request stays 30 seconds after playback stops. Event-driven, no polling.
/// </summary>
public static class ScreenKeeper
{
    public static readonly TimeSpan PauseGrace = TimeSpan.FromSeconds(30);
    private static AppServices? _services;
    private static Windows.System.Display.DisplayRequest? _request;
    private static bool _active;
    private static Microsoft.UI.Dispatching.DispatcherQueueTimer? _release;

    public static bool IsActive => _active;

    public static void Start(AppServices services)
    {
        _services = services;
        services.Player.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(PlayerController.IsPlaying) or nameof(PlayerController.State)) Update();
        };
        services.Settings.Changed += Update;
        if (App.MainWindow is { } window) window.AppWindow.Changed += (_, e) => { if (e.DidPresenterChange || e.DidSizeChange) Update(); };
    }

    /// <summary>Called when playback, the setting, Now Playing or full-screen lyrics changes.</summary>
    public static void Update()
    {
        if (_services is not { } services) return;
        var shell = ShellPage.Current;
        var watching = shell is not null && (shell.IsNowPlayingOpen || shell.IsFullscreenLyricsOpen)
            && App.MainWindow?.AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Minimized };
        var on = services.Settings.Values.KeepScreenOnMinutes != 0;
        var playing = services.Player.IsPlaying;
        if (on && watching && playing)
        {
            _release?.Stop();
            Set(true);
        }
        else if (_active && on && watching)
        {
            // Stopped playing while watching: wait a little, the next song is usually just loading.
            if (_release is null)
            {
                _release = services.Dispatcher.CreateTimer();
                _release.IsRepeating = false;
                _release.Interval = PauseGrace;
                _release.Tick += (_, _) => Set(false);
            }
            if (!_release.IsRunning) _release.Start();
        }
        else
        {
            _release?.Stop();
            Set(false);
        }
    }

    private static void Set(bool wanted)
    {
        if (wanted == _active) return;
        try
        {
            _request ??= new Windows.System.Display.DisplayRequest();
            if (wanted) _request.RequestActive();
            else _request.RequestRelease();
            _active = wanted;
            Log.Info(wanted ? "screen: keeping the display on (Now Playing open, music playing)" : "screen: back to the power settings");
        }
        catch (Exception e)
        {
            Log.Info($"screen: couldn't {(wanted ? "keep the display on" : "release the display")} ({e.GetType().Name})");
        }
    }
}
