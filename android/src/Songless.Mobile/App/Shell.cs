using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using Songless.Mobile.Pages;
using Songless.Mobile.PlayerViews;

namespace Songless.Mobile.App;

/// <summary>The whole app (RootView.swift): four tabs, each with its own stack of pages, the glass tab bar with the mini
/// player over them, and above those Now Playing, sheets, menus and toasts.</summary>
public sealed partial class Shell : Panel
{
    public static Shell Current { get; private set; } = null!;

    private readonly AppModel _model;
    private readonly Panel _tabs = new();
    private readonly Dictionary<AppTab, NavStack> _stacks = [];
    private readonly BottomBar _bar;
    private readonly NowPlayingView _player;
    private readonly Panel _overlays = new();
    private readonly ToastHost _toasts = new();
    private readonly List<IOverlay> _open = [];
    private Thickness _safe;

    /// <summary>For screenshots and tests, where there is no phone to ask.</summary>
    public static Thickness? FixedSafeArea { get; set; }

    public Shell(AppModel model)
    {
        Current = this;
        _model = model;
        Background = Look.Background;
        ClipToBounds = true;
        _safe = FixedSafeArea ?? default;
        _bar = new BottomBar(model);
        _player = new NowPlayingView(model);
        // What nobody sees isn't drawn.
        _player.CoveringChanged += () => _tabs.Opacity = _bar.Opacity = _player.IsCovering ? 0 : 1;
        StartAutoMode();
        Children.Add(_tabs);
        Children.Add(_offline);
        Children.Add(_bar);
        Children.Add(_player);
        Children.Add(_overlays);
        Children.Add(_toasts);
        foreach (var tab in Enum.GetValues<AppTab>())
        {
            var stack = new NavStack(tab switch
            {
                AppTab.Home => new HomePage(),
                AppTab.Library => new LibraryPage(),
                AppTab.History => new HistoryPage(),
                _ => new SearchPage(),
            }) { IsVisible = tab == model.Tab };
            stack.Scrolled += _bar.Follow;
            stack.Changed += () => _bar.Show();
            _stacks[tab] = stack;
        }
        // Only the tab shown is in the tree; the others come with their first visit.
        _tabs.Children.Add(_stacks[model.Tab]);
        model.TabChanged += ShowTab;
        model.TabAgain += tab => _stacks[tab].Home();
        model.Opened += page =>
        {
            CloseOverlays();
            _player.Show(false);
            _stacks[_model.Tab].Push(page as Page ?? throw new InvalidOperationException("not a page"));
        };
        model.NowPlayingAsked += on => _player.Show(on);
        model.SheetAsked += content => Present(new Sheet(content));
        model.ToastShown += toast => _toasts.Show(toast);
        FollowHub();
        L.Changed += Rebuild;
        WatchConnection();
        model.Screen.Watch(this);
        Onboarding.FirstRunView.ShowIfNew(this, model);
    }

    public event Action? SafeAreaChanged;
    /// <summary>What the status bar and the gesture bar take.</summary>
    public Thickness Safe => _safe;
    /// <summary>Free space under a page's content: the tab bar and, with a song, the mini player.</summary>
    public double BottomRoom => _safe.Bottom + 4 + 62 + 12 + (_model.Player.Current is null ? 0 : 56) + HubRoom;
    /// <summary>A note's distance from the bottom: 8 above the mini player, or the tabs (BottomBar's places).</summary>
    public double ToastRoom => Math.Max(_safe.Bottom, 12) + 4 + 62 + 8 + (_model.Player.Current is null ? 0 : 52 + 8) + HubRoom;
    /// <summary>No sheet, menu or player over the pages.</summary>
    public bool IsQuiet => _open.Count == 0 && !_player.IsShown;
    /// <summary>Something is open that Auto Mode must not push away by itself.</summary>
    public bool IsBusy => _open.Any(o => o is not AutoModeView);

    private async void StartAutoMode()
    {
        // Going on playing needs the saved queue and the sign-ins.
        await _model.ReadyAsync();
        _model.Auto.Start();
    }

    public NavStack Stack => _stacks[_model.Tab];
    public NowPlayingView NowPlaying => _player;
    public BottomBar Bar => _bar;

