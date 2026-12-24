using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenMusic.Core;

namespace Songless.Mobile.PlayerViews;

/// <summary>Edits the transition from one song into the next, laid out like a DJ deck (FlowEditor.swift): both songs and
/// what they play together, the presets, and the transition's parts as pages to swipe through. Dark like Now
/// Playing.</summary>
internal sealed class TransitionEditor : Panel, IDarkSheet
{
    private static readonly IBrush Dim = Look.White(0.6);

    private readonly TransitionWork _work;
    private readonly TransitionDeck _deck;
    private readonly SongOverview _wholeA, _wholeB;
    private readonly TransitionSteps _steps;
    /// <summary>How to get anywhere, or what the beat there is up to. As high whatever it says.</summary>
    private readonly TextBlock _status = Ui.Text("", Style.Footnote, Dim, lines: Ui.TextScale > 1.15 ? 3 : 2).Centered();
    private readonly Panel _stage = new() { Height = TransitionDeck.Tall };
    private readonly Panel _play = new(), _save = new(), _headA = new(), _headB = new(), _presets = new(), _versions = new(), _about = new(), _again = new(), _why = new();
    private readonly TextBlock _failed = Ui.Text(L.T("Couldn't load the songs for the preview."), Style.Caption, Look.Red, lines: 2).Centered();
    private readonly ScrollViewer _scroll, _pager;
    private readonly List<Card> _cards = [];
    private readonly List<Border> _dots = [];
    private readonly DispatcherTimer _clock, _restart;
    private readonly Motion _turn;
    private readonly Control _dotRow;
    private readonly FlowCurves _curves;
    private ScrollViewer? _chips;
    private FlowVersion? _shownVersion;
    private bool _wasStarting, _whyOpen;
    /// <summary>A change is still to be heard: once the finger is off, and the beat there measured.</summary>
    private bool _toHear;
    /// <summary>What plays, or played last.</summary>
    private FlowPlan? _heard;
    private Sheet? _sheet;

