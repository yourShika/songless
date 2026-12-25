using System.Globalization;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using OpenMusic.App.Services;
using OpenMusic.Core;
using VirtualKey = Windows.System.VirtualKey;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Controls;

/// <summary>
/// The tab Position, for both Flows: a strip of each whole song, and under them one table of where the transition leaves the one
/// song and comes into the other, how long it is and how fast the next song plays (TransitionEditor.Tempo.cs), with a value and
/// - and + in every row. Any place can be chosen. The beat around it is measured when it isn't known yet, from the stream there
/// is; until then, and where there is none, it goes by time. What the changes do to the choice is <see cref="TransitionEdits"/>'.
/// </summary>
public sealed partial class TransitionEditor
{
    private readonly SongOverview _overviewA = new(ColorsA);
    private readonly SongOverview _overviewB = new(ColorsB);
    /// <summary>The box's right edge for the keyboard and screen readers; the pointer has the deck.</summary>
    private readonly PictureSlider _edge = new() { Width = 24, Height = 60 };
    private readonly Canvas _front = new() { IsHitTestVisible = false };

    private readonly RepeatButton _shorter = Nudge("\uE738", T("Shorter"), "TransitionShorter", T("Length"));
    private readonly RepeatButton _longer = Nudge("\uE710", T("Longer"), "TransitionLonger", T("Length"));
    private readonly RepeatButton _earlierA = Nudge("\uE738", T("Earlier"), "TransitionOutEarlier", T("Ending song")), _laterA = Nudge("\uE710", T("Later"), "TransitionOutLater", T("Ending song"));
    private readonly RepeatButton _earlierB = Nudge("\uE738", T("Earlier"), "TransitionInEarlier", T("Next song")), _laterB = Nudge("\uE710", T("Later"), "TransitionInLater", T("Next song"));
    /// <summary>The menus' arrows have a column of their own right of the values, also in the rows without one: the numbers end on one
    /// line (an arrow, the space on both its sides, the button's edge).</summary>
    private const double ArrowRoom = 8 + 12 + 8 + 1;
    private readonly TextBlock _lengthText = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly DropDownButton _length = new() { MinHeight = RowHeight, Padding = new Thickness(10, 0, 8, 0), HorizontalAlignment = HorizontalAlignment.Right };
    private readonly MenuFlyout _lengths = new();
    /// <summary>One table: the names, the values, and what changes them at the right edge.</summary>
    private readonly Grid _places = new() { RowSpacing = RowGap, ColumnSpacing = 8 };
    private readonly TextBlock _timeA = PlaceTime("TransitionOutTime"), _timeB = PlaceTime("TransitionInTime");
    private ChoiceRow<PlaceStep> _steps = null!;
    private PlaceStep _step = PlaceStep.Beat;
    /// <summary>The names' column, for the strips as for the table.</summary>
    private double _nameWidth;
    private double StripWidth => Math.Max(60, _deckWidth - _nameWidth);

    /// <summary>The choice with the places that count, and what is known around them, as last planned with.</summary>
    private TransitionChoice? _held;
    private (FlowPlace A, FlowPlace B)? _around;
    /// <summary>The most beats that fit there.</summary>
    private int _most = TransitionChoice.MostBeats;
    /// <summary>What was shown when a pointer took one of the songs: it goes along as it is until that is let go.</summary>
    private FlowPlan? _taken;
    /// <summary>Let go in the overview before the beat was known there: from here to the next bar, unless it was moved since.</summary>
    private readonly int?[] _toBar = new int?[2];

    private sealed class Asked(string audio, double start)
    {
        public string Audio { get; } = audio;
        public double Start { get; } = start;
        public CancellationTokenSource Cancel { get; } = new();
    }

    private readonly Asked?[] _asked = new Asked?[2];
    private DispatcherQueueTimer? _ask;
    /// <summary>Measured while a pointer held something.</summary>
    private bool _measuredMeanwhile;

    /// <summary>The beat of the ending song where it is left, and of the next one where it comes in.</summary>
    private BeatGrid? GridA => _held?.OutAt is null ? InfoA?.Tail : _around?.A.Info.Place;
    private BeatGrid? GridB => _held?.InAt is null ? InfoB?.Intro : _around?.B.Info.Place;

