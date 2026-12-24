using System.ComponentModel;
using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace OpenMusic.App.Controls;

public sealed partial class NowPlayingView : UserControl
{
    private double _side = 420;
    private Border? _cover;
    private Uri? _coverArt;
    private bool _shown;

    public PlayerViewModel Player { get; } = App.Services.PlayerViewModel;

    public event Action? CloseRequested;

    /// <summary>The lyrics beside the cover, or instead of it (the bar's Lyrics button); kept while the app runs. A song
    /// without lyrics shows its cover all the same.</summary>
    public bool ShowsLyrics
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            UpdateMiddle(animate: true);
        }
    }

    private bool LyricsInMiddle => ShowsLyrics && Player.HasTrack && !Player.NoLyrics;

    /// <summary>Room for the song on the left and its lyrics on the right, as in full screen.</summary>
    private static bool Beside(Windows.Foundation.Size size) => size.Width >= 900 && size.Height >= 420;

    private Windows.Foundation.Size Size => new(ActualWidth, ActualHeight);

    private Storyboard? _artMove;
    private Storyboard? _shadeFade;

    /// <summary>The song alone, or with its lyrics. While the next song's lyrics load they stay (the view says so), so the
    /// cover doesn't jump to the middle and back between two songs.</summary>
    private void UpdateMiddle(bool animate)
    {
        var lyrics = LyricsInMiddle;
        var note = ShowsLyrics && Player.NoLyrics ? Visibility.Visible : Visibility.Collapsed;
        var noted = LyricsNote.Visibility != note;
        if (noted) LyricsNote.Visibility = note;
        if (lyrics == (LyricsPanel.Visibility == Visibility.Visible))
        {
            if (noted) LayoutFor(Size);
            return;
        }
        animate = animate && _shown && Motion.Enabled;
        var stays = ArtPanel.Visibility == Visibility.Visible && Beside(Size);
        var from = stays ? ArtPanel.TransformToVisual(Layout).TransformPoint(default) : default;
        var side = _side;
        _artMove?.Stop();
        _artMove = null;
        LyricsPanel.Visibility = lyrics ? Visibility.Visible : Visibility.Collapsed;
        LayoutFor(Size);
        UpdateShade(animate);
        if (lyrics) DispatcherQueue.TryEnqueue(() => Lyrics.ScrollTo(Player.CurrentLyricIndex, animate: false));
        if (!animate) return;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var story = new Storyboard();
        if (lyrics || !stays) Add(story, lyrics ? LyricsPanel : ArtPanel, "Opacity", 0, 1, 320, ease);
        if (stays)
        {
            // The song glides aside for the lyrics, or back to the middle.
            Layout.UpdateLayout();
            var to = ArtPanel.TransformToVisual(Layout).TransformPoint(default);
            var scale = _canvasLayout ? 1 : side / _side;
            Add(story, ArtMove, "TranslateX", from.X - to.X, 0, 420, ease);
            Add(story, ArtMove, "TranslateY", from.Y - to.Y, 0, 420, ease);
            Add(story, ArtMove, "ScaleX", scale, 1, 420, ease);
            Add(story, ArtMove, "ScaleY", scale, 1, 420, ease);
        }
        _artMove = story;
        story.Begin();
    }

    /// <summary>Darker behind the lyrics: a lot over a Canvas, a little over the song's own colors.</summary>
    private void UpdateShade(bool animate)
    {
        var to = !LyricsInMiddle ? 0 : Canvas.Fills ? 0.55 : 0.3;
        var from = LyricsShade.Opacity;
        _shadeFade?.Stop();
        _shadeFade = null;
        LyricsShade.Opacity = to;
        if (!animate || from == to) return;
        _shadeFade = new Storyboard();
        Add(_shadeFade, LyricsShade, "Opacity", from, to, 420, new CubicEase { EasingMode = EasingMode.EaseOut });
        _shadeFade.Begin();
    }

    public NowPlayingView()
    {
        InitializeComponent();
        OpenMusic.App.Services.Strings.Localize(this);
        Lyrics.SetType("large");
        SizeChanged += (_, e) => LayoutFor(e.NewSize);
        Player.PaletteChanged += p => Backdrop.Show(p, animate: true);
        Player.TrackChanged += forward => SlideCover(forward);
        Player.PropertyChanged += Player_PropertyChanged;
        Backdrop.Show(Player.Palette, animate: false);
        ShowCover(Player.Artwork, animate: false, forward: true);
        UpdateServiceMark();
        CoverHost.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
        SetHost.Child = _set;
        var flow = new FlowLine(SourceText);
        Grid.SetColumn(flow, 3);
        SourceRow.Children.Add(flow);
        _set.Toggled += () => LayoutFor(new Windows.Foundation.Size(ActualWidth, ActualHeight));
        // Over the song's colors, under the Canvas' curtain with them.
        var lights = new SoundPictureView();
        CanvasCurtain.Children.Add(lights);
        Canvas = new CanvasLayer(CanvasHost, CanvasCurtain, CanvasScrim, CanvasMark, CanvasMarkText) { Lights = lights };
        Canvas.FillsChanged += UpdateCanvasLayout;
        var close = Strings.T("Close Now Playing");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(CloseButton, close);
        ToolTipService.SetToolTip(CloseButton, Shortcuts.Tip(close, "close"));
        var fullscreen = Strings.T("Full-Screen Lyrics");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(FullscreenButton, fullscreen);
        ToolTipService.SetToolTip(FullscreenButton, Shortcuts.Tip(fullscreen, "fullscreenlyrics"));
        ChooseLyricsText.Text = Strings.T("Choose Lyrics…").Replace(' ', '\u00a0');
        var more = Strings.T("More");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(MoreButton, more);
        ToolTipService.SetToolTip(MoreButton, more);
        ShowSourceTip();
        ToolTipService.SetToolTip(TitleLink, Strings.T("Go to Album"));
        ToolTipService.SetToolTip(ArtistLink, Strings.T("Go to Artist"));
    }

    /// <summary>The song has none, or the listener wanted none: the way to others, and back.</summary>
    private void ChooseLyrics_Click(Microsoft.UI.Xaml.Documents.Hyperlink sender, Microsoft.UI.Xaml.Documents.HyperlinkClickEventArgs e)
    {
        if (App.Services.Player.Current is { } track) _ = LyricsVersionsDialog.ShowAsync(XamlRoot, track);
    }

    private void Fullscreen_Click(object sender, RoutedEventArgs e) => ShellPage.Current.ShowFullscreenLyrics(true);

    private void TitleLink_Click(object sender, RoutedEventArgs e)
    {
        if (App.Services.Player.Current is { } track) _ = MediaMenus.GoToAlbumAsync(track);
    }

    private void ArtistLink_Click(object sender, RoutedEventArgs e)
    {
        if (App.Services.Player.Current is { } track) _ = MediaMenus.GoToArtistAsync(track);
    }

    private void More_Click(object sender, RoutedEventArgs e)
    {
        if (App.Services.Player.Current is { } track) MediaMenus.ForTrack(track).ShowAt(MoreButton);
    }

    /// <summary>In a small window the title needs the width more than the menu, which a right click opens there too.</summary>
    private void ShowMore() =>
        MoreButton.Visibility = Player.HasTrack && (_canvasLayout ? ArtPanel.Width : _sideBySide ? SongPanel.Width : _side) >= 260 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Where the song plays from, in full: the line itself may be cut off.</summary>
    private void ShowSourceTip() => ToolTipService.SetToolTip(SourceText, Player.SourceLabel.Length > 0 ? Player.SourceLabel : null);

    private void Layout_ContextRequested(UIElement sender, Microsoft.UI.Xaml.Input.ContextRequestedEventArgs e)
    {
        if (!_canvasLayout || ArtPanel.Visibility == Visibility.Collapsed || App.Services.Player.Current is not { } track) return;
        var placed = e.TryGetPosition(Layout, out var point);
        // The lyrics' side is the lyrics' own.
        if (placed && LyricsInMiddle && point.X > Layout.Padding.Left + _side) return;
        var menu = MediaMenus.ForTrack(track);
        if (placed) menu.ShowAt(Layout, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = point });
        else menu.ShowAt(SongPanel);
        e.Handled = true;
    }

    private void Cover_ContextRequested(UIElement sender, Microsoft.UI.Xaml.Input.ContextRequestedEventArgs e)
    {
        if (App.Services.Player.Current is not { } track) return;
        var menu = MediaMenus.ForTrack(track);
        if (e.TryGetPosition(CoverHost, out var point)) menu.ShowAt(CoverHost, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = point });
        else menu.ShowAt(CoverHost);
        e.Handled = true;
    }

    /// <summary>The music video's loop behind Now Playing.</summary>
    internal CanvasLayer Canvas { get; }

    private readonly TracklistRow _set = new("NowPlaying") { Margin = new Thickness(0, 10, 0, 0) };

    private void Player_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PlayerViewModel.Artwork):
                // A cover that arrives later for the same song (found by search) replaces it in place.
                if (_cover is not null && Player.Artwork != _coverArt) SetCoverImage(_cover, Player.Artwork);
                _coverArt = Player.Artwork;
                break;
            case nameof(PlayerViewModel.Service) or nameof(PlayerViewModel.ServiceName):
                UpdateServiceMark();
                break;
            case nameof(PlayerViewModel.SourceLabel):
                ShowSourceTip();
                break;
            case nameof(PlayerViewModel.Title) when _shown:
                // Its title may take a line more or less than the last one's.
                DispatcherQueue.TryEnqueue(() => LayoutFor(Size));
                break;
            case nameof(PlayerViewModel.NoLyrics) or nameof(PlayerViewModel.HasTrack):
                UpdateMiddle(animate: true);
                ShowMore();
                break;
            case nameof(PlayerViewModel.IsPlaying):
                // Playing, the cover sits full size; paused, it settles back a little (as on the iPhone).
                ScaleCover(Player.IsPlaying || !Player.HasTrack ? 1 : 0.92);
                break;
        }
    }

    public void OnShown()
    {
        _shown = true;
        DispatcherQueue.TryEnqueue(() => Lyrics.ScrollTo(Player.CurrentLyricIndex, animate: false));
        ScaleCover(Player.IsPlaying || !Player.HasTrack ? 1 : 0.92, animate: false);
        Canvas.SetVisible(true);
    }

    public void OnHidden()
    {
        _shown = false;
        Canvas.SetVisible(false);
    }

    // MARK: Canvas instead of the cover

    /// <summary>No cover, the song's title at the foot of the Canvas (what is laid out now).</summary>
    private bool _canvasLayout;
    private Storyboard? _coverFade;
    private Storyboard? _songMove;

    private static readonly Windows.UI.ViewManagement.AccessibilitySettings Accessibility = new();

    private static bool HighContrast
    {
        get
        {
            try { return Accessibility.HighContrast; }
            catch (Exception) { return false; }
        }
    }

    /// <summary>The Canvas came or went: the cover fades out and the title glides down to the foot of the picture, or both
    /// come back. Either way round at any moment: a change halfway through starts from what is wanted now.</summary>
    private void UpdateCanvasLayout()
    {
        UpdateShade(_shown && Motion.Enabled);
        // High Contrast hides the Canvas, so the cover stays.
        var canvas = Canvas.Fills && !HighContrast;
        _coverFade?.Stop();
        _coverFade = null;
        CoverHost.Opacity = 1;
        if (canvas == _canvasLayout) return;
        var animate = _shown && Motion.Enabled && ArtPanel.Visibility == Visibility.Visible;
        if (!animate)
        {
            SetCanvasLayout(canvas, animate: false);
            return;
        }
        if (!canvas) SetCanvasLayout(false, animate: true);
        var fade = new Storyboard();
        Add(fade, CoverHost, "Opacity", canvas ? 1 : 0, canvas ? 0 : 1, canvas ? 240 : 360, new CubicEase { EasingMode = EasingMode.EaseOut });
        if (canvas)
            fade.Completed += (_, _) =>
            {
                if (!ReferenceEquals(fade, _coverFade)) return;
                _coverFade = null;
                SetCanvasLayout(true, animate: true);
                fade.Stop();
            };
        _coverFade = fade;
        fade.Begin();
    }

    private void SetCanvasLayout(bool canvas, bool animate)
    {
        var from = animate ? SongPanel.TransformToVisual(Layout).TransformPoint(default) : default;
        _artMove?.Stop();
        _artMove = null;
        _songMove?.Stop();
        _songMove = null;
        _canvasLayout = canvas;
        CoverHost.Visibility = canvas ? Visibility.Collapsed : Visibility.Visible;
        ArtPanel.VerticalAlignment = canvas ? VerticalAlignment.Bottom : VerticalAlignment.Center;
        LayoutFor(Size);
        if (!animate) return;
        Layout.UpdateLayout();
        var to = SongPanel.TransformToVisual(Layout).TransformPoint(default);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var story = new Storyboard();
        Add(story, SongMove, "X", from.X - to.X, 0, 420, ease);
        Add(story, SongMove, "Y", from.Y - to.Y, 0, 420, ease);
        _songMove = story;
        story.Begin();
    }

    private void UpdateServiceMark()
    {
        ServiceMark.Content = Player.Service is { } service ? BrandMarks.For(service, 12) : null;
        ToolTipService.SetToolTip(ServiceChip, string.IsNullOrEmpty(Player.ServiceName) ? null : Player.ServiceName);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ServiceChip, Player.ServiceName);
    }

    // MARK: Cover

    private Border MakeCover(Uri? art)
    {
        var border = new Border
        {
            Width = _side,
            Height = _side,
            CornerRadius = new CornerRadius(12),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)),
            RenderTransform = new CompositeTransform(),
            RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
            Translation = new System.Numerics.Vector3(0, 0, 40),
            Shadow = new ThemeShadow(),
        };
        SetCoverImage(border, art);
        return border;
    }

    private static void SetCoverImage(Border border, Uri? art)
    {
        var brush = new ImageBrush { Stretch = Stretch.UniformToFill };
        Art.Set(brush, art, 900, 1);
        var cover = new Border { CornerRadius = new CornerRadius(12), Background = brush };
        // A file of the listener's without a cover shows a note; one that comes later lies over it.
        border.Child = art is null || !OpenMusic.Core.Library.OwnCover.IsOwn(art) || App.Services.Own.PictureOf(art) is not null ? cover : new Grid
        {
            Children = { new FontIcon { Glyph = "\uEC4F", FontSize = 96, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0x59, 0xFF, 0xFF, 0xFF)), IsHitTestVisible = false }, cover },
        };
    }

    private void ShowCover(Uri? art, bool animate, bool forward)
    {
        var next = MakeCover(art);
        _coverArt = art;
        var old = _cover;
        _cover = next;
        CoverHost.Children.Add(next);
        if (old is null || !animate)
        {
            if (old is not null) CoverHost.Children.Remove(old);
            return;
        }
        // The next cover slides in from the side the skip went (and grows a little); the last one slides away and fades.
        var distance = Math.Max(80, _side * 0.55) * (forward ? 1 : -1);
        var story = new Storyboard();
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        Add(story, next, "(UIElement.RenderTransform).(CompositeTransform.TranslateX)", distance, 0, 520, ease);
        Add(story, next, "(UIElement.RenderTransform).(CompositeTransform.ScaleX)", 0.92, 1, 520, ease);
        Add(story, next, "(UIElement.RenderTransform).(CompositeTransform.ScaleY)", 0.92, 1, 520, ease);
        Add(story, next, "Opacity", 0, 1, 360, ease);
        Add(story, old, "(UIElement.RenderTransform).(CompositeTransform.TranslateX)", 0, -distance, 520, ease);
        Add(story, old, "Opacity", 1, 0, 400, ease);
        story.Completed += (_, _) => CoverHost.Children.Remove(old);
        story.Begin();
    }

    private void SlideCover(bool forward)
    {
        // Closed, there's nothing to watch: swap without the animation (it would only cost frames).
        var animate = _shown && Visibility == Visibility.Visible;
        ShowCover(Player.Artwork, animate, forward);
        if (!animate) return;
        // The title follows the cover a beat later.
        var story = new Storyboard();
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        Add(story, TitleShift, "X", forward ? 24 : -24, 0, 420, ease);
        Add(story, TitlePanel, "Opacity", 0, 1, 420, ease);
        story.Begin();
    }

    private Storyboard? _scaleStory;

    private void ScaleCover(double scale, bool animate = true)
    {
        _scaleStory?.Stop();
        if (!animate || !_shown)
        {
            CoverScale.ScaleX = CoverScale.ScaleY = scale;
            return;
        }
        var story = new Storyboard();
        var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.3 };
        Add(story, CoverScale, "ScaleX", null, scale, 450, ease);
        Add(story, CoverScale, "ScaleY", null, scale, 450, ease);
        _scaleStory = story;
        story.Begin();
    }

    private static void Add(Storyboard story, DependencyObject target, string property, double? from, double to, int ms, EasingFunctionBase ease)
    {
        var animation = new DoubleAnimation { To = to, Duration = TimeSpan.FromMilliseconds(ms), EasingFunction = ease };
        if (from is { } f) animation.From = f;
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, property);
        story.Children.Add(animation);
    }

    // MARK: Layout

    /// <summary>Keeps the cover square and as large as fits between the navigation and the queue.</summary>
    private void LayoutFor(Windows.Foundation.Size size)
    {
        if (size.Width <= 0) return;
        // Between two open sides in a narrow window: thinner margins, and the Canvas mark without its words.
        var slim = size.Width < 480;
        var margin = slim ? 24 : 48;
        Layout.Padding = new Thickness(margin, 56, margin, slim ? 20 : 32);
        CanvasMarkText.Visibility = size.Width < 360 ? Visibility.Collapsed : Visibility.Visible;
        var room = size.Width - margin * 2;
        var lyrics = LyricsInMiddle;
        var beside = lyrics && Beside(size);
        // Measured for the cover over the song first (below: maybe beside it).
        ArtPanel.Orientation = Orientation.Vertical;
        ArtPanel.Spacing = 6;
        SongPanel.Width = double.NaN;
        SongPanel.VerticalAlignment = VerticalAlignment.Stretch;
        SongPanel.Margin = new Thickness(0, _canvasLayout ? 0 : 26, 0, 0);
        _side = Math.Max(160, Math.Min(Math.Min(beside ? room * 0.34 : room, 580), size.Height - 260 - (_set.IsShown ? 66 : 0)));
        // A title over two lines and the note about the lyrics need more than that: what they really take (a smaller
        // cover makes them narrower, so once more).
        for (var i = 0; i < 2 && !_canvasLayout && _side > 160; i++)
        {
            SongPanel.Measure(new Windows.Foundation.Size(_side, double.PositiveInfinity));
            _side = Math.Max(160, Math.Min(_side, size.Height - Layout.Padding.Top - Layout.Padding.Bottom - ArtPanel.Spacing - SongPanel.DesiredSize.Height));
        }
        // A low window, where the cover over the song would be small: the cover on the left and the song beside it, at
        // least TextBeside wide where there's room (TextBesideAtLeast in the narrowest window), so a short title isn't
        // broken in two (BUG-34). From about 700 high
        // the cover stands over the song as before.
        _sideBySide = !_canvasLayout && !lyrics && _side < 260 && room >= 160 + SideGap + TextBesideAtLeast;
        if (_sideBySide)
        {
            _side = Math.Clamp(Math.Min(size.Height - Layout.Padding.Top - Layout.Padding.Bottom, room - SideGap - TextBeside), 160, 260);
            ArtPanel.Orientation = Orientation.Horizontal;
            ArtPanel.Spacing = SideGap;
            SongPanel.Margin = new Thickness(0);
            SongPanel.VerticalAlignment = VerticalAlignment.Center;
            SongPanel.Width = Math.Min(room - _side - SideGap, 460);
        }
        // The song's column is as wide as its cover, with a Canvas too: the lyrics keep their place when one starts.
        SongColumn.Width = beside ? new GridLength(_side) : new GridLength(1, GridUnitType.Star);
        LyricsColumn.Width = beside ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        Grid.SetColumn(LyricsPanel, beside ? 1 : 0);
        LyricsPanel.Margin = new Thickness(beside ? Math.Clamp(room * 0.06, 36, 130) : 0, 0, 0, 0);
        LyricsTitle.Visibility = beside ? Visibility.Collapsed : Visibility.Visible;
        ArtPanel.Visibility = lyrics && !beside ? Visibility.Collapsed : Visibility.Visible;
        ArtPanel.HorizontalAlignment = _canvasLayout || beside ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        // A big window gets the full-screen type (its white doesn't suit High Contrast).
        Lyrics.SetType(beside && size.Width >= 1500 && size.Height >= 760 && !HighContrast ? "huge" : "large");
        foreach (var cover in CoverHost.Children.OfType<Border>())
        {
            cover.Width = _side;
            cover.Height = _side;
        }
        CoverHost.Width = _side;
        CoverHost.Height = _side;
        ArtPanel.Width = !_canvasLayout ? double.NaN : beside ? _side : Math.Min(room, 520);
        ArtPanel.MaxWidth = _canvasLayout || _sideBySide ? double.PositiveInfinity : _side;
        ShowMore();
    }

    /// <summary>The song beside its cover (a low window), not under it.</summary>
    private bool _sideBySide;
    private const double SideGap = 36;
    private const double TextBeside = 300, TextBesideAtLeast = 240;

    private void Close_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();
}
