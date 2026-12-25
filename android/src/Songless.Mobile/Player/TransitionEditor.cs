using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenMusic.Core;

namespace Songless.Mobile.PlayerViews;

/// <summary>What the panel under the songs shows.</summary>
internal enum EditorTab { Style, Position, Sound }

/// <summary>Edits the transition from one song into the next (FlowEditor.swift). Both songs and what they play together
/// always stay in sight; under them one panel, with the transition's style, the songs' places or the sound's parts. While a
/// part's curves are drawn the songs take the panel's room, so their points are never off the screen. Dark like Now
/// Playing.</summary>
internal sealed class TransitionEditor : Panel, IDarkSheet, IPages
{
    private static readonly IBrush Dim = Look.White(0.6);
    private static string OwnMix => L.T("Your own mix of volume, EQ, filter and effect.");

    private readonly TransitionWork _work;
    private readonly TransitionDeck _deck;
    private readonly SongOverview _wholeA, _wholeB;
    private readonly TransitionSteps _steps;
    private readonly FlowCurves _curves;
    private readonly Panel _play = new(), _save = new(), _headA = new(), _headB = new(), _stage = new() { ClipToBounds = true }, _tabs = new(), _panel = new() { ClipToBounds = true };
    private readonly Panel _versions = new(), _presets = new(), _variants = new(), _reasons = new(), _reset = new(), _whyRow = new();
    private readonly TextBlock _way = Ui.Text("", Style.Title3, Brushes.White, FontWeight.SemiBold), _seconds = Ui.Text("", Style.Body, Dim);
    private readonly Sentence _detail = new();
    private readonly TextBlock _notice = Ui.Text("", Style.Footnote, Dim, lines: 3).Centered();
    private readonly Control _top, _what, _whyMore, _placeHint, _dragHint;
    private readonly ScrollViewer[] _pages;
    private readonly PartRow _parts;
    private readonly Ways[] _ways;
    private readonly DrawBar _bar;
    private readonly DispatcherTimer _clock, _restart;
    private readonly Motion _turn, _draw, _tell, _other;
    private EditorTab _tab, _left;
    private FlowVersion? _shownVersion, _tapped;
    private bool _wasStarting, _whyOpen, _failed;
    /// <summary>A change is still to be heard: once the finger is off, and the beat there measured.</summary>
    private bool _toHear;
    /// <summary>What plays, or played last.</summary>
    private FlowPlan? _heard;
    private Sheet? _sheet;

    public TransitionEditor(Track a, Track b)
    {
        _work = new TransitionWork(a, b);
        Background = Look.Solid(Color.FromRgb(18, 18, 18));
        ClipToBounds = true;
        _deck = new TransitionDeck(_work);
        _curves = new FlowCurves(_work);
        (_wholeA, _wholeB, _steps) = (new SongOverview(_work, true), new SongOverview(_work, false), new TransitionSteps(_work));
        _deck.LetGo += Hear;

        var more = Round("ellipsis", 20, L.T("More"), from => Menus.Show(from, Lines(), dark: true));
        // (large text on a small phone: Save still fits)
        _top = Ui.Row(Ui.TextScale > 1.15 ? 6 : 12, Round("xmark", 18, L.T("Cancel"), _ => Sheet.CloseFrom(this)), Ui.Spacer(), _play, more, _save).Pad(18, 20, 18, 4);

        _whyMore = Ui.Column(12, _reasons, _curves).Pad(0, 4, 0, 0);
        _what = Ui.Column(3, Ui.Row(12, new Fit { Child = _way }.Grow(), _seconds), _detail).Pad(0, 16, 0, 0);
        var style = Ui.Column(0, _versions, _what, _presets.Pad(0, 14, 0, 0), _variants.Pad(0, 14, 0, 0), _whyRow.Pad(0, 10, 0, 0), _whyMore);
        _placeHint = Ui.Text(L.T("Tap the whole song to go to any place in it."), Style.Footnote, Dim, lines: 3).Centered().Pad(0, 6, 0, 14);
        _dragHint = Ui.Text(L.T("Drag a song sideways to move it, the right edge of the box to change how long they play together."), Style.Footnote, Dim, lines: 5).Pad(2, 12, 2, 0);
        var position = Ui.Column(0, _wholeA, _wholeB.Pad(0, 2, 0, 0), _placeHint, _steps, _reset, _dragHint);
        _ways = [.. Enum.GetValues<TransitionPart>().Select(part => new Ways(_work, part))];
        var ways = Ui.Layers(_ways);
        _other = new Motion(this, v => ways.Opacity = v) { Fades = true };
        _parts = new PartRow(_work, Turn);
        var sound = Ui.Column(0, _parts, ways.Pad(0, 12, 0, 0));
        _pages = [.. new Control[] { style, position, sound }.Select(page => new ScrollViewer
        {
            Content = page.Pad(18, 2, 18, 24), IsVisible = page == style,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
        })];
        _panel.Children.AddRange(_pages);
        _bar = new DrawBar(_work) { IsVisible = false, Opacity = 0 };

        foreach (var view in new Control[] { _headA, _headB, _panel, _tabs, _bar, _notice, _stage, _top }) Children.Add(view);

        _turn = new Motion(this, Turning) { Fades = true };
        _tell = new Motion(this, v => { _notice.Opacity = v; InvalidateMeasure(); }) { Fades = true };
        _draw = new Motion(this, _ => Grow()) { Fades = true };
        _notice.Opacity = 0;

        _clock = new DispatcherTimer(TimeSpan.FromMilliseconds(33), DispatcherPriority.Render, (_, _) => Follow());
        _clock.Stop();
        _restart = new DispatcherTimer(TimeSpan.FromMilliseconds(350), DispatcherPriority.Normal, (_, _) => { _restart!.Stop(); if (_toHear) Preview(); });
        _restart.Stop();
        Write(false);
    }

