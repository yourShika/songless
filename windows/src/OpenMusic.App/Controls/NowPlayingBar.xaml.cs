using System.ComponentModel;
using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;

namespace OpenMusic.App.Controls;

public sealed partial class NowPlayingBar : UserControl
{
    private bool _scrubbing;
    private bool _settingScrubber;
    private Guid? _scrubbed;

    public PlayerViewModel ViewModel { get; } = App.Services.PlayerViewModel;

    public event Action<bool>? LyricsToggled;
    public event Action<bool>? QueueToggled;
    public event Action? NowPlayingRequested;
    public event Action? MiniPlayerRequested;

    public NowPlayingBar()
    {
        InitializeComponent();
        OpenMusic.App.Services.Strings.Localize(this);
        ViewModel.PropertyChanged += ViewModel_PropertyChanged;
        // The slider handles pointer events itself; listen to handled ones too, so a drag only seeks when it ends.
        Scrubber.AddHandler(PointerPressedEvent, new PointerEventHandler((_, _) => (_scrubbing, _scrubbed) = (true, App.Services.Player.CurrentEntry?.Uid)), true);
        Scrubber.AddHandler(PointerReleasedEvent, new PointerEventHandler((_, _) => EndScrub()), true);
        Scrubber.AddHandler(PointerCaptureLostEvent, new PointerEventHandler((_, _) => EndScrub()), true);
        Scrubber.ValueChanged += Scrubber_ValueChanged;
        SetScrubber(ViewModel.Position);
        _ = new FlowMarkerOverlay(Scrubber, () => App.Services.Player.Current?.Id,
            // Full screen lies over it.
            () => !ShellPage.Current.IsFullscreenLyricsOpen && WindowSight.IsSeenNow());
        TracklistMarks.Attach(Scrubber);
        // The scrubber's played part takes the song's color (Settings › Now Playing): one brush behind every state of
        // the track and thumb, recolored in place, so the color flows from song to song.
        foreach (var key in TintKeys) Scrubber.Resources[key] = _tint;
        ViewModel.PaletteChanged += _ => UpdateTint(animate: true);
        App.Services.Settings.Changed += () => UpdateTint(animate: true);
        ActualThemeChanged += (_, _) => UpdateTint(animate: false);
        UpdateTint(animate: false);
        UpdateServiceMark();
        SetLabels();
        ShowModes();
        AccentColor.Changed += () => UpdateTint(animate: true);
        VolumeButton.ContextFlyout = CreateVolumeFlyout();
        VolumeWheel.Attach(VolumeSlider, ChangeVolume);
        VolumeWheel.Attach(VolumeButton, ChangeVolume);
        SyncVolume();
        InitSleepTimer();
        InitRemote();
        InitAdjust();
    }

    /// <summary>Names and tooltips, the shortcut in each tooltip from <see cref="Shortcuts"/>.</summary>
    private void SetLabels()
    {
        static void Label(FrameworkElement element, string name, string? shortcut = null)
        {
            AutomationProperties.SetName(element, name);
            ToolTipService.SetToolTip(element, shortcut is null ? name : Shortcuts.Tip(name, shortcut));
        }
        Label(PreviousButton, Strings.T("Previous"), "previous");
        Label(NextButton, Strings.T("Next"), "next");
        Label(LyricsButton, Strings.T("Lyrics"), "lyrics");
        Label(QueueButton, Strings.T("Playing Next"), "queue");
        Label(DevicesButton, Strings.T("Devices"), "devices");
        Label(MiniButton, Strings.T("Mini Player"), "mini");
        Label(MoreButton, Strings.T("More"));
        ToolTipService.SetToolTip(ArtistLink, Strings.T("Go to Artist"));
        AutomationProperties.SetName(Scrubber, Strings.T("Position"));
        AutomationProperties.SetName(VolumeSlider, Strings.T("Volume"));
        SetNowPlayingOpen(false);
    }

    private static readonly string[] TintKeys =
    [
        "SliderTrackValueFill", "SliderTrackValueFillPointerOver", "SliderTrackValueFillPressed",
        "SliderThumbBackground", "SliderThumbBackgroundPointerOver", "SliderThumbBackgroundPressed",
    ];

    private readonly Microsoft.UI.Xaml.Media.SolidColorBrush _tint = new(Windows.UI.Color.FromArgb(255, 0x7E, 0xCE, 0xC8));
    private Microsoft.UI.Xaml.Media.Animation.Storyboard? _tintStory;

