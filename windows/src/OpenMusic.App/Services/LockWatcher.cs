using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;
using OpenMusic.App.Controls;
using OpenMusic.App.Interop;
using OpenMusic.Core;
using OpenMusic.Core.Support;
using H = Songless.Hub.Protocol;

namespace OpenMusic.App.Services;

/// <summary>
/// Locking and unlocking this PC (Settings › Devices, off by default): pauses the music, offers it to the other devices
/// or moves it to one of them, and brings it back at the next unlock (the decisions: <see cref="LockHandover"/>).
/// Windows tells the main window about its session only while one of the two settings is on.
/// </summary>
internal sealed class LockWatcher
{
    private const uint WM_WTSSESSION_CHANGE = 0x02B1;
    private const int WTS_SESSION_LOCK = 7;
    private const int WTS_SESSION_UNLOCK = 8;

    private readonly IntPtr _hwnd;
    private readonly AppServices _services;
    private readonly bool _allowed;
    private readonly LockHandover _handover = new();
    private readonly DispatcherQueueTimer _retry;
    private bool _registered;
    private int _tries;
    private bool _locked;
    /// <summary>The unlock that waits for the hub; locking again ends it.</summary>
    private CancellationTokenSource? _deciding;

    public static LockWatcher? Current { get; private set; }

    public LockWatcher(IntPtr hwnd, WindowHook hook, AppServices services, bool allowed)
    {
        Current = this;
        _hwnd = hwnd;
        _services = services;
        _allowed = allowed;
        _retry = services.Dispatcher.CreateTimer();
        _retry.Interval = TimeSpan.FromSeconds(10);
        _retry.IsRepeating = false;
        _retry.Tick += (_, _) => Register();
        hook.Message += (msg, wParam, _) =>
        {
            if (msg != WM_WTSSESSION_CHANGE) return false;
            // After the message: locking isn't held up by what happens here.
            if ((int)wParam == WTS_SESSION_LOCK) services.Dispatcher.TryEnqueue(Locked);
            else if ((int)wParam == WTS_SESSION_UNLOCK) services.Dispatcher.TryEnqueue(Unlocked);
            return false;
        };
        services.Settings.Changed += Register;
        services.Player.AddChangeHandler(change =>
        {
            if (change is PlayerChange.State && services.Player.IsPlaying) PlaysAgain();
        });
        services.Hub.Changed += () =>
        {
            if (!_locked || !HubIsThere || services.Hub.ActiveRemote is not { } device || services.Hub.StateOf(device.Id)?.IsPlaying != true) return;
            _handover.PlaysOn(device.Id);
            services.Hub.OffersPlayback = false;
        };
        Register();
    }

    /// <summary>Without a connection the hub's last picture may be hours old.</summary>
    private bool HubIsThere =>
#if DEBUG
        _services.Hub.TestRemote is not null ||
#endif
        _services.Hub.IsConnected;

    private LockAction OnLock => LockHandover.ParseLock(_services.Settings.Values.WhenLocked);
    private UnlockAction OnUnlock => LockHandover.ParseUnlock(_services.Settings.Values.WhenUnlocked);

    /// <summary>The PC is locked, and the music is to stop then.</summary>
    public bool KeepsQuiet => _locked && OnLock != LockAction.Keep;

    /// <summary>Asks Windows for the session's messages while a setting needs them.</summary>
    private void Register()
    {
        var wanted = _allowed && (OnLock != LockAction.Keep || OnUnlock != UnlockAction.Nothing);
        if (wanted == _registered) return;
        if (!wanted)
        {
            WTSUnRegisterSessionNotification(_hwnd);
            _registered = false;
            return;
        }
        _registered = WTSRegisterSessionNotification(_hwnd, 0);
        if (_registered) Log.Info("lock: watching the session");
        // Right after signing in, Windows' session service may not answer yet.
        else if (++_tries < 12) _retry.Start();
        else Log.Error($"lock: Windows doesn't tell about locking ({Marshal.GetLastWin32Error()})");
    }

    public void Dispose()
    {
        _retry.Stop();
        if (_registered) WTSUnRegisterSessionNotification(_hwnd);
        _registered = false;
    }

    private void PlaysAgain()
    {
        _handover.PlaysAgain();
        _services.Hub.OffersPlayback = false;
    }