    internal TransitionWork Work => _work;

    private IReadOnlyList<MenuLine> Lines()
    {
        var lines = new List<MenuLine> { new(L.T("Reset Positions"), "arrow.uturn.backward", _work.Reset, IsOff: !_work.CanReset) };
        if (_work.HasOwn) lines.Add(new(L.T("Back to Automatic"), "wand.and.stars", () => { _work.Forget(); Sheet.CloseFrom(this); }, Destructive: true));
        return lines;
    }

    /// <summary>Android's back: out of drawing first.</summary>
    public bool GoBack()
    {
        if (_work.Editing is null) return false;
        _work.StopDrawing();
        return true;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        // The music waits until the sheet closes, not only until this leaves the screen: Android may end the activity behind
        // it in the background, and nothing may start to play then.
        if (_sheet is null && this.FindAncestorOfType<Sheet>() is { } sheet)
        {
            _sheet = sheet;
            var pause = AppModel.Current.EditorPause;
            pause.Open();
            sheet.Closed += () =>
            {
                FlowLab.Close();
                pause.Close();
            };
        }
        _work.Changed += Write;
        _work.Redrawn += Move;
        FlowLab.Open();
        _work.Open();
        if (_work.IsLoading) _ = _work.LoadAsync();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _work.Changed -= Write;
        _work.Redrawn -= Move;
        _work.Close();
        _toHear = false;
        _clock.Stop();
        _restart.Stop();
        FlowLab.Close();
        ScreenEdge.Keep(this, null);
    }

    /// <summary>A finger on the songs near the screen's edge moves them, and isn't Android's way back (beside them it is). The
    /// sheet stands on the screen's lower edge once it is in.</summary>
    private void Guard(Rect songs, double high)
    {
        if (_draw.IsRunning || TopLevel.GetTopLevel(this) is not { } top) return;
        ScreenEdge.Keep(this, PixelRect.FromRect(new Rect(songs.X, top.ClientSize.Height - high + songs.Y, songs.Width, songs.Height), top.RenderScaling));
    }

    // MARK: Where everything is

    private const double TabsTall = 44, OverTabs = 8, UnderTabs = 12;
    /// <summary>The songs' least and most height, and what the panel has at least.</summary>
    private const double Least = 160, Most = 300, PanelLeast = 230;

    /// <summary>What a song's line needs.</summary>
    private double _head;

    private readonly record struct Places(Rect HeadA, Rect Deck, Rect HeadB, Rect Notice, Rect Tabs, Rect Panel, Rect Bar);

    /// <summary>A phone held sideways: the songs and the panel beside each other.</summary>
    private static bool IsLow(Size all) => all.Width > all.Height * 1.2 && all.Height < 520;

    /// <summary>How wide the panel is, and the bar for drawing.</summary>
    private static (double Panel, double Bar) Columns(double wide) => (Math.Clamp(wide * 0.5, 280, 440), Math.Clamp(wide * 0.36, 220, 320));

    /// <summary>Everything's place, with the panel or while drawing. Measured before: the top, the heads, the notice and the bar.</summary>
    private Places Lay(Size all, bool drawing)
    {
        var safe = Shell.Current?.Safe ?? default;
        var (left, wide, top) = (safe.Left, Math.Max(1, all.Width - safe.Left - safe.Right), _top.DesiredSize.Height);
        var (head, notice, body) = (_head, _notice.DesiredSize.Height * Told, Math.Max(0, all.Height - top));
        if (IsLow(all))
        {
            var (panel, side) = Columns(wide);
            var songs = wide - (drawing ? side : panel);
            var room = body - safe.Bottom - 8;
            if (room - 2 * head < 130) head = 0;
            var high = Math.Max(60, room - 2 * head);
            var (x, y) = (left + songs, top + notice);
            // (behind the songs, as far as they grow)
            var tabs = left + songs;
            return new Places(new(left, top, songs, head), new(left, top + head, songs, high), new(left, top + head + high, songs, head), new(x, top, wide - songs, notice),
                new(tabs + 18, y + 2, panel - 36, TabsTall), new(tabs, y + 2 + TabsTall + UnderTabs, panel, Math.Max(0, body - 2 - TabsTall - UnderTabs - notice)), new(left + wide - side, y, side, Math.Max(0, body - notice)));
        }
        var under = OverTabs + TabsTall + UnderTabs;
        // (a window of half a screen: less of the songs, or there would be no panel)
        var free = body - 2 * head - under;
        var tall = Math.Clamp(free - PanelLeast, Math.Clamp(free - 90, 60, Least), Most);
        // The panel keeps its size and only moves out of the way.
        var rest = Math.Max(0, free - tall - notice);
        // (there its hint scrolls)
        var bar = Math.Min(_bar.DesiredSize.Height, Math.Max(96, body - notice - Least));
        if (drawing)
        {
            var room = body - bar - notice;
            if (room - 2 * head < Least) head = 0;
            tall = Math.Max(60, room - 2 * head);
        }
        var at = top + 2 * head + tall;
        return new Places(new(left, top, wide, head), new(0, top + head, all.Width, tall), new(left, top + head + tall, wide, head), new(left, at, wide, notice),
            new(left + 18, at + notice + OverTabs, wide - 36, TabsTall), new(left, at + notice + under, wide, rest), new(left, at + notice, wide, bar));
    }

