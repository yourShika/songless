using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Threading;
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
    private readonly Panel _stage = new() { Height = TransitionDeck.Tall };
    private readonly Panel _play = new(), _save = new(), _headA = new(), _headB = new(), _presets = new();
    private readonly TextBlock _failed = Ui.Text(L.T("Couldn't load the songs for the preview."), Style.Caption, Look.Red, lines: 2).Centered();
    private readonly ScrollViewer _scroll, _pager;
    private readonly List<Card> _cards = [];
    private readonly List<Border> _dots = [];
    private readonly DispatcherTimer _clock, _restart;
    private readonly Motion _turn;
    private ScrollViewer? _chips;
    private bool _wasStarting;

    public TransitionEditor(Track a, Track b)
    {
        _work = new TransitionWork(a, b);
        Background = Look.Solid(Color.FromRgb(18, 18, 18));
        _deck = new TransitionDeck(_work);
        _failed.IsVisible = false;

        var more = Round("ellipsis", 20, L.T("More"), from => Menus.Show(from, Lines(), dark: true));
        var bar = Ui.Row(12, Round("xmark", 18, L.T("Cancel"), _ => Sheet.CloseFrom(this)), Ui.Spacer(), _play, more, _save).Pad(18, 20, 18, 6);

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
            dots.Children.Add(new Press { Shrink = 1, Width = 17, Height = 24, Child = dot.Center(), OnTap = () => Turn(page) });
        }

        _scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            Content = Ui.Column(0, _headA.Pad(18, 8, 18, 0), _stage.Pad(0, 14, 0, 14), _headB.PadX(18), _failed.Pad(18, 8, 18, 0),
                _presets.Pad(0, 26, 0, 0), _pager.Pad(0, 22, 0, 0), dots.Center().Pad(0, 8, 0, 30 + (Shell.Current?.Safe.Bottom ?? 0))),
        };
        Children.Add(Ui.Column(0, bar, _scroll.Grow()));

        _clock = new DispatcherTimer(TimeSpan.FromMilliseconds(33), DispatcherPriority.Render, (_, _) => Follow());
        _clock.Stop();
        _restart = new DispatcherTimer(TimeSpan.FromMilliseconds(350), DispatcherPriority.Normal, (_, _) => { _restart!.Stop(); if (FlowLab.IsPreviewing) Preview(); });
        _restart.Stop();
        Write(false);
    }

    private const double Between = 10;

    internal TransitionWork Work => _work;

    private IReadOnlyList<MenuLine> Lines()
    {
        var lines = new List<MenuLine> { new(L.T("Reset Positions"), "arrow.uturn.backward", () => _work.Set(_work.Choice with { OutShift = 0, InShift = 0 })) };
        if (_work.HasOwn) lines.Add(new(L.T("Back to Automatic"), "wand.and.stars", () => { _work.Forget(); Sheet.CloseFrom(this); }, Destructive: true));
        return lines;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _work.Changed += Write;
        if (_work.IsLoading) _ = _work.LoadAsync();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _work.Changed -= Write;
        _clock.Stop();
        _restart.Stop();
        FlowLab.Stop();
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
        Head(_headA, _work.A);
        Head(_headB, _work.B);
        Presets();
        Saving();
        foreach (var card in _cards) card.Write();
        Dots();
        PlayButton();
        if (!transition || !FlowLab.IsPreviewing) return;
        // A changed transition plays again from its start, once the change has settled.
        _restart.Stop();
        _restart.Start();
    }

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
                : choice.Style == TransitionStyle.Auto && _work.Plan?.Recipe is { } recipe ? $"{FlowText.Detail(choice.Style)}\n{L.F("Here: %@", FlowText.Detail(recipe))}" : FlowText.Detail(choice.Style), Style.Footnote, Dim, lines: 6).PadX(18)));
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
            if (!FlowLab.IsPreviewing) { Preview(); return; }
            FlowLab.Stop();
            Follow();
        }, on ? Brushes.Black : Brushes.White, on ? Look.AccentOnDark : null);
        if (starting && button.Child is Border round) round.Child = new Spinner { Foreground = Brushes.Black }.Frame(20, 20).Center();
        _play.Children.Add(button);
    }

    private async void Preview()
    {
        if (_work.Plan is not { } plan) return;
        _failed.IsVisible = false;
        var playing = FlowLab.PreviewAsync(plan, _work.A, _work.B, TransitionDeck.Around(plan));
        _clock.Start();
        PlayButton();
        if (await playing) return;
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
        _deck.Heard(FlowLab.Position);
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
                press.OnTap = () => Menus.Show(press, [.. TransitionChoice.LengthOptions.Select(beats => new MenuLine(_work.LengthTitle(beats), null, () => _work.Set(_work.Choice with { Beats = beats }),
                    Checked: beats == TransitionChoice.AutomaticBeats ? _work.Choice.IsAutomaticLength : _work.Choice.Beats == beats))], dark: true);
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
