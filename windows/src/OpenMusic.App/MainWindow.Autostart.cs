using OpenMusic.App.Services;
using Microsoft.UI.Windowing;

namespace OpenMusic.App;

/// <summary>Started with Windows: the window is made but stays in the notification area until it's asked for.</summary>
public sealed partial class MainWindow
{
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _trayWait;
    /// <summary>It was maximized last time: done when it first shows (maximizing shows a window).</summary>
    private bool _maximizeOnShow;
    private TaskCompletionSource? _firstShow;

    /// <summary>Done once the window is there to be seen; at once unless it started hidden. Its pages load then: at
    /// sign-in there may be no network yet, and the window may not be opened for hours.</summary>
    public Task Seen => _firstShow?.Task ?? Task.CompletedTask;

    /// <summary>At sign-in the taskbar can come after Songless: the icon is tried again until it's there. A window that
    /// can't have one shows instead, so Songless never runs without anything to open it with.</summary>
    public void StartHidden()
    {
        _hiddenToTray = true;
        _firstShow = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        WindowSight.Look();
        UpdateTray();
        if (_tray?.IsShown == true) return;
        var tries = 0;
        _trayWait = App.Services.Dispatcher.CreateTimer();
        _trayWait.Interval = TimeSpan.FromSeconds(2);
        _trayWait.Tick += (timer, _) =>
        {
            if (_hiddenToTray) UpdateTray();
            if (_tray?.IsShown != true && _hiddenToTray && ++tries < 30) return;
            timer.Stop();
            if (_tray?.IsShown == true || !_hiddenToTray) return;
            Log.Info("autostart: no notification area; the window shows");
            BringToFront();
        };
        _trayWait.Start();
    }

    /// <summary>A launch by hand, or Songless was opened while it was still starting with Windows.</summary>
    public void StartShown()
    {
        Activate();
        MaximizeIfWaiting();
    }

    private void MaximizeIfWaiting()
    {
        if (!_maximizeOnShow) return;
        _maximizeOnShow = false;
        if (AppWindow.Presenter is OverlappedPresenter presenter) presenter.Maximize();
    }

    /// <summary>Settings › Go On Playing: once the song can load (the network may take a moment after sign-in), unless
    /// the listener did something first, locked the PC (and music stops then) or listens on another device.</summary>
    public static async Task ResumeAfterAutostartAsync()
    {
        var player = App.Services.Player;
        if (player.Current is not { } track) return;
        var position = player.CurrentTime;
        for (var waited = 0; waited < 120 && !DownloadCenter.Shared.IsOnline && DownloadCenter.Shared.Store.PlayableFile(track) is null; waited++)
            await Task.Delay(TimeSpan.FromSeconds(1));
        // Whether another device plays by now: the hub gets a few seconds to say so.
        var hub = App.Services.Hub;
        for (var waited = 0; waited < 20 && hub.IsPaired && !hub.IsConnected; waited++) await Task.Delay(250);
        if (player.IsPlaying || player.Current?.Id != track.Id || player.CurrentTime != position) return;
        if (LockWatcher.Current?.KeepsQuiet == true)
        {
            Log.Info("autostart: the PC is locked, stays paused");
            return;
        }
        if (hub.ActiveRemote is { } remote && hub.StateOf(remote.Id)?.IsPlaying == true)
        {
            Log.Info("autostart: another device plays, stays paused");
            return;
        }
        Log.Info("autostart: goes on playing");
        player.Resume();
    }
}
