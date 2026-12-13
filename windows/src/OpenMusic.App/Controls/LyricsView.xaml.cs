using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace OpenMusic.App.Controls;

public sealed partial class LyricsView : UserControl
{
    private ScrollViewer? _scroller;
    private readonly List<(DependencyObject Owner, long Token)> _watched = [];
    private static readonly List<WeakReference<LyricsView>> Instances = [];

    public ILyricsSource ViewModel { get; }

    private string _type = "pane";

    /// <summary>The lines' size: "pane" (the side pane), "large" (Now Playing) or "huge" (full screen, and Now Playing in a
    /// big window).</summary>
    public void SetType(string type)
    {
        if (_type == type) return;
        _type = type;
        Lines.ItemTemplate = (DataTemplate)Resources[type switch { "huge" => "HugeLineTemplate", "large" => "LargeLineTemplate", _ => "LineTemplate" }];
        KaraokeStage.Kind = type;
        DispatcherQueue.TryEnqueue(() => ScrollTo(ViewModel.CurrentLyricIndex, animate: false));
    }

    /// <summary>Lines dissolve toward the top and bottom instead of being cut off there: for lyrics that lie straight on a
    /// picture, with no card around them.</summary>
    public bool FadesEdges { get; set; }

    private const double EdgeFade = 90;

    private void FadeEdges()
    {
        if (!FadesEdges) return;
        FindLines();
        if (_scroller is not { ViewportHeight: > 0 } scroller || Lines.ItemsPanelRoot is not { } panel) return;
        // Nothing beyond the edge, no fade: the first line stands clear at the start.
        var above = Math.Min(EdgeFade, scroller.VerticalOffset);
        var below = Math.Min(EdgeFade, scroller.ScrollableHeight - scroller.VerticalOffset);
        foreach (var line in panel.Children)
        {
            var top = line.TransformToVisual(scroller).TransformPoint(default).Y;
            var bottom = scroller.ViewportHeight - top - line.ActualSize.Y;
            var opacity = Math.Min(above < 1 ? 1 : Math.Clamp(top / above, 0, 1), below < 1 ? 1 : Math.Clamp(bottom / below, 0, 1));
            if (Math.Abs(line.Opacity - opacity) > 0.005) line.Opacity = opacity;
        }
    }

    private void FindLines()
    {
        if (_scroller is not null) return;
        _scroller = FindScroller(Lines);
        if (_scroller is not null && FadesEdges) _scroller.ViewChanged += (_, _) => FadeEdges();
    }

    /// <summary>The Karaoke and Share buttons, which full screen fades with its own controls.</summary>
    internal FrameworkElement ToolButtons => Tools;

    /// <summary>Where the current line sits, as a fraction of the visible height.</summary>
    public double Anchor { get; set; } = 0.3;

    /// <summary>Starts the AutomationIds of the Karaoke and Share buttons (Pane, NowPlaying, Fullscreen), so each view's own can be found.</summary>
    public string IdPrefix
    {
        get => _idPrefix;
        set
        {
            _idPrefix = value;
            AutomationProperties.SetAutomationId(KaraokeButton, value + "KaraokeButton");
            AutomationProperties.SetAutomationId(ShareButton, value + "ShareLyricsButton");
            AutomationProperties.SetAutomationId(OptionsButton, value + "LyricsOptionsButton");
            AutomationProperties.SetAutomationId(ChooseButton, value + "ChooseLyricsButton");
        }
    }

    private string _idPrefix = "";

    public LyricsView() : this(App.Services.PlayerViewModel) { }

