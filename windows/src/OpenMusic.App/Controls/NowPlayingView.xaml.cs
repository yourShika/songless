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

    /// <summary>What the card beside the cover shows: the lyrics, Playing Next, or nothing (the cover alone, centered).
    /// The bar's Lyrics and queue buttons switch it while Now Playing is open.</summary>
    public SidePaneTab? Panel
    {
        get => _panel;
        set
        {
            _panel = value;
            Lyrics.Visibility = value == SidePaneTab.Lyrics ? Visibility.Visible : Visibility.Collapsed;
            var queue = value == SidePaneTab.UpNext;
            UpNextList.Visibility = queue ? Visibility.Visible : Visibility.Collapsed;
            UpNextEmpty.Visibility = queue && Player.UpNext.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            LyricsHeading.Text = queue ? Strings.T("Playing Next") : Strings.T("Lyrics");
            LayoutFor(new Windows.Foundation.Size(ActualWidth, ActualHeight));
            if (value == SidePaneTab.Lyrics && _shown) DispatcherQueue.TryEnqueue(() => Lyrics.ScrollTo(Player.CurrentLyricIndex, animate: false));
        }
    }

    private SidePaneTab? _panel = SidePaneTab.Lyrics;

    private void UpNextList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is QueueRow row) Player.Play(row);
    }

    public NowPlayingView()
    {
        InitializeComponent();
        OpenMusic.App.Services.Strings.Localize(this);
        Lyrics.Large = true;
        LyricsHeading.Text = Strings.T("Lyrics");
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
        Canvas = new CanvasLayer(CanvasHost, CanvasScrim, CanvasMark, CanvasMarkText);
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
            case nameof(PlayerViewModel.NoLyrics) or nameof(PlayerViewModel.HasLyrics):
                LayoutFor(new Windows.Foundation.Size(ActualWidth, ActualHeight));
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

    /// <summary>Keeps the cover square and as large as fits; narrow windows, and songs without lyrics, drop the lyrics
    /// card and center the cover.</summary>
    private void LayoutFor(Windows.Foundation.Size size)
    {
        if (size.Width <= 0) return;
        // The lyrics card only once lyrics are found: while they load (and for a song without any) the cover stays
        // alone in the middle, so it doesn't flash up and vanish again with every song.
        var narrow = size.Width < 900 || _panel is null || _panel == SidePaneTab.Lyrics && !Player.HasLyrics;
        if (_panel == SidePaneTab.UpNext) UpNextEmpty.Visibility = Player.UpNext.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        LyricsColumn.Width = narrow ? new GridLength(0) : new GridLength(6, GridUnitType.Star);
        Layout.ColumnSpacing = narrow ? 0 : 64;
        ArtColumn.MaxWidth = narrow ? double.PositiveInfinity : 600;
        LyricsCard.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        CoverHost.HorizontalAlignment = narrow ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        var width = Math.Min(size.Width, Layout.MaxWidth);
        var columnWidth = narrow ? width - 112 : Math.Min(600, (width - 168) * 5 / 11);
        _side = Math.Max(160, Math.Min(Math.Min(columnWidth, 580), size.Height - 260));
        foreach (var cover in CoverHost.Children.OfType<Border>())
        {
            cover.Width = _side;
            cover.Height = _side;
        }
        CoverHost.Width = _side;
        CoverHost.Height = _side;
        ArtPanel.MaxWidth = _side;
        ArtPanel.HorizontalAlignment = narrow ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();
}
