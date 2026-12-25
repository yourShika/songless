using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using OpenMusic.Core;

namespace Songless.Mobile.PlayerViews;

/// <summary>Under the deck: for how many beats the songs play together, to the beat, and where each one goes, by bars down to
/// 10 ms; and how their tempos go together. Built once, then only written.</summary>
internal sealed class TransitionSteps : Border
{
    private static readonly IBrush Dim = Look.White(0.6);

    private readonly TransitionWork _work;
    private readonly TextBlock _beats = Ui.Text("", Style.Body, Brushes.White, FontWeight.Medium), _seconds = Ui.Text("", Style.Caption, Dim);
    private readonly Press _length, _shorter, _longer;
    private readonly Line _ending, _next;
    private readonly TextBlock _tempo = Ui.Text("", Style.Subheadline, Dim, lines: 2);
    private readonly Segments _picker;
    private readonly double _widest;
    private PlaceStep _step = PlaceStep.Beat;

    public TransitionSteps(TransitionWork work)
    {
        _work = work;
        (Background, CornerRadius, Padding) = (Look.White(0.075), new CornerRadius(22), new Thickness(16, 6));

        _length = new Press
        {
            Shrink = 1, Dim = 0.6, Height = Math.Max(44, 40 * Ui.TextScale), DisabledOpacity = 0.6,
            Child = Ui.Row(7, Ui.Column(0, new Fit { Child = _beats }.Center(), new Fit { Child = _seconds }.Center()).Center().Grow(), Ui.Icon("chevron.down", 12, Dim)).PadX(8),
        };
        _length.OnTap = () => Menus.Show(_length, Lengths(_work), dark: true);
        // As wide as its longest text: minus and plus stay where they are.
        _widest = new[] { L.F("%lld beats", 64), Under(true, 88.8) }.Zip([Style.Body, Style.Caption], (text, style) => Scrubber.WidthOf(text, Ui.SizeOf(style))).Max() + 12 + 7 + 16 + 4;
        (_shorter, _longer) = (Button("minus", L.T("Shorter"), () => By(-1)), Button("plus", L.T("Longer"), () => By(1)));

        PlaceStep[] steps = [PlaceStep.Bar, PlaceStep.Beat, PlaceStep.Quarter, PlaceStep.Fine];
        _picker = new Segments(["4", "1", "¼", "10 ms"], 1, i => _step = steps[i], dark: true, height: 44,
            spoken: [L.F("%lld beats", 4), L.F("%lld beats", 1), L.T("¼ beat"), "10 ms"]);
        (_ending, _next) = (new Line(this, true), new Line(this, false));
        static Border Rule() => new() { Height = 1, Background = Look.White(0.08) };
        Child = Ui.Column(0, new Beside { Halves = true, Children = { Row(L.T("Length"), Ui.Row(4, _shorter, _length, _longer)), Row(L.T("Step in beats"), _picker) } },
            Rule(), new Beside { Halves = true, Children = { _ending.View, _next.View } }, Rule(), Row(L.T("Tempo"), _tempo));
    }

    /// <summary>On a small phone, or beside the songs on one held sideways, what fits.</summary>
    protected override Size MeasureOverride(Size available)
    {
        var wide = Beside.Each(available.Width - Padding.Left - Padding.Right);
        _length.Width = Math.Min(Math.Min(_widest, 200), wide - 2 * (48 + 4));
        _picker.Width = Math.Min(216 + 60 * (Ui.TextScale - 1), wide);
        return base.MeasureOverride(available);
    }

    private static Beside Row(string title, Control control) => new() { Children = { Ui.Text(title, Style.Body, Brushes.White, lines: 2), control } };

    private static Press Button(string icon, string name, Action tapped) => new Press
    {
        Shrink = 0.92, Width = 48, Height = 44, DisabledOpacity = 0.35, OnTap = tapped, Child = Ui.Rounded(Ui.Icon(icon, 17, Brushes.White).Center(), Look.White(0.1), 14),
    }.Named(name);

    private void By(int beats)
    {
        if (_work.Plan is not { } plan) return;
        Haptics.Selection();
        _work.Take(plan.Beats + beats);
    }

    private static string Under(bool automatic, double seconds) =>
        (automatic ? L.T("Automatic") + " · " : "") + L.F("%@ s", seconds.ToString("0.0", L.Culture));

    /// <summary>The lengths of the menu. Any other one is a few steps from one of them.</summary>
    public static readonly int[] Options = [TransitionChoice.AutomaticBeats, 4, 8, 12, 16, 20, 24, 28, 32];

    /// <summary>Those that don't fit where the songs are now can be read, not picked.</summary>
    public static IReadOnlyList<MenuLine> Lengths(TransitionWork work)
    {
        var longest = work.Longest;
        return [.. Options.Select(beats => new MenuLine(work.LengthTitle(beats), null, () => work.Take(beats),
            Checked: beats == TransitionChoice.AutomaticBeats ? work.Choice.IsAutomaticLength : work.Choice.Beats == beats, IsOff: beats > longest))];
    }

