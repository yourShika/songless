using OpenMusic.App.Interop;
using OpenMusic.App.Services;
using OpenMusic.Core;
using OpenMusic.Core.Support;
using Microsoft.UI.Windowing;

namespace OpenMusic.App;

/// <summary>
/// The main window's place in Windows beyond itself: the tray icon (Close to Tray, Minimize to Tray), song
/// notifications, system-wide hotkeys and the taskbar jump list. Only the tray icon exists in demo runs (it goes with
/// the process); nothing here runs for snapshots, and isolated runs register nothing with Windows.
/// </summary>
public sealed partial class MainWindow
{
    private TrayIcon? _tray;
    private bool _quitting;
    private bool _hiddenToTray;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _jumpListTimer;

    /// <summary>Hotkeys, notifications and the jump list touch Windows beyond this process: live runs only.</summary>
    private static bool RegistersWithWindows => !AppPaths.Isolated && !App.Services.Options.IsDemo;

    private void StartShellFeatures()
    {
        var services = App.Services;
        // Downloaded songs play from disk (every run: a demo's downloads stay in its own folder).
        DownloadCenter.Start(services);
        OwnAccord.Start(services);
        // Lyrics that couldn't be loaded offline come by themselves once the connection is back.
        DownloadCenter.Shared.OnlineChanged += () =>
        {
            if (DownloadCenter.Shared.IsOnline) services.PlayerViewModel.RetryLyrics();
        };
        // New songs of the playlists kept downloaded.
        Activated += (_, e) =>
        {
            if (e.WindowActivationState != Microsoft.UI.Xaml.WindowActivationState.Deactivated && Seen.IsCompleted) DownloadCenter.Shared.CameToFront();
        };
        if (services.Options.IsSnapshot) return;
        _tray = new TrayIcon(Hwnd, _hook, Path.Combine(AppContext.BaseDirectory, "Assets", "Songless.ico"))
        {
            Menu = TrayMenu,
        };
        _tray.Activated += () => services.Dispatcher.TryEnqueue(BringToFront);
        services.Settings.Changed += UpdateTray;
        services.Player.AddChangeHandler(change =>
        {
            if (change is PlayerChange.Track) UpdateTray();
        });
        // Lyrics in Media Controls: the sung line under the song in the icon's tooltip.
        services.LiveLyrics.Changed += UpdateTray;
        UpdateTray();

        AppWindow.Closing += (_, e) =>
        {
            if (_quitting || !services.Settings.Values.CloseToTray) return;
            e.Cancel = true;
            HideToTray();
        };
        AppWindow.Changed += (_, e) =>
        {
            if (!e.DidPresenterChange && !e.DidVisibilityChange && !e.DidSizeChange) return;
            WindowSight.Look();
            if (!e.DidPresenterChange && !e.DidVisibilityChange) return;
            if (services.Settings.Values.MinimizeToTray && AppWindow.IsVisible
                && AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized })
                services.Dispatcher.TryEnqueue(HideToTray);
        };
        Closed += (_, _) =>
        {
            GlobalHotkeys.Current?.UnregisterAll();
            _tray?.Dispose();
            _tray = null;
        };