    /// <summary>How far the songs are grown for drawing. With Reduce Motion they are where they go at once, unseen in between.</summary>
    private double Grown => Motion.Calm ? _draw.Value < 0.5 ? 0 : 1 : _draw.Value;
    private double Told => Motion.Calm ? _tell.Goal : _tell.Value;

    private Places Lay(Size all)
    {
        var grown = Grown;
        if (grown <= 0) return Lay(all, false);
        if (grown >= 1) return Lay(all, true);
        var (from, to) = (Lay(all, false), Lay(all, true));
        Rect Way(Rect a, Rect b) => new(a.X + (b.X - a.X) * grown, a.Y + (b.Y - a.Y) * grown, a.Width + (b.Width - a.Width) * grown, a.Height + (b.Height - a.Height) * grown);
        return new Places(Way(from.HeadA, to.HeadA), Way(from.Deck, to.Deck), Way(from.HeadB, to.HeadB), Way(from.Notice, to.Notice), Way(from.Tabs, to.Tabs), Way(from.Panel, to.Panel), Way(from.Bar, to.Bar));
    }

    protected override Size MeasureOverride(Size available)
    {
        var all = new Size(double.IsInfinity(available.Width) ? 360 : available.Width, double.IsInfinity(available.Height) ? 640 : available.Height);
        var safe = Shell.Current?.Safe ?? default;
        var wide = Math.Max(1, all.Width - safe.Left - safe.Right);
        var (low, beside) = (IsLow(all), Columns(wide));
        Size Free(double width) => new(width, double.PositiveInfinity);
        _bar.Foot = safe.Bottom;
        _top.Measure(Free(all.Width));
        _headA.Measure(Free(low ? wide - beside.Panel : wide));
        _headB.Measure(Free(low ? wide - beside.Panel : wide));
        _head = Math.Max(_headA.DesiredSize.Height, _headB.DesiredSize.Height);
        _notice.Measure(Free(!low ? wide : _work.Editing is null ? beside.Panel : beside.Bar));
        _bar.Measure(low ? new Size(beside.Bar, all.Height) : Free(wide));
        var places = Lay(all);
        foreach (var (view, place) in new[] { (_stage, places.Deck), (_tabs, places.Tabs), (_panel, places.Panel) }) view.Measure(place.Size);
        return all;
    }

    protected override Size ArrangeOverride(Size final)
    {
        var places = Lay(final);
        _top.Arrange(new Rect(0, 0, final.Width, _top.DesiredSize.Height));
        foreach (var (head, place) in new[] { (_headA, places.HeadA), (_headB, places.HeadB) })
        {
            // (without room for it, it fades as the songs grow over it)
            head.Opacity = _head > 0 ? Math.Clamp(place.Height / _head, 0, 1) : 1;
            head.Arrange(place.WithHeight(_head));
        }
        _stage.Arrange(places.Deck);
        _notice.Arrange(places.Notice);
        _tabs.Arrange(places.Tabs);
        _panel.Arrange(places.Panel);
        _bar.Arrange(places.Bar);
        Guard(places.Deck, final.Height);
        return final;
    }

    // MARK: Tabs, and drawing

    /// <summary>The page left goes, then the new one comes from the side it is on.</summary>
    internal void Go(EditorTab tab)
    {
        if (tab == _tab) return;
        (_left, _tab) = (_tab, tab);
        foreach (var page in _pages) page.IsVisible = page == _pages[(int)_tab] || page == _pages[(int)_left];
        _deck.ShowsPart = tab == EditorTab.Sound;
        _deck.Again();
        _turn.Set(0);
        _turn.Ease(1, 0.25, () => { if (_left != _tab) _pages[(int)_left].IsVisible = false; });
    }

    private void Turning(double v)
    {
        var (gone, coming) = (Math.Clamp(v / 0.4, 0, 1), Math.Clamp((v - 0.4) / 0.6, 0, 1));
        var way = Motion.Calm ? 0 : _tab > _left ? 1 : -1;
        Put(_pages[(int)_left], 1 - gone, -16 * way * gone);
        Put(_pages[(int)_tab], coming, 16 * way * (1 - coming));

        static void Put(ScrollViewer page, double seen, double x)
        {
            (page.Opacity, page.IsHitTestVisible) = (seen, seen > 0.5);
            page.RenderTransform = x == 0 ? null : new TranslateTransform(x, 0);
        }
    }

    /// <summary>Another part of the sound.</summary>
    private void Turn(TransitionPart part)
    {
        if (part == _work.Part) return;
        _work.Part = part;
        _deck.Again();
        Parts();
        _other.Set(0);
        _other.Ease(1, 0.2);
    }

    private void Parts()
    {
        // (a cut has none)
        _parts.IsVisible = !_work.IsLocked;
        _parts.Write();
        foreach (var ways in _ways) ways.Write();
    }