    private void ShowTab(AppTab tab)
    {
        foreach (var (key, stack) in _stacks) stack.IsVisible = key == tab;
        if (!_tabs.Children.Contains(_stacks[tab])) _tabs.Children.Add(_stacks[tab]);
        _bar.Show();
        Haptics.Selection();
    }

    /// <summary>The language changed: everything is written anew.</summary>
    private void Rebuild()
    {
        if (Parent is null || TopLevel.GetTopLevel(this) is null) return;
        Dispatcher.UIThread.Post(() =>
        {
            foreach (var stack in _stacks.Values) stack.Reload();
            _bar.Reload();
            _player.Reload();
        });
    }

    private Action? _sized;
    private bool _listens;

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        _sized?.Invoke();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        var top = TopLevel.GetTopLevel(this)!;
        if (top.InsetsManager is { } insets)
        {
            insets.DisplayEdgeToEdgePreference = true;
            insets.IsSystemBarVisible = true;
            void Take(Thickness safe)
            {
                if (FixedSafeArea is not null || _safe == safe) return;
                _safe = safe;
                SafeAreaChanged?.Invoke();
                InvalidateArrange();
            }
            Take(insets.SafeAreaPadding);
            insets.SafeAreaChanged += (_, a) => Take(a.SafeAreaPadding);
            // Before the window knows its scale, Android's numbers are pixels: ask again once it does.
            top.ScalingChanged += (_, _) => Take(insets.SafeAreaPadding);
            _sized = () => Take(insets.SafeAreaPadding);
        }
        top.BackRequested += (_, a) =>
        {
            a.Handled = true;
            if (!Back()) Platform.Current.Leave();
        };
        if (Application.Current?.PlatformSettings is { } platform)
        {
            _model.ApplyLook(platform.GetColorValues().ThemeVariant == PlatformThemeVariant.Dark);
            if (!_listens) platform.ColorValuesChanged += (_, c) => _model.ApplyLook(c.ThemeVariant == PlatformThemeVariant.Dark);
            _listens = true;
        }
        // The keyboard: what is typed in stays above it.
        if (top.InputPane is { } keyboard)
            keyboard.StateChanged += (_, a) => KeyboardHeight = a.NewState == InputPaneState.Open ? a.EndRect.Height : 0;
    }

    /// <summary>Light or dark as the phone has it, or as chosen in Settings.</summary>
    public void FollowSystemLook() =>
        _model.ApplyLook(Application.Current?.PlatformSettings?.GetColorValues().ThemeVariant != PlatformThemeVariant.Light);

    private double _keyboard;
    public event Action? KeyboardChanged;
    public double KeyboardHeight
    {
        get => _keyboard;
        private set
        {
            _keyboard = value;
            _bar.IsVisible = value <= 0;
            KeyboardChanged?.Invoke();
        }
    }

    /// <summary>Android's back: what is on top goes first. False leaves the app.</summary>
    public bool Back()
    {
        if (_open.Count > 0) { if (!_open[^1].GoBack()) _open[^1].Dismiss(); return true; }
        if (_player.IsShown) { if (!_player.Back()) _player.Show(false); return true; }
        if (Stack.Pop()) return true;
        if (_model.Tab != AppTab.Home) { _model.Tab = AppTab.Home; return true; }
        return false;
    }

    // MARK: Sheets and menus

    public void Present(IOverlay overlay)
    {
        _open.Add(overlay);
        _overlays.Children.Add((Control)overlay);
        overlay.Closed += () =>
        {
            _open.Remove(overlay);
            _overlays.Children.Remove((Control)overlay);
            if (!IsBusy) _model.Auto.Quieted();
        };
    }

    public void CloseOverlays()
    {
        foreach (var overlay in _open.ToList()) overlay.Dismiss();
    }
}

/// <summary>A sheet or menu over the app.</summary>
public interface IOverlay
{
    event Action? Closed;
    void Dismiss();
    /// <summary>One page back inside it; false when it is on its first.</summary>
    bool GoBack() => false;
}

/// <summary>What a sheet shows when it has pages of its own.</summary>
public interface IPages
{
    bool GoBack();
}

/// <summary>A tab's pages: a new one slides in from the right over the last, which moves a little to the left under a
/// shade, and back (a swipe from the left edge takes it back by hand).</summary>
public sealed class NavStack : Panel
{
    private readonly List<Page> _pages;
    private readonly Border _shade = new() { Background = Brushes.Black, Opacity = 0, IsHitTestVisible = false };
    private readonly Motion _slide;
    private Page? _leaving;
    private double _edgeFrom = -1;

