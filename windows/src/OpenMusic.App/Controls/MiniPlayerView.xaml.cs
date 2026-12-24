using System.ComponentModel;
using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;

namespace OpenMusic.App.Controls;

public sealed partial class MiniPlayerView : UserControl
{
    private bool _scrubbing;
    private Guid? _scrubbed;
    private bool _setting;

    public PlayerViewModel Player { get; } = App.Services.PlayerViewModel;

    public UIElement DragElement => DragRegion;

    public MiniPlayerView()
    {
        InitializeComponent();
        OpenMusic.App.Services.Strings.Localize(this);
        static void Label(FrameworkElement element, string name, string? shortcut)
        {
            AutomationProperties.SetName(element, name);
            ToolTipService.SetToolTip(element, shortcut is null ? name : Shortcuts.Tip(name, shortcut));
        }
        Label(BackButton, Strings.T("Back to Songless"), null);
        Label(PreviousButton, Strings.T("Previous"), "previous");
        Label(NextButton, Strings.T("Next"), "next");
        Label(VolumeButton, Strings.T("Volume"), null);
        AutomationProperties.SetName(Scrubber, Strings.T("Position"));
        AutomationProperties.SetName(VolumeSlider, Strings.T("Volume"));
        // The playback shortcuts (Space, Ctrl+arrows, M, …) work in this window too.
        Shortcuts.Register(MiniRoot, () => false, playbackOnly: true);
        AddHandler(PreviewKeyDownEvent, new KeyEventHandler((_, e) => Shortcuts.HandleSpace(XamlRoot, e)), true);
        // A drag only seeks when it ends; arrows and clicks on the track seek at once.
        Scrubber.AddHandler(PointerPressedEvent, new PointerEventHandler((_, _) => (_scrubbing, _scrubbed) = (true, App.Services.Player.CurrentEntry?.Uid)), true);
        Scrubber.AddHandler(PointerReleasedEvent, new PointerEventHandler((_, _) => EndScrub()), true);
        Scrubber.AddHandler(PointerCaptureLostEvent, new PointerEventHandler((_, _) => EndScrub()), true);
        Scrubber.ValueChanged += Scrubber_ValueChanged;
        // Behind the scrubber the cover is nearly black.
        _ = new FlowMarkerOverlay(Scrubber, () => App.Services.Player.Current?.Id, () => true,
            () => ArtworkPalette.Mix(Player.Palette.Bottom, Windows.UI.Color.FromArgb(255, 0, 0, 0), 0.75));
        TracklistMarks.Attach(Scrubber);
        InitAdjust();
        Player.PropertyChanged += Player_PropertyChanged;
        Unloaded += (_, _) => Player.PropertyChanged -= Player_PropertyChanged;
        App.Services.LiveLyrics.Changed += ShowLiveLine;
        Unloaded += (_, _) => App.Services.LiveLyrics.Changed -= ShowLiveLine;
        ShowLiveLine();
        SetScrubber();
        UpdateVolumeGlyph();
        // Start with focus on Play, without a keyboard focus rectangle on the first button.
        Loaded += (_, _) => PlayButton.Focus(FocusState.Programmatic);
    }

    /// <summary>Lyrics in Media Controls: the sung line stands where the artist does.</summary>
    private void ShowLiveLine()
    {
        var line = App.Services.LiveLyrics.Line;
        LiveLineText.Text = line ?? "";
        LiveLineText.Visibility = line is null ? Visibility.Collapsed : Visibility.Visible;
        ArtistText.Visibility = line is null ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The song's own start and end on the scrubber, and its tempo between the times while it isn't 1x.</summary>
    private void InitAdjust()
    {
        _ = new TrimHandles(Scrubber, (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["NowPlayingTextBrush"]);
        Times.Children.Add(new TempoBadge { Height = 18, HorizontalAlignment = HorizontalAlignment.Center });
    }

    private void Player_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlayerViewModel.Position) or nameof(PlayerViewModel.DurationSeconds) && !_scrubbing) SetScrubber();
        if (e.PropertyName is nameof(PlayerViewModel.Volume)) UpdateVolumeGlyph();
    }

    private void SetScrubber()
    {
        _setting = true;
        // Set here, not bound (as in the bar).
        Scrubber.Maximum = Player.DurationSeconds;
        Scrubber.Value = Math.Min(Player.Position, Scrubber.Maximum);
        _setting = false;
    }

    private void Scrubber_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_setting) return;
        if (_scrubbing)
        {
            PositionLabel.Text = Format.Time(e.NewValue);
            return;
        }
        Player.Seek(e.NewValue);
    }

    private void EndScrub()
    {
        if (!_scrubbing) return;
        _scrubbing = false;
        // Another song came meanwhile (as in the bar).
        if (_scrubbed != App.Services.Player.CurrentEntry?.Uid) SetScrubber();
        else Player.Seek(Scrubber.Value);
    }

    private void UpdateVolumeGlyph() => VolumeButton.Content = NowPlayingBar.VolumeGlyph(App.Services.Player.Volume);

    private void VolumeFlyout_Opening(object? sender, object e)
    {
        _setting = true;
        VolumeSlider.Value = Math.Round(App.Services.Player.Volume * 100);
        _setting = false;
    }

    private void VolumeSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_setting) return;
        App.Services.Player.Volume = (float)(e.NewValue / 100);
        UpdateVolumeGlyph();
    }

    private void BackToMain_Click(object sender, RoutedEventArgs e)
    {
        App.MainWindow?.Activate();
        App.MainWindow?.MiniPlayer?.Close();
    }
}
