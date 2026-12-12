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

    /// <summary>The lyrics in the middle instead of the cover (the bar's Lyrics button); kept while the app runs. A song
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

    /// <summary>The cover or the lyrics. While the next song's lyrics load the card stays (it says so), so the cover
    /// doesn't flash up between two songs.</summary>
    private void UpdateMiddle(bool animate)
    {
        var lyrics = LyricsInMiddle;
        var note = ShowsLyrics && Player.NoLyrics ? Visibility.Visible : Visibility.Collapsed;
        if (LyricsNote.Visibility != note) LyricsNote.Visibility = note;
        if (lyrics == (LyricsCard.Visibility == Visibility.Visible)) return;
        LyricsCard.Visibility = lyrics ? Visibility.Visible : Visibility.Collapsed;
        ArtPanel.Visibility = lyrics ? Visibility.Collapsed : Visibility.Visible;
        if (lyrics) DispatcherQueue.TryEnqueue(() => Lyrics.ScrollTo(Player.CurrentLyricIndex, animate: false));
        if (!animate || !_shown || !Motion.Enabled) return;
        var story = new Storyboard();
        Add(story, lyrics ? LyricsCard : ArtPanel, "Opacity", 0, 1, 260, new CubicEase { EasingMode = EasingMode.EaseOut });
        story.Begin();
    }

    public NowPlayingView()
    {
        InitializeComponent();
        OpenMusic.App.Services.Strings.Localize(this);
        Lyrics.Large = true;
        SizeChanged += (_, e) => LayoutFor(e.NewSize);
        Player.PaletteChanged += p =>
        {
            Backdrop.Show(p, animate: true);
            TintCard(p, animate: true);
        };
        Player.TrackChanged += forward => SlideCover(forward);
        Player.PropertyChanged += Player_PropertyChanged;
        Backdrop.Show(Player.Palette, animate: false);
        TintCard(Player.Palette, animate: false);
        ShowCover(Player.Artwork, animate: false, forward: true);
        UpdateServiceMark();
        CoverHost.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
        Canvas = new CanvasLayer(CanvasHost, CanvasCurtain, CanvasScrim, CanvasMark, CanvasMarkText);
        Canvas.FillsChanged += UpdateCanvasLayout;
        var close = Strings.T("Close Now Playing");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(CloseButton, close);
        ToolTipService.SetToolTip(CloseButton, Shortcuts.Tip(close, "close"));
        var fullscreen = Strings.T("Full-Screen Lyrics");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(FullscreenButton, fullscreen);
        ToolTipService.SetToolTip(FullscreenButton, Shortcuts.Tip(fullscreen, "fullscreenlyrics"));
        ToolTipService.SetToolTip(TitleLink, Strings.T("Go to Album"));
        ToolTipService.SetToolTip(ArtistLink, Strings.T("Go to Artist"));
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

    private void Layout_ContextRequested(UIElement sender, Microsoft.UI.Xaml.Input.ContextRequestedEventArgs e)
    {
        if (!_canvasLayout || LyricsInMiddle || App.Services.Player.Current is not { } track) return;
        var menu = MediaMenus.ForTrack(track);
        if (e.TryGetPosition(Layout, out var point)) menu.ShowAt(Layout, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = point });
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
            case nameof(PlayerViewModel.NoLyrics) or nameof(PlayerViewModel.HasTrack):
                UpdateMiddle(animate: true);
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
        _songMove?.Stop();
        _songMove = null;
        _canvasLayout = canvas;
        CoverHost.Visibility = canvas ? Visibility.Collapsed : Visibility.Visible;
        SongPanel.Margin = new Thickness(0, canvas ? 0 : 26, 0, 0);
        ArtPanel.VerticalAlignment = canvas ? VerticalAlignment.Bottom : VerticalAlignment.Center;
        ArtPanel.HorizontalAlignment = canvas ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        LayoutFor(new Windows.Foundation.Size(ActualWidth, ActualHeight));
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
        border.Child = new Border { CornerRadius = new CornerRadius(12), Background = brush };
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

    // MARK: Card

    private Storyboard? _tintStory;

    private void TintCard(ArtworkPalette palette, bool animate)
    {
        var color = palette.CardTint;
        _tintStory?.Stop();
        if (!animate)
        {
            CardTint.Color = color;
            return;
        }
        var anim = new ColorAnimation { To = color, Duration = TimeSpan.FromMilliseconds(900), EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } };
        Storyboard.SetTarget(anim, CardTint);
        Storyboard.SetTargetProperty(anim, "Color");
        var story = new Storyboard();
        story.Children.Add(anim);
        _tintStory = story;
        story.Begin();
    }

    /// <summary>Keeps the cover square and as large as fits between the navigation and the queue.</summary>
    private void LayoutFor(Windows.Foundation.Size size)
    {
        if (size.Width <= 0) return;
        // Between two open sides in a narrow window: thinner margins, and the Canvas mark without its words.
        var slim = size.Width < 480;
        var margin = slim ? 24 : 48;
        Layout.Padding = new Thickness(margin, 56, margin, slim ? 20 : 32);
        CanvasMarkText.Visibility = size.Width < 360 ? Visibility.Collapsed : Visibility.Visible;
        _side = Math.Max(160, Math.Min(Math.Min(size.Width - margin * 2, 580), size.Height - 260));
        foreach (var cover in CoverHost.Children.OfType<Border>())
        {
            cover.Width = _side;
            cover.Height = _side;
        }
        CoverHost.Width = _side;
        CoverHost.Height = _side;
        ArtPanel.Width = _canvasLayout ? Math.Min(size.Width - margin * 2, 520) : double.NaN;
        ArtPanel.MaxWidth = _canvasLayout ? double.PositiveInfinity : _side;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();
}
