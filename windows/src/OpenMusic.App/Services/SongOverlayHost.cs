using OpenMusic.App.Interop;
using OpenMusic.Core;
using OpenMusic.Core.Support;

namespace OpenMusic.App.Services;

/// <summary>Shows the song over other apps when it changes (Settings › General › Overlay, off by default), and when the
/// What's Playing hotkey is pressed. Its window is made the first time it's needed.</summary>
internal sealed class SongOverlayHost
{
    public static SongOverlayHost? Current { get; private set; }

    private readonly PlayerController _player;
    private readonly AppSettings _settings;
    private SongOverlayWindow? _window;
    private string? _shownId;

    public SongOverlayHost(PlayerController player, AppSettings settings)
    {
        _player = player;
        _settings = settings;
        Current = this;
        player.AddChangeHandler(change =>
        {
            if (change is PlayerChange.Track or PlayerChange.State) SongChanged();
        });
    }

    private void SongChanged()
    {
        if (_player.Current is not { } track || !_player.IsPlaying || track.Id == _shownId) return;
        _shownId = track.Id;
        var values = _settings.Values;
        if (!values.SongOverlay) return;
        var front = Desktop.Front();
        if (!SongOverlay.ShowsAtSongChange(values.SongOverlay, values.SongOverlayEverywhere, front?.Info,
                Desktop.NotificationState() == FullscreenApps.ExclusiveState, TargetScreen(front).Bounds)) return;
        Show();
    }

    /// <summary>What's playing now, here or on the device the bar controls, wherever the listener is.</summary>
    public void Show()
    {
        if (Transport.Remote is { State.Track: { } remote } r)
            Show(TitleNoise.Display(remote.Title), string.Join(", ", remote.Artists.Select(a => a.Name)), Strings.F("Playing on {0}", r.Device.Name),
                Uri.TryCreate(remote.ArtworkUrl, UriKind.Absolute, out var art) ? art : null);
        else if (_player.Current is { } track)
            Show(track.DisplayTitle, track.ArtistLine, _player.IsPlaying ? track.Album?.Title ?? "" : Strings.T("Paused"), track.Artwork?.Url(200));
        else Show(ProductInfo.Name, Strings.T("Nothing is playing"), "", null);
    }

    private void Show(string title, string artist, string more, Uri? artwork)
    {
        var (area, scale) = Area();
        Window().Show(title, artist, more, artwork, area, scale, _settings.Values.SongOverlayPosition, TimeSpan.FromSeconds(SongOverlay.Seconds(_settings.Values.SongOverlaySeconds)));
    }

    private SongOverlayWindow Window()
    {
        if (_window is null)
        {
            _window = new SongOverlayWindow();
            _window.Closed += (_, _) => _window = null;
        }
        return _window;
    }

    /// <summary>The target screen's area, without the taskbar's place while that can be seen.</summary>
    private (ScreenRect Area, double Scale) Area()
    {
        var front = Desktop.Front();
        var screen = TargetScreen(front);
        var filled = front is { Info: { FillsScreen: true } info } && info.Monitor == screen.Bounds;
        return (filled ? screen.Bounds : screen.WorkArea, screen.Scale);
    }

    /// <summary>The screen picked in Settings, or the one the app in front is on.</summary>
    private Desktop.Screen TargetScreen((IntPtr Handle, FrontWindow Info)? front)
    {
        var screens = Desktop.Screens();
        var picked = _settings.Values.SongOverlayScreen switch
        {
            "" => null,
            "primary" => screens.FirstOrDefault(s => s.Primary),
            var name => screens.FirstOrDefault(s => s.Name == name), // not connected now: as if none was picked
        };
        return picked ?? (front is { } f ? Desktop.MonitorOf(f.Handle) : screens.FirstOrDefault(s => s.Primary) ?? Desktop.MonitorOf(App.MainWindow!.Hwnd));
    }

    /// <summary>Goes with the main window: a window left would keep the app running.</summary>
    public void Close() => _window?.Close();

#if DEBUG
    /// <summary>Debug self-test: shown far off every screen, so nobody's game is disturbed; returns the window's handle.</summary>
    internal async Task<(IntPtr Handle, Microsoft.UI.Xaml.FrameworkElement Card)> ShowOffScreenAsync()
    {
        var track = _player.Current!;
        var window = Window();
        window.Show(track.DisplayTitle, track.ArtistLine, track.Album?.Title ?? "", track.Artwork?.Url(200), new ScreenRect(-31000, -31000, -29000, -29500), 1,
            _settings.Values.SongOverlayPosition, TimeSpan.FromSeconds(4));
        await Task.Delay(900);
        return (window.Handle, (Microsoft.UI.Xaml.FrameworkElement)window.Content);
    }

    internal (ScreenRect Area, double Scale) TestArea() => Area();
#endif
}