    /// <summary>Another device's lyrics (<see cref="RemoteLyrics"/>) have no karaoke: its words are timed on this PC's player.</summary>
    internal LyricsView(ILyricsSource source)
    {
        ViewModel = source;
        InitializeComponent();
        RetryButton.Content = Strings.T("Try Again");
        IdPrefix = "";
        var karaoke = Strings.T("Karaoke");
        AutomationProperties.SetName(KaraokeButton, karaoke);
        ToolTipService.SetToolTip(KaraokeButton, karaoke);
        var share = Strings.T("Share Lyrics");
        AutomationProperties.SetName(ShareButton, share);
        ToolTipService.SetToolTip(ShareButton, share);
        PrepareTools();
        Loaded += (_, _) =>
        {
            TimingChanged += UpdateMode;
            ViewModel.LyricIndexChanged += OnLyricIndexChanged;
            ViewModel.PropertyChanged += ViewModel_PropertyChanged;
            LookChanged += Refresh;
            Karaoke.Changed += UpdateMode;
            lock (Instances) Instances.Add(new WeakReference<LyricsView>(this));
            WatchAncestors();
            UpdateMode();
            ScrollTo(ViewModel.CurrentLyricIndex, animate: false);
        };
        Unloaded += (_, _) =>
        {
            TimingChanged -= UpdateMode;
            ViewModel.LyricIndexChanged -= OnLyricIndexChanged;
            ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
            LookChanged -= Refresh;
            Karaoke.Changed -= UpdateMode;
            lock (Instances) Instances.RemoveAll(w => !w.TryGetTarget(out var v) || ReferenceEquals(v, this));
            Unwatch();
            StopGlide();
            EndKaraokeIfHidden();
        };
        // Scrolling by hand goes first.
        Lines.AddHandler(PointerWheelChangedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, _) => StopGlide()), handledEventsToo: true);
        Lines.AddHandler(PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, _) => StopGlide()), handledEventsToo: true);
        Lines.ContainerContentChanging += (_, args) =>
        {
            if (args.ItemContainer is not { } container || container.ContentTemplateRoot is not LyricLineView line) return;
            line.ApplyLook();
            if (FadesEdges) DispatcherQueue.TryEnqueue(FadeEdges);
            if (container.Tag is null)
            {
                container.Tag = true;
                container.PointerEntered += (_, _) => Hover(container, true);
                container.PointerExited += (_, _) => Hover(container, false);
                container.PointerCanceled += (_, _) => Hover(container, false);
            }
        };
        // Shown or resized (Now Playing opening, the pane switching tabs): put the current line back in place.
        Lines.SizeChanged += (_, _) => ScrollTo(ViewModel.CurrentLyricIndex, animate: false);
        RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => EndKaraokeIfHidden());
    }

    /// <summary>Settings › Appearance › Lyrics changed the size, alignment or style: every lyrics view lays out again.</summary>
    public static event Action? LookChanged;

    public static void NotifyLookChanged() => LookChanged?.Invoke();

    private void Refresh()
    {
        var template = Lines.ItemTemplate;
        Lines.ItemTemplate = null;
        Lines.ItemTemplate = template;
        KaraokeStage.Rebuild();
        DispatcherQueue.TryEnqueue(() => ScrollTo(ViewModel.CurrentLyricIndex, animate: false));
    }

    private void Retry_Click(object sender, RoutedEventArgs e) => ViewModel.RetryLyrics();

    private void ViewModel_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlayerViewModel.HasLyrics) or nameof(PlayerViewModel.LyricsStatus) or nameof(PlayerViewModel.CurrentLyrics)) UpdateMode();
        // The next song's lines come in softly, once they lie where they belong.
        if (e.PropertyName is nameof(PlayerViewModel.HasLyrics) && ViewModel.HasLyrics && Lines.Visibility == Visibility.Visible) Fade(Lines);
    }

    /// <summary>Karaoke (synced lyrics only) or the lines; the switch shows which.</summary>
    private void UpdateMode()
    {
        var synced = ViewModel.CurrentLyrics is { IsSynced: true } && ViewModel.HasLyrics && ViewModel is PlayerViewModel;
        KaraokeButton.Visibility = synced ? Visibility.Visible : Visibility.Collapsed;
        KaraokeButton.IsChecked = Karaoke.IsOn;
        UpdateTools();
        // Moving the lyrics needs lines to click.
        var karaoke = Karaoke.IsOn && synced && !IsTiming;
        var wasKaraoke = KaraokeStage.Visibility == Visibility.Visible;
        KaraokeStage.Visibility = karaoke ? Visibility.Visible : Visibility.Collapsed;
        Lines.Visibility = karaoke ? Visibility.Collapsed : Visibility.Visible;
        if (karaoke != wasKaraoke)
        {
            Fade(karaoke ? KaraokeStage : Lines);
            if (!karaoke) DispatcherQueue.TryEnqueue(() => ScrollTo(ViewModel.CurrentLyricIndex, animate: false));
        }
    }

    private static void Fade(UIElement element)
    {
        if (!Motion.Enabled) return;
        var fade = Microsoft.UI.Xaml.Media.CompositionTarget.GetCompositorForCurrentThread().CreateScalarKeyFrameAnimation();
        fade.Target = "Opacity";
        fade.InsertKeyFrame(0, 0);
        fade.InsertKeyFrame(1, 1);
        fade.Duration = TimeSpan.FromMilliseconds(350);
        element.StartAnimation(fade);
    }

    private void Karaoke_Click(object sender, RoutedEventArgs e) => Karaoke.IsOn = KaraokeButton.IsChecked == true;

    private void Share_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.LyricsTrack is { } track && ViewModel.CurrentLyrics is { Lines.Count: > 0 } lyrics)
            _ = LyricsShareDialog.ShowAsync(XamlRoot, track, lyrics, ViewModel.CurrentLyricIndex);
    }

    // MARK: Karaoke ends when no lyrics show

    /// <summary>Hears every ancestor's Visibility (Now Playing, full screen and the pane come and go that way).</summary>
    private void WatchAncestors()
    {
        Unwatch();
        for (var node = VisualTreeHelper.GetParent(this); node is not null; node = VisualTreeHelper.GetParent(node))
            if (node is UIElement)
                _watched.Add((node, node.RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => EndKaraokeIfHidden())));
    }

    private void Unwatch()
    {
        foreach (var (owner, token) in _watched) owner.UnregisterPropertyChangedCallback(VisibilityProperty, token);
        _watched.Clear();
    }

    private bool IsShown
    {
        get
        {
            if (!IsLoaded || XamlRoot is null) return false;
            for (DependencyObject? node = this; node is not null; node = VisualTreeHelper.GetParent(node))
                if (node is UIElement { Visibility: Visibility.Collapsed }) return false;
            return true;
        }
    }

    /// <summary>Leaving the lyrics ends karaoke (iOS: leaving the full lyrics), once the layout settled.</summary>
    private void EndKaraokeIfHidden()
    {
        if (!Karaoke.IsOn && _timing is null) return;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (!Karaoke.IsOn && _timing is null) return;
            List<LyricsView> views;
            lock (Instances) views = Instances.Select(w => w.TryGetTarget(out var v) ? v : null).OfType<LyricsView>().ToList();
            if (views.Any(v => v.IsShown)) return;
            Karaoke.IsOn = false;
            SetTiming(null);
        });
    }

    /// <summary>Hovering a line (a click jumps there): it lights up and leans in a little, eased.</summary>
    private static void Hover(Microsoft.UI.Xaml.Controls.Primitives.SelectorItem container, bool on)
    {
        if (container.ContentTemplateRoot is LyricLineView line) line.SetHover(on);
    }

    public static Visibility StatusVisibility(bool hasLyrics, string status) =>
        status.Length > 0 && !hasLyrics ? Visibility.Visible : Visibility.Collapsed;

    private void Lines_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not LyricRow row) return;
        if (IsTiming) SungNow(row);
        else ViewModel.SeekToLyric(row);
    }

    private void OnLyricIndexChanged(int index)
    {
        if (Visibility == Visibility.Visible && Lines.Visibility == Visibility.Visible) ScrollTo(index, animate: true);
    }

    /// <summary>Scrolls so line <paramref name="index"/> sits at <see cref="Anchor"/> of the view.</summary>
    public void ScrollTo(int index, bool animate)
    {
        if (index >= ViewModel.LyricLines.Count) return;
        // Before the first line (the song starts over, or was wound back into its intro): the top. Lyrics without times
        // never have a line, and stay where they were scrolled to.
        if (index < 0 && ViewModel.CurrentLyrics is not { IsSynced: true }) return;
        FindLines();
        if (_scroller is null || _scroller.ViewportHeight <= 0) return;
        if (index < 0)
        {
            MoveTo(0, animate);
            return;
        }
        if (Lines.ContainerFromIndex(index) is not UIElement container)
        {
            Lines.ScrollIntoView(ViewModel.LyricLines[index], ScrollIntoViewAlignment.Leading);
            Lines.UpdateLayout();
            if (Lines.ContainerFromIndex(index) is not UIElement retry) return;
            container = retry;
        }
        var top = container.TransformToVisual((UIElement)_scroller.Content).TransformPoint(default).Y;
        var target = Math.Max(0, top - _scroller.ViewportHeight * Anchor);
        MoveTo(Math.Min(target, _scroller.ScrollableHeight), animate);
    }

    private void MoveTo(double target, bool animate)
    {
        if (animate && Motion.Enabled && WindowSight.IsSeenNow()) Glide(target);
        else
        {
            StopGlide();
            _scroller!.ChangeView(null, target, null, true);
        }
        FadeEdges();
    }

    // MARK: Gliding to the next line

    private const double GlideTime = 0.6;
    private double _glideFrom, _glideTo;
    private long _glideStart;
    private bool _gliding;

    /// <summary>Moves the lines as long as their light changes, setting off and arriving softly. The scroller's own
    /// animation is over in a sixth of a second: it reads as a jerk.</summary>
    private void Glide(double target)
    {
        if (Math.Abs(target - _scroller!.VerticalOffset) < 1)
        {
            StopGlide();
            return;
        }
        if (_gliding && Math.Abs(target - _glideTo) < 1) return;
        _glideFrom = _scroller.VerticalOffset;
        _glideTo = target;
        _glideStart = System.Diagnostics.Stopwatch.GetTimestamp();
        if (_gliding) return;
        _gliding = true;
        CompositionTarget.Rendering += GlideStep;
    }

    private void GlideStep(object? sender, object e)
    {
        var t = Math.Min(1, System.Diagnostics.Stopwatch.GetElapsedTime(_glideStart).TotalSeconds / GlideTime);
        var eased = t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
        _scroller?.ChangeView(null, _glideFrom + (_glideTo - _glideFrom) * eased, null, true);
        if (t >= 1) StopGlide();
    }

    private void StopGlide()
    {
        if (!_gliding) return;
        _gliding = false;
        CompositionTarget.Rendering -= GlideStep;
    }

    private static ScrollViewer? FindScroller(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer sv) return sv;
            if (FindScroller(child) is { } found) return found;
        }
        return null;
    }
}
