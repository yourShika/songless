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
/// where it plays, its position and controls, and Continue on This PC. A click on the bar's song opens it; the device
/// line there still opens Devices.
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
    private readonly DispatcherQueueTimer _tick;
    private string? _art;

    public RemoteNowPlaying()
    {
        RequestedTheme = ElementTheme.Dark;
        Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x0B, 0x13, 0x19));
        Visibility = Visibility.Collapsed;
        AutomationProperties.SetAutomationId(this, "RemoteNowPlaying");
        Children.Add(_backdrop);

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
            Margin = new Thickness(0, 10, 0, 0),
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { new FontIcon { Glyph = "\uE8EA", FontSize = 12, Foreground = White(0xE6) }, _where } },
        };
        AutomationProperties.SetAutomationId(chip, "RemoteNowPlayingDevice");
        chip.Click += (_, _) => ShellPage.Current.ShowDevices();
        _column.Children.Add(chip);

        _track.Children.Add(_fill);
        _track.Margin = new Thickness(0, 24, 0, 0);
        _track.SizeChanged += (_, _) => Tick();
        _column.Children.Add(_track);
        var times = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        times.Children.Add(_position);
        times.Children.Add(_remaining);
        _column.Children.Add(times);

        var transport = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 0) };
        transport.Children.Add(Command("\uE892", Strings.T("Previous"), H.CommandKinds.Previous));
        _play.Content = _playGlyph;
        AutomationProperties.SetAutomationId(_play, "RemoteNowPlayingPlay");
        _play.Click += async (_, _) =>
        {
            if (Device() is not { } d) return;
            var playing = App.Services.Hub.StateOf(d.Id)?.IsPlaying == true;
            await App.Services.Hub.RemoteAsync(d.Id, playing ? H.CommandKinds.Pause : H.CommandKinds.Play);
        };
        transport.Children.Add(_play);
        transport.Children.Add(Command("\uE893", Strings.T("Next"), H.CommandKinds.Next));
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
        _tick.Start();
    }

    public void Close()
    {
        Visibility = Visibility.Collapsed;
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
        _where.Text = (state.IsPlaying ? Strings.F("Playing on {0}", device.Name) : Strings.F("Paused on {0}", device.Name));
        _playGlyph.Glyph = state.IsPlaying ? "\uE769" : "\uE768";
        var label = Strings.T(state.IsPlaying ? "Pause" : "Play");
        AutomationProperties.SetName(_play, label);
        ToolTipService.SetToolTip(_play, label);
        Tick();
        if (track.ArtworkUrl == _art) return;
        _art = track.ArtworkUrl;
        var url = Uri.TryCreate(track.ArtworkUrl, UriKind.Absolute, out var u) ? u : null;
        Art.Set(_cover, url, 900, 1);
        var palette = ArtworkPalette.Cached(url) ?? await ArtworkPalette.LoadAsync(url);
        if (palette is not null && _art == track.ArtworkUrl) _backdrop.Show(palette, animate: true);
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
        var side = Math.Clamp(Math.Min(ActualWidth * 0.4, ActualHeight - 360), 180, 460);
        _coverBox.Width = _coverBox.Height = side;
        _column.Width = Math.Max(side, Math.Min(320, Math.Max(180, ActualWidth - 32)));
    }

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
