using OpenMusic.App.Services;
using OpenMusic.Core;
using OpenMusic.App.ViewModels;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using H = Songless.Hub.Protocol;

namespace OpenMusic.App.Controls;

/// <summary>
/// The bar as a remote: while another device (the iPhone) is the active one on the Songless Hub and this PC isn't
/// playing, the song and transport on the bar are that device's, like Spotify's "Listening on …". The buttons and the
/// scrubber send commands to it; a line under the song names the device.
/// </summary>
public sealed partial class NowPlayingBar
{
    private Grid? _remoteLeft;
    private StackPanel? _remoteCenter;
    private Image? _remoteArt;
    private TextBlock? _remoteTitle, _remoteArtist, _remoteDevice, _remotePosition, _remoteDuration;
    private FontIcon? _remoteDeviceIcon;
    private ContentPresenter? _remoteService;
    private Button? _remotePlay;
    private Slider? _remoteScrubber;
    private bool _remoteScrubbing, _remoteSetting;
    private string? _remoteArtUrl;
    private DispatcherQueueTimer? _remoteTick;

    /// <summary>The device the bar controls now; null when it shows this PC.</summary>
    public H.DeviceView? RemoteDevice { get; private set; }

    private void InitRemote()
    {
        App.Services.Hub.Changed += UpdateRemote;
        App.Services.Player.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(OpenMusic.Core.PlayerController.State) or nameof(OpenMusic.Core.PlayerController.Current)) UpdateRemote();
        };
        UpdateRemote();
    }

    private void UpdateRemote()
    {
        var hub = App.Services.Hub;
        var device = App.Services.Player.IsPlaying ? null : hub.ActiveRemote;
        var state = device is null ? null : hub.StateOf(device.Id);
        if (device is null || state?.Track is not { } track)
        {
            if (RemoteDevice is null) return;
            RemoteDevice = null;
            ((FrameworkElement)TrackButton.Parent).Visibility = Visibility.Visible;
            Center.Visibility = Visibility.Visible;
            _remoteLeft!.Visibility = Visibility.Collapsed;
            _remoteCenter!.Visibility = Visibility.Collapsed;
            _remoteTick?.Stop();
            ShellPage.Current?.ShowRemoteNowPlaying(false);
            ShowLocalOnly(true);
            ShowDevicesButton();
            ShowVolume();
            SyncVolume();
            return;
        }
        BuildRemote();
        RemoteDevice = device;
        ((FrameworkElement)TrackButton.Parent).Visibility = Visibility.Collapsed;
        Center.Visibility = Visibility.Collapsed;
        _remoteLeft!.Visibility = Visibility.Visible;
        _remoteCenter!.Visibility = Visibility.Visible;
        ShowLocalOnly(false);
        ShowDevicesButton();
        _remoteTitle!.Text = OpenMusic.Core.Support.TitleNoise.Display(track.Title);
        _remoteArtist!.Text = string.Join(", ", track.Artists.Select(a => a.Name));
        // Which service the song comes from, as for this PC's own song (HUB-13).
        var service = ProviderIdExtensions.Parse(track.Provider);
        _remoteService!.Content = service is { } id ? BrandMarks.For(id, 12) : null;
        _remoteService.Visibility = service is null ? Visibility.Collapsed : Visibility.Visible;
        ToolTipService.SetToolTip(_remoteService, service?.DisplayName());
        AutomationProperties.SetName(_remoteService, service?.DisplayName() ?? "");
        // Paused says so, as the large view and the lock screen do, and isn't tinted (HUB-5). Loading its next song it plays.
        var plays = hub.Plays(device.Id, state);
        _remoteDevice!.Text = plays ? Strings.F("Playing on {0}", device.Name) : Strings.F("Paused on {0}", device.Name);
        PaintRemoteDevice(plays);
        if (track.ArtworkUrl != _remoteArtUrl)
        {
            _remoteArtUrl = track.ArtworkUrl;
            _remoteArt!.Source = Uri.TryCreate(track.ArtworkUrl, UriKind.Absolute, out var art) ? new BitmapImage(art) { DecodePixelWidth = 112 } : null;
        }
        _remotePlay!.Content = plays ? "" : "";
        var label = plays ? Strings.T("Pause") : Strings.T("Play");
        AutomationProperties.SetName(_remotePlay, $"{label} · {device.Name}");
        ToolTipService.SetToolTip(_remotePlay, Shortcuts.Tip($"{label} · {device.Name}", "playpause"));
        // A shorter song pulls the thumb back to its end: nobody moved it, so the device isn't sent there (it skipped the song).
        _remoteSetting = true;
        _remoteScrubber!.Maximum = Math.Max(1, (track.DurationMs ?? 0) / 1000.0);
        _remoteSetting = false;
        TickRemote();
        ShowVolume();
        SyncVolume();
        // The time moves only once the song sounds.
        if (state.IsPlaying) _remoteTick!.Start();
        else _remoteTick!.Stop();
    }

    private void TickRemote()
    {
        if (RemoteDevice is not { } device || App.Services.Hub.StateOf(device.Id) is not { } state) return;
        var position = App.Services.Hub.LivePosition(state);
        _remotePosition!.Text = Format.Time(position);
        // As on this PC: the time left, counting down.
        _remoteDuration!.Text = state.Track?.DurationMs is { } ms ? Format.Remaining(position, ms / 1000.0) : "";
        if (_remoteScrubbing) return;
        _remoteSetting = true;
        _remoteScrubber!.Value = Math.Min(position, _remoteScrubber.Maximum);
        _remoteSetting = false;
    }

    private void BuildRemote()
    {
        if (_remoteLeft is not null) return;
        _remoteTick = DispatcherQueue.CreateTimer();
        _remoteTick.Interval = TimeSpan.FromSeconds(0.5);
        _remoteTick.Tick += (_, _) => TickRemote();

        // Left: the song and which device plays it.
        _remoteLeft = new Grid { ColumnSpacing = 12, Padding = new Thickness(4), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
        _remoteLeft.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
        _remoteLeft.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _remoteArt = new Image { Width = 56, Height = 56, Stretch = Stretch.UniformToFill };
        var artBox = new Grid { Width = 56, Height = 56, CornerRadius = new CornerRadius(6) }
            .Painted((box, brush) => box.Background = brush("CardBackgroundFillColorSecondaryBrush"));
        artBox.Children.Add(new FontIcon { Glyph = "", FontSize = 20 }.Colored("TextFillColorTertiaryBrush"));
        artBox.Children.Add(_remoteArt);
        _remoteLeft.Children.Add(artBox);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1 };
        _remoteTitle = new TextBlock { Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"], TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 };
        _remoteArtist = new TextBlock { Style = (Style)Application.Current.Resources["CardSubtitleTextStyle"], TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 };
        var deviceLine = new Grid { ColumnSpacing = 6 };
        deviceLine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        deviceLine.ColumnDefinitions.Add(new ColumnDefinition());
        _remoteDeviceIcon = new FontIcon { Glyph = "", FontSize = 12, Foreground = _tint };
        deviceLine.Children.Add(_remoteDeviceIcon);
        _remoteDevice = new TextBlock { FontSize = 12, Foreground = _tint, TextTrimming = TextTrimming.CharacterEllipsis };
        AutomationProperties.SetAutomationId(_remoteDevice, "RemoteDeviceLabel");
        Grid.SetColumn(_remoteDevice, 1);
        deviceLine.Children.Add(_remoteDevice);
        text.Children.Add(_remoteTitle);
        var artistLine = new Grid();
        artistLine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        artistLine.ColumnDefinitions.Add(new ColumnDefinition());
        _remoteService = new ContentPresenter { Width = 12, Height = 12, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        artistLine.Children.Add(_remoteService);
        Grid.SetColumn(_remoteArtist, 1);
        artistLine.Children.Add(_remoteArtist);
        text.Children.Add(artistLine);
        text.Children.Add(deviceLine);
        Grid.SetColumn(text, 1);
        _remoteLeft.Children.Add(text);
        // The song opens its Now Playing; the device line opens Devices.
        _remoteLeft.Tapped += (_, _) => ShellPage.Current.ShowRemoteNowPlaying(!ShellPage.Current.IsRemoteNowPlayingOpen);
        deviceLine.Tapped += (_, e) =>
        {
            e.Handled = true;
            ShowDevices();
        };
        BarRoot.Children.Add(_remoteLeft);

        // Center: the device's transport and position.
        _remoteCenter = new StackPanel { Width = Center.Width, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(_remoteCenter, 1);
        var transport = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Orientation = Orientation.Horizontal, Spacing = 6 };
        transport.Children.Add(RemoteButton("", Shortcuts.Tip(Strings.T("Previous"), "previous"), H.CommandKinds.Previous, "TransportButtonStyle"));
        _remotePlay = RemoteButton("", Strings.T("Play"), "", "PlayPauseButtonStyle");
        AutomationProperties.SetAutomationId(_remotePlay, "RemotePlayPause");
        transport.Children.Add(_remotePlay);
        transport.Children.Add(RemoteButton("", Shortcuts.Tip(Strings.T("Next"), "next"), H.CommandKinds.Next, "TransportButtonStyle"));
        _remoteCenter.Children.Add(transport);
        var row = new Grid { ColumnSpacing = 10, Margin = new Thickness(0, -2, 0, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
        _remotePosition = new TextBlock { Style = TimeStyle(), HorizontalAlignment = HorizontalAlignment.Right };
        _remoteScrubber = new Slider { Minimum = 0, StepFrequency = 1, VerticalAlignment = VerticalAlignment.Center, IsThumbToolTipEnabled = false };
        foreach (var key in TintKeys) _remoteScrubber.Resources[key] = _tint;
        AutomationProperties.SetName(_remoteScrubber, Strings.T("Position"));
        _remoteScrubber.AddHandler(PointerPressedEvent, new PointerEventHandler((_, _) => (_remoteScrubbing, _remoteScrubbed) = (true, RemoteSong())), true);
        _remoteScrubber.AddHandler(PointerReleasedEvent, new PointerEventHandler((_, _) => EndRemoteScrub()), true);
        _remoteScrubber.AddHandler(PointerCaptureLostEvent, new PointerEventHandler((_, _) => EndRemoteScrub()), true);
        _remoteScrubber.ValueChanged += (_, e) =>
        {
            if (_remoteSetting || _remoteScrubbing) return;
            // Keyboard steps seek at once.
            if (RemoteDevice is { } d) _ = App.Services.Hub.RemoteAsync(d.Id, H.CommandKinds.Seek, positionMs: (long)(e.NewValue * 1000));
        };
        _remoteDuration = new TextBlock { Style = TimeStyle() };
        Grid.SetColumn(_remoteScrubber, 1);
        Grid.SetColumn(_remoteDuration, 2);
        row.Children.Add(_remotePosition);
        row.Children.Add(_remoteScrubber);
        row.Children.Add(_remoteDuration);
        _remoteCenter.Children.Add(row);
        BarRoot.Children.Add(_remoteCenter);
    }

    /// <summary>The device line in the accent while the device plays, in the secondary text color while it's paused.</summary>
    private void PaintRemoteDevice(bool playing)
    {
        if (_remoteDevice is null || _remoteDeviceIcon is null) return;
        if (playing)
        {
            _remoteDevice.Foreground = _remoteDeviceIcon.Foreground = _tint;
            return;
        }
        _remoteDevice.Foreground = _remoteDeviceIcon.Foreground = Appearance.ThemeBrush("TextFillColorSecondaryBrush", _remoteDevice.ActualTheme);
    }

    /// <summary>Volume and Mute for a device that can't be turned up or down from here (an iPhone refuses it, as the iPhone
    /// and Android apps know: they leave the slider out for it too) are hidden instead of doing nothing (HUB-4).</summary>
    private bool RemoteHasVolume => RemoteDevice is not { } device || App.Services.Hub.StateOf(device.Id) is not { } state || Transport.HasVolume(device, state);

    /// <summary>Lyrics, Playing Next, the sleep timer, the mini player and the heart are about this PC's song: hidden while
    /// the bar is a remote. Volume and Devices stay (they control the remote device, or pick another).</summary>
    private void ShowLocalOnly(bool show)
    {
        var visibility = show ? Visibility.Visible : Visibility.Collapsed;
        LyricsButton.Visibility = visibility;
        QueueButton.Visibility = visibility;
        SleepButton.Visibility = visibility;
        MiniButton.Visibility = visibility;
    }

    private Style TimeStyle() => (Style)(Resources.TryGetValue("TimeTextStyle", out var local) ? local : Application.Current.Resources["TimeTextStyle"]);

    /// <summary>The song the thumb was taken in.</summary>
    private string? _remoteScrubbed;

    private string? RemoteSong() => RemoteDevice is { } d && App.Services.Hub.StateOf(d.Id)?.Track is { } song ? $"{d.Id} {HubTracks.Key(song)}" : null;

    private void EndRemoteScrub()
    {
        if (!_remoteScrubbing) return;
        _remoteScrubbing = false;
        // Another song came while the thumb was held: the place was one in the last song.
        if (_remoteScrubbed != RemoteSong()) TickRemote();
        else if (RemoteDevice is { } d) _ = App.Services.Hub.RemoteAsync(d.Id, H.CommandKinds.Seek, positionMs: (long)(_remoteScrubber!.Value * 1000));
    }

    private Button RemoteButton(string glyph, string label, string kind, string style)
    {
        var button = new Button { Content = glyph, Style = (Style)Application.Current.Resources[style] };
        AutomationProperties.SetName(button, label);
        ToolTipService.SetToolTip(button, label);
        button.Click += async (_, _) =>
        {
            if (RemoteDevice is not { } d) return;
            var k = kind.Length > 0 ? kind : App.Services.Hub.StateOf(d.Id) is { } s && App.Services.Hub.Plays(d.Id, s) ? H.CommandKinds.Pause : H.CommandKinds.Play;
            await App.Services.Hub.RemoteAsync(d.Id, k);
        };
        return button;
    }
}