    /// <summary>The songs take the panel's room, or give it back.</summary>
    private void Draw(bool on)
    {
        _bar.Write();
        if (_draw.Goal == (on ? 1 : 0)) return;
        _tabs.IsHitTestVisible = _panel.IsHitTestVisible = !on;
        _bar.IsHitTestVisible = on;
        _tabs.IsVisible = _panel.IsVisible = _bar.IsVisible = true;
        _deck.IsGrowing = true;
        _draw.Ease(on ? 1 : 0, 0.3, () =>
        {
            // What isn't seen can't be read out either.
            _tabs.IsVisible = _panel.IsVisible = !on;
            _bar.IsVisible = on;
            _deck.IsGrowing = false;
            _deck.Again();
            InvalidateArrange();
        });
    }

    private void Grow()
    {
        var v = _draw.Value;
        _tabs.Opacity = _panel.Opacity = 1 - Math.Clamp(v / 0.45, 0, 1);
        _bar.Opacity = Math.Clamp((v - 0.55) / 0.45, 0, 1);
        _stage.Opacity = Motion.Calm ? Math.Abs(2 * v - 1) : 1;
        _deck.Opened = Grown;
        _deck.Again();
        InvalidateMeasure();
        InvalidateArrange();
    }

    /// <summary>For the screenshots.</summary>
    internal void Show(EditorTab tab, TransitionPart part = TransitionPart.Volume, double down = 0)
    {
        Tabs(tab);
        Go(tab);
        Turn(part);
        ScrollTo(down);
    }
    internal void ScrollTo(double y) => _pages[(int)_tab].Offset = new Vector(0, y);
    internal void ShowWhy() { _whyOpen = true; Why(); }

    // MARK: What changes

    private void Write(bool transition)
    {
        if (_work.Plan is not null)
        {
            if (!_stage.Children.Contains(_deck))
            {
                _stage.Children.Clear();
                _stage.Children.Add(_deck);
            }
        }
        else
        {
            _stage.Children.Clear();
            _stage.Children.Add(_work.IsLoading ? Ui.Column(10, new Spinner { Foreground = Dim }.Frame(26, 26).Center(), Ui.Text(L.T("Measuring the beat…"), Style.Footnote, Dim)).Center()
                : Ui.Text(L.T("These two songs can't be measured right now (offline, or the service didn't give the audio)."), Style.Footnote, Dim, lines: 6).Centered().Center().PadX(30));
        }
        _deck.Again();
        _wholeA.Again();
        _wholeB.Again();
        _wholeA.IsVisible = _wholeB.IsVisible = _placeHint.IsVisible = _dragHint.IsVisible = _work.Plan is not null;
        _steps.Write();
        Tell();
        Head(_headA, _work.A);
        Head(_headB, _work.B);
        Tabs(_tab);
        Versions();
        About();
        // Flow Classic's; the other one picks everything itself, and has other ways instead.
        _presets.IsVisible = _work.Version == FlowVersion.Classic;
        _variants.IsVisible = _work.Version == FlowVersion.Experimental && _work.Plan is not null;
        if (_presets.IsVisible) Presets();
        else Variants();
        Why();
        Reset();
        Parts();
        Saving();
        PlayButton();
        Draw(_work.Editing is not null);
        _toHear |= transition;
        Hear();
    }

    /// <summary>A changed transition plays from its start once the change has settled, whether one played or not. Not under a
    /// finger, nor while the beat there is measured: then after it.</summary>
    private void Hear()
    {
        _restart.Stop();
        if (_toHear && !_work.IsHeld && !_work.IsMeasuring && _work.Plan is not null && FlowLab.CanPreview) _restart.Start();
    }

    /// <summary>Only the places run along under the finger, or more of a song is there to be seen.</summary>
    private void Move()
    {
        if (_work.IsSliding) _restart.Stop();
        _deck.Run();
        _wholeA.Again();
        _wholeB.Again();
        _steps.Places();
    }

    /// <summary>Between the songs and the panel, whatever is open there: that the preview couldn't be loaded, or that there is no
    /// beat to go by. Not anew with every place a finger passes.</summary>
    private void Tell()
    {
        if (!_failed && (_work.IsMeasuring || _work.IsSliding)) return;
        var says = _failed ? "Couldn't load the songs for the preview." : _work.GoesByTime ? "No beat known here: the songs go by time." : null;
        if (says is not null)
        {
            _notice.Text = L.T(says);
            _notice.Foreground = _failed ? Look.Red : Dim;
            _notice.Margin = new Thickness(18, 8, 18, 0);
        }
        if (_tell.Goal != (says is null ? 0 : 1)) _tell.Ease(says is null ? 0 : 1, 0.2);
    }

    private void Head(Panel into, Track track)
    {
        var far = _work.TemposTooFar;
        IBrush ink = far ? Look.Solid(Color.Parse("#FF9F0A")) : Dim;
        var tempo = FlowLab.Bpm(track) is { } beats ? Ui.Row(4, far ? Ui.Icon("exclamationmark.circle.fill", 14, ink) : null, Ui.Text(L.F("%lld BPM", (int)Math.Round(beats)), Style.Footnote, ink, FontWeight.Medium)) : null;
        into.Children.Clear();
        into.Children.Add(Ui.Row(10, new ArtworkView(track.Artwork) { CornerRadius = 5 }.Frame(28, 28),
            Ui.Text(track.DisplayTitle, Style.Subheadline, Brushes.White, FontWeight.Medium).Grow(), tempo).Pad(18, 5, 18, 5));
    }

