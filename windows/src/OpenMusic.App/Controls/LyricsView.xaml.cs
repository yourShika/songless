using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using OpenMusic.Core.Support;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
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
        var (offset, height) = (scroller.VerticalOffset, scroller.ViewportHeight);
        var above = Math.Min(EdgeFade, offset);
        var below = Math.Min(EdgeFade, scroller.ScrollableHeight - offset);
        var lines = panel.Children;
        var start = Top(panel) - offset;
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var top = start + line.ActualOffset.Y;
            var bottom = height - top - line.ActualSize.Y;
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
        if (e.PropertyName is nameof(PlayerViewModel.CurrentLyrics)) StayInPlace();
        if (e.PropertyName is not nameof(PlayerViewModel.HasLyrics) || !ViewModel.HasLyrics) return;
        StopGlide();
        _new = true;
        if (Lines.Visibility != Visibility.Visible) return;
        // The next song's lines come in softly, once they lie where they belong: the list is still scrolled as it was for
        // the last song.
        if (IsShown) ScrollTo(ViewModel.CurrentLyricIndex, animate: false);
        Fade(Lines);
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
                _watched.Add((node, node.RegisterPropertyChangedCallback(VisibilityProperty, (_, _) =>
                {
                    EndKaraokeIfHidden();
                    DispatcherQueue.TryEnqueue(() => { if (IsShown) ScrollTo(ViewModel.CurrentLyricIndex, animate: false); });
                })));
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
        if (e.ClickedItem is LyricRow row) LineClicked(row);
    }

    private void LineClicked(LyricRow row)
    {
        if (IsTiming) SungNow(row);
        else
        {
            ViewModel.SeekToLyric(row);
            // The current line again (a double click): the press stopped it on its way, and no other line follows.
            if (row.Index == ViewModel.CurrentLyricIndex && !_follow.Moves) ScrollTo(row.Index, animate: true);
        }
    }

    private void OnLyricIndexChanged(int index)
    {
        // Unseen lines are put in place when they come up again (WatchAncestors).
        if (Lines.Visibility == Visibility.Visible && IsShown) ScrollTo(index, animate: true);
    }

    /// <summary>Scrolls so line <paramref name="index"/> sits at <see cref="Anchor"/> of the view.</summary>
    public void ScrollTo(int index, bool animate)
    {
        if (index >= ViewModel.LyricLines.Count) return;
        // Before the first line (the song starts over, or was wound back into its intro): the top. Lyrics without times
        // never have a line, and stay where they were scrolled to; only new ones start at the top.
        if (index < 0 && !_new && ViewModel.CurrentLyrics is not { IsSynced: true }) return;
        FindLines();
        if (_scroller is not { ViewportHeight: > 0 }) return;
        // On its way to another line: on from where it is drawn.
        double? drawn = _steps ? _follow.Now(Look(), System.Diagnostics.Stopwatch.GetElapsedTime(_stepped).TotalSeconds) : null;
        var forward = index > _aim;
        _aim = Math.Max(-1, index);
        // A song's lines that have just come: they fade in where they belong. (With a song that starts, its lines can come
        // a moment before the time goes back to 0.)
        var softly = animate && !_new && Motion.Enabled && ViewModel.HasLyrics && WindowSight.IsSeenNow();
        if (!softly)
        {
            if (Place() is null)
            {
                BringIn();
                Lines.UpdateLayout();
            }
            if (Place() is { } place) _scroller.ChangeView(null, place, null, true);
        }
        _follow.Go(softly && drawn is { } at ? Look() with { Offset = at } : Look(), forward, softly);
        ShowFollow();
        FadeEdges();
    }

    // MARK: Moving to a line

    private readonly LineFollow _follow = new();
    /// <summary>The line the view is at or on its way to; −1: the top.</summary>
    private int _aim = -1;
    /// <summary>Another song's lines, not drawn in their place yet.</summary>
    private bool _new;
    private bool _steps;
    private long _stepped;

    /// <summary>Where the scroller has to be for the line; null while the line has no row.</summary>
    private double? Place()
    {
        if (_aim < 0) return 0;
        if (_scroller is not { } scroller || Lines.ItemsPanelRoot is not { } panel || Lines.ContainerFromIndex(_aim) is not UIElement row) return null;
        return Math.Clamp(Top(panel) + row.ActualOffset.Y - scroller.ViewportHeight * Anchor, 0, scroller.ScrollableHeight);
    }

    /// <summary>Where the rows begin in what is scrolled. (Asked for in every frame, and so not with TransformToVisual: each
    /// answer is an object of Windows' own, and a few hundred of them have all memory cleaned up, 30 ms in which the lines
    /// stood still.)</summary>
    private double Top(UIElement panel)
    {
        var top = 0.0;
        for (var element = panel; element is not null && !ReferenceEquals(element, _scroller!.Content); element = VisualTreeHelper.GetParent(element) as UIElement)
            top += element.ActualOffset.Y;
        return top;
    }

    /// <summary>A translation that comes or goes makes the lines above higher or lower: the current line stays where it is,
    /// unless the listener scrolled away from it.</summary>
    private void StayInPlace()
    {
        if (_follow.Moves || !IsShown || _scroller is not { ViewportHeight: > 0 } scroller) return;
        if (Place() is not { } place || Math.Abs(place - scroller.VerticalOffset) > 2) return;
        DispatcherQueue.TryEnqueue(() => { if (!_follow.Moves) ScrollTo(ViewModel.CurrentLyricIndex, animate: false); });
    }

    /// <summary>Has the list make the line's row; it is there after the next layout.</summary>
    private void BringIn() => Lines.ScrollIntoView(ViewModel.LyricLines[_aim], ScrollIntoViewAlignment.Leading);

    private LineFollow.View Look() => new(_scroller!.VerticalOffset, Place(), _scroller.ViewportHeight, _scroller.ScrollableHeight);

    /// <summary>Moves the lines as long as their light changes, setting off and arriving softly. The scroller's own
    /// animation is over in a sixth of a second: it reads as a jerk.</summary>
    private void Step(object? sender, object e)
    {
        if (_scroller is not { ViewportHeight: > 0 } scroller || _aim >= ViewModel.LyricLines.Count)
        {
            StopGlide();
            return;
        }
        _new = false;
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        var frame = _follow.Step(Look(), System.Diagnostics.Stopwatch.GetElapsedTime(_stepped, now).TotalSeconds);
        _stepped = now;
        if (frame.NeedsRow) BringIn();
        if (frame.Offset is { } offset)
        {
            scroller.ChangeView(null, offset, null, true);
            FadeEdges();
        }
        ShowFollow();
    }

    // MARK: Drawing the way

    private LineFollow.Glide? _drawing;
    private double _drawnPlace;
    private CompositionPropertySet? _way;
    private ExpressionAnimation? _draw;

    /// <summary>The compositor draws a glide by itself, at its own pace. The steps above come from the app's thread, which
    /// is held up now and then: the lines stood still and then jumped. The list is still scrolled along, unseen, for its
    /// rows and for clicks; what it is ahead or behind is taken off again.</summary>
    private void Draw()
    {
        if (!_follow.Moves || _follow.Gliding is not { } glide)
        {
            if (_drawing is not null) _way!.InsertScalar("On", 0);
            _drawing = null;
            return;
        }
        if (Place() is not { } place) return;
        if (ReferenceEquals(glide, _drawing))
        {
            if (place != _drawnPlace) _way!.InsertScalar("Place", (float)(_drawnPlace = place));
            return;
        }
        if (Lines.ItemsPanelRoot is not { } panel) return;
        var compositor = CompositionTarget.GetCompositorForCurrentThread();
        _way ??= compositor.CreatePropertySet();
        _way.InsertScalar("On", 1);
        _way.InsertScalar("Place", (float)(_drawnPlace = place));
        _way.InsertScalar("Left", (float)glide.Far);
        // The same curve as LineFollow.Glide.Left.
        var left = compositor.CreateScalarKeyFrameAnimation();
        left.InsertKeyFrame(0, (float)glide.Far);
        left.InsertKeyFrame(0.5f, (float)glide.Far / 2, compositor.CreateCubicBezierEasingFunction(new(1 / 3f, 0), new(2 / 3f, 0)));
        left.InsertKeyFrame(1, 0, compositor.CreateCubicBezierEasingFunction(new(1 / 3f, 1), new(2 / 3f, 1)));
        left.Duration = TimeSpan.FromSeconds(glide.Seconds);
        _way.StartAnimation("Left", left);
        if (_draw is null)
        {
            _draw = compositor.CreateExpressionAnimation("way.On * (way.Left - way.Place - list.Translation.Y)");
            _draw.Target = "Translation.Y";
            _draw.SetReferenceParameter("way", _way);
            _draw.SetReferenceParameter("list", ElementCompositionPreview.GetScrollViewerManipulationPropertySet(_scroller));
        }
        panel.StartAnimation(_draw);
        _drawing = glide;
    }

    private void StopGlide()
    {
        _follow.Stop();
        ShowFollow();
    }

    /// <summary>The lines as strong as they are on their way, and a step every frame while there is one.</summary>
    private void ShowFollow()
    {
        if (Lines.Opacity != _follow.Opacity) Lines.Opacity = _follow.Opacity;
        Draw();
        if (_steps == _follow.Moves) return;
        _steps = _follow.Moves;
        _stepped = System.Diagnostics.Stopwatch.GetTimestamp();
        if (_steps) CompositionTarget.Rendering += Step;
        else CompositionTarget.Rendering -= Step;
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
