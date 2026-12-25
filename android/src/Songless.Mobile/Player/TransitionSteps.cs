using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using OpenMusic.Core;

namespace Songless.Mobile.PlayerViews;

/// <summary>The Position tab's table: for how many beats the songs play together, to the beat, and where each one goes, by bars down
/// to 10 ms; and how their tempos go together. Built once, then only written.</summary>
internal sealed class TransitionSteps : Panel
{
    private readonly TransitionWork _work;
    private readonly EditorLine _head;
    private readonly EditorRow _length, _tempo;
    private readonly Press _shorter, _longer, _slower, _faster;
    private readonly Place _ending, _next;
    private PlaceStep _step = PlaceStep.Beat;

    public TransitionSteps(TransitionWork work)
    {
        _work = work;
        PlaceStep[] steps = [PlaceStep.Bar, PlaceStep.Beat, PlaceStep.Quarter, PlaceStep.Fine];
        _head = new EditorLine(Ui.Text(L.T("Step in beats"), Style.Subheadline, EditorGrid.Dim), new Segments(["4", "1", "¼", "10 ms"], 1, i => _step = steps[i], dark: true,
            spoken: [L.F("%lld beats", 4), L.F("%lld beats", 1), L.T("¼ beat"), "10 ms"], calm: true, hugs: true));
        (_shorter, _longer) = (EditorGrid.Step("minus", L.T("Shorter"), () => By(-1)), EditorGrid.Step("plus", L.T("Longer"), () => By(1)));
        _length = new EditorRow(L.T("Length"), _shorter, _longer, from => Menus.Show(from, Lengths(_work), dark: true)) { Longest = $"{L.T("Automatic")} · {L.F("%lld beats", 16)}" };
        (_ending, _next) = (new Place(this, true), new Place(this, false));
        (_slower, _faster) = (EditorGrid.Step("minus", $"{L.T("Tempo")}, {L.T("Slower")}", () => Tempo(false)), EditorGrid.Step("plus", $"{L.T("Tempo")}, {L.T("Faster")}", () => Tempo(true)));
        _tempo = new EditorRow(L.T("Tempo"), _slower, _faster, from => Menus.Show(from, Tempos(_work), dark: true), new TempoRange(_work)) { Longest = $"{L.T("Automatic")} · {L.F("%@ BPM", "188")}" };
        Children.AddRange([_head, _length, _ending.Row, _next.Row, _tempo]);
    }

    protected override Size MeasureOverride(Size available)
    {
        var rows = Children.OfType<EditorRow>().Where(r => r.IsVisible).ToList();
        // (one for all: the values stay below each other)
        var tall = rows.Any(r => r.Least > available.Width);
        foreach (var row in rows) row.IsTall = tall;
        double high = 0;
        foreach (var view in Children.Where(c => c.IsVisible))
        {
            view.Measure(new Size(available.Width, double.PositiveInfinity));
            high += (high > 0 ? EditorGrid.Row : 0) + view.DesiredSize.Height;
        }
        return new Size(available.Width, high);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var y = 0.0;
        foreach (var view in Children.Where(c => c.IsVisible))
        {
            view.Arrange(new Rect(0, y, final.Width, view.DesiredSize.Height));
            y += view.DesiredSize.Height + EditorGrid.Row;
        }
        return final;
    }

    private bool By(int beats)
    {
        if (_work.Plan is not { } plan) return false;
        _work.Take(plan.Beats + beats);
        return true;
    }

    /// <summary>Held, it stops where the beats meet and at the song's own tempo: from there on with a new press.</summary>
    private bool Tempo(bool up) => !_work.StepTempo(up);

    public static IReadOnlyList<MenuLine> Tempos(TransitionWork work) =>
        [.. work.TempoChoices.Select(line => new MenuLine(line.Title, null, () => work.Take(line.Pick), Checked: line.IsChecked, IsOff: line.IsOff))];