    private static Press Round(string icon, double size, string name, Action<Press> tapped, IBrush? ink = null, IBrush? back = null)
    {
        var press = new Press { Shrink = 0.9, Width = 44, Height = 44, Child = Ui.Rounded(Ui.Icon(icon, size, ink ?? Brushes.White).Center(), back ?? Look.White(0.08), 22) };
        press.OnTap = () => tapped(press);
        return press.Named(name);
    }

    private void Saving()
    {
        var on = _work.IsChanged && !_work.IsLoading;
        _save.Children.Clear();
        _save.Children.Add(new Press
        {
            Shrink = 0.95, Height = 44, IsEnabled = on, DisabledOpacity = 1, OnTap = () => { Haptics.Success(); _work.Save(); Sheet.CloseFrom(this); },
            Child = Ui.Rounded(Ui.Text(L.T("Save"), Style.Body, on ? Brushes.Black : Dim, FontWeight.SemiBold).Center(), on ? Look.AccentOnDark : Look.White(0.08), 22, new Thickness(22, 0)),
        }.Named(L.T("Save")));
    }

    private int _tabCount;

    /// <summary>Flow Experimental picks its sound itself.</summary>
    private void Tabs(EditorTab at)
    {
        EditorTab[] tabs = _work.Version == FlowVersion.Classic ? [EditorTab.Style, EditorTab.Position, EditorTab.Sound] : [EditorTab.Style, EditorTab.Position];
        if (at != _tab) _tabCount = 0;
        if (!tabs.Contains(_tab)) { Go(EditorTab.Style); at = _tab; }
        if (tabs.Length == _tabCount) return;
        _tabCount = tabs.Length;
        _tabs.Children.Clear();
        _tabs.Children.Add(new Segments([.. tabs.Select(tab => L.T(tab.ToString()))], (int)at, i => Go(tabs[i]), dark: true, height: TabsTall));
    }

    // MARK: Style

    private void Versions()
    {
        if (_work.IsLoading) { _versions.IsHitTestVisible = false; if (_shownVersion is not null) return; }
        else _versions.IsHitTestVisible = true;
        if (_shownVersion == _work.Version) return;
        // Tapped, it slid there by itself.
        if (_shownVersion is not null && _versions.Children.Count > 0 && _tapped == _work.Version) { _shownVersion = _work.Version; return; }
        _shownVersion = _work.IsLoading ? null : _work.Version;
        var at = _work.IsLoading && AppModel.Current.Flow.Version == FlowVersion.Experimental ? 1 : (int)_work.Version;
        _versions.Children.Clear();
        // Their names, as in Settings: not translated.
        _versions.Children.Add(new Segments(["Classic", "Experimental"], at, picked => _work.Use((_tapped = (FlowVersion)picked).Value), dark: true));
    }

    /// <summary>The way it goes, in words.</summary>
    private void About()
    {
        var (plan, own) = (_work.Plan, _work.Choice.Mix is not null);
        // (what Flow Experimental would pick isn't known without)
        _what.IsVisible = plan is not null || _work.Version == FlowVersion.Classic;
        _way.Text = own ? L.T("Custom") : plan is null ? FlowText.Title(_work.Choice.Style) : FlowText.Way(plan);
        _seconds.Text = plan is null or { Style: TransitionStyle.Cut } ? "" : FlowText.Seconds(_work.Heard);
        _detail.Say(own ? OwnMix : plan is null ? FlowText.Detail(_work.Choice.Style) : FlowText.WayDetail(plan),
            _work.Version == FlowVersion.Experimental ? Enum.GetValues<FlowBlend>().Select(FlowText.Detail)
                : TransitionStyles.All.Select(FlowText.Detail).Concat(Enum.GetValues<FlowRecipe>().Select(FlowText.Detail)).Append(OwnMix));
    }

    private void Presets()
    {
        var row = new WrapPanel { ItemSpacing = 8, LineSpacing = 8 };
        static Control Chip(string icon, string text, bool picked, Action? tapped)
        {
            IBrush ink = picked ? Brushes.Black : Brushes.White;
            return new Press
            {
                Shrink = 0.96, Height = 44, OnTap = tapped, IsChecked = picked,
                Child = Ui.Rounded(Ui.Row(7, Ui.Icon(icon, 16, ink), Ui.Text(text, Style.Subheadline, ink, FontWeight.Medium)).Center(), picked ? Brushes.White : Look.White(0.1), 12, new Thickness(13, 0)),
            }.Named(text);
        }
        var choice = _work.Choice;
        if (choice.Mix is not null) row.Children.Add(Chip("slider.horizontal.3", L.T("Custom"), true, null));
        foreach (var style in TransitionStyles.All)
            row.Children.Add(Chip(FlowText.Symbol(style), FlowText.Title(style), choice.Style == style && choice.Mix is null, () => { Haptics.Selection(); _work.Pick(style); }));
        _presets.Children.Clear();
        _presets.Children.Add(row);
    }