    /// <summary>The song's accent on dark, deepened on light (the accent is lifted toward white for dark backdrops);
    /// the app's accent when the setting is off or nothing plays.</summary>
    public static Windows.UI.Color TintFor(ArtworkPalette palette, bool dark, bool songColored)
    {
        if (!songColored || ReferenceEquals(palette, ArtworkPalette.Songless)) return AccentColor.Fill(dark ? ElementTheme.Dark : ElementTheme.Light);
        return dark ? palette.Accent : ArtworkPalette.Mix(palette.Accent, Windows.UI.Color.FromArgb(255, 0, 0, 0), 0.5);
    }

    private void UpdateTint(bool animate)
    {
        var target = TintFor(ViewModel.Palette, ActualTheme == ElementTheme.Dark, App.Services.Settings.Values.SongColoredProgress);
        var from = _tint.Color;
        _tintStory?.Stop();
        _tint.Color = target;
        if (!animate || !Motion.Enabled || from == target) return;
        // The brush belongs to no element the compositor could animate it on, so the UI thread does.
        var anim = new Microsoft.UI.Xaml.Media.Animation.ColorAnimation
        {
            From = from, To = target, Duration = TimeSpan.FromMilliseconds(900), EnableDependentAnimation = true,
            FillBehavior = Microsoft.UI.Xaml.Media.Animation.FillBehavior.Stop,
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(anim, _tint);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(anim, "Color");
        var story = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        story.Children.Add(anim);
        _tintStory = story;
        story.Begin();
    }

    private void UpdateServiceMark()
    {
        ServiceMark.Content = ViewModel.Service is { } service ? BrandMarks.For(service, 12) : null;
        ServiceMark.Visibility = ViewModel.Service is null ? Visibility.Collapsed : Visibility.Visible;
        ToolTipService.SetToolTip(ServiceMark, string.IsNullOrEmpty(ViewModel.ServiceName) ? null : ViewModel.ServiceName);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ServiceMark, ViewModel.ServiceName);
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlayerViewModel.Position) or nameof(PlayerViewModel.DurationSeconds) && !_scrubbing)
            SetScrubber(ViewModel.Position);
        if (e.PropertyName is nameof(PlayerViewModel.Service) or nameof(PlayerViewModel.ServiceName)) UpdateServiceMark();
        if (e.PropertyName is nameof(PlayerViewModel.ShuffleMode) or nameof(PlayerViewModel.DiscoverRests) or nameof(PlayerViewModel.RepeatLabel)) ShowModes();
        if (e.PropertyName is nameof(PlayerViewModel.HasTrack)) LayoutSides();
        if (e.PropertyName is nameof(PlayerViewModel.Volume) && RemoteDevice is null) SyncVolume();
    }

    private void SetScrubber(double value)
    {
        _settingScrubber = true;
        // Set here, not bound: a shorter song pulls the thumb back to its end, which would count as a seek.
        Scrubber.Maximum = ViewModel.DurationSeconds;
        Scrubber.Value = Math.Min(value, Scrubber.Maximum);
        _settingScrubber = false;
    }

    private void Scrubber_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_settingScrubber) return;
        if (_scrubbing)
        {
            PositionLabel.Text = Format.Time(e.NewValue);
            return;
        }
        // Keyboard (arrows, Page Up/Down) or a click on the track.
        ViewModel.Seek(e.NewValue);
    }

    private void EndScrub()
    {
        if (!_scrubbing) return;
        _scrubbing = false;
        // Another song came while the thumb was held: the place was one in the last song.
        if (_scrubbed != App.Services.Player.CurrentEntry?.Uid) SetScrubber(ViewModel.Position);
        else ViewModel.Seek(Scrubber.Value);
    }

    private void TrackButton_Click(object sender, RoutedEventArgs e) => NowPlayingRequested?.Invoke();

    public static Visibility HasText(string text) => text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    private void ArtistLink_Click(object sender, RoutedEventArgs e)
    {
        if (App.Services.Player.Current is { } track) _ = MediaMenus.GoToArtistAsync(track);
    }

    private void MoreButton_Click(object sender, RoutedEventArgs e)
    {
        if (App.Services.Player.Current is { } track)
            MediaMenus.ForTrack(track).ShowAt(MoreButton, new FlyoutShowOptions { Placement = FlyoutPlacementMode.Top });
    }

    /// <summary>A right click (or the menu key) on the song: its menu, as everywhere else.</summary>
    private void SongSide_ContextRequested(UIElement sender, ContextRequestedEventArgs e)
    {
        if (App.Services.Player.Current is not { } track) return;
        var menu = MediaMenus.ForTrack(track);
        if (e.TryGetPosition(TrackButton, out var point)) menu.ShowAt(TrackButton, new FlyoutShowOptions { Position = point });
        else menu.ShowAt(TrackButton, new FlyoutShowOptions { Placement = FlyoutPlacementMode.Top });
        e.Handled = true;
    }

    private void RepeatButton_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.CycleRepeat();
        if (ViewModel.DiscoverRests) SayDiscover();
    }

    private void ShuffleButton_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.CycleShuffle();
        if (ViewModel.ShuffleMode == OpenMusic.Core.ShuffleMode.Discover) SayDiscover();
    }

    private void SayDiscover() => ShellPage.Current.ShowNotice(Strings.T(ViewModel.DiscoverRests
        ? "Shuffle & Discover: rests while the playlist repeats"
        : "Shuffle & Discover: a new song that fits after every one or two."), InfoBarSeverity.Informational);

    /// <summary>Shuffle and repeat as they are now, with their state in the name and tooltip.</summary>
    private void ShowModes()
    {
        ShuffleButton.Show("\uE8B1", ViewModel.ShuffleMode != OpenMusic.Core.ShuffleMode.Off, ViewModel.ShuffleMode == OpenMusic.Core.ShuffleMode.Discover);
        RepeatButton.Show(ViewModel.RepeatGlyph, ViewModel.IsRepeatOn);
        foreach (var (button, label) in new[] { (ShuffleButton, ViewModel.ShuffleLabel), (RepeatButton, ViewModel.RepeatLabel) })
        {
            AutomationProperties.SetName(button, label);
            ToolTipService.SetToolTip(button, label);
        }
    }

    private void LyricsButton_Click(object sender, RoutedEventArgs e) => LyricsToggled?.Invoke(LyricsButton.IsChecked == true);

    private void QueueButton_Click(object sender, RoutedEventArgs e) => QueueToggled?.Invoke(QueueButton.IsChecked == true);

    private void DevicesFlyout_Opening(object? sender, object e) => DevicesFlyout.Content = new DevicesView { Compact = true };

    // The view stops its one-second tick when it leaves the tree.
    private void DevicesFlyout_Closed(object? sender, object e) => DevicesFlyout.Content = null;

    public void ShowDevices()
    {
        if (DevicesButton.Visibility == Visibility.Visible) DevicesFlyout.ShowAt(DevicesButton);
        else ShellPage.Current.Navigate("devices");
    }

    public void CloseDevices() => DevicesFlyout.Hide();

    private void MiniButton_Click(object sender, RoutedEventArgs e) => MiniPlayerRequested?.Invoke();

    /// <summary>Reflects on the two toggles whether the lyrics and the queue show (with Now Playing open, both can).</summary>
    public void SetPaneState(bool lyrics, bool queue)
    {
        LyricsButton.IsChecked = lyrics;
        QueueButton.IsChecked = queue;
    }

    public void SetNowPlayingOpen(bool open)
    {
        var label = open ? Strings.T("Close Now Playing") : Strings.T("Now Playing");
        TrackToolTip.Content = Shortcuts.Tip(label, "nowplaying");
        AutomationProperties.SetName(TrackButton, label);
    }

    private bool _wide = true;

    /// <summary>Narrow windows drop the inline volume slider (the button opens the volume panel) and shrink the scrubber.</summary>
    public void LayoutForWidth(double width)
    {
        _wide = width >= 1180;
        ShowVolume();
        SyncVolume();
        _hasDevicesRoom = width >= 900;
        ShowDevicesButton();
        Center.Width = width switch { >= 1280 => 560, >= 1000 => 440, >= 880 => 360, >= 720 => 300, _ => 260 };
        if (_remoteCenter is not null) _remoteCenter.Width = Center.Width;
        _side = (width - Center.Width - 28 - 24) / 2;
        LayoutSides();
    }

    private bool _hasDevicesRoom = true;

    /// <summary>Narrow windows leave it out, except while the bar is another device's remote: only Volume is beside it then.</summary>
    private void ShowDevicesButton() => DevicesButton.Visibility = _hasDevicesRoom || RemoteDevice is not null ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>The room on either side of the transport.</summary>
    private double _side;

    private void LayoutSides()
    {
        var more = ViewModel.HasTrack && _side >= 300;
        MoreButton.Visibility = more ? Visibility.Visible : Visibility.Collapsed;
        // The song's title trims before the heart (and the menu) beside it would be pushed under the transport.
        TrackButton.MaxWidth = Math.Max(140, _side - (more ? 82 : 44));
        Discovery.Short = TrackButton.MaxWidth < 260;
        ShowSleepTimer();
    }

    // MARK: Sleep timer

    private DispatcherQueueTimer? _sleepTick;

    private void InitSleepTimer()
    {
        SleepButton.Flyout = SleepTimerMenu.Build();
        App.Services.Player.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(OpenMusic.Core.PlayerController.SleepTimer)) ShowSleepTimer();
        };
        ShowSleepTimer();
    }

    /// <summary>The moon, with the time left beside it where the right side has room (the volume slider gives up a little).
    /// The tooltip says it at any width.</summary>
    private void ShowSleepTimer()
    {
        var on = SleepTimerMenu.IsOn;
        SleepOnIcon.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        SleepOffIcon.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        var label = Strings.T("Sleep Timer");
        var name = SleepTimerMenu.Status() is { } status ? $"{label}: {status}" : label;
        AutomationProperties.SetName(SleepButton, name);
        ToolTipService.SetToolTip(SleepButton, name);

        SleepText.Text = SleepTimerMenu.Remaining();
        SleepText.Visibility = HasText(SleepText.Text);
        double width = 34, slider = 96;
        if (SleepText.Text.Length > 0)
        {
            SleepText.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            var others = (DevicesButton.Visibility == Visibility.Visible ? 5 : 4) * 36 + (_wide ? 106 : 0);
            // The moon, the gap, the text and the button's own edges.
            width = 15 + 6 + Math.Ceiling(SleepText.DesiredSize.Width) + 16;
            if (others + width > _side && _wide) slider = 60;
            if (others + width - (96 - slider) > _side)
            {
                SleepText.Visibility = Visibility.Collapsed;
                (width, slider) = (34, 96);
            }
        }
        SleepButton.Width = width;
        VolumeSlider.Width = slider;

        _sleepTick?.Stop();
        if (App.Services.Player.SleepTimerRemaining is not { } left) return;
        if (_sleepTick is null)
        {
            _sleepTick = DispatcherQueue.CreateTimer();
            _sleepTick.IsRepeating = false;
            _sleepTick.Tick += (_, _) => ShowSleepTimer();
        }
        // Once a minute, and every second only in the last one.
        _sleepTick.Interval = TimeSpan.FromSeconds(OpenMusic.Core.Support.SleepCountdown.UntilChange(left) + 0.02);
        _sleepTick.Start();
    }

    // MARK: Volume

    private bool _settingVolume;
    private Slider? _flyoutSlider;
    private Button? _flyoutMute;
    private ComboBox? _outputBox;
    private DispatcherQueueTimer? _remoteVolumeSend;
    private double _pendingVolume;

    /// <summary>The speaker glyph for a volume of 0…1.</summary>
    public static string VolumeGlyph(double volume) => volume switch
    {
        <= 0.001 => "\uE74F",
        < 0.34 => "\uE993",
        < 0.67 => "\uE994",
        _ => "\uE995",
    };

    /// <summary>Shows the volume of what the bar controls (this PC, or the remote device) on the button and sliders.</summary>
    /// <summary>The volume slider when the bar is wide, the button always, both only for a device whose volume can be set.</summary>
    private void ShowVolume()
    {
        var has = RemoteHasVolume;
        VolumeButton.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        VolumeSlider.Visibility = has && _wide ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SyncVolume()
    {
        var volume = Transport.Volume;
        _settingVolume = true;
        VolumeSlider.Value = Math.Round(volume * 100);
        if (_flyoutSlider is not null) _flyoutSlider.Value = Math.Round(volume * 100);
        _settingVolume = false;
        VolumeButton.Content = VolumeGlyph(volume);
        var mute = Transport.IsMuted ? Strings.T("Unmute") : Strings.T("Mute");
        // Wide, the button mutes; narrow, it opens the volume panel (Mute is in there).
        var label = _wide ? mute : Strings.T("Volume");
        AutomationProperties.SetName(VolumeButton, label);
        ToolTipService.SetToolTip(VolumeButton, _wide ? Shortcuts.Tip(mute, "mute") : label);
        if (_flyoutMute is not null)
        {
            _flyoutMute.Content = VolumeGlyph(volume);
            AutomationProperties.SetName(_flyoutMute, mute);
            ToolTipService.SetToolTip(_flyoutMute, Shortcuts.Tip(mute, "mute"));
        }
    }

    private void VolumeButton_Click(object sender, RoutedEventArgs e)
    {
        if (_wide)
        {
            Transport.ToggleMute();
            SyncVolume();
        }
        else VolumeButton.ContextFlyout.ShowAt(VolumeButton, new FlyoutShowOptions { Placement = FlyoutPlacementMode.Top });
    }

    private void VolumeSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e) => SetVolumeFromSlider(e.NewValue);

    /// <summary>The mouse wheel over the speaker or its slider.</summary>
    private void ChangeVolume(double by)
    {
        if (RemoteDevice is null)
        {
            Transport.VolumeBy(by);
            SyncVolume();
            return;
        }
        // Several notches in a row add up before the device has answered the first.
        var from = _remoteVolumeSend is { IsRunning: true } ? _pendingVolume : Transport.Volume;
        var to = Math.Round(Math.Clamp(from + by, 0, 1) * 100);
        _settingVolume = true;
        VolumeSlider.Value = to;
        if (_flyoutSlider is not null) _flyoutSlider.Value = to;
        _settingVolume = false;
        SetVolumeFromSlider(to);
    }

    private void SetVolumeFromSlider(double value)
    {
        if (_settingVolume) return;
        if (RemoteDevice is null)
        {
            Transport.SetVolume(value / 100);
            SyncVolume();
            return;
        }
        // A remote device gets the volume a few times a second while dragging, not on every pixel.
        _pendingVolume = value / 100;
        VolumeButton.Content = VolumeGlyph(_pendingVolume);
        if (_remoteVolumeSend is null)
        {
            _remoteVolumeSend = DispatcherQueue.CreateTimer();
            _remoteVolumeSend.Interval = TimeSpan.FromMilliseconds(150);
            _remoteVolumeSend.IsRepeating = false;
            _remoteVolumeSend.Tick += (_, _) => Transport.SetVolume(_pendingVolume);
        }
        _remoteVolumeSend.Start();
    }

    /// <summary>The volume panel: mute, the slider, and which speakers this PC plays on.</summary>
    private Flyout CreateVolumeFlyout()
    {
        var panel = new StackPanel { Spacing = 10, Width = 260 };
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _flyoutMute = new Button { Style = (Style)Application.Current.Resources["BarIconButtonStyle"], VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAutomationId(_flyoutMute, "VolumeMute");
        _flyoutMute.Click += (_, _) =>
        {
            Transport.ToggleMute();
            SyncVolume();
        };
        _flyoutSlider = new Slider { Minimum = 0, Maximum = 100, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(_flyoutSlider, Strings.T("Volume"));
        _flyoutSlider.ValueChanged += (_, e) => SetVolumeFromSlider(e.NewValue);
        VolumeWheel.Attach(row, ChangeVolume);
        Grid.SetColumn(_flyoutSlider, 1);
        row.Children.Add(_flyoutMute);
        row.Children.Add(_flyoutSlider);
        panel.Children.Add(row);
        _outputBox = new ComboBox { Header = Strings.T("Output Device"), HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetAutomationId(_outputBox, "OutputDevice");
        panel.Children.Add(_outputBox);
        // win-eq: the equalizer, a click away from the volume (Settings › Equalizer).
        var equalizer = new HyperlinkButton { Padding = new Thickness(0, 2, 0, 2) };
        AutomationProperties.SetAutomationId(equalizer, "VolumeEqualizer");
        var flyout = new Flyout { Content = panel, Placement = FlyoutPlacementMode.Top };
        equalizer.Click += (_, _) =>
        {
            flyout.Hide();
            ShellPage.Current.Navigate("settings", "equalizer");
        };
        panel.Children.Add(equalizer);
        flyout.Opening += async (_, _) =>
        {
            SyncVolume();
            // The speakers are this PC's: a remote device's output isn't ours to pick.
            _outputBox.Visibility = RemoteDevice is null ? Visibility.Visible : Visibility.Collapsed;
            equalizer.Visibility = _outputBox.Visibility;
            equalizer.Content = $"{Strings.T("Equalizer")}: {Pages.SettingsPage.EqualizerSummary()}";
            if (RemoteDevice is null) await OutputDevices.FillAsync(_outputBox);
        };
        return flyout;
    }
}