    /// <summary>The lengths of the menu. Any other one is a few steps from one of them.</summary>
    public static readonly int[] Options = [TransitionChoice.AutomaticBeats, 4, 8, 12, 16, 20, 24, 28, 32];

    /// <summary>Those that don't fit where the songs are now can be read, not picked.</summary>
    public static IReadOnlyList<MenuLine> Lengths(TransitionWork work)
    {
        var longest = work.Longest;
        return [.. Options.Select(beats => new MenuLine(work.LengthTitle(beats), null, () => work.Take(beats),
            Checked: beats == TransitionChoice.AutomaticBeats ? work.Choice.IsAutomaticLength : work.Choice.Beats == beats, IsOff: beats > longest))];
    }

    /// <summary>What is chosen now. Without a plan the songs' place says why, and only a length can be picked.</summary>
    public void Write()
    {
        var plan = _work.Plan;
        var cut = plan is null or { Style: TransitionStyle.Cut };
        IsVisible = !_work.IsLoading;
        foreach (var view in Children) view.IsVisible = plan is not null || view == _length;
        // (its seconds stand in the box)
        var beats = plan is null ? _work.LengthTitle(_work.Choice.Beats) : _work.NoBeat ? L.F("%@ s", _work.Heard.ToString("0.0", L.Culture)) : L.F("%lld beats", plan.Beats);
        _length.Value = cut && plan is not null ? L.T("Automatic") : _work.Choice.IsAutomaticLength && plan is not null ? $"{L.T("Automatic")} · {beats}" : beats;
        _length.Opens!.Named($"{L.T("Length")}, {_work.LengthLine()}");
        _length.Opens!.IsEnabled = _work.Choice.Style != TransitionStyle.Cut;
        _shorter.IsEnabled = !cut && plan!.Beats > 1;
        _longer.IsEnabled = !cut && plan!.Beats < _work.Longest;
        var tempo = _work.Tempo;
        _tempo.Value = tempo.Mode == TempoMode.Automatic ? $"{L.T("Automatic")} · {_work.TempoText}" : _work.TempoText;
        _tempo.Opens!.Named($"{L.T("Tempo")}, {_work.TempoSpoken}");
        (_tempo.Opens!.IsEnabled, _slower.IsEnabled, _faster.IsEnabled) = (tempo.CanChange, tempo.CanLower, tempo.CanRaise);
        Places();
    }

    /// <summary>Only where the songs are.</summary>
    public void Places()
    {
        _ending.Write();
        _next.Write();
    }

    private sealed class TempoRange(TransitionWork work) : IStepRange
    {
        public bool CanChange => work.Tempo.CanChange;
        public (double Least, double Most) Ends => work.TempoEnds;
        public double Value { get => work.Tempo.Value; set => work.SetTempo(value); }
    }

    /// <summary>One song: where the transition is in it, and one step earlier or later.</summary>
    private sealed class Place
    {
        private readonly TransitionSteps _of;
        private readonly bool _first;
        private readonly Press _earlier, _later;
        public EditorRow Row { get; }

        public Place(TransitionSteps of, bool first)
        {
            (_of, _first) = (of, first);
            var name = L.T(first ? "Ending song" : "Next song");
            _earlier = EditorGrid.Step("minus", $"{name}, {L.T("Earlier")}", () => Go(-1));
            _later = EditorGrid.Step("plus", $"{name}, {L.T("Later")}", () => Go(1));
            Row = new EditorRow(name, _earlier, _later) { Longest = "88:88.88" };
        }

        private bool Go(int count)
        {
            _of._work.Move(_first, count, _of._step);
            return true;
        }

        public void Write()
        {
            var work = _of._work;
            Row.Value = work.Plan is null ? "" : SongOverview.Clock(work.Place(_first));
            Row.Waits = work.IsMeasuringAt(_first);
            var range = work.Range(_first);
            _earlier.IsEnabled = range is { } r && work.Place(_first) > r.First + 0.0005;
            _later.IsEnabled = range is { } s && work.Place(_first) < s.Last - 0.0005;
        }
    }
}
