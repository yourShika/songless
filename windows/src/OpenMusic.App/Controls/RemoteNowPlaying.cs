using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using H = Songless.Hub.Protocol;

namespace OpenMusic.App.Controls;

/// <summary>
/// Now Playing for a song another device plays (the iPhone, through the hub): its cover big over its colors, the song,
/// where it plays, its position and controls, and Continue on This PC. Beside it (or over it in a narrow window) what
/// plays there next and the lyrics (<see cref="RemotePane"/>). Shuffle, repeat, the heart and the queue's buttons show
/// only for a device that runs them. A click on the bar's song opens it; the device line there still opens Devices.
/// </summary>
internal sealed partial class RemoteNowPlaying : Grid
{
    private readonly PaletteBackdrop _backdrop = new() { Dim = 0.3 };
    private readonly ImageBrush _cover = new() { Stretch = Stretch.UniformToFill };
    private readonly Grid _coverBox = new() { CornerRadius = new CornerRadius(14), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)) };
    private readonly TextBlock _title = new() { FontSize = 30, FontWeight = Microsoft.UI.Text.FontWeights.Bold, Foreground = White(0xFF), TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _artist = new() { FontSize = 18, Foreground = White(0xC8), TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _where = new() { FontSize = 13, Foreground = White(0xE6), VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _fill = new() { HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(2), Background = White(0xFF) };
    private readonly Grid _track = new() { Height = 4, CornerRadius = new CornerRadius(2), Background = White(0x40) };
    private readonly TextBlock _position = new() { FontSize = 13, Foreground = White(0xB3) };
    private readonly TextBlock _remaining = new() { FontSize = 13, Foreground = White(0xB3), HorizontalAlignment = HorizontalAlignment.Right };
    private readonly FontIcon _playGlyph = new() { FontSize = 22, Foreground = new SolidColorBrush(Microsoft.UI.Colors.Black) };
    private readonly Button _play = new()
    {
        Width = 64,
        Height = 64,
        CornerRadius = new CornerRadius(32),
        Padding = new Thickness(0),
        Background = White(0xFF),
        BorderThickness = new Thickness(0),
    };
    private readonly StackPanel _column = new() { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Spacing = 4 };
    private readonly Button _here = new();
    private readonly ModeButton _shuffle = new() { Visibility = Visibility.Collapsed };
    private readonly ModeButton _repeat = new() { Visibility = Visibility.Collapsed };
    private readonly Button _heart = Round("\uEB51");
    private readonly Button _more = Round("\uE712");
    private readonly RemotePane _pane = new() { Visibility = Visibility.Collapsed };
    private readonly Microsoft.UI.Xaml.Controls.Primitives.ToggleButton _paneButton = new();
    /// <summary>The pane shown or hidden by the user; null: beside the song where there is room for it.</summary>
    private static bool? _wantsPane;
    private readonly DispatcherQueueTimer _tick;
    private string? _art;

    public RemoteNowPlaying()
    {
        RequestedTheme = ElementTheme.Dark;
        Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x0B, 0x13, 0x19));
        Visibility = Visibility.Collapsed;
        AutomationProperties.SetAutomationId(this, "RemoteNowPlaying");
        Children.Add(_backdrop);
        // The cover brings itself when it comes late; its colors follow.
        ArtworkLoader.Shared.Arrived += url =>
        {
            if (Uri.TryCreate(_art, UriKind.Absolute, out var shown) && ArtworkLoader.IsFrom(shown, url)) _ = ShowColors(shown);
        };

        _coverBox.Children.Add(new FontIcon { Glyph = "\uE8D6", FontSize = 56, Foreground = White(0x66) });
        _coverBox.Children.Add(new Border { Background = _cover });
        _coverBox.Translation = new System.Numerics.Vector3(0, 0, 40);
        _coverBox.Shadow = new ThemeShadow();
        _column.Children.Add(_coverBox);
        _title.Margin = new Thickness(0, 28, 0, 0);
        _column.Children.Add(_title);
        _column.Children.Add(_artist);

        // Where it plays: a chip that opens Devices.
        var chip = new Button
        {
            Padding = new Thickness(10, 4, 12, 4),
            CornerRadius = new CornerRadius(12),
            Background = White(0x26),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { new FontIcon { Glyph = "\uE8EA", FontSize = 12, Foreground = White(0xE6) }, _where } },
        };
        AutomationProperties.SetAutomationId(chip, "RemoteNowPlayingDevice");
        chip.Click += (_, _) => ShellPage.Current.ShowDevices();
        var about = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(0, 10, 0, 0) };
        chip.Margin = new Thickness(0, 0, 4, 0);
        about.Children.Add(chip);
        AutomationProperties.SetAutomationId(_heart, "RemoteNowPlayingLike");
        _heart.Click += (_, _) =>
        {
            if (Device() is { } d) Transport.ToggleLikeOn(d);
        };
        about.Children.Add(_heart);
        AutomationProperties.SetAutomationId(_more, "RemoteNowPlayingMore");
        AutomationProperties.SetName(_more, Strings.T("More"));
        ToolTipService.SetToolTip(_more, Strings.T("More"));
        _more.Click += (_, _) =>
        {
            if (Device() is { } d && App.Services.Hub.StateOf(d.Id)?.Track is { } song && HubTracks.FromHub(song) is { } track)
                MediaMenus.ForTrack(track).ShowAt(_more);
        };
        about.Children.Add(_more);
        _column.Children.Add(about);

        _track.Children.Add(_fill);
        _track.Margin = new Thickness(0, 24, 0, 0);
        _track.SizeChanged += (_, _) => Tick();
        _column.Children.Add(_track);
        var times = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        times.Children.Add(_position);
        times.Children.Add(_remaining);
        _column.Children.Add(times);

        var transport = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 0) };
        _shuffle.VerticalAlignment = _repeat.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetAutomationId(_shuffle, "RemoteNowPlayingShuffle");
        _shuffle.Click += (_, _) =>
        {
            if (Device() is { } d) Transport.ToggleShuffleOn(d);
        };
        AutomationProperties.SetAutomationId(_repeat, "RemoteNowPlayingRepeat");
        _repeat.Click += (_, _) =>
        {
            if (Device() is { } d) Transport.CycleRepeatOn(d);
        };
        transport.Children.Add(_shuffle);
        transport.Children.Add(Command("\uE892", Strings.T("Previous"), H.CommandKinds.Previous));
        _play.Content = _playGlyph;
        AutomationProperties.SetAutomationId(_play, "RemoteNowPlayingPlay");
        _play.Click += async (_, _) =>
        {
            if (Device() is not { } d) return;
            var playing = App.Services.Hub.StateOf(d.Id) is { } s && App.Services.Hub.Plays(d.Id, s);
            await App.Services.Hub.RemoteAsync(d.Id, playing ? H.CommandKinds.Pause : H.CommandKinds.Play);
        };
        transport.Children.Add(_play);
        transport.Children.Add(Command("\uE893", Strings.T("Next"), H.CommandKinds.Next));
        transport.Children.Add(_repeat);
        _column.Children.Add(transport);

        _here.Content = DevicesView.ContinueHereLabel;
        _here.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        _here.HorizontalAlignment = HorizontalAlignment.Center;
        _here.Margin = new Thickness(0, 18, 0, 0);
        AutomationProperties.SetAutomationId(_here, "RemoteNowPlayingHere");
        _here.Click += async (_, _) =>
        {
            var hub = App.Services.Hub;
            if (Device() is not { } d || hub.DeviceId is not { } me) return;
            _here.IsEnabled = false;
            if (await hub.TransferAsync(d.Id, me)) ShellPage.Current.ShowRemoteNowPlaying(false);
            _here.IsEnabled = true;
        };
        _column.Children.Add(_here);
        Children.Add(_column);

        var close = new Button
        {
            Content = new FontIcon { Glyph = "\uE70D", FontSize = 16 },
            Style = Ui.Style("BarIconButtonStyle"),
            Foreground = White(0xFF),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 12, 16, 0),
        };
        AutomationProperties.SetName(close, Strings.T("Close Now Playing"));
        AutomationProperties.SetAutomationId(close, "RemoteNowPlayingClose");
        ToolTipService.SetToolTip(close, Strings.T("Close Now Playing"));
        close.Click += (_, _) => ShellPage.Current.ShowRemoteNowPlaying(false);
        Children.Add(close);

        // Beside Close: what plays next there, and the lyrics.
        _paneButton.Content = new FontIcon { Glyph = "\uE8FD", FontSize = 16 };
        _paneButton.Style = Ui.Style("BarIconToggleStyle");
        _paneButton.HorizontalAlignment = HorizontalAlignment.Right;
        _paneButton.VerticalAlignment = VerticalAlignment.Top;
        _paneButton.Margin = new Thickness(0, 12, 60, 0);
        AutomationProperties.SetAutomationId(_paneButton, "RemoteNowPlayingPane");
        _paneButton.Click += (_, _) =>
        {
            _wantsPane = _pane.Visibility == Visibility.Collapsed;
            Size();
        };
        Children.Insert(Children.IndexOf(close), _pane);
        Children.Add(_paneButton);

        _tick = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _tick.Interval = TimeSpan.FromSeconds(0.5);
        _tick.Tick += (_, _) => Tick();
        App.Services.Hub.Changed += () => DispatcherQueue.TryEnqueue(Update);
        SizeChanged += (_, _) => Size();
    }

    public bool IsOpen => Visibility == Visibility.Visible;

    public void Open()
    {
        Visibility = Visibility.Visible;
        Size();
        Update();
        _pane.IsShown = _pane.Visibility == Visibility.Visible;
        _tick.Start();
    }

    public void Close()
    {
        Visibility = Visibility.Collapsed;
        _pane.IsShown = false;
        _tick.Stop();
    }

    private static H.DeviceView? Device() => App.Services.Hub.ActiveRemote;

    private async void Update()
    {
        if (!IsOpen) return;
        var hub = App.Services.Hub;
        if (Device() is not { } device || hub.StateOf(device.Id) is not { Track: { } track } state)
        {
            ShellPage.Current.ShowRemoteNowPlaying(false);
            return;
        }
        _title.Text = OpenMusic.Core.Support.TitleNoise.Display(track.Title);
        _artist.Text = string.Join(", ", track.Artists.Select(a => a.Name));
        // Loading its next song it plays.
        var plays = hub.Plays(device.Id, state);
        _where.Text = plays ? Strings.F("Playing on {0}", device.Name) : Strings.F("Paused on {0}", device.Name);
        _playGlyph.Glyph = plays ? "\uE769" : "\uE768";
        var label = Strings.T(plays ? "Pause" : "Play");
        AutomationProperties.SetName(_play, label);
        ToolTipService.SetToolTip(_play, label);
        ShowModes(device, state);
        _pane.Show((device, state));
        Tick();
        if (track.ArtworkUrl == _art) return;
        _art = track.ArtworkUrl;
        var url = Uri.TryCreate(track.ArtworkUrl, UriKind.Absolute, out var u) ? u : null;
        Art.Set(_cover, url, 900, 1);
        await ShowColors(url);
    }

    private async Task ShowColors(Uri? url)
    {
        var art = _art;
        var palette = ArtworkPalette.Cached(url) ?? await ArtworkPalette.LoadAsync(url);
        if (palette is null || _art != art) return;
        _backdrop.Show(palette, animate: true);
        _pane.Lyrics.Show(palette);
    }

    /// <summary>Shuffle, repeat and the heart, for a device that runs them.</summary>
    private void ShowModes(H.DeviceView device, H.PlaybackState state)
    {
        var hub = App.Services.Hub;
        _shuffle.Visibility = hub.Runs(device, H.CommandKinds.SetShuffle) ? Visibility.Visible : Visibility.Collapsed;
        _shuffle.Show(MediaMenus.ShuffleGlyph, state.Shuffle == true);
        Name(_shuffle, state.Shuffle == true ? Strings.T("Shuffle: On") : Strings.T("Shuffle: Off"));
        _repeat.Visibility = hub.Runs(device, H.CommandKinds.SetRepeat) ? Visibility.Visible : Visibility.Collapsed;
        _repeat.Show(state.Repeat == "one" ? "\uE8ED" : "\uE8EE", state.Repeat is "one" or "all");
        Name(_repeat, state.Repeat switch { "all" => Strings.T("Repeat: All"), "one" => Strings.T("Repeat: One"), _ => Strings.T("Repeat: Off") });
        // No heart for a song the device can't like.
        _heart.Visibility = state.Liked is not null && hub.Runs(device, H.CommandKinds.Like) ? Visibility.Visible : Visibility.Collapsed;
        ((FontIcon)_heart.Content).Glyph = state.Liked == true ? MediaMenus.LikedGlyph : MediaMenus.LikeGlyph;
        Name(_heart, state.Liked == true ? Strings.T("Remove from Liked Songs") : Strings.T("Like"));

        static void Name(Button button, string text)
        {
            if (AutomationProperties.GetName(button) == text) return;
            AutomationProperties.SetName(button, text);
            ToolTipService.SetToolTip(button, text);
        }
    }

    /// <summary>For the self-test: the pane with this tab ("queue", "lyrics"), or without.</summary>
    internal void ShowPane(string tab)
    {
        _wantsPane = tab != "off";
        if (tab != "off") _pane.ShowLyricsTab(tab == "lyrics");
        Size();
    }

    private void Tick()
    {
        if (!IsOpen || Device() is not { } device || App.Services.Hub.StateOf(device.Id) is not { Track: { } track } state) return;
        var position = App.Services.Hub.LivePosition(state);
        var duration = Math.Max(1, (track.DurationMs ?? 0) / 1000.0);
        _fill.Width = _track.ActualWidth * Math.Clamp(position / duration, 0, 1);
        _position.Text = Format.Time(position);
        _remaining.Text = track.DurationMs is { } ms ? Format.Remaining(position, ms / 1000.0) : "";
    }

    private void Size()
    {
        // The pane beside the song from 820 on; narrower, it takes the song's place while it is open.
        var beside = ActualWidth >= 820;
        var pane = _wantsPane ?? beside;
        var paneWidth = beside ? Math.Clamp(ActualWidth * 0.4, 320, 520) : Math.Max(0, ActualWidth - 32);
        var width = pane && beside ? ActualWidth - paneWidth - 24 : ActualWidth;
        var side = Math.Clamp(Math.Min(width * (pane && beside ? 0.62 : 0.4), ActualHeight - 360), 180, 460);
        _coverBox.Width = _coverBox.Height = side;
        _column.Width = Math.Max(side, Math.Min(340, Math.Max(180, width - 32)));
        _column.Margin = new Thickness(0, 0, pane && beside ? paneWidth + 24 : 0, 0);
        _column.Visibility = pane && !beside ? Visibility.Collapsed : Visibility.Visible;
        _pane.Visibility = pane ? Visibility.Visible : Visibility.Collapsed;
        _pane.HorizontalAlignment = beside ? HorizontalAlignment.Right : HorizontalAlignment.Center;
        _pane.Width = paneWidth;
        _pane.Margin = new Thickness(0, 56, beside ? 24 : 0, 0);
        _pane.SetLyricsSize(paneWidth >= 420 ? "large" : "pane");
        _pane.IsShown = pane && IsOpen;
        var label = pane ? Strings.T("Hide Playing Next and Lyrics") : Strings.T("Show Playing Next and Lyrics");
        AutomationProperties.SetName(_paneButton, label);
        ToolTipService.SetToolTip(_paneButton, label);
        _paneButton.IsChecked = pane;
    }

    private static Button Round(string glyph) => new()
    {
        Content = new FontIcon { Glyph = glyph, FontSize = 16 },
        Style = Ui.Style("BarIconButtonStyle"),
        Foreground = White(0xFF),
        Width = 36,
        Height = 36,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private static Button Command(string glyph, string label, string kind)
    {
        var button = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 22 },
            Style = Ui.Style("BarIconButtonStyle"),
            Foreground = White(0xFF),
            Width = 52,
            Height = 52,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(button, label);
        ToolTipService.SetToolTip(button, label);
        button.Click += async (_, _) =>
        {
            if (Device() is { } d) await App.Services.Hub.RemoteAsync(d.Id, kind);
        };
        return button;
    }

    private static SolidColorBrush White(byte alpha) => new(Windows.UI.Color.FromArgb(alpha, 0xFF, 0xFF, 0xFF));
}
