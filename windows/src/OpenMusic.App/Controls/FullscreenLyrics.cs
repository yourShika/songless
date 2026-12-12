using System.ComponentModel;
using System.Numerics;
using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;

namespace OpenMusic.App.Controls;

/// <summary>
/// Full-screen lyrics (F11, or the button in Now Playing): the cover, the song and its progress and controls on the
/// left, the synced lyrics in big type on the right, over the song's colors and, when it has one, its Canvas clip. The
/// cover stays on the left for a song without lyrics too.
/// Esc or F11 leaves. The shell puts it over everything and switches the window to full screen while it shows.
/// </summary>
internal sealed partial class FullscreenLyrics : Grid
{
    private readonly PaletteBackdrop _backdrop = new() { Dim = 0.35 };
    private readonly LyricsView _lyrics = new() { Anchor = 0.42, FadesEdges = true, IdPrefix = "Fullscreen" };
    private readonly TextBlock _title = new() { FontSize = 34, FontWeight = Microsoft.UI.Text.FontWeights.Bold, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _artist = new() { FontSize = 20, TextAlignment = TextAlignment.Center, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0xC8, 0xFF, 0xFF, 0xFF)), TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _album = new() { FontSize = 15, TextAlignment = TextAlignment.Center, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0x8C, 0xFF, 0xFF, 0xFF)), TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly DiscoveryBadge _discovery = new() { OnCover = true, TextSize = 13, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
    private readonly ImageBrush _cover = new() { Stretch = Stretch.UniformToFill };
    private readonly Grid _layout = new() { Padding = new Thickness(88, 64, 72, 48), ColumnSpacing = 150 };
    private readonly Grid _coverBox = new() { CornerRadius = new CornerRadius(14), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)) };
    private readonly Border _progressFill = new() { HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(Microsoft.UI.Colors.White) };
    private readonly Grid _progressTrack = new() { Height = 4, CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)) };
    private readonly TextBlock _position = new() { FontSize = 13, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0xB3, 0xFF, 0xFF, 0xFF)) };
    private readonly TextBlock _remaining = new() { FontSize = 13, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0xB3, 0xFF, 0xFF, 0xFF)), HorizontalAlignment = HorizontalAlignment.Right };
    private readonly FontIcon _playGlyph = new() { FontSize = 22, Foreground = new SolidColorBrush(Microsoft.UI.Colors.Black) };
    private readonly ModeButton _shuffle = new() { VerticalAlignment = VerticalAlignment.Center }, _repeat = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _mute = new() { Style = Ui.Style("BarIconButtonStyle") };
    private readonly Slider _volume = new() { Width = 200, Minimum = 0, Maximum = 100, StepFrequency = 1, VerticalAlignment = VerticalAlignment.Center };
    private bool _settingVolume;
    private readonly SidePane _queue = new() { QueueOnly = true, IsFlat = true, Width = 360 };
    private readonly Microsoft.UI.Xaml.Controls.Primitives.ToggleButton _queueButton = new() { Style = Ui.Style("BarIconToggleStyle"), Content = "\uE8FD", Margin = new Thickness(0, 20, 0, 0) };
    private readonly StackPanel _side = new() { VerticalAlignment = VerticalAlignment.Center, Spacing = 4 };
    private Uri? _coverUrl;
    private bool _alone;
    private Button? _play;
    private readonly CanvasLayer _canvas;
    private readonly PlayerViewModel _player = App.Services.PlayerViewModel;

    public event Action? CloseRequested;

    public FullscreenLyrics()
    {
        RequestedTheme = ElementTheme.Dark;
        Background = new SolidColorBrush(Microsoft.UI.Colors.Black);
        Visibility = Visibility.Collapsed;
        AutomationProperties.SetAutomationId(this, "FullscreenLyrics");

        // The Canvas, under a scrim dark enough for white lyrics.
        var canvasHost = new Grid { Opacity = 0, IsHitTestVisible = false };
        var scrim = new Border { Opacity = 0, IsHitTestVisible = false, Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x99, 0, 0, 0)) };
        var markText = new TextBlock { FontSize = 12, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)) };
        var markContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        markContent.Children.Add(markText);
        markContent.Children.Add(new FontIcon { Glyph = "\uE70D", FontSize = 9, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF)) });
        var mark = new Button { Padding = new Thickness(10, 4, 10, 4), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(0), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x33, 0, 0, 0)), Visibility = Visibility.Collapsed, Content = markContent };
        AutomationProperties.SetAutomationId(mark, "FullscreenCanvasMark");
        Children.Add(canvasHost);
        var curtain = new Grid { IsHitTestVisible = false, Children = { _backdrop } };
        Children.Add(curtain);
        Children.Add(scrim);
        _canvas = new CanvasLayer(canvasHost, curtain, scrim, mark, markText);

        // Left the song, right the lyrics.
        var layout = _layout;
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star), MaxWidth = 640 });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Children.Add(layout);

        _coverBox.Children.Add(new FontIcon { Glyph = "\uE8D6", FontSize = 64, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF)) });
        _coverBox.Children.Add(new Border { Background = _cover });
        _coverBox.HorizontalAlignment = HorizontalAlignment.Center;
        _coverBox.Translation = new System.Numerics.Vector3(0, 0, 40);
        _coverBox.Shadow = new ThemeShadow();
        _side.Children.Add(_coverBox);
        _title.Margin = new Thickness(0, 30, 0, 0);
        _side.Children.Add(_title);
        _side.Children.Add(_artist);
        _side.Children.Add(_album);
        _side.Children.Add(_discovery);

        _progressTrack.Children.Add(_progressFill);
        _progressTrack.Margin = new Thickness(0, 26, 0, 0);
        _side.Children.Add(_progressTrack);
        var times = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        times.Children.Add(_position);
        times.Children.Add(_remaining);
        _side.Children.Add(times);
        _progressTrack.SizeChanged += (_, _) => UpdateProgress();

        var transport = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 0) };
        _shuffle.Click += (_, _) => _player.CycleShuffle();
        AutomationProperties.SetAutomationId(_shuffle, "FullscreenShuffle");
        transport.Children.Add(_shuffle);
        transport.Children.Add(Transport("\uE892", Strings.T("Previous"), _player.PreviousCommand));
        var play = new Button
        {
            Width = 64,
            Height = 64,
            CornerRadius = new CornerRadius(32),
            Padding = new Thickness(0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.White),
            BorderThickness = new Thickness(0),
            Content = _playGlyph,
            Command = _player.PlayPauseCommand,
        };
        AutomationProperties.SetAutomationId(play, "FullscreenPlayPause");
        transport.Children.Add(play);
        _play = play;
        transport.Children.Add(Transport("\uE893", Strings.T("Next"), _player.NextCommand));
        _repeat.Click += (_, _) => _player.CycleRepeat();
        AutomationProperties.SetAutomationId(_repeat, "FullscreenRepeat");
        transport.Children.Add(_repeat);
        _side.Children.Add(transport);

        var volume = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0), Children = { _mute, _volume } };
        AutomationProperties.SetAutomationId(_mute, "FullscreenMute");
        AutomationProperties.SetAutomationId(_volume, "FullscreenVolume");
        AutomationProperties.SetName(_volume, Strings.T("Volume"));
        _mute.Click += (_, _) =>
        {
            Services.Transport.ToggleMute();
            ShowVolume();
        };
        _volume.ValueChanged += (_, e) =>
        {
            if (_settingVolume) return;
            Services.Transport.SetVolume(e.NewValue / 100);
            ShowVolume();
        };
        _side.Children.Add(volume);
        layout.Children.Add(_side);

        _lyrics.SetType("huge");
        Grid.SetColumn(_lyrics, 1);
        layout.Children.Add(_lyrics);

        // What plays next, at the right edge: shown or hidden as it was last time.
        Grid.SetColumn(_queue, 2);
        AutomationProperties.SetAutomationId(_queue, "FullscreenQueue");
        layout.Children.Add(_queue);
        var next = Strings.T("Playing Next");
        AutomationProperties.SetName(_queueButton, next);
        AutomationProperties.SetAutomationId(_queueButton, "FullscreenQueueButton");
        ToolTipService.SetToolTip(_queueButton, next);
        _queueButton.Click += (_, _) => ShowQueue(_queueButton.IsChecked == true);
        SizeChanged += (_, _) =>
        {
            if (HasRoomForQueue != (_queueButton.Visibility == Visibility.Visible)) Arrange();
            SizeCover();
        };

        var close = new Button
        {
            Content = new FontIcon { Glyph = "", FontSize = 16 },
            Style = Ui.Style("BarIconButtonStyle"),
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 20, 24, 0),
        };
        var leave = Strings.T("Exit Full Screen");
        AutomationProperties.SetName(close, leave);
        AutomationProperties.SetAutomationId(close, "FullscreenLyricsClose");
        ToolTipService.SetToolTip(close, leave + " (Esc)");
        close.Click += (_, _) => CloseRequested?.Invoke();
        var corner = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
        mark.VerticalAlignment = VerticalAlignment.Center;
        mark.Margin = new Thickness(0, 20, 0, 0);
        corner.Children.Add(mark);
        corner.Children.Add(_queueButton);
        corner.Children.Add(close);
        Children.Add(corner);

        _player.PaletteChanged += p => _backdrop.Show(p, animate: true);
        _player.PropertyChanged += Player_PropertyChanged;
        UpdateTitle();
    }

    public bool IsOpen => Visibility == Visibility.Visible;

    public void Open()
    {
        _backdrop.Show(_player.Palette, animate: false);
        Visibility = Visibility.Visible;
        _alone = !_player.HasLyrics && (_player.NoLyrics || !_player.HasTrack);
        Arrange();
        SizeCover();
        UpdateTitle();
        ShowModes();
        ShowVolume();
        _canvas.SetVisible(true);
        DispatcherQueue.TryEnqueue(() => _lyrics.ScrollTo(_player.CurrentLyricIndex, animate: false));
    }

    /// <summary>The keyboard starts at Play (Space plays and pauses), without a focus ring until Tab is used; not at the
    /// first button, which is shuffle.</summary>
    public void FocusPlay()
    {
        if (_side.Visibility != Visibility.Visible || _play?.Focus(FocusState.Pointer) != true) Focus(FocusState.Programmatic);
    }

    public void Close()
    {
        Visibility = Visibility.Collapsed;
        _canvas.SetVisible(false);
    }

    /// <summary>The song's lyrics are on screen (not for a song without any).</summary>
    public bool ShowsLyrics => IsOpen && !_alone;

    /// <summary>Playing Next is on screen, on the right.</summary>
    public bool ShowsQueue => IsOpen && _queue.Visibility == Visibility.Visible;

    private bool HasRoomForQueue => ActualWidth is 0 or >= 1200;

    private void ShowQueue(bool show)
    {
        App.Services.Settings.Values.FullscreenQueue = show;
        App.Services.Settings.Save();
        Arrange();
        SizeCover();
        DispatcherQueue.TryEnqueue(() => _lyrics.ScrollTo(_player.CurrentLyricIndex, animate: false));
    }

    /// <summary>Shuffle and repeat as they are, as in the player bar.</summary>
    private void ShowModes()
    {
        _shuffle.Show("\uE8B1", _player.ShuffleMode != OpenMusic.Core.ShuffleMode.Off, _player.ShuffleMode == OpenMusic.Core.ShuffleMode.Discover);
        _repeat.Show(_player.RepeatGlyph, _player.IsRepeatOn);
        foreach (var (button, label) in new[] { (_shuffle, _player.ShuffleLabel), (_repeat, _player.RepeatLabel) })
        {
            button.IsEnabled = _player.HasTrack;
            AutomationProperties.SetName(button, label);
            ToolTipService.SetToolTip(button, label);
        }
    }

    /// <summary>The volume of what the player controls (this PC, or the remote device).</summary>
    private void ShowVolume()
    {
        _settingVolume = true;
        _volume.Value = Math.Round(Services.Transport.Volume * 100);
        _settingVolume = false;
        _mute.Content = NowPlayingBar.VolumeGlyph(Services.Transport.Volume);
        var label = Strings.T(Services.Transport.IsMuted ? "Unmute" : "Mute");
        AutomationProperties.SetName(_mute, label);
        ToolTipService.SetToolTip(_mute, Shortcuts.Tip(label, "mute"));
    }

    /// <summary>The song beside the lyrics, or the lyrics alone (Settings › Appearance › Lyrics); without lyrics the
    /// song alone, still on the left.</summary>
    private void Arrange()
    {
        var queue = HasRoomForQueue && App.Services.Settings.Values.FullscreenQueue;
        _queue.Visibility = queue ? Visibility.Visible : Visibility.Collapsed;
        _queueButton.Visibility = HasRoomForQueue ? Visibility.Visible : Visibility.Collapsed;
        _queueButton.IsChecked = queue;
        _layout.ColumnSpacing = queue ? 64 : 150;
        _layout.Padding = queue ? new Thickness(72, 64, 32, 48) : new Thickness(88, 64, 72, 48);
        var side = App.Services.Settings.Values.FullscreenCover;
        _side.Visibility = side || _alone ? Visibility.Visible : Visibility.Collapsed;
        _lyrics.Visibility = _alone ? Visibility.Collapsed : Visibility.Visible;
        Grid.SetColumn(_lyrics, side ? 1 : 0);
        Grid.SetColumnSpan(_lyrics, side ? 1 : 2);
        _lyrics.MaxWidth = side ? double.PositiveInfinity : 1400;
    }

    /// <summary>The next song's lyrics are there, or it has none: the song stays on the left either way. While
    /// they load, everything stays where it is.</summary>
    private void LyricsChanged()
    {
        var alone = !_player.HasLyrics && (_player.NoLyrics || !_player.HasTrack);
        if (alone == _alone || (!alone && !_player.HasLyrics)) return;
        _alone = alone;
        if (!IsOpen) return;
        var shown = _side.Visibility == Visibility.Visible;
        var focused = XamlRoot is null ? null : Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(XamlRoot) as DependencyObject;
        while (focused is not null && focused != _lyrics) focused = VisualTreeHelper.GetParent(focused);
        Arrange();
        UpdateLayout();
        if (_alone && focused is not null) FocusPlay();
        if (!_alone) _lyrics.ScrollTo(_player.CurrentLyricIndex, animate: false);
        // The cover is off in Settings, but shows for a song without lyrics: it fades in.
        if (shown || _side.Visibility != Visibility.Visible || !Motion.Enabled) return;
        var visual = ElementCompositionPreview.GetElementVisual(_side);
        var fade = visual.Compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0, 0);
        fade.InsertKeyFrame(1, 1);
        fade.Duration = TimeSpan.FromMilliseconds(350);
        visual.StartAnimation("Opacity", fade);
    }

    private void Player_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlayerViewModel.ShuffleMode) or nameof(PlayerViewModel.RepeatLabel) or nameof(PlayerViewModel.HasTrack)) ShowModes();
        if (e.PropertyName is nameof(PlayerViewModel.Volume)) ShowVolume();
        if (e.PropertyName is nameof(PlayerViewModel.HasLyrics) or nameof(PlayerViewModel.NoLyrics) or nameof(PlayerViewModel.HasTrack)) LyricsChanged();
        if (e.PropertyName is nameof(PlayerViewModel.Title) or nameof(PlayerViewModel.Artist) or nameof(PlayerViewModel.AlbumTitle) or nameof(PlayerViewModel.Artwork) or nameof(PlayerViewModel.IsDiscovery)) UpdateTitle();
        else if (e.PropertyName is nameof(PlayerViewModel.Position) or nameof(PlayerViewModel.DurationSeconds)) UpdateProgress();
        else if (e.PropertyName is nameof(PlayerViewModel.PlayPauseGlyphText)) _playGlyph.Glyph = _player.PlayPauseGlyphText;
    }

    private void UpdateTitle()
    {
        _title.Text = _player.Title;
        _artist.Text = _player.Artist;
        _album.Text = _player.AlbumTitle;
        _album.Visibility = _player.AlbumTitle.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _discovery.Visibility = _player.IsDiscovery ? Visibility.Visible : Visibility.Collapsed;
        _playGlyph.Glyph = _player.PlayPauseGlyphText;
        if (_player.Artwork != _coverUrl)
        {
            _coverUrl = _player.Artwork;
            Art.Set(_cover, _coverUrl, 1000, 1);
        }
        UpdateProgress();
    }

    private void UpdateProgress()
    {
        if (!IsOpen) return;
        var duration = Math.Max(1, _player.DurationSeconds);
        var position = Math.Clamp(_player.Position, 0, duration);
        _progressFill.Width = _progressTrack.ActualWidth * position / duration;
        _position.Text = _player.PositionText;
        _remaining.Text = _player.DurationText;
    }

    /// <summary>As big as fits: a third of the width, at most half the height.</summary>
    private void SizeCover()
    {
        var queue = _queue.Visibility == Visibility.Visible;
        // Below it: the title, the progress, the transport and the volume.
        var size = Math.Clamp(Math.Min(ActualWidth * (queue ? 0.25 : 0.3), Math.Min(ActualHeight * 0.48, ActualHeight - 480)), 180, 600);
        _coverBox.Width = _coverBox.Height = size;
        _side.MaxWidth = Math.Max(size, 360);
    }

    private static Button Transport(string glyph, string label, System.Windows.Input.ICommand command)
    {
        var button = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 22 },
            Style = Ui.Style("BarIconButtonStyle"),
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
            Width = 52,
            Height = 52,
            VerticalAlignment = VerticalAlignment.Center,
            Command = command,
        };
        AutomationProperties.SetName(button, label);
        ToolTipService.SetToolTip(button, label);
        return button;
    }
}