    private static Press Pill(string icon, string text, bool on, Action tapped) => new Press
    {
        Shrink = 0.97, Height = 46, IsEnabled = on, OnTap = tapped,
        Child = Ui.Rounded(new Fit { Child = Ui.Row(7, Ui.Icon(icon, 16, Brushes.White), Ui.Text(text, Style.Subheadline, Brushes.White, FontWeight.Medium)) }.Center(), Look.White(0.1), 14, new Thickness(10, 0)),
    }.Named(text);

    /// <summary>The other ways there are for these songs.</summary>
    private void Variants()
    {
        var count = _work.Variants.Count;
        _variants.Children.Clear();
        _variants.Children.Add(Ui.Column(8, Pill("shuffle", L.T("Another Variant"), count > 1, () => { Haptics.Selection(); _work.NextVariant(); }),
            // (a way kept that is none of them now has no number; its line stays)
            Ui.Text(count > 1 ? _work.Variant >= 0 ? L.F("Variant %lld of %lld", _work.Variant + 1, count) : "\u00A0" : L.T("Flow found no other way that suits these songs."), Style.Footnote, Dim, lines: 3).Centered()));
    }

    /// <summary>What spoke for it and what happens to its bass, middle and highs, for whoever wants to know.</summary>
    private void Why()
    {
        var hasCurves = _work.Plan is { Style: not TransitionStyle.Cut };
        var reasons = _work.Reasons;
        _whyRow.IsVisible = hasCurves || reasons.Count > 0;
        _whyMore.IsVisible = _whyOpen && _whyRow.IsVisible;
        _whyRow.Children.Clear();
        _whyRow.Children.Add(new Press
        {
            Shrink = 1, Dim = 0.6, Height = 46, IsChecked = _whyOpen, OnTap = () => { Haptics.Selection(); _whyOpen = !_whyOpen; Why(); if (_whyOpen) Dispatcher.UIThread.Post(_whyMore.BringIntoView, DispatcherPriority.Loaded); },
            Child = Ui.Row(8, Ui.Text(L.T("Why This Transition"), Style.Subheadline, Brushes.White, FontWeight.Medium).Grow(), Ui.Icon(_whyOpen ? "chevron.up" : "chevron.down", 14, Dim)),
        }.Named(L.T("Why This Transition")));
        if (!_whyMore.IsVisible) return;
        _curves.IsVisible = hasCurves;
        _curves.Again();
        _reasons.IsVisible = reasons.Count > 0;
        _reasons.Children.Clear();
        _reasons.Children.Add(Ui.Column(8, [.. reasons.Select(reason => Ui.Row(10, new Border { Width = 4, Height = 4, CornerRadius = new CornerRadius(2), Background = Look.White(0.4) }.At(Avalonia.Layout.HorizontalAlignment.Left, Avalonia.Layout.VerticalAlignment.Top).Pad(0, 8 * Ui.TextScale, 0, 0),
            Ui.Text(FlowText.Reason(reason), Style.Subheadline, Dim, lines: 4).Grow()).PadX(2))]));
    }

    /// <summary>One sentence, with the room of the longest it could be: what is below it stays where it is.</summary>
    private sealed class Sentence : Panel
    {
        private readonly TextBlock _text = Make(), _longest = Make();
        private IReadOnlyList<string> _all = [];
        private (double Wide, IReadOnlyList<string> Of, double Tall) _known;

        private static TextBlock Make() => Ui.Text("", Style.Footnote, Dim, lines: 8).Top();

        public Sentence() => Children.Add(_text);

        public void Say(string text, IEnumerable<string> all)
        {
            _text.Text = text;
            var list = all.Distinct().ToList();
            if (!list.SequenceEqual(_all)) _all = list;
            InvalidateMeasure();
        }

        protected override Size MeasureOverride(Size available)
        {
            if (_known.Wide != available.Width || _known.Of != _all)
            {
                var tall = 0.0;
                foreach (var one in _all)
                {
                    _longest.Text = one;
                    _longest.Measure(available);
                    tall = Math.Max(tall, _longest.DesiredSize.Height);
                }
                _known = (available.Width, _all, tall);
            }
            _text.Measure(available);
            return new Size(_text.DesiredSize.Width, Math.Max(_known.Tall, _text.DesiredSize.Height));
        }
    }

    // MARK: Position

    private void Reset()
    {
        _reset.IsVisible = _work.CanReset;
        if (!_work.CanReset || _reset.Children.Count > 0) return;
        _reset.Children.Add(Pill("arrow.uturn.backward", L.T("Reset Positions"), true, () => { Haptics.Selection(); _work.Reset(); }).Pad(0, 10, 0, 0));
    }

    // MARK: Sound

    private static string Name(TransitionPart part) => L.T(part.ToString());

    /// <summary>The parts beside each other, the one shown in its colour.</summary>
    private sealed class PartRow : Panel
    {
        private const double Gap = 4;
        private double[] _widths = [];
        private readonly TransitionWork _work;
        private readonly Action<TransitionPart> _tapped;

        public PartRow(TransitionWork work, Action<TransitionPart> tapped) => (_work, _tapped) = (work, tapped);

        /// <summary>As wide as its name, and what is left shared out: a long one needn't be cut off beside short ones.</summary>
        private double[] Widths(double wide)
        {
            var room = Math.Max(0, wide - Gap * (Children.Count - 1));
            var (own, all) = (Children.Select(c => c.DesiredSize.Width).ToArray(), Children.Sum(c => c.DesiredSize.Width));
            return [.. own.Select(w => all <= 0 ? 0 : all <= room ? w + (room - all) / own.Length : w * room / all)];
        }

