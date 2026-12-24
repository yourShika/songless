using System.ComponentModel;
using System.Numerics;
using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace OpenMusic.App.Controls;

/// <summary>
/// Full-screen lyrics (F11, or the button in Now Playing): the cover, the song and its progress and controls on the
/// left, the synced lyrics in big type on the right, over the song's colors and, when it has one, its Canvas clip. The
/// cover stays on the left for a song without lyrics too. While a song plays, the buttons and the mouse pointer fade after
/// a few seconds without a movement or a key, and come back with the next one.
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
    /// <summary>The progress line, which seeks: 32 px to hit, with the line itself in the middle; its thumb shows under
    /// the pointer and the keyboard.</summary>
    private readonly Slider _seek = new() { Minimum = 0, StepFrequency = 1, SmallChange = 5, LargeChange = 15, Margin = new Thickness(0, 12, 0, -14) };
    private FrameworkElement? _thumb;
    private bool _thumbShows;
    private readonly FlowMarkerOverlay _flowMark;
    private readonly FlowLine _flowLine;
    private bool _seeking, _settingSeek;
    private Guid? _sought;
    private readonly TextBlock _position = new() { FontSize = 13, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0xB3, 0xFF, 0xFF, 0xFF)) };
    private readonly TextBlock _remaining = new() { FontSize = 13, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0xB3, 0xFF, 0xFF, 0xFF)), HorizontalAlignment = HorizontalAlignment.Right };
    private readonly FontIcon _playGlyph = new() { FontSize = 22, Foreground = new SolidColorBrush(Microsoft.UI.Colors.Black) };
    private readonly ModeButton _shuffle = new() { VerticalAlignment = VerticalAlignment.Center }, _repeat = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _mute = new() { Style = Ui.Style("BarIconButtonStyle") };
    private readonly Slider _volume = new() { Width = 200, Minimum = 0, Maximum = 100, StepFrequency = 1, VerticalAlignment = VerticalAlignment.Center };
    private bool _settingVolume;
    private readonly SidePane _queue = new() { QueueOnly = true, IsFlat = true, Width = 360 };
    private readonly Microsoft.UI.Xaml.Controls.Primitives.ToggleButton _queueButton = new() { Style = Ui.Style("BarIconToggleStyle"), Content = "\uE8FD", Margin = new Thickness(0, 20, 0, 0) };
    /// <summary>Only for a song without lyrics; it fades with the other buttons.</summary>
    private readonly Button _choose = new() { Padding = new Thickness(10, 4, 10, 4), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(0), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x33, 0, 0, 0)), Margin = new Thickness(0, 20, 0, 0), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
    private readonly StackPanel _side = new() { VerticalAlignment = VerticalAlignment.Center, Spacing = 4 };
    private Uri? _coverUrl;
    private bool _alone;
    private Button? _play;
    private readonly CanvasLayer _canvas;
    private readonly TracklistRow _set = new("Fullscreen") { Margin = new Thickness(0, 12, 0, 0) };
    private readonly PlayerViewModel _player = App.Services.PlayerViewModel;

    public event Action? CloseRequested;

    public FullscreenLyrics()
    {
        RequestedTheme = ElementTheme.Dark;
        Background = new SolidColorBrush(Microsoft.UI.Colors.Black);
        Visibility = Visibility.Collapsed;
        AutomationProperties.SetAutomationId(this, "FullscreenLyrics");
        // Tab stays in full screen, as in the Recap and the command palette (win-3); Esc still closes (Shortcuts).
        TabFocusNavigation = KeyboardNavigationMode.Cycle;

        // The Canvas, under a scrim dark enough for white lyrics.
        var canvasHost = new Grid { Opacity = 0, IsHitTestVisible = false };
        var scrim = new Border { Opacity = 0, IsHitTestVisible = false, Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x99, 0, 0, 0)) };
        var markText = new TextBlock { FontSize = 12, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)) };
        var markContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        markContent.Children.Add(new FontIcon { Glyph = "\uE714", FontSize = 12, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)) });
        markContent.Children.Add(markText);
        markContent.Children.Add(new FontIcon { Glyph = "\uE70D", FontSize = 9, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF)) });
        var mark = new Button { Padding = new Thickness(10, 4, 10, 4), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(0), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x33, 0, 0, 0)), Visibility = Visibility.Collapsed, Content = markContent };
        AutomationProperties.SetAutomationId(mark, "FullscreenCanvasMark");
        Children.Add(canvasHost);
        var lights = new SoundPictureView();
        var curtain = new Grid { IsHitTestVisible = false, Children = { _backdrop, lights } };
        Children.Add(curtain);
        Children.Add(scrim);
        _canvas = new CanvasLayer(canvasHost, curtain, scrim, mark, markText) { Lights = lights };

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

        InitSeek();
        _side.Children.Add(_seek);
        var times = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        _position.IsHitTestVisible = _remaining.IsHitTestVisible = false;
        times.Children.Add(_position);
        times.Children.Add(_remaining);
        // Flow's words between them, over free room: nothing makes way for them.
        _flowLine = new FlowLine(null, _position.Foreground) { Active = false, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(56, 0, 56, 0) };
        times.Children.Add(_flowLine);
        _side.Children.Add(times);
        _flowMark = new FlowMarkerOverlay(_seek, () => App.Services.Player.Current?.Id, WindowSight.IsSeenNow, () => Microsoft.UI.Colors.Black, overPicture: true) { Active = false };
        _flowMark.ShowThumb(false);
        TracklistMarks.Attach(_seek);
        _set.Toggled += SizeCover;
        _side.Children.Add(_set);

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
            Services.Transport.ToggleMuteHere();
            ShowVolume();
        };
        _volume.ValueChanged += (_, e) =>
        {
            if (_settingVolume) return;
            Services.Transport.VolumeHere = e.NewValue / 100;
            ShowVolume();
        };
        foreach (var part in new UIElement[] { _mute, _volume }) VolumeWheel.Attach(part, by => Services.Transport.VolumeHere += by);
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
        _choose.Content = new TextBlock { Text = Strings.T("Choose Lyrics…"), FontSize = 12, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)) };
        AutomationProperties.SetAutomationId(_choose, "FullscreenChooseLyrics");
        _choose.Click += (_, _) =>
        {
            if (App.Services.Player.Current is { } track) _ = LyricsVersionsDialog.ShowAsync(XamlRoot, track);
        };
        corner.Children.Add(_choose);
        corner.Children.Add(mark);
        corner.Children.Add(_queueButton);
        corner.Children.Add(close);
        Children.Add(corner);

        // What fades while nobody moves: the buttons, not the cover, the song, its progress or the lyrics.
        _fading = [transport, volume, corner, _lyrics.ToolButtons];
        _idle = DispatcherQueue.CreateTimer();
        _idle.Interval = TimeSpan.FromSeconds(3);
        _idle.IsRepeating = false;
        _idle.Tick += (_, _) => Idle();
        AddHandler(PointerMovedEvent, new PointerEventHandler((_, e) =>
        {
            // Windows also reports a move when only what's under the pointer changed.
            var at = e.GetCurrentPoint(this).Position;
            if (Math.Abs(at.X - _pointer.X) < 2 && Math.Abs(at.Y - _pointer.Y) < 2) return;
            _pointer = at;
            Wake();
        }), true);
        AddHandler(PointerPressedEvent, new PointerEventHandler((_, _) => Wake()), true);
        AddHandler(PointerWheelChangedEvent, new PointerEventHandler((_, _) => Wake()), true);
        AddHandler(PreviewKeyDownEvent, new KeyEventHandler((_, _) => Wake()), true);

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
        _flowMark.Active = _flowLine.Active = true;
        Wake();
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
        _flowMark.Active = _flowLine.Active = false;
        Wake();
    }

    // MARK: Seeking

    private void InitSeek()
    {
        var line = new SolidColorBrush(Windows.UI.Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF));
        var played = new SolidColorBrush(Microsoft.UI.Colors.White);
        foreach (var state in new[] { "", "PointerOver", "Pressed", "Disabled" })
        {
            _seek.Resources["SliderTrackFill" + state] = line;
            _seek.Resources["SliderTrackValueFill" + state] = played;
            _seek.Resources["SliderThumbBackground" + state] = played;
        }
        _seek.Resources["SliderOuterThumbBackground"] = played;
        _seek.Resources["SliderThumbBorderBrush"] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        _seek.ThumbToolTipValueConverter = (IValueConverter)Application.Current.Resources["Duration"];
        AutomationProperties.SetAutomationId(_seek, "FullscreenSeek");
        AutomationProperties.SetName(_seek, Strings.T("Position"));
        _seek.Loaded += (_, _) =>
        {
            _thumb = FlowCapsule.Find(_seek, "HorizontalThumb") as FrameworkElement;
            if (_thumb is not null) _thumb.Opacity = _thumbShows ? 1 : 0;
        };
        _seek.PointerEntered += (_, _) => ShowThumb(true);
        _seek.PointerExited += (_, _) => ShowThumb(false);
        _seek.GotFocus += (_, _) => ShowThumb(true);
        _seek.LostFocus += (_, _) => ShowThumb(false);
        // The slider handles the pointer itself; a drag seeks once, when it ends (as in the bar).
        _seek.AddHandler(PointerPressedEvent, new PointerEventHandler((_, _) => (_seeking, _sought) = (true, App.Services.Player.CurrentEntry?.Uid)), true);
        _seek.AddHandler(PointerReleasedEvent, new PointerEventHandler((_, _) => EndSeek()), true);
        _seek.AddHandler(PointerCaptureLostEvent, new PointerEventHandler((_, _) => EndSeek()), true);
        _seek.ValueChanged += (_, e) =>
        {
            if (_settingSeek) return;
            if (_seeking) _position.Text = Format.Time(e.NewValue);
            else _player.Seek(e.NewValue);
        };
    }

    /// <summary>The thumb fades in and out, and the transition's capsule opens and closes around it with that.</summary>
    private void ShowThumb(bool show)
    {
        _thumbShows = show;
        _flowMark.ShowThumb(show);
        if (_thumb is null) return;
        _thumb.OpacityTransition = GameMode.Active ? null : new ScalarTransition { Duration = TimeSpan.FromSeconds(OpenMusic.Core.FlowMarkMotion.CalmSeconds) };
        _thumb.Opacity = show ? 1 : 0;
    }

    private void EndSeek()
    {
        if (!_seeking) return;
        _seeking = false;
        // Another song came meanwhile (as in the bar).
        if (_sought != App.Services.Player.CurrentEntry?.Uid) UpdateProgress();
        else _player.Seek(_seek.Value);
    }

    // MARK: Controls that step back

    private readonly FrameworkElement[] _fading;
    private readonly DispatcherQueueTimer _idle;
    private Windows.Foundation.Point _pointer;
    private bool _faded;

    /// <summary>A movement or a key: the controls and the pointer are there, and the wait starts again.</summary>
    private void Wake()
    {
        _idle.Stop();
        if (_faded) Fade(false);
        // Paused, they stay: there is something to press.
        if (IsOpen && _player.IsPlaying) _idle.Start();
    }

    private void Idle()
    {
        if (!IsOpen || !_player.IsPlaying || _faded) return;
        // Not under an open menu, and not while the keyboard is on one of them.
        var keyboard = FocusManager.GetFocusedElement(XamlRoot) is Control { FocusState: FocusState.Keyboard };
        if (keyboard || _seeking || VisualTreeHelper.GetOpenPopupsForXamlRoot(XamlRoot).Count > 0)
        {
            _idle.Start();
            return;
        }
        Fade(true);
    }

    private void Fade(bool away)
    {
        _faded = away;
        ShowPointer(!away);
        var to = away ? 0.0 : 1.0;
        Storyboard? story = null;
        foreach (var part in _fading)
        {
            // A tap where a button was brings the controls back, it doesn't press it.
            part.IsHitTestVisible = !away;
            var from = part.Opacity;
            part.Opacity = to;
            if (!Motion.Enabled || !IsOpen || from == to) continue;
            var fade = new DoubleAnimation { From = from, To = to, Duration = TimeSpan.FromMilliseconds(away ? 500 : 150), FillBehavior = FillBehavior.Stop };
            Storyboard.SetTarget(fade, part);
            Storyboard.SetTargetProperty(fade, "Opacity");
            (story ??= new Storyboard()).Children.Add(fade);
        }
        story?.Begin();
    }

    /// <summary>Hides the mouse pointer over full screen: a cursor that is closed draws nothing.</summary>
    private void ShowPointer(bool show)
    {
        try
        {
            if (show)
            {
                ProtectedCursor = null;
                return;
            }
            var none = InputSystemCursor.Create(InputSystemCursorShape.Arrow);
            ProtectedCursor = none;
            none.Dispose();
        }
        catch (Exception e)
        {
            Log.Info($"full screen: pointer: {e.GetType().Name}");
        }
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

    /// <summary>This PC's volume: full screen shows its song, also while the bar controls another device.</summary>
    private void ShowVolume()
    {
        _settingVolume = true;
        _volume.Value = Math.Round(Services.Transport.VolumeHere * 100);
        _settingVolume = false;
        _mute.Content = NowPlayingBar.VolumeGlyph(Services.Transport.VolumeHere);
        var label = Strings.T(Services.Transport.VolumeHere <= 0.001 ? "Unmute" : "Mute");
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
        _choose.Visibility = _alone && _player.HasTrack ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetColumn(_lyrics, side ? 1 : 0);
        Grid.SetColumnSpan(_lyrics, side ? 1 : 2);
        _lyrics.MaxWidth = side ? double.PositiveInfinity : 1400;
    }

    /// <summary>The next song's lyrics are there, or it has none: the song stays on the left either way. While
    /// they load, everything stays where it is.</summary>
    private void LyricsChanged()
    {
        var alone = !_player.HasLyrics && (_player.NoLyrics || !_player.HasTrack);
        if (alone == _alone || (!alone && !_player.HasLyrics && !_player.LyricsFailed)) return;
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
        if (e.PropertyName is nameof(PlayerViewModel.ShuffleMode) or nameof(PlayerViewModel.DiscoverRests) or nameof(PlayerViewModel.RepeatLabel) or nameof(PlayerViewModel.HasTrack)) ShowModes();
        if (e.PropertyName is nameof(PlayerViewModel.Volume)) ShowVolume();
        if (e.PropertyName is nameof(PlayerViewModel.HasLyrics) or nameof(PlayerViewModel.NoLyrics) or nameof(PlayerViewModel.LyricsFailed) or nameof(PlayerViewModel.HasTrack)) LyricsChanged();
        if (e.PropertyName is nameof(PlayerViewModel.IsPlaying) && IsOpen) Wake();
        if (e.PropertyName is nameof(PlayerViewModel.Title) or nameof(PlayerViewModel.Artist) or nameof(PlayerViewModel.AlbumTitle) or nameof(PlayerViewModel.Artwork) or nameof(PlayerViewModel.IsDiscovery)) UpdateTitle();
        else if (e.PropertyName is nameof(PlayerViewModel.Position) or nameof(PlayerViewModel.DurationSeconds)) UpdateProgress();
        else if (e.PropertyName is nameof(PlayerViewModel.PlayPauseGlyphText) or nameof(PlayerViewModel.PlayPauseLabel)) ShowPlay();
    }

    /// <summary>Play or Pause, as the bar's button says it.</summary>
    private void ShowPlay()
    {
        _playGlyph.Glyph = _player.PlayPauseGlyphText;
        if (_play is null) return;
        AutomationProperties.SetName(_play, _player.PlayPauseLabel);
        ToolTipService.SetToolTip(_play, _player.PlayPauseLabel);
    }

    private void UpdateTitle()
    {
        _title.Text = _player.Title;
        _artist.Text = _player.Artist;
        _album.Text = _player.AlbumTitle;
        _album.Visibility = _player.AlbumTitle.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _discovery.Visibility = _player.IsDiscovery ? Visibility.Visible : Visibility.Collapsed;
        ShowPlay();
        if (_player.Artwork != _coverUrl)
        {
            _coverUrl = _player.Artwork;
            Art.Set(_cover, _coverUrl, 1000, 1);
        }
        UpdateProgress();
    }

    private void UpdateProgress()
    {
        if (!IsOpen || _seeking) return;
        _settingSeek = true;
        _seek.Maximum = Math.Max(1, _player.DurationSeconds);
        _seek.Value = Math.Clamp(_player.Position, 0, _seek.Maximum);
        _seek.IsEnabled = _player.HasTrack;
        _settingSeek = false;
        _position.Text = _player.PositionText;
        _remaining.Text = _player.DurationText;
    }

    /// <summary>As big as fits: a third of the width, at most half the height.</summary>
    private void SizeCover()
    {
        var queue = _queue.Visibility == Visibility.Visible;
        // Below it: the title, the progress, the transport and the volume.
        var size = Math.Clamp(Math.Min(ActualWidth * (queue ? 0.25 : 0.3), Math.Min(ActualHeight * 0.48, ActualHeight - 480 - (_set.IsShown ? 58 : 0))), 180, 600);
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