    /// <summary>What is chosen now.</summary>
    public void Write()
    {
        var plan = _work.Plan;
        var cut = plan is null or { Style: TransitionStyle.Cut };
        _beats.Text = plan is null ? _work.LengthTitle(_work.Choice.Beats) : cut ? FlowText.Title(TransitionStyle.Cut)
            : _work.NoBeat ? L.F("%@ s", _work.Heard.ToString("0.0", L.Culture)) : L.F("%lld beats", plan.Beats);
        _seconds.Text = plan is null || cut ? "" : !_work.NoBeat ? Under(_work.Choice.IsAutomaticLength, _work.Heard) : _work.Choice.IsAutomaticLength ? L.T("Automatic") : "";
        _seconds.IsVisible = _seconds.Text.Length > 0;
        _length.Named($"{L.T("Length")}, {_work.LengthLine()}");
        _length.IsEnabled = !_work.IsLoading && _work.Choice.Style != TransitionStyle.Cut;
        _tempo.Text = plan is null ? "–" : _work.TempoLine();
        _shorter.IsEnabled = !cut && plan!.Beats > 1;
        _longer.IsEnabled = !cut && plan!.Beats < _work.Longest;
        Places();
    }

    /// <summary>Only where the songs are.</summary>
    public void Places()
    {
        _ending.Write();
        _next.Write();
    }

    /// <summary>One song: where the transition is in it, and one step earlier or later.</summary>
    private sealed class Line
    {
        private readonly TransitionSteps _of;
        private readonly bool _first;
        private readonly TextBlock _time = Ui.Text("", Style.Body, Brushes.White, FontWeight.Medium);
        private readonly Press _earlier, _later;
        public Control View { get; }

        public Line(TransitionSteps of, bool first)
        {
            (_of, _first) = (of, first);
            var name = L.T(first ? "Ending song" : "Next song");
            _earlier = Button("chevron.left", $"{name}, {L.T("Earlier")}", () => Go(-1));
            _later = Button("chevron.right", $"{name}, {L.T("Later")}", () => Go(1));
            View = Ui.Row(8, Ui.Column(1, new Fit { Child = Ui.Text(name, Style.Footnote, Dim) }, new Fit { Child = _time }).At(Avalonia.Layout.HorizontalAlignment.Stretch).Grow(), _earlier, _later).Pad(0, 7, 0, 7);
        }

        private void Go(int count)
        {
            Haptics.Selection();
            _of._work.Move(_first, count, _of._step);
        }

        public void Write()
        {
            var work = _of._work;
            _time.Text = work.Plan is null ? "–" : SongOverview.Clock(work.Place(_first));
            var range = work.Range(_first);
            _earlier.IsEnabled = range is { } r && work.Place(_first) > r.First + 0.0005;
            _later.IsEnabled = range is { } s && work.Place(_first) < s.Last - 0.0005;
        }
    }
}

/// <summary>Two things beside each other where there is room for both, else one below the other: a name and what is set for it
/// (that at the right edge), or two halves.</summary>
internal sealed class Beside : Panel
{
    /// <summary>Two of the same width, on a wide screen.</summary>
    public bool Halves { get; init; }
    private const double Gap = 12, Wide = 620, Between = 28, Least = 58;
    private bool _stacked;

    /// <summary>How wide one half is.</summary>
    public static double Each(double wide) => wide < Wide ? wide : (wide - Between) / 2;

    protected override Size MeasureOverride(Size available)
    {
        var (a, b, wide) = (Children[0], Children[1], available.Width);
        if (Halves)
        {
            _stacked = wide < Wide;
            var each = new Size(Each(wide), double.PositiveInfinity);
            a.Measure(each);
            b.Measure(each);
            return new Size(wide, _stacked ? a.DesiredSize.Height + b.DesiredSize.Height : Math.Max(a.DesiredSize.Height, b.DesiredSize.Height));
        }
        b.Measure(new Size(wide, double.PositiveInfinity));
        a.Measure(Size.Infinity);
        _stacked = a.DesiredSize.Width + Gap + b.DesiredSize.Width > wide;
        a.Measure(new Size(wide, double.PositiveInfinity));
        return new Size(wide, _stacked ? a.DesiredSize.Height + b.DesiredSize.Height + 22 : Math.Max(Least, Math.Max(a.DesiredSize.Height, b.DesiredSize.Height)));
    }

    protected override Size ArrangeOverride(Size final)
    {
        var (a, b) = (Children[0], Children[1]);
        if (Halves)
        {
            var half = (final.Width - Between) / 2;
            a.Arrange(_stacked ? new Rect(0, 0, final.Width, a.DesiredSize.Height) : new Rect(0, 0, half, final.Height));
            b.Arrange(_stacked ? new Rect(0, a.DesiredSize.Height, final.Width, b.DesiredSize.Height) : new Rect(half + Between, 0, half, final.Height));
            return final;
        }
        var wide = Math.Min(final.Width, b.DesiredSize.Width);
        if (_stacked)
        {
            a.Arrange(new Rect(0, 8, final.Width, a.DesiredSize.Height));
            b.Arrange(new Rect(0, 14 + a.DesiredSize.Height, wide, b.DesiredSize.Height));
            return final;
        }
        a.Arrange(new Rect(0, (final.Height - a.DesiredSize.Height) / 2, final.Width - wide - Gap, a.DesiredSize.Height));
        b.Arrange(new Rect(final.Width - wide, (final.Height - b.DesiredSize.Height) / 2, wide, b.DesiredSize.Height));
        return final;
    }
}