    public TransitionEditor(Track a, Track b)
    {
        _work = new TransitionWork(a, b);
        Background = Look.Solid(Color.FromRgb(18, 18, 18));
        _deck = new TransitionDeck(_work);
        _curves = new FlowCurves(_work);
        (_wholeA, _wholeB, _steps) = (new SongOverview(_work, true), new SongOverview(_work, false), new TransitionSteps(_work));
        _status.Height = Math.Ceiling(_status.LineHeight * _status.MaxLines) + 1;
        _deck.LetGo += Hear;
        _failed.IsVisible = false;

        var more = Round("ellipsis", 20, L.T("More"), from => Menus.Show(from, Lines(), dark: true));
        // (large text on a small phone: Save still fits)
        var bar = Ui.Row(Ui.TextScale > 1.15 ? 6 : 12, Round("xmark", 18, L.T("Cancel"), _ => Sheet.CloseFrom(this)), Ui.Spacer(), _play, more, _save).Pad(18, 20, 18, 6);

        foreach (var part in Enum.GetValues<TransitionPart>()) _cards.Add(new Card(_work, part));
        var pages = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = Between, Margin = new Thickness(22, 0) };
        pages.Children.AddRange(_cards);
        _pager = new ScrollViewer
        {
            Content = pages, Height = 440, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalSnapPointsType = SnapPointsType.MandatorySingle, HorizontalSnapPointsAlignment = SnapPointsAlignment.Near,
        };
        _pager.ScrollChanged += (_, _) => Turned();
        _turn = new Motion(this, x => _pager.Offset = new Vector(x, 0));
        var dots = Ui.Row(0);
        for (var i = 0; i < _cards.Count; i++)
        {
            var page = i;
            var dot = new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4) };
            _dots.Add(dot);
            dots.Children.Add(new Press { Shrink = 1, Width = 28, Height = 44, Child = dot.Center(), OnTap = () => Turn(page) });
        }

        _scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            Content = Ui.Column(0, _versions.Pad(18, 8, 18, 10), _headA.Pad(18, 8, 18, 0), _wholeA.Pad(18, 10, 18, 0), _stage.Pad(0, 8, 0, 8), _wholeB.Pad(18, 0, 18, 10), _headB.PadX(18),
                _status.Pad(18, 16, 18, 10), _steps.PadX(18), _failed.Pad(18, 8, 18, 0),
                _again.Pad(18, 20, 18, 0), _about.Pad(18, 22, 18, 0), _curves.Pad(18, 16, 18, 0), _why.Pad(18, 12, 18, 0),
                _presets.Pad(0, 26, 0, 0), _pager.Pad(0, 22, 0, 0), _dotRow = dots.Center().Pad(0, 8, 0, 0), new Border { Height = 30 + (Shell.Current?.Safe.Bottom ?? 0) }),
        };
        Children.Add(Ui.Column(0, bar, _scroll.Grow()));

        _clock = new DispatcherTimer(TimeSpan.FromMilliseconds(33), DispatcherPriority.Render, (_, _) => Follow());
        _clock.Stop();
        _restart = new DispatcherTimer(TimeSpan.FromMilliseconds(350), DispatcherPriority.Normal, (_, _) => { _restart!.Stop(); if (_toHear) Preview(); });
        _restart.Stop();
        Write(false);
    }

    private const double Between = 10;

    internal TransitionWork Work => _work;

    private IReadOnlyList<MenuLine> Lines()
    {
        var lines = new List<MenuLine> { new(L.T("Reset Positions"), "arrow.uturn.backward", _work.Reset, IsOff: !_work.CanReset) };
        if (_work.HasOwn) lines.Add(new(L.T("Back to Automatic"), "wand.and.stars", () => { _work.Forget(); Sheet.CloseFrom(this); }, Destructive: true));
        return lines;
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
    }

    protected override Size MeasureOverride(Size available)
    {
        foreach (var card in _cards) card.Width = Math.Max(200, available.Width - 44);
        return base.MeasureOverride(available);
    }

    // MARK: Pages

    private double PageWidth => _cards[0].Width + Between;

    private void Turn(int page)
    {
        if (_work.Editing is not null) return;
        _turn.Set(_pager.Offset.X);
        _turn.Spring(page * PageWidth, 0.35, 1);
    }

    private void Turned()
    {
        if (!(PageWidth > 0)) return;
        var page = (TransitionPart)Math.Clamp((int)Math.Round(_pager.Offset.X / PageWidth), 0, _cards.Count - 1);
        if (page == _work.Part) return;
        _work.Part = page;
        Dots();
        // What was being drawn belongs to the page left.
        if (_work.Editing is not null) _work.StopDrawing();
        else _deck.Again();
    }

    /// <summary>For the screenshots.</summary>
    internal void Show(TransitionPart part, double down = 0)
    {
        _pager.Offset = new Vector((int)part * PageWidth, 0);
        _scroll.Offset = new Vector(0, down);
        Turned();
    }

    private void Dots()
    {
        for (var i = 0; i < _dots.Count; i++) _dots[i].Background = Look.White((int)_work.Part == i ? 0.95 : 0.3);
    }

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
                : Ui.Text(L.T("These two songs can't be measured right now (offline, or the service didn't give the audio)."), Style.Footnote, Dim, lines: 4).Centered().Center().PadX(30));
        }
        _deck.Again();
        _wholeA.Again();
        _wholeB.Again();
        _wholeA.IsVisible = _wholeB.IsVisible = _steps.IsVisible = _status.IsVisible = _work.Plan is not null;
        _steps.Write();
        Status();
        Head(_headA, _work.A);
        Head(_headB, _work.B);
        Versions();
        Again();
        About();
        Why();
        // The presets, beats and parts are Flow Classic's; the other one picks everything itself.
        _presets.IsVisible = _pager.IsVisible = _dotRow.IsVisible = _work.Version == FlowVersion.Classic;
        if (_presets.IsVisible) Presets();
        Saving();
        foreach (var card in _cards) card.Write();
        Dots();
        PlayButton();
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
        Status();
    }

    private void Status() => _status.Text = L.T(_work.IsMeasuring ? "Measuring the beat…" : _work.GoesByTime ? "No beat known here: the songs go by time." : "Tap the whole song to go to any place in it.");

    private void Head(Panel into, Track track)
    {
        var far = _work.TemposTooFar;
        IBrush ink = far ? Look.Solid(Color.Parse("#FF9F0A")) : Brushes.White;
        var tempo = FlowLab.Bpm(track) is { } beats ? Ui.Row(4, far ? Ui.Icon("exclamationmark.circle.fill", 15, ink) : null, Ui.Text(L.F("%lld BPM", (int)Math.Round(beats)), Style.Subheadline, ink, FontWeight.Medium)) : null;
        var length = track.Duration is { } seconds ? Ui.Text(Ui.Clock(seconds), Style.Subheadline, Dim) : null;
        tempo?.At(Avalonia.Layout.HorizontalAlignment.Right);
        length?.At(Avalonia.Layout.HorizontalAlignment.Right);
        into.Children.Clear();
        into.Children.Add(Ui.Row(14, new ArtworkView(track.Artwork) { CornerRadius = 6 }.Frame(52, 52),
            Ui.Column(3, Ui.Text(track.DisplayTitle, Style.Title3, Brushes.White, FontWeight.Medium), Ui.Text(track.ArtistLine, Style.Subheadline, Dim)).Grow(), Ui.Column(4, tempo, length)));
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

    private FlowVersion? _tapped;

    private static Press Pill(string icon, string text, bool on, Action tapped) => new Press
    {
        Shrink = 0.96, Height = 46, IsEnabled = on, OnTap = tapped,
        Child = Ui.Rounded(Ui.Row(7, Ui.Icon(icon, 16, Brushes.White), new Fit { Child = Ui.Text(text, Style.Subheadline, Brushes.White, FontWeight.Medium) }.Grow()).Center(), Look.White(0.1), 14, new Thickness(10, 0)),
    }.Named(text);

    /// <summary>Hearing it once more, and the other ways there are for these songs.</summary>
    private void Again()
    {
        _again.Children.Clear();
        if (_work.Plan is null) return;
        var play = FlowLab.CanPreview ? Pill("play.fill", L.T("Play Again"), true, () => { Haptics.Selection(); _restart.Stop(); Preview(); }) : null;
        if (_work.Version == FlowVersion.Classic)
        {
            if (play is not null) _again.Children.Add(play);
            return;
        }
        var count = _work.Variants.Count;
        var other = Pill("shuffle", L.T("Another Variant"), count > 1, () => { Haptics.Selection(); _work.NextVariant(); });
        // Beside each other, or with large text on a small phone below each other.
        var wide = new[] { L.T("Play Again"), L.T("Another Variant") }.Max(w => Scrubber.WidthOf(w, Ui.SizeOf(Style.Subheadline))) + 43;
        var row = new Avalonia.Controls.Primitives.UniformGrid { Columns = wide > ((Bounds.Width > 0 ? Bounds.Width : Shell.Current?.Bounds.Width ?? 360) - 46) / 2 ? 1 : 2, ColumnSpacing = 10, RowSpacing = 10 };
        if (play is not null) row.Children.Add(play);
        row.Children.Add(other);
        _again.Children.Add(Ui.Column(9, row, Ui.Text(count > 1 ? L.F("Variant %lld of %lld", _work.Variant + 1, count) : L.T("Flow found no other way that suits these songs."), Style.Footnote, Dim, lines: 2).Centered()));
    }

    /// <summary>The way it goes, in words.</summary>
    private void About()
    {
        _about.Children.Clear();
        _curves.IsVisible = _work.Plan is { Style: not TransitionStyle.Cut };
        _curves.Again();
        if (_work.Plan is not { } plan) return;
        var way = _work.Choice.Mix is not null ? L.T("Custom") : FlowText.Way(plan);
        _about.Children.Add(Ui.Column(4,
            Ui.Row(12, Ui.Text(way, Style.Title3, Brushes.White, FontWeight.SemiBold, lines: 2).Grow(), plan.Style == TransitionStyle.Cut ? null : Ui.Text(FlowText.Seconds(_work.Heard), Style.Body, Dim)),
            Ui.Text(_work.Choice.Mix is not null ? L.T("Your own mix of volume, EQ, filter and effect.") : FlowText.WayDetail(plan), Style.Subheadline, Dim, lines: 5)));
    }

    /// <summary>What spoke for it, for whoever wants to know.</summary>
    private void Why()
    {
        _why.Children.Clear();
        var reasons = _work.Reasons;
        if (reasons.Count == 0) return;
        var column = Ui.Column(0, new Press
        {
            Shrink = 1, Dim = 0.6, Height = 46, IsChecked = _whyOpen, OnTap = () => { Haptics.Selection(); _whyOpen = !_whyOpen; Why(); },
            Child = Ui.Row(8, Ui.Text(L.T("Why This Transition"), Style.Subheadline, Brushes.White, FontWeight.Medium).Grow(), Ui.Icon(_whyOpen ? "chevron.up" : "chevron.down", 14, Dim)),
        }.Named(L.T("Why This Transition")));
        if (_whyOpen)
            foreach (var reason in reasons)
                column.Children.Add(Ui.Row(10, new Border { Width = 4, Height = 4, CornerRadius = new CornerRadius(2), Background = Look.White(0.4) }.At(Avalonia.Layout.HorizontalAlignment.Left, Avalonia.Layout.VerticalAlignment.Top).Pad(0, 8 * Ui.TextScale, 0, 0), Ui.Text(FlowText.Reason(reason), Style.Subheadline, Dim, lines: 4).Grow()).Pad(2, 0, 0, 10));
        _why.Children.Add(column);
    }

    /// <summary>For the screenshots.</summary>
    internal void ShowWhy() { _whyOpen = true; Why(); }
    internal void ScrollTo(double y) => _scroll.Offset = new Vector(0, y);
    internal void ShowLines()
    {
        UpdateLayout();
        ScrollTo((_about.TranslatePoint(default, (Visual)_scroll.Content!)?.Y ?? 0) - 12);
    }

    private void Presets()
    {
        var offset = _chips?.Offset ?? default;
        var row = Ui.Row(10).PadX(18);
        static Control Chip(string? icon, string text, bool picked, Action? tapped) => new Press
        {
            Shrink = 0.96, Height = 48, OnTap = tapped,
            Child = Ui.Rounded(Ui.Row(7, icon is null ? null : Ui.Icon(icon, 17, picked ? Brushes.Black : Brushes.White), Ui.Text(text, Style.Body, picked ? Brushes.Black : Brushes.White, FontWeight.Medium)).Center(),
                picked ? Brushes.White : Look.White(0.1), 12, new Thickness(18, 0)),
        }.Named(text);
        var choice = _work.Choice;
        if (choice.Mix is not null) row.Children.Add(Chip("slider.horizontal.3", L.T("Custom"), true, null));
        foreach (var style in TransitionStyles.All)
        {
            var picked = choice.Style == style && choice.Mix is null;
            row.Children.Add(Chip(style == TransitionStyle.Auto || picked ? FlowText.Symbol(style) : null, FlowText.Title(style), picked, () => { Haptics.Selection(); _work.Pick(style); }));
        }
        _chips = new ScrollViewer { Content = row, Height = 48, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Offset = offset };
        static Control Rule() => new Border { Height = 1, Background = Look.White(0.12), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center }.Grow();
        _presets.Children.Clear();
        _presets.Children.Add(Ui.Column(12, Ui.Row(12, Rule(), Ui.Text(L.T("Presets"), Style.Subheadline, Dim), Rule()).PadX(18), _chips,
            Ui.Text(choice.Mix is not null ? L.T("Your own mix of volume, EQ, filter and effect.")
                : FlowText.Detail(choice.Style), Style.Footnote, Dim, lines: 6).PadX(18)));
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
        _failed.IsVisible = false;
        (_toHear, _heard) = (false, plan);
        var playing = FlowLab.PreviewAsync(plan, _work.Choice.Fitted(_work.Edges), _work.A, _work.B, TransitionDeck.Around(plan));
        _clock.Start();
        PlayButton();
        var plays = await playing;
        _work.LinksAreNew();
        if (plays) return;
        _failed.IsVisible = true;
        Follow();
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

    // MARK: One page

    /// <summary>A part of the transition and the ways to do it, the one in use checked.</summary>
    private sealed class Card : Border
    {
        private readonly TransitionWork _work;
        private readonly TransitionPart _part;
        private readonly IBrush _color;
        private readonly List<(Control Check, Func<TransitionMix, bool> Is)> _ways = [];
        private readonly Panel _button = new(), _length = new();
        private readonly Border _edge = new() { CornerRadius = new CornerRadius(22), BorderThickness = new Thickness(1.5), IsHitTestVisible = false, IsVisible = false };
        private readonly TextBlock _hint, _locked;
        private readonly Control? _custom;
        private readonly ScrollViewer? _list;
        private readonly TextBlock _tempo = Ui.Text("", Style.Subheadline, Dim, lines: 2), _picks = Ui.Text(L.T("Flow picks how many beats each transition takes, to fit the two songs."), Style.Footnote, Dim, lines: 3);

        public Card(TransitionWork work, TransitionPart part)
        {
            (_work, _part) = (work, part);
            (Background, CornerRadius, Height, ClipToBounds) = (Look.White(0.075), new CornerRadius(22), 440, true);
            _color = part == TransitionPart.Timing ? Brushes.White : Look.Solid(TransitionDeck.ColorOf(part));
            _edge.BorderBrush = part == TransitionPart.Timing ? null : Look.Solid(TransitionDeck.ColorOf(part).Fade(0.6));
            var title = L.T(part switch { TransitionPart.Volume => "Volume", TransitionPart.EQ => "EQ", TransitionPart.Filter => "Filter", TransitionPart.Effect => "Effect", _ => "Timing" });
            var top = Ui.Column(0, Ui.Row(12, new Border { Width = 5, Height = 26, CornerRadius = new CornerRadius(2), Background = _color }, Ui.Text(title, Style.Title3, Brushes.White, FontWeight.Bold), Ui.Spacer(), _button).Frame(height: 63).PadX(18),
                new Border { Height = 1, Background = Look.White(0.1) });
            _hint = Ui.Text(L.T("Drag the points in the box: the upper line is this song, the lower one the next. Tap the box to add a point, tap a point to remove it."), Style.Footnote, Dim, lines: 6).Pad(18, 12, 18, 4);
            _locked = Ui.Text(L.T("A cut has no overlap to shape."), Style.Footnote, Dim, lines: 2).Pad(18);
            if (part == TransitionPart.Timing)
            {
                Child = Ui.Column(0, top, Timing().PadX(18));
                return;
            }
            var rows = new Stack();
            rows.Children.Add(_custom = Way(L.T("Custom"), null, _ => true));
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
            _list = new ScrollViewer { Content = rows.Pad(0, 4, 0, 4), HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden };
            Child = Ui.Layers(Ui.Column(0, top, _hint, _locked, _list.Grow()), _edge);
        }

        /// <summary>One line; without <paramref name="set"/> the curves drawn by hand.</summary>
        private RowPress Way(string text, Func<TransitionMix, TransitionMix>? set, Func<TransitionMix, bool> isPicked)
        {
            var check = Ui.Icon("checkmark", 18, Look.AccentOnDark);
            if (set is not null) _ways.Add((check, isPicked));
            return new RowPress
            {
                Height = 58, Child = Ui.Row(12, Ui.Text(text, Style.Body, Brushes.White, lines: 2).Grow(), check).PadX(18),
                OnTap = () =>
                {
                    Haptics.Selection();
                    if (set is not null) _work.SetMix(set);
                    else _work.Customize(_part);
                },
            }.Named(text);
        }

        private Stack Timing()
        {
            static Control Detail(IBrush color, string title, Control value) => Ui.Column(0,
                Ui.Row(12, new Border { Width = 4, Height = 22, CornerRadius = new CornerRadius(2), Background = color }, Ui.Text(title, Style.Body, Brushes.White), value.Grow()).Frame(height: 47),
                new Border { Height = 1, Background = Look.White(0.07) });
            return Ui.Column(0, Detail(Brushes.White, L.T("Length"), _length), Detail(Look.AccentOnDark, L.T("Tempo"), _tempo),
                Ui.Text(L.T("Drag a song sideways to move it, the right edge of the box to change how long they play together."), Style.Footnote, Dim, lines: 4).Pad(0, 14, 0, 0), _picks.Pad(0, 8, 0, 0));
        }

        public void Write()
        {
            var choice = _work.Choice;
            if (_part == TransitionPart.Timing)
            {
                var cut = choice.Style == TransitionStyle.Cut;
                var press = new Press { Shrink = 1, Dim = 0.6, IsEnabled = !cut, DisabledOpacity = 0.6, Child = Ui.Row(6, Ui.Text(_work.LengthLine(), Style.Body, Dim), Ui.Icon("chevron.down", 13, Dim)) };
                press.OnTap = () => Menus.Show(press, TransitionSteps.Lengths(_work), dark: true);
                _length.Children.Clear();
                _length.Children.Add(press.Named(L.T("Length")));
                press.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right;
                _tempo.Text = _work.TempoLine();
                _tempo.TextAlignment = TextAlignment.Right;
                _picks.IsVisible = choice.IsAutomaticLength && !cut;
                return;
            }
            var (mix, locked, editing) = (_work.Mix, _work.IsLocked, _work.Editing == _part);
            var custom = TransitionWork.Curves(mix, _part) is not null;
            _custom!.IsVisible = custom;
            _hint.IsVisible = _edge.IsVisible = editing;
            _locked.IsVisible = locked;
            _list!.IsVisible = !locked;
            foreach (var (check, isPicked) in _ways) check.IsVisible = !custom && isPicked(mix);
            _button.Children.Clear();
            if (_part == TransitionPart.Effect || locked || _work.Plan is null) return;
            var word = L.T(editing ? "Done" : "Customize");
            _button.Children.Add(new Press
            {
                Shrink = 1, Dim = 0.6, Height = 44, Child = Ui.Text(word, Style.Body, Look.AccentOnDark, FontWeight.SemiBold).Center(),
                OnTap = () => { Haptics.Selection(); if (editing) _work.StopDrawing(); else _work.Customize(_part); },
            }.Named(word));
        }
    }
}