        // Before the hotkeys: the hook goes by the last listener's answer.
        var locks = new LockWatcher(Hwnd, _hook, services, RegistersWithWindows);
        Closed += (_, _) => locks.Dispose();
        _hook.Message += (msg, wParam, _) =>
        {
            const uint WM_POWERBROADCAST = 0x0218;
            const int PBT_APMRESUMEAUTOMATIC = 0x0012;
            if (msg == WM_POWERBROADCAST && (int)wParam == PBT_APMRESUMEAUTOMATIC) services.Dispatcher.TryEnqueue(services.Hub.Woke);
            return false;
        };
        _ = new GlobalHotkeys(Hwnd, _hook, services.Settings, RegistersWithWindows);
        _ = new SongOverlayHost(services.Player, services.Settings);
        WindowSight.Start(this, Hwnd, IsInBackground);
        GameMode.Start(services.Player, services.Settings);
        _ = new SongNotifier(services.Player, services.Settings, IsInBackground, RegistersWithWindows);
        if (RegistersWithWindows)
        {
            UpdateJumpList();
            services.Mixes.Changed += ScheduleJumpList;
        }
    }

    /// <summary>A warning while the window is hidden or minimized (a tray command that found nothing to play): the tray
    /// icon says it, as the window can't be seen. Never in a demo, isolated or self-test run (it would show on the real
    /// desktop). False when it wasn't said there.</summary>
    internal bool TellFromTray(string text)
    {
        if (_tray is not { IsShown: true } tray || !IsInBackground() || !RegistersWithWindows || AppOptions.Silent) return false;
        tray.Tell(ProductInfo.Name, text);
        return true;
    }

    /// <summary>Minimized or hidden in the tray: where a song notification helps.</summary>
    private bool IsInBackground() =>
        !AppWindow.IsVisible || AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized };

    private string TrayTip()
    {
        var player = App.Services.Player;
        if (player.Current is not { } t) return ProductInfo.Name;
        var song = t.ArtistLine.Length > 0 ? $"{t.DisplayTitle} – {t.ArtistLine}" : t.DisplayTitle;
        return TrayIcon.Tip(App.Services.LiveLyrics.Line is { } line ? $"{song}\n♪ {line}" : song);
    }

    /// <summary>The icon is there while either tray setting is on, or while the window is hidden in it.</summary>
    private void UpdateTray()
    {
        if (_tray is null) return;
        var values = App.Services.Settings.Values;
        if (values.CloseToTray || values.MinimizeToTray || values.TrayAlways || _hiddenToTray) _tray.Show(TrayTip());
        else _tray.Hide();
    }

    private IReadOnlyList<TrayIcon.MenuEntry> TrayMenu()
    {
        var player = App.Services.Player;
        var hasTrack = player.Current is not null || Transport.IsRemote;
        var playing = Transport.IsRemote ? Transport.RemotePlays : player.IsPlaying;
        return
        [
            new(playing ? Strings.T("Pause") : Strings.T("Play"), Transport.TogglePlayPause, hasTrack),
            new(Strings.T("Next"), Transport.Next, hasTrack),
            new(Strings.T("Previous"), Transport.Previous, hasTrack),
            TrayIcon.MenuEntry.Line,
            .. TrayPlayEntries(),
            SleepTimerMenu.TrayEntry(),
            TrayIcon.MenuEntry.Line,
            new(Strings.F("Show {0}", ProductInfo.Name), BringToFront),
            new(Strings.F("Quit {0}", ProductInfo.Name), Quit),
        ];
    }

    /// <summary>What the icon's menu starts without the window, like a widget (iOS and Android Home widgets): Your Mix,
    /// Liked Songs, and the songs heard last.</summary>
    private static IEnumerable<TrayIcon.MenuEntry> TrayPlayEntries()
    {
        var services = App.Services;
        void Run(SonglessCommand command) => ShellPage.Current?.RunCommand(command);
        if (services.Suggestions.Mix is not null) yield return new(Strings.T("Your Mix"), () => Run(new SonglessCommand.YourMix(false)));
        yield return new(Strings.T("Liked Songs"), () => Run(new SonglessCommand.Liked(false)));
        var played = services.Player.RecentlyPlayed;
        var recent = OpenMusic.Core.Library.HeardOnce.Rows([.. played.Select(p => p.Track)], services.MainService.Main).Take(8).Select(r => played[r.Shown].Track).ToList();
        if (recent.Count == 0) yield break;
        var context = new PlaybackContext(PlaybackContextKind.Library, Strings.T("Recently Played"));
        yield return new(Strings.T("Recently Played"), () => { }, Children:
            [.. recent.Select((track, i) => new TrayIcon.MenuEntry(TrayIcon.MenuText(track.ArtistLine.Length > 0 ? $"{track.DisplayTitle} – {track.ArtistLine}" : track.DisplayTitle),
                () => services.Player.Play(recent, startAt: i, context: context)))]);
    }

    /// <summary>For the self-test: whether the icon is there, its tooltip and its menu, submenus in brackets.</summary>
    internal string DescribeTray()
    {
        static string Menu(IEnumerable<TrayIcon.MenuEntry> entries) => string.Join(" | ", entries.Select(e =>
            e.Separator ? "—" : e.Children is { } c ? $"{e.Text} [{Menu(c)}]" : e.Enabled ? e.Text : $"({e.Text})"));
        return _tray is null ? "none" : $"{(_tray.IsShown ? "shown" : "hidden")}, tip \"{TrayTip().Replace("\n", " / ")}\", menu {Menu(TrayMenu())}";
    }

    /// <summary>For the self-test: runs the first menu entry (submenus too) whose text has <paramref name="words"/>.</summary>
    internal bool PickTrayEntry(string words)
    {
        static TrayIcon.MenuEntry? Find(IEnumerable<TrayIcon.MenuEntry> entries, string words)
        {
            foreach (var e in entries)
            {
                if (e.Children is { } c) { if (Find(c, words) is { } inner) return inner; }
                else if (!e.Separator && e.Text.Contains(words, StringComparison.OrdinalIgnoreCase)) return e;
            }
            return null;
        }
        if (Find(TrayMenu(), words) is not { } entry) return false;
        entry.Run();
        return true;
    }

    /// <summary>Hides the window to the tray; the music keeps playing.</summary>
    public void HideToTray()
    {
        if (_tray is null) return;
        _hiddenToTray = true;
        _tray.Show(TrayTip());
        if (_tray.IsShown) AppWindow.Hide();
    }

    /// <summary>Brings a window hidden in the tray back (restored, not minimized).</summary>
    private void ShowFromTray()
    {
        if (!_hiddenToTray && AppWindow.IsVisible) return;
        _hiddenToTray = false;
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } p) p.Restore();
        AppWindow.Show();
        MaximizeIfWaiting();
        _firstShow?.TrySetResult();
        UpdateTray();
    }

    /// <summary>Quits even when closing would hide to the tray.</summary>
    public void Quit()
    {
        _quitting = true;
        if (!AppWindow.IsVisible) AppWindow.Show();
        Close();
    }

    private void ScheduleJumpList()
    {
        if (_jumpListTimer is null)
        {
            _jumpListTimer = App.Services.Dispatcher.CreateTimer();
            _jumpListTimer.Interval = TimeSpan.FromSeconds(2);
            _jumpListTimer.IsRepeating = false;
            _jumpListTimer.Tick += (_, _) => UpdateJumpList();
        }
        _jumpListTimer.Stop();
        _jumpListTimer.Start();
    }

    /// <summary>Your Mix, Play/Pause, Next, Previous and Search, then the five newest Songless playlists.</summary>
    private static void UpdateJumpList()
    {
        var tasks = new List<JumpList.Entry>
        {
            new(Strings.T("Your Mix"), new JumpCommand(JumpCommandKind.YourMix)),
            new(Strings.T("Play or Pause"), new JumpCommand(JumpCommandKind.PlayPause)),
            new(Strings.T("Next Song"), new JumpCommand(JumpCommandKind.Next)),
            new(Strings.T("Previous Song"), new JumpCommand(JumpCommandKind.Previous)),
            new(Strings.T("Search"), new JumpCommand(JumpCommandKind.Search)),
        };
        var mixes = App.Services.Mixes.Sorted.Take(5)
            .Select(m => new JumpList.Entry(m.Title, new JumpCommand(JumpCommandKind.OpenMix, m.Id), Strings.F("{0} songs", m.Tracks.Count)))
            .ToList();
        var title = Strings.T("Playlists");
        // The shell's list objects want a single-threaded apartment of their own.
        var thread = new Thread(() => JumpList.Set(tasks, title, mixes)) { IsBackground = true, Name = "Jump list" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }
}