    /// <summary>A beat around a place is being measured, or is about to be.</summary>
    private bool Measuring => _ask is not null || _asked[0] is not null || _asked[1] is not null;
    private bool PointerDown => _drag is not null || _taken is not null || _overviewA.IsHeld || _overviewB.IsHeld;

    /// <summary>The plan shown knows the beats it goes by, or that there are none.</summary>
    private bool Sure => _taken is null && _around is { A.IsSettled: true, B.IsSettled: true };

    private bool IsMoved => _choice.HasPlace || _choice.HasTempo || _choice.Recipe is not null || _choice.OutShift != 0 || _choice.InShift != 0;

    private static TextBlock PlaceTime(string id)
    {
        var time = new TextBlock { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, ArrowRoom, 0) };
        AutomationProperties.SetAutomationId(time, id);
        return time;
    }

    // MARK: Layout

    private void BuildPlaces()
    {
        foreach (var (overview, leaving, name, id) in new[] { (_overviewA, true, T("Ending song"), "TransitionOverviewA"), (_overviewB, false, T("Next song"), "TransitionOverviewB") })
        {
            AutomationProperties.SetName(overview, name);
            AutomationProperties.SetAutomationId(overview, id);
            AutomationProperties.SetHelpText(overview, T("Tap the whole song to go to any place in it."));
            ToolTipService.SetToolTip(overview, T("Tap the whole song to go to any place in it."));
            overview.Dragged = at => Drag(leaving, at);
            overview.Released = moved => LetGo(leaving, moved);
            overview.State = () => PlaceOf(leaving) is { } at && RangeOf(leaving) is { } range
                ? (at, range.First / 1000.0, range.Last / 1000.0, Exact(at)) : (0, 0, 0, "");
            overview.Set = to => Place(leaving, TransitionPlaces.Ms(to));
            overview.Pressed = (key, shift, control) => Pressed(leaving, key, shift, control);
        }
        AutomationProperties.SetName(_edge, T("Length"));
        AutomationProperties.SetAutomationId(_edge, "TransitionLengthEdge");
        _edge.State = () => (_plan?.Beats ?? 0, 1, _most, LengthValue());
        _edge.Set = beats => SetLength((int)Math.Round(beats));
        _edge.Pressed = (key, _, _) =>
        {
            var by = key switch { VirtualKey.Left => -1, VirtualKey.Right => 1, VirtualKey.PageDown => -4, VirtualKey.PageUp => 4, _ => 0 };
            if (by != 0) LengthBy(by);
            return by != 0;
        };
        _front.Children.Add(_edge);

        _shorter.Click += (_, _) => LengthBy(-1);
        _longer.Click += (_, _) => LengthBy(1);
        AutomationProperties.SetAutomationId(_length, "TransitionLength");
        Plain(_length);
        _length.Content = _lengthText;
        _length.Flyout = _lengths;
        _lengths.Opening += (_, _) => FillLengths();
        foreach (var (button, leaving, by) in new[] { (_earlierA, true, -1), (_laterA, true, 1), (_earlierB, false, -1), (_laterB, false, 1) })
            button.Click += (_, _) =>
            {
                Step(leaving, _step, by);
                Says(leaving ? _timeA : _timeB, Exact(PlaceOf(leaving) ?? 0));
            };
        _steps = new ChoiceRow<PlaceStep>(
            [(PlaceStep.Bar, "4", "TransitionStep-bar"), (PlaceStep.Beat, "1", "TransitionStep-beat"), (PlaceStep.Quarter, "¼", "TransitionStep-quarter"), (PlaceStep.Fine, "10 ms", "TransitionStep-fine")],
            SetStep) { HorizontalAlignment = HorizontalAlignment.Right };
        AutomationProperties.SetName(_steps, T("Step in beats"));
        foreach (var (button, name) in _steps.Buttons.Zip([FlowText.Beats(4), FlowText.Beats(1), T("¼ beat"), "10 ms"]))
        {
            AutomationProperties.SetName(button, name);
            ToolTipService.SetToolTip(button, name);
            button.MinWidth = 40;
        }

        var names = new ColumnDefinition { Width = GridLength.Auto };
        foreach (var column in new[] { names, new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }, new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = GridLength.Auto } })
            _places.ColumnDefinitions.Add(column);
        var tempo = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { _tempoBox, _tempoMenu } };
        Row(T("Step in beats"), null, _steps);
        Row(T("Length"), _length, _shorter, _longer);
        Row(T("Ending song"), _timeA, _earlierA, _laterA);
        Row(T("Next song"), _timeB, _earlierB, _laterB);
        Row(T("Tempo"), tempo, _slower, _faster);

        var strips = new Grid();
        var captions = new ColumnDefinition { Width = GridLength.Auto };
        strips.ColumnDefinitions.Add(captions);
        strips.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        foreach (var (overview, name, row) in new[] { (_overviewA, T("Ending song"), 0), (_overviewB, T("Next song"), 1) })
        {
            strips.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var caption = Label(name);
            Grid.SetRow(caption, row);
            strips.Children.Add(caption);
        }
        var ground = new Border
        {
            Child = new StackPanel { Children = { _overviewA, _overviewB } }, CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(StageColor), RequestedTheme = ElementTheme.Dark,
        };
        Grid.SetColumn(ground, 1);
        Grid.SetRowSpan(ground, 2);
        strips.Children.Add(ground);
        _positionPanel.Children.Add(strips);
        _positionPanel.Children.Add(_places);
        _places.SizeChanged += (_, _) =>
        {
            var width = Math.Ceiling(names.ActualWidth) + 16;
            if (Math.Abs(width - _nameWidth) < 1) return;
            (_nameWidth, captions.Width) = (width, new GridLength(width));
            ShowPlaces();
        };

        void Row(string name, FrameworkElement? value, params FrameworkElement[] buttons)
        {
            var row = _places.RowDefinitions.Count;
            _places.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto, MinHeight = RowHeight });
            var label = Label(name);
            Put(label, 0);
            if (value is not null) Put(value, 1);
            if (buttons is [var one])
            {
                Put(one, 1);
                Grid.SetColumnSpan(one, 3);
                return;
            }
            for (var i = 0; i < buttons.Length; i++) Put(buttons[i], 2 + i);

            void Put(FrameworkElement part, int column)
            {
                Grid.SetRow(part, row);
                Grid.SetColumn(part, column);
                _places.Children.Add(part);
            }
        }
    }

    private static TextBlock Label(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center, Style = Ui.Style("OpenMusicSecondaryTextStyle"), TextWrapping = TextWrapping.NoWrap };

    /// <summary>- or + of a row (one kind for all of them); held, it repeats.</summary>
    /// <param name="row">What it changes, for its name.</param>
    private static RepeatButton Nudge(string glyph, string name, string id, string row)
    {
        var button = new RepeatButton { Content = new FontIcon { Glyph = glyph, FontSize = 12 }, Style = Ui.Style("NudgeButtonStyle") };
        AutomationProperties.SetName(button, $"{row}: {name}");
        AutomationProperties.SetAutomationId(button, id);
        ToolTipService.SetToolTip(button, name);
        return button;
    }

    /// <summary>A menu's button that is only its text until the pointer is on it.</summary>
    private static void Plain(DropDownButton button)
    {
        foreach (var key in new[] { "ButtonBackground", "ButtonBackgroundDisabled", "ButtonBorderBrush", "ButtonBorderBrushDisabled", "ButtonBorderBrushPointerOver", "ButtonBorderBrushPressed" })
            button.Resources[key] = new SolidColorBrush(Colors.Transparent);
    }

    // MARK: What is shown

    /// <summary>"1:23.45".</summary>
    private static string Exact(double seconds)
    {
        var hundredths = (long)Math.Round(seconds * 100, MidpointRounding.AwayFromZero);
        return $"{hundredths / 6000}:{(hundredths % 6000 / 100.0).ToString("00.00", CultureInfo.CurrentCulture)}";
    }

    private double? PlaceOf(bool leaving) => leaving ? _plan?.OutStart : _plan?.InStart;

    private (int First, int Last)? RangeOf(bool leaving) =>
        _songs is { } songs && (_taken ?? _plan) is { } plan ? _choice.Fitted(songs.Edges).Pinned(plan).Range(songs.Edges, leaving) : null;

    /// <summary>The songs' lines, the strips, the rows and what there is to say, as the plan has them now.</summary>
    private void ShowPlaces()
    {
        var known = _plan is not null && _songs is not null;
        _overviewA.IsEnabled = _overviewB.IsEnabled = known;
        _edge.Visibility = known && HasLength ? Visibility.Visible : Visibility.Collapsed;
        _steps.Show(_step);
        foreach (var button in new[] { _earlierA, _laterA, _earlierB, _laterB }) button.IsEnabled = known;
        ShowTempo();
        ShowSongs();
        ShowStatus();
        if (!known)
        {
            (_timeA.Text, _timeB.Text) = ("", "");
            _overviewA.Show(SongWaveform.Empty, 1, StripWidth, (0, 1), (0, 0), (0, 0), 0, "");
            _overviewB.Show(SongWaveform.Empty, 1, StripWidth, (0, 1), (0, 0), (0, 0), 0, "");
            ShowLength();
            return;
        }
        var (plan, songs) = (_plan!, _songs!);
        // What the deck shows beside the box, in each song's own time.
        var beside = _deckWidth / 2 / Scale;
        double pace = plan.Rate / RateA, middle = plan.Length / 2;
        var analyzer = S.FlowAnalyzer;
        _overviewA.Show(analyzer.WaveOf(songs.A.Audio), songs.A.Length ?? songs.End, StripWidth, (songs.Edges.StartA, songs.End),
            (plan.OutStart + middle - beside, plan.OutStart + middle + beside), (plan.OutStart, plan.OutEnd), plan.OutStart, ViewModels.Format.Time(plan.OutStart));
        var lengthB = songs.B.Length ?? plan.InStart + 60;
        _overviewB.Show(analyzer.WaveOf(songs.B.Audio), lengthB, StripWidth, (songs.Edges.StartB, songs.Edges.EndB ?? lengthB),
            (plan.InStart + (middle - beside) * pace, plan.InStart + (middle + beside) * pace), (plan.InStart, plan.InStart + plan.Length * pace), plan.InStart, ViewModels.Format.Time(plan.InStart));
        (_timeA.Text, _timeB.Text) = (Exact(plan.OutStart), Exact(plan.InStart));
        ShowLength();
    }

    /// <summary>A length as it is counted here: beats, or seconds where the songs just crossfade.</summary>
    private string LengthText(FlowPlan plan) => NoBeat
        ? F("{0} s", Heard(plan).ToString("0.0", CultureInfo.CurrentCulture))
        : FlowText.Beats(plan.Beats);

    /// <summary>"Automatic · 16 beats · 8.0 s", "14 beats · 6.9 s": what plays, also when less fits than was picked.</summary>
    private string LengthValue()
    {
        if (_plan is not { } plan || plan.Style == TransitionStyle.Cut) return T("Automatic");
        var text = NoBeat ? LengthText(plan) : $"{LengthText(plan)} · {F("{0} s", Heard(plan).ToString("0.0", CultureInfo.CurrentCulture))}";
        return _choice.IsAutomaticLength ? $"{T("Automatic")} · {text}" : text;
    }

    /// <summary>Another length would be heard (<see cref="TransitionEdits.TakesLength"/>).</summary>
    private bool TakesLength => (_held ?? _choice).TakesLength(InfoA?.Tail, FlowHost.EffectsAvailable);
    /// <summary>And there is one to go on from.</summary>
    private bool HasLength => _plan is { Style: not TransitionStyle.Cut } && TakesLength;

    private void ShowLength()
    {
        var cut = _choice.Style == TransitionStyle.Cut || _choice.Recipe == FlowRecipe.Cut;
        var length = _plan?.Beats ?? 0;
        _lengthText.Text = Narrow && _plan is { } narrow && !cut ? _choice.IsAutomaticLength ? $"{T("Automatic")} · {LengthText(narrow)}" : LengthText(narrow) : LengthValue();
        AutomationProperties.SetName(_length, $"{T("Length")}: {LengthValue()}");
        _length.IsEnabled = _plan is not null && TakesLength;
        _shorter.IsEnabled = HasLength && length > 1;
        _longer.IsEnabled = HasLength && length < _most;
        _edge.Moved();
    }

    private void FillLengths()
    {
        _lengths.Items.Clear();
        if (_plan is not { } plan || _songs is not { } songs) return;
        var beat = plan.Beat / RateA;
        // What Flow picks for these two songs, also while another length is picked.
        var picked = _choice.IsAutomaticLength ? plan : songs.Plan(_choice with { Beats = TransitionChoice.AutomaticBeats }, varied: false);
        foreach (var beats in (int[])[TransitionChoice.AutomaticBeats, 4, 8, 12, 16, 20, 24, 28, 32])
        {
            var auto = beats == TransitionChoice.AutomaticBeats;
            var seconds = F("{0} s", (beats * beat).ToString("0.0", CultureInfo.CurrentCulture));
            var item = new RadioMenuFlyoutItem
            {
                GroupName = "TransitionLengths",
                Text = auto ? picked is not { Style: not TransitionStyle.Cut } p ? T("Automatic") : $"{T("Automatic")} · {LengthText(p)}"
                    : NoBeat ? seconds : $"{FlowText.Beats(beats)} · {seconds}",
                IsChecked = auto ? _choice.IsAutomaticLength : beats == _choice.Beats,
                IsEnabled = auto || beats <= _most || beats == _choice.Beats,
            };
            AutomationProperties.SetAutomationId(item, "TransitionBeats-" + (auto ? "auto" : beats));
            item.Click += (_, _) => SetLength(beats);
            _lengths.Items.Add(item);
        }
    }

    // MARK: Changes

    private void SetLength(int beats)
    {
        _turns.PicksLength(beats);
        Change(_choice.Lengthened(_plan, beats == TransitionChoice.AutomaticBeats ? beats : Math.Clamp(beats, 1, _most)));
    }

    /// <summary>Counted from what plays: when less fits than was picked, minus is heard at once.</summary>
    private void LengthBy(int beats)
    {
        if (HasLength) SetLength(_plan!.Beats + beats);
        Says(_length, LengthValue());
    }

    private void SetStep(PlaceStep step)
    {
        _step = step;
        _steps.Show(step);
    }

    private void Step(bool leaving, PlaceStep step, int count)
    {
        if (_plan is not { } plan) return;
        var at = TransitionPlaces.Ms(leaving ? plan.OutStart : plan.InStart);
        Place(leaving, TransitionPlaces.Moved(at, leaving ? GridA : GridB, step, count, leaving ? RateA : RateB));
    }

    private bool Pressed(bool leaving, VirtualKey key, bool shift, bool control)
    {
        switch (key)
        {
            case VirtualKey.Left or VirtualKey.Right:
                Step(leaving, control ? PlaceStep.Fine : shift ? PlaceStep.Quarter : PlaceStep.Beat, key == VirtualKey.Left ? -1 : 1);
                return true;
            case VirtualKey.PageUp or VirtualKey.PageDown:
                Step(leaving, PlaceStep.Bar, key == VirtualKey.PageDown ? -1 : 1);
                return true;
            case VirtualKey.Home or VirtualKey.End:
                if (RangeOf(leaving) is { } range) Place(leaving, key == VirtualKey.Home ? range.First : range.Last);
                return true;
            default:
                return false;
        }
    }

    /// <summary>One song to a place in it (ms); the other one stays.</summary>
    /// <param name="shown">What was shown before it was taken.</param>
    private void Place(bool leaving, int at, FlowPlan? shown = null, bool toBar = false)
    {
        if (_songs is not { } songs || (shown ?? _plan) is not { } plan) return;
        var from = PlaceOf(leaving);
        var sure = shown is null ? Sure : _around is { A.IsSettled: true, B.IsSettled: true };
        var next = _choice.Placed(plan, songs.Edges, Version, leaving, at, sure);
        _toBar[leaving ? 0 : 1] = null;
        if (toBar)
        {
            var around = songs.Around(next);
            var side = leaving ? around.A : around.B;
            var there = (leaving ? next.OutAt : next.InAt) ?? at;
            if (side.IsSettled) next = _choice.Placed(plan, songs.Edges, Version, leaving, TransitionPlaces.AtBar(there, side.Info.Place), sure);
            else _toBar[leaving ? 0 : 1] = there;
        }
        _taken = null;
        if (next == _choice)
        {
            Replan();
            Refresh();
        }
        else Change(next);
        GlideFrom(leaving, from);
    }

    /// <summary>A song follows the pointer: the transition goes along as it is, planned anew where it is let go.</summary>
    private void Drag(bool leaving, double at)
    {
        if (_plan is null || RangeOf(leaving) is not { } range) return;
        _taken ??= _plan;
        var place = Math.Clamp(TransitionPlaces.Ms(at), range.First, range.Last) / 1000.0;
        _plan = leaving ? _taken with { OutStart = place, OutEnd = place + _taken.Length } : _taken with { InStart = place };
        DrawLanes();
        ShowPlaces();
    }

    private void LetGo(bool leaving, bool moved)
    {
        if (_taken is { } taken)
        {
            if (moved && PlaceOf(leaving) is { } at) Place(leaving, TransitionPlaces.Ms(at), taken, toBar: true);
            else
            {
                (_plan, _taken) = (taken, null);
                Refresh();
            }
        }
        PointerIsUp();
    }

    /// <summary>What waited for the pointer to be let go.</summary>
    private void PointerIsUp()
    {
        if (_measuredMeanwhile) PlacesMeasured();
        if (_previewDue) RestartPreview();
    }

    /// <summary>The songs come to where they are drawn now from where they were a moment ago.</summary>
    private void GlideFrom(bool leaving, double? from)
    {
        if (_plan is not { } plan || from is not { } before || PlaceOf(leaving) is not { } at || !_glides || !Motion.Enabled) return;
        var by = (at - before) * Scale * (leaving ? 1 : RateA / plan.Rate);
        if (Math.Abs(by) < 1 || Math.Abs(by) > Pad) return;
        var slide = leaving ? _slideA : _slideB;
        ref var glide = ref _glide[leaving ? 0 : 1];
        glide?.Stop();
        glide = null;
        slide.X = -Pad + by;
        Glide(slide, -Pad);
    }

    // MARK: Measuring

    /// <summary>What isn't known around the places yet is asked for, a quarter second after the last move.</summary>
    private void AskPlaces()
    {
        _ask?.Stop();
        _ask = null;
        if (_songs is not { } songs || _around is not { } around) return;
        // Not where nothing can be had it from.
        bool a = Needs(around.A, songs.A, 0), b = Needs(around.B, songs.B, 1);
        if (!a && !b) return;
        var timer = _ask = DispatcherQueue.GetForCurrentThread().CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(250);
        timer.IsRepeating = false;
        timer.Tick += (_, _) =>
        {
            if (!ReferenceEquals(_ask, timer)) return;
            _ask = null;
            if (_closed.IsCancellationRequested) return;
            if (a) AskPlace(around.A, songs.A, 0);
            if (b) AskPlace(around.B, songs.B, 1);
        };
        timer.Start();
    }

    /// <summary>Another piece has to be measured; one that isn't needed any more is given up.</summary>
    private bool Needs(FlowPlace place, FlowPair.Side side, int song)
    {
        var needed = !place.IsSettled && side.Stream is not null && place.Stretch is not null;
        if (_asked[song] is { } running && needed && running.Audio == side.Audio && running.Start == place.Stretch) return false;
        _asked[song]?.Cancel.Cancel();
        _asked[song] = null;
        return needed;
    }

    private async void AskPlace(FlowPlace place, FlowPair.Side side, int song)
    {
        var asked = _asked[song] = new Asked(side.Audio, place.Stretch!.Value);
        try
        {
            await S.FlowAnalyzer.StretchAsync(side.Audio, side.Stream!, asked.Start, asked.Cancel.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (!ReferenceEquals(_asked[song], asked) || _closed.IsCancellationRequested) return;
        _asked[song] = null;
        if (PointerDown) _measuredMeanwhile = true;
        else PlacesMeasured();
    }

    /// <summary>The beat around a place is known now, or known not to be had: planned with it, and what was let go in the
    /// overview goes on to the bar there.</summary>
    private void PlacesMeasured()
    {
        _measuredMeanwhile = false;
        Replan();
        double? fromA = PlaceOf(true), fromB = PlaceOf(false);
        foreach (var leaving in (bool[])[true, false])
        {
            var song = leaving ? 0 : 1;
            if (_toBar[song] is not { } let || _around is not { } around || !(leaving ? around.A : around.B).IsSettled) continue;
            _toBar[song] = null;
            if ((leaving ? _choice.OutAt : _choice.InAt) != let || _plan is not { } plan || _songs is not { } songs) continue;
            _choice = _choice.Placed(plan, songs.Edges, Version, leaving, TransitionPlaces.AtBar(let, leaving ? GridA : GridB), sure: false);
            Replan();
        }
        Refresh();
        GlideFrom(true, fromA);
        GlideFrom(false, fromB);
        // It went by time, or waited for this.
        if (_previewDue || _preview is not null) RestartPreview();
        FillWaves();
    }

    /// <summary>Saved while the beat at a new place was still being measured: once it is known, the places let go in the
    /// overview go on to their bar, and way and length are kept too, as if it had been waited for. Off the bar the beats would
    /// clash each time. Null: nothing was open, or it can't be had now; it stays as it was saved.</summary>
    private async Task<TransitionChoice?> FinishedAsync()
    {
        if (_songs is not { } songs || Sure || !_choice.HasPlace || _choice == _opening) return null;
        var asked = new HashSet<(bool, double)>();
        // (on its bar a place may belong to the next piece)
        for (var known = false; !known;)
        {
            var (a, b) = songs.Around(_choice);
            var waits = new[] { (Leaving: true, Place: a, Side: songs.A, Track: _a), (Leaving: false, Place: b, Side: songs.B, Track: _b) }.Where(w => !w.Place.IsSettled).ToList();
            foreach (var (leaving, place, side, track) in waits)
                if (place.Stretch is not { } start || !asked.Add((leaving, start)) || (side.Stream ??= await StreamAsync(track, side.Audio)) is null) return null;
            await Task.WhenAll(waits.Select(w => S.FlowAnalyzer.StretchAsync(w.Side.Audio, w.Side.Stream!, w.Place.Stretch!.Value)));
            var before = _choice;
            foreach (var leaving in (bool[])[true, false])
            {
                var song = leaving ? 0 : 1;
                var around = songs.Around(_choice);
                var place = leaving ? around.A : around.B;
                if (_toBar[song] is not { } let || !place.IsSettled) continue;
                _toBar[song] = null;
                if ((leaving ? _choice.OutAt : _choice.InAt) == let && songs.Plan(_choice) is { } plan)
                    _choice = _choice.Placed(plan, songs.Edges, Version, leaving, TransitionPlaces.AtBar(let, place.Info.Place), sure: false);
            }
            known = waits.Count == 0 && _choice == before;
        }
        (_held, _around, _plan) = (_choice.Fitted(songs.Edges), songs.Around(_choice), songs.Plan(_choice));
        return Kept;

        static async Task<PlayableStream?> StreamAsync(Track track, string audio)
        {
            // (looked for already when the editor opened, and playback asks for the same one)
            using (YouTubeBotCheck.Background())
                return await S.Streams.ResolveStreamAsync(track, false, CancellationToken.None) is var stream && (stream.AudioId ?? track.Id) == audio ? stream : null;
        }
    }

    private bool _filling;

    /// <summary>The rest of the songs' waveforms, from files only: piece by piece, those next to the places first, while no
    /// beat is waited for.</summary>
    private async void FillWaves()
    {
        if (_filling || _songs is not { } songs) return;
        _filling = true;
        try
        {
            bool a = true, b = true;
            while ((a || b) && !Measuring && !_closed.IsCancellationRequested)
            {
                a = a && await Next(songs.A, true);
                if (Measuring) return;
                b = b && await Next(songs.B, false);
            }
        }
        catch (OperationCanceledException)
        {
            // Closed.
        }
        finally
        {
            _filling = false;
        }

        async Task<bool> Next(FlowPair.Side side, bool leaving)
        {
            if (side.Stream is not { } stream || side.Length is not { } length) return false;
            if (await S.FlowAnalyzer.NextWaveAsync(side.Audio, stream, length, PlaceOf(leaving) ?? 0, _closed.Token) is null) return false;
            if (_closed.IsCancellationRequested) return false;
            DrawLanes();
            ShowPlaces();
            return true;
        }
    }
}