        protected override Size MeasureOverride(Size available)
        {
            foreach (var child in Children) child.Measure(Size.Infinity);
            _widths = Widths(available.Width);
            for (var i = 0; i < _widths.Length; i++) Children[i].Measure(new Size(_widths[i], available.Height));
            return new Size(available.Width, 44);
        }

        protected override Size ArrangeOverride(Size final)
        {
            var x = 0.0;
            for (var i = 0; i < _widths.Length; i++)
            {
                Children[i].Arrange(new Rect(x, 0, _widths[i], final.Height));
                x += _widths[i] + Gap;
            }
            return final;
        }

        public void Write()
        {
            var parts = Enum.GetValues<TransitionPart>();
            if (Children.Count == 0)
                foreach (var part in parts)
                    Children.Add(new Press { Shrink = 0.96, Height = 44, OnTap = () => { Haptics.Selection(); _tapped(part); } }.Named(Name(part)));
            for (var i = 0; i < parts.Length; i++)
            {
                var (press, on, color) = ((Press)Children[i], _work.Part == parts[i], TransitionDeck.ColorOf(parts[i]));
                if (press.IsChecked == on) continue;
                press.IsChecked = on;
                press.Child = Ui.Rounded(new Fit { Child = Ui.Text(Name(parts[i]), Style.Subheadline, on ? Look.Solid(color) : Dim, on ? FontWeight.SemiBold : FontWeight.Medium) }.Center(), on ? Look.Solid(color.Fade(0.16)) : null, 17, new Thickness(6, 0)).Frame(height: 34);
            }
        }
    }

    /// <summary>A part's ways, the one in use checked, and the way to curves of one's own.</summary>
    private sealed class Ways : Panel
    {
        private readonly TransitionWork _work;
        private readonly TransitionPart _part;
        private readonly List<(RowPress Row, Control Check, Func<TransitionMix, bool> Is)> _all = [];
        private readonly RowPress _custom;
        private readonly Control _own, _list;
        private readonly TextBlock _locked = Ui.Text(L.T("A cut has no overlap to shape."), Style.Subheadline, Dim, lines: 3).Centered().Pad(0, 24, 0, 0);

        public Ways(TransitionWork work, TransitionPart part)
        {
            (_work, _part) = (work, part);
            var rows = new Stack();
            _custom = Way(L.T("Custom"), null, _ => true);
            rows.Children.Add(_custom);
            switch (part)
            {
                case TransitionPart.Volume:
                    foreach (var v in Enum.GetValues<MixVolume>()) rows.Children.Add(Way(FlowText.Title(v), m => m with { Volume = v, CustomVolume = null }, m => m.Volume == v));
                    break;
                case TransitionPart.EQ:
                    foreach (var v in Enum.GetValues<MixEQ>()) rows.Children.Add(Way(FlowText.Title(v), m => m with { EQ = v, CustomEQ = null }, m => m.EQ == v));
                    break;
                case TransitionPart.Filter:
                    foreach (var v in Enum.GetValues<MixFilter>()) rows.Children.Add(Way(FlowText.Title(v), m => m with { Filter = v, CustomFilter = null }, m => m.Filter == v));
                    break;
                default:
                    foreach (var v in Enum.GetValues<MixEffect>()) rows.Children.Add(Way(FlowText.Title(v), m => m with { Effect = v }, m => m.Effect == v));
                    break;
            }
            _own = Pill("slider.horizontal.3", L.T("Customize"), true, Draw).Pad(0, 0, 0, 10);
            _list = Ui.Rounded(rows.Pad(0, 4, 0, 4), Look.White(0.075), 18);
            Children.Add(Ui.Column(0, _own, _list, _locked));
        }

        private void Draw() { Haptics.Selection(); _work.Customize(_part); }

        /// <summary>One line; without <paramref name="set"/> the curves drawn by hand.</summary>
        private RowPress Way(string text, Func<TransitionMix, TransitionMix>? set, Func<TransitionMix, bool> isPicked)
        {
            var check = Ui.Icon("checkmark", 17, Look.AccentOnDark);
            var row = new RowPress { MinHeight = 48, Child = Ui.Row(12, Ui.Text(text, Style.Body, Brushes.White, lines: 2).Grow(), check).Pad(16, 6, 16, 6) }.Named(text);
            row.OnTap = set is null ? Draw : () => { Haptics.Selection(); _work.SetMix(set); };
            if (set is not null) _all.Add((row, check, isPicked));
            return row;
        }

        public void Write()
        {
            IsVisible = _work.Part == _part;
            if (!IsVisible) return;
            var (mix, locked) = (_work.Mix, _work.IsLocked);
            var custom = TransitionWork.Curves(mix, _part) is not null;
            (_custom.IsVisible, _custom.IsChecked) = (custom, custom);
            (_locked.IsVisible, _list.IsVisible) = (locked, !locked);
            _own.IsVisible = _part != TransitionPart.Effect && !locked && _work.Plan is not null;
            foreach (var (row, check, isPicked) in _all) row.IsChecked = check.IsVisible = !custom && isPicked(mix);
        }
    }