    /// <summary>The PC was locked (also the self-test's "lock").</summary>
    internal async void Locked()
    {
        var (player, hub) = (_services.Player, _services.Hub);
        _locked = true;
        _deciding?.Cancel();
        // Silent here only: the others play on.
        if (OnLock != LockAction.Keep) _services.Sync.Leave();
        var target = OnLock == LockAction.Move ? hub.OtherDevices.FirstOrDefault(d => d.Id == _services.Settings.Values.WhenLockedDevice) : null;
        var step = _handover.Locked(OnLock, player.IsPlaying, target is { Online: true } && hub.IsConnected && hub.DeviceId is not null);
        Log.Info($"lock: locked, {step}");
        if (step == LockHandover.Step.Move)
        {
            var ok = await hub.TransferAsync(hub.DeviceId!, target!.Id);
            step = _handover.Moved(ok, player.IsPlaying, target.Id);
            Log.Info($"lock: moving the music {(ok ? "worked" : $"failed, {step}")}");
            // Unlocked while the other device took its time: nothing to pause any more.
            if (!_locked) return;
        }
        if (step is not (LockHandover.Step.Pause or LockHandover.Step.PauseAndOffer)) return;
        player.Pause();
        hub.OffersPlayback = step == LockHandover.Step.PauseAndOffer;
    }

    /// <summary>The PC was unlocked (also the self-test's "unlock").</summary>
    internal async void Unlocked()
    {
        if (!_locked && OnUnlock == UnlockAction.Nothing) return;
        var (player, hub) = (_services.Player, _services.Hub);
        _locked = false;
        hub.OffersPlayback = false;
        // Locked again meanwhile: the next unlock decides.
        if (await HubSettlesAsync() is not { } known) return;
        var remote = known ? hub.ActiveRemote ?? hub.DeviceWithSong(_handover.TakenBy) : null;
        var step = _handover.Unlocked(OnUnlock, player.IsPlaying, player.Current is not null, remote is null ? null : hub.StateOf(remote.Id)?.IsPlaying == true);
        Log.Info($"lock: unlocked, {step}");
        switch (step)
        {
            case LockHandover.Step.Resume:
                player.Resume();
                break;
            case LockHandover.Step.TakeBack:
                _ = TakeAsync(remote!);
                break;
            case LockHandover.Step.AskResume when player.Current is { } track:
                Ask(Strings.F("Paused when this PC was locked: {0}", track.DisplayTitle), () =>
                {
                    if (!player.IsPlaying) player.Resume();
                });
                break;
            case LockHandover.Step.AskTakeBack:
                Ask(hub.StateOf(remote!.Id)?.IsPlaying == true ? Strings.F("Playing on {0}", remote.Name) : Strings.F("Paused on {0}", remote.Name), () => _ = TakeAsync(remote));
                break;
        }
    }

    /// <summary>Waits until the hub's picture is current and the device that took the music is back, as long as that
    /// matters (<see cref="LockHandover.Waits"/>). False: the hub can't say; null: the PC was locked again.</summary>
    private async Task<bool?> HubSettlesAsync()
    {
        _deciding?.Cancel();
        if (OnUnlock == UnlockAction.Nothing) return false;
        var deciding = _deciding = new CancellationTokenSource();
        var hub = _services.Hub;
        var check = hub.EnsureConnectedAsync(deciding.Token);
        var since = Stopwatch.StartNew();
        TimeSpan? vanished = null;
        bool MayComeBack()
        {
            if (!HubIsThere || hub.ActiveRemote is not null || _handover.TakenBy is not { } device) return false;
            if (hub.MayComeBack(device)) vanished = since.Elapsed;
            // Back on the hub, it says a moment later what it plays.
            return since.Elapsed - vanished < TimeSpan.FromSeconds(1);
        }
        try
        {
            while (_handover.Waits(OnUnlock, _services.Player.IsPlaying, !check.IsCompleted || check.Result && !HubIsThere, MayComeBack(), since.Elapsed))
                await Task.Delay(100, deciding.Token);
            return check is { IsCompleted: true, Result: true } && HubIsThere;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        finally
        {
            deciding.Cancel();
        }
    }

    private async Task TakeAsync(H.DeviceView device)
    {
        var hub = _services.Hub;
        if (hub.DeviceId is not { } me || _services.Player.IsPlaying) return;
        if (!await hub.TransferAsync(device.Id, me)) ShellPage.Current.ShowNotice(hub.LastProblem ?? Strings.T("Not connected to your hub."), InfoBarSeverity.Warning);
    }

    /// <summary>A notice in the window, and a Windows notification when the window isn't in front.</summary>
    private void Ask(string text, Action run)
    {
        var label = DevicesView.ContinueHereLabel;
        ShellPage.Current.ShowNotice(text, InfoBarSeverity.Informational, label, run);
        if (GetForegroundWindow() != _hwnd) SongNotifier.Current?.Ask(text, label, run);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSRegisterSessionNotification(IntPtr hwnd, int flags);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSUnRegisterSessionNotification(IntPtr hwnd);
}