    public event Action<double, double>? Scrolled;
    public event Action? Changed;

    public NavStack(Page root)
    {
        ClipToBounds = true;
        _pages = [root];
        _slide = new Motion(this, Place);
        Add(root);
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (_pages.Count > 1 && !_slide.IsRunning && e.GetPosition(this).X < 22) _edgeFrom = e.GetPosition(this).X;
        }, RoutingStrategies.Tunnel);
        AddHandler(PointerMovedEvent, (_, e) =>
        {
            if (_edgeFrom < 0) return;
            var x = e.GetPosition(this).X - _edgeFrom;
            if (_leaving is null && x < 12) return;
            if (_leaving is null)
            {
                e.Pointer.Capture(this);
                BeginBack();
            }
            _slide.Set(Math.Clamp(x / Bounds.Width, 0, 1));
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, (_, _) => EndEdge(), RoutingStrategies.Tunnel, handledEventsToo: true);
        PointerCaptureLost += (_, _) => EndEdge();
    }

    public Page Top => _pages[^1];
    public int Depth => _pages.Count;

    private void Add(Page page)
    {
        page.Stack = this;
        page.IsRoot = _pages.Count == 0 || _pages[0] == page;
        page.Scrolled += (offset, by) => { if (page == Top) Scrolled?.Invoke(offset, by); };
        Children.Add(page);
    }

    public void Push(Page page)
    {
        Finish();
        var before = Top;
        _pages.Add(page);
        Children.Add(_shade);
        Add(page);
        _before = before;
        _coming = page;
        _slide.Set(1);
        _slide.Spring(0, 0.42, 1, done: () => { before.IsVisible = false; Finish(); });
        Changed?.Invoke();
    }

    private Page? _before, _coming;

    /// <summary>Back to the page before; false on the first.</summary>
    public bool Pop()
    {
        if (_pages.Count < 2) return false;
        if (_leaving is not null) return true;
        BeginBack();
        EndBack();
        return true;
    }

    private void BeginBack()
    {
        Finish();
        _leaving = _coming = Top;
        _before = _pages[^2];
        _before.IsVisible = true;
        Children.Remove(_shade);
        Children.Insert(Children.IndexOf(_leaving), _shade);
        _slide.Set(0);
    }

    private void EndEdge()
    {
        _edgeFrom = -1;
        if (_leaving is null || _slide.IsRunning) return;
        if (_slide.Value > 0.35) EndBack();
        else _slide.Spring(0, 0.35, 1, done: () => { _before!.IsVisible = false; _leaving = null; Finish(); });
    }

    private void EndBack()
    {
        var leaving = _leaving!;
        _pages.Remove(leaving);
        Changed?.Invoke();
        _slide.Spring(1, 0.4, 1, done: () => { Children.Remove(leaving); _leaving = null; Finish(); });
    }

    private void Place(double v)
    {
        if (_coming is null || _before is null) return;
        var width = Math.Max(1, Bounds.Width);
        _coming.RenderTransform = new TranslateTransform(v * width, 0);
        _before.RenderTransform = new TranslateTransform(-(1 - v) * width * 0.28, 0);
        _shade.Opacity = (1 - v) * 0.22;
    }

    private void Finish()
    {
        if (_slide.IsRunning)
        {
            var goal = _slide.Goal;
            _slide.Set(goal);
            if (_leaving is { } leaving && goal >= 1) Children.Remove(leaving);
            if (_leaving is null && _before is not null) _before.IsVisible = false;
            _leaving = null;
        }
        foreach (var page in _pages) page.RenderTransform = null;
        Children.Remove(_shade);
        _coming = _before = null;
    }

    /// <summary>The tab was tapped again: to its first page, or that page's top.</summary>
    public void Home()
    {
        if (_pages.Count == 1)
        {
            // Search at its root: the search made goes, back to the start.
            if (Top is SearchPage search) search.Reset();
            Top.ToTop();
            return;
        }
        while (_pages.Count > 2)
        {
            Children.Remove(_pages[^2]);
            _pages.RemoveAt(_pages.Count - 2);
        }
        Pop();
    }

    public void Reload()
    {
        foreach (var page in _pages) page.Reload();
    }
}