    /// <summary>In place of the panel while a part's curves are drawn: which part, how, and the way back.</summary>
    private sealed class DrawBar : ScrollViewer
    {
        private readonly TransitionWork _work;
        private readonly TextBlock _name = Ui.Text("", Style.Headline);
        private readonly Press _back;
        private readonly Control _all;

        /// <summary>What the phone's own bar takes below.</summary>
        public double Foot { set { if (_all.Margin.Bottom != value + 12) _all.Margin = new Thickness(18, 10, 18, value + 12); } }

        protected override Type StyleKeyOverride => typeof(ScrollViewer);

        public DrawBar(TransitionWork work)
        {
            _work = work;
            (HorizontalScrollBarVisibility, VerticalScrollBarVisibility) = (ScrollBarVisibility.Disabled, ScrollBarVisibility.Hidden);
            Press Button(string text, IBrush ink, IBrush back, Action tapped) => new Press
            {
                Shrink = 0.96, Height = 44, OnTap = () => { Haptics.Selection(); tapped(); },
                Child = Ui.Rounded(Ui.Text(text, Style.Subheadline, ink, FontWeight.SemiBold).Center(), back, 22, new Thickness(16, 0)),
            }.Named(text);
            _back = Button(L.T("Reset"), Brushes.White, Look.White(0.1), work.Restore);
            _all = Ui.Column(8, new Titled { Children = { new Fit { Child = _name }, _back, Button(L.T("Done"), Brushes.Black, Look.AccentOnDark, work.StopDrawing) } },
                Ui.Text(L.T("Drag the points in the box: the upper line is this song, the lower one the next. Tap the box to add a point, tap a point to remove it."), Style.Footnote, Dim, lines: 12)).Pad(18, 10, 18, 12);
            Content = _all;
        }

        public void Write()
        {
            if (_work.Editing is not { } part) return;
            (_name.Text, _name.Foreground) = (Name(part), Look.Solid(TransitionDeck.ColorOf(part)));
            _back.IsEnabled = _work.CanRestore;
        }

        /// <summary>A name and its two buttons in one line, the name above them, or each by itself: whatever the words need, none of
        /// them is cut off.</summary>
        private sealed class Titled : Panel
        {
            private const double Gap = 8, Between = 12;
            private bool _above, _apart;

            protected override Size MeasureOverride(Size available)
            {
                foreach (var child in Children) child.Measure(Size.Infinity);
                var (name, back, done) = (Children[0].DesiredSize, Children[1].DesiredSize, Children[2].DesiredSize);
                var buttons = back.Width + Gap + done.Width;
                (_above, _apart) = (name.Width + Between + buttons > available.Width, buttons > available.Width);
                Children[0].Measure(available);
                return new Size(available.Width, !_above ? Math.Max(name.Height, done.Height) : name.Height + Gap + (_apart ? back.Height + Gap : 0) + done.Height);
            }

            protected override Size ArrangeOverride(Size final)
            {
                var (name, back, done) = (Children[0].DesiredSize, Children[1].DesiredSize, Children[2].DesiredSize);
                Children[0].Arrange(new Rect(0, _above ? 0 : (final.Height - name.Height) / 2, final.Width, name.Height));
                var foot = final.Height - done.Height;
                Children[2].Arrange(new Rect(final.Width - done.Width, foot, done.Width, done.Height));
                Children[1].Arrange(_apart ? new Rect(final.Width - back.Width, foot - Gap - back.Height, back.Width, back.Height)
                    : new Rect(final.Width - done.Width - Gap - back.Width, foot, back.Width, back.Height));
                return final;
            }
        }
    }

    // MARK: Preview

    private void PlayButton()
    {
        _play.Children.Clear();
        if (_work.Plan is null || !FlowLab.CanPreview) return;
        var (on, starting) = (FlowLab.IsPreviewing, FlowLab.IsStarting);
        _wasStarting = starting;
        var button = Round(on ? "stop.fill" : "play.fill", 18, L.T(on ? "Stop Preview" : "Preview Transition"), _ =>
        {
            _restart.Stop();
            _toHear = false;
            if (!FlowLab.IsPreviewing) { Preview(); return; }
            FlowLab.Stop();
            Follow();
        }, on ? Brushes.Black : Brushes.White, on ? Look.AccentOnDark : null);
        if (starting && button.Child is Border round) round.Child = new Spinner { Foreground = Brushes.Black }.Frame(20, 20).Center();
        _play.Children.Add(button);
    }

    internal async void Preview()
    {
        if (_work.Plan is not { } plan) return;
        Failed(false);
        (_toHear, _heard) = (false, plan);
        var playing = FlowLab.PreviewAsync(plan, _work.A, _work.B, TransitionDeck.Around(plan));
        _clock.Start();
        PlayButton();
        var plays = await playing;
        _work.LinksAreNew();
        if (plays) return;
        Failed(true);
        Follow();
    }

    private void Failed(bool on)
    {
        if (_failed == on) return;
        _failed = on;
        Tell();
    }

    /// <summary>The line over the deck runs with the preview.</summary>
    private void Follow()
    {
        if (FlowLab.IsOver) FlowLab.Stop();
        if (!FlowLab.IsPreviewing)
        {
            _clock.Stop();
            _deck.Heard(null);
            PlayButton();
            return;
        }
        if (_wasStarting != FlowLab.IsStarting) PlayButton();
        // (no line where something else is shown by now)
        _deck.Heard(_heard == _work.Plan ? FlowLab.Position : null);
    }
}
