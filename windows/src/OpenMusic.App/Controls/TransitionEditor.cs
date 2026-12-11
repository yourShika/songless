using System.Diagnostics;
using System.Globalization;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using OpenMusic.App.Services;
using OpenMusic.Core;
using Windows.Media.Core;
using Windows.Media.Playback;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Controls;

/// <summary>
/// win-flow: the transition from one song into the next in a playlist. Both songs' beats are drawn as bars (their
/// loudness per beat) on one time line: the ending song's last minute on top, the next song's start below, placed as
/// Flow would play them, with a line every bar (4 beats) and the overlap highlighted. Dragging a lane sideways moves
/// that song against the other, a beat at a time (half a second when there's no steady beat: then the songs simply
/// crossfade). Style, length, both tempos and the tempo bend are shown; Preview plays from about 8 s before to 8 s after
/// on two players of its own (the normal playback pauses meanwhile), Save keeps it for this pair of songs, Reset to
/// Automatic drops it.
/// </summary>
public sealed class TransitionEditor
{
    public static TransitionEditor? Current { get; private set; }

    private const double CanvasWidth = 820;
    private const double LaneHeight = 66;
    private const double TopA = 22;
    private const double TopB = 118;
    private const double AxisTop = 190;
    private const double CanvasHeight = 210;
    private const double Margin = 9; // seconds shown before and after the transition

    private static AppServices S => App.Services;

    private readonly Track _a;
    private readonly Track _b;
    private FlowInfo? _infoA;
    private FlowInfo? _infoB;
    private TransitionChoice _choice;
    private FlowPlan? _plan;
    private FlowPlan? _auto;
    private double _aEnd;
    private readonly ContentDialog _dialog;
    private readonly StackPanel _root = new() { Spacing = 12, Width = CanvasWidth };
    private readonly Canvas _canvas = new() { Width = CanvasWidth, Height = CanvasHeight, Background = new SolidColorBrush(Colors.Transparent) };
    private readonly TextBlock _tempo = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _where = new() { TextWrapping = TextWrapping.Wrap, Style = Ui.Style("CaptionTextBlockStyle") };
    private readonly TextBlock _detail = new() { TextWrapping = TextWrapping.Wrap, Style = Ui.Style("CaptionTextBlockStyle") };
    private readonly StackPanel _chips = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    private readonly StackPanel _lengths = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    private readonly Button _previewButton = new();
    private readonly Line _playhead = new() { StrokeThickness = 2, Visibility = Visibility.Collapsed };
    /// <summary>The self-test's Save or Reset (it closes the dialog itself).</summary>
    private ContentDialogResult? _forced;
    private double _x0;
    private double _x1;

    private TransitionEditor(Track a, Track b, TransitionChoice choice)
    {
        _a = a;
        _b = b;
        _choice = choice;
        _dialog = new ContentDialog
        {
            Title = T("Edit Transition"),
            Content = new ScrollViewer { Content = _root, Padding = new Thickness(0, 0, 12, 0), HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled },
            PrimaryButtonText = T("Save"),
            SecondaryButtonText = T("Reset to Automatic"),
            CloseButtonText = T("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        _dialog.Resources["ContentDialogMaxWidth"] = 900.0;
        _dialog.Resources["ContentDialogMaxHeight"] = 900.0;
        AutomationProperties.SetAutomationId(_dialog, "TransitionEditor");
    }

    /// <summary>Opens the editor for <paramref name="from"/> into <paramref name="to"/>; <paramref name="changed"/> runs
    /// after Save or Reset.</summary>
    public static async Task ShowAsync(Track from, Track to, PlaybackContext? context, Action? changed = null)
    {
        var flow = S.Flow;
        var choice = flow.TransitionBetween(from.Id, to.Id)
            ?? (flow.ResolvedTransition(from.Id, to.Id, context) ?? flow.FlowDefault) with { OutShift = 0, InShift = 0 };
        var editor = new TransitionEditor(from, to, choice);
        Current = editor;
        try
        {
            editor.Build();
            var showing = Dialogs.ShowAsync(editor._dialog);
            await editor.MeasureAsync();
            var result = await showing;
            if (editor._forced is { } forced) result = forced;
            editor.StopPreview();
            if (result == ContentDialogResult.Primary)
            {
                flow.SetTransition(editor._choice, from.Id, to.Id);
                Log.Info($"flow: transition saved for {from.Title} → {to.Title}: {editor._choice.Style.RawValue()}, {editor._choice.Beats} beats, shifts {editor._choice.OutShift}/{editor._choice.InShift}");
                changed?.Invoke();
            }
            else if (result == ContentDialogResult.Secondary)
            {
                flow.SetTransition(null, from.Id, to.Id);
                Log.Info($"flow: transition for {from.Title} → {to.Title} back to automatic");
                changed?.Invoke();
            }
        }
        finally
        {
            editor.StopPreview();
            if (Current == editor) Current = null;
        }
    }

    // MARK: Layout

    private void Build()
    {
        _root.Children.Add(new TextBlock
        {
            Text = $"{_a.Title}  →  {_b.Title}",
            Style = Ui.Style("BodyStrongTextBlockStyle"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        _root.Children.Add(_tempo);
        _tempo.Text = T("Measuring…");

        var lanes = new Border
        {
            Child = _canvas,
            CornerRadius = new CornerRadius(6),
            Background = Brush("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Brush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(0),
        };
        AutomationProperties.SetName(lanes, T("Drag a song sideways to move it against the other."));
        ToolTipService.SetToolTip(lanes, T("Drag a song sideways to move it against the other."));
        _canvas.PointerPressed += Canvas_PointerPressed;
        _canvas.PointerMoved += Canvas_PointerMoved;
        _canvas.PointerReleased += Canvas_PointerReleased;
        _canvas.PointerCaptureLost += (_, _) => _drag = null;
        _root.ActualThemeChanged += (_, _) => Draw();
        _root.Children.Add(lanes);
        _root.Children.Add(_where);

        // Moving with buttons too (keyboard, and exact steps).
        var nudges = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        nudges.Children.Add(Caption(T("Ending song")));
        nudges.Children.Add(Nudge("", T("Earlier"), () => Shift(outDelta: -1), "TransitionOutEarlier"));
        nudges.Children.Add(Nudge("", T("Later"), () => Shift(outDelta: 1), "TransitionOutLater"));
        nudges.Children.Add(new Border { Width = 18 });
        nudges.Children.Add(Caption(T("Next song")));
        nudges.Children.Add(Nudge("", T("Earlier"), () => Shift(inDelta: -1), "TransitionInEarlier"));
        nudges.Children.Add(Nudge("", T("Later"), () => Shift(inDelta: 1), "TransitionInLater"));
        nudges.Children.Add(new Border { Width = 18 });
        _previewButton.Click += (_, _) =>
        {
            if (_preview is null) _ = StartPreviewAsync();
            else StopPreview();
        };
        AutomationProperties.SetAutomationId(_previewButton, "TransitionPreview");
        SetPreviewButton(false);
        nudges.Children.Add(_previewButton);
        _root.Children.Add(nudges);

        _root.Children.Add(Section(T("Style")));
        foreach (var style in TransitionStyles.All)
        {
            var s = style;
            var chip = new ToggleButton { Content = FlowText.Title(s), Tag = s, CornerRadius = new CornerRadius(14), Padding = new Thickness(12, 4, 12, 5) };
            AutomationProperties.SetAutomationId(chip, "TransitionStyle-" + s.RawValue());
            chip.Click += (_, _) => Change(_choice with { Style = s });
            _chips.Children.Add(chip);
        }
        _root.Children.Add(_chips);
        _root.Children.Add(_detail);
        _root.Children.Add(Section(T("Length")));
        foreach (var beats in TransitionChoice.BeatOptions)
        {
            var n = beats;
            var button = new ToggleButton { Tag = n, MinWidth = 96 };
            AutomationProperties.SetAutomationId(button, "TransitionBeats-" + n);
            button.Click += (_, _) => Change(_choice with { Beats = n });
            _lengths.Children.Add(button);
        }
        _root.Children.Add(_lengths);
        Refresh();
    }

    private static TextBlock Section(string text) => new() { Text = text, Style = Ui.Style("BodyStrongTextBlockStyle"), Margin = new Thickness(0, 4, 0, -4) };

    private static TextBlock Caption(string text) => new()
    {
        Text = text,
        VerticalAlignment = VerticalAlignment.Center,
        Style = Ui.Style("CaptionTextBlockStyle"),
        Opacity = 0.75,
    };

    private static Button Nudge(string glyph, string name, Action run, string id)
    {
        var button = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 12 }, Padding = new Thickness(10, 6, 10, 6) };
        AutomationProperties.SetName(button, name);
        AutomationProperties.SetAutomationId(button, id);
        ToolTipService.SetToolTip(button, name);
        button.Click += (_, _) => run();
        return button;
    }

    private static Brush Brush(string key) => (Brush)Application.Current.Resources[key];

    /// <summary>The time line's colors for the dialog's theme (the app's theme brushes follow the app's theme, not the
    /// window's when Settings picked another).</summary>
    private sealed record Palette(Brush Text, Brush Lane, Brush Line, Brush A, Brush B, Brush Playhead);

    private Palette ThemeColors()
    {
        var light = _root.ActualTheme == ElementTheme.Light;
        static Brush Solid(uint argb) => new SolidColorBrush(Windows.UI.Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
        var sea = (Windows.UI.Color)Application.Current.Resources[light ? "SonglessSeaDeepColor" : "SonglessSeaColor"];
        return light
            ? new Palette(Solid(0x9E000000), Solid(0x0D000000), Solid(0x38000000), new SolidColorBrush(sea), Solid(0xFFB4570A), Solid(0xE4000000))
            : new Palette(Solid(0xC5FFFFFF), Solid(0x10FFFFFF), Solid(0x38FFFFFF), new SolidColorBrush(sea), Solid(0xFFFFB25C), Solid(0xFFFFFFFF));
    }

    // MARK: Measuring and planning

    private async Task MeasureAsync()
    {
        var analyzer = S.FlowAnalyzer;
        var a = analyzer.InfoAsync(_a);
        var b = analyzer.InfoAsync(_b);
        _infoA = await a;
        _infoB = await b;
        _aEnd = _infoA?.Length ?? _a.Duration ?? 0;
        Replan();
        Refresh();
    }

    /// <summary>Without a steady beat in the ending song there's nothing to line up: the songs crossfade, and lengths
    /// and moves count half seconds.</summary>
    private bool NoBeat => _infoA?.Tail is not { IsTrusted: true };

    private void Replan()
    {
        if (_infoA is null || _infoB is null) return;
        var effects = FlowHost.EffectsAvailable;
        _plan = FlowPlanner.Plan(_infoA, _infoB, _aEnd, _choice, effects);
        _auto = FlowPlanner.Plan(_infoA, _infoB, _aEnd, _choice with { OutShift = 0, InShift = 0 }, effects);
    }

    private void Change(TransitionChoice choice)
    {
        _choice = choice;
        Replan();
        Refresh();
        if (_preview is not null) StopPreview();
    }

    /// <summary>Moves a song by whole steps (beats, or half seconds); what the plan allows is what's kept, so a move past
    /// the song's end stops there.</summary>
    private void Shift(int outDelta = 0, int inDelta = 0, TransitionChoice? from = null)
    {
        if (_infoA is null || _infoB is null) return;
        var start = from ?? _choice;
        var wanted = start with { OutShift = start.OutShift + outDelta, InShift = start.InShift + inDelta };
        var plan = FlowPlanner.Plan(_infoA, _infoB, _aEnd, wanted, FlowHost.EffectsAvailable);
        if (plan is null || _auto is null) return;
        // The shifts as they came out (clamped): counted from the automatic plan.
        var outUnit = NoBeat ? 0.5 : _infoA.Tail!.Period;
        var inUnit = _infoB.Intro is { IsTrusted: true } gb ? gb.Period : NoBeat ? 0.5 : _infoA.Tail!.Period;
        var effective = wanted with
        {
            OutShift = (int)Math.Round((plan.OutStart - _auto.OutStart) / outUnit),
            InShift = (int)Math.Round((plan.InStart - _auto.InStart) / inUnit),
        };
        if (effective == _choice) return;
        _choice = effective;
        _plan = plan;
        Refresh();
        if (_preview is not null) StopPreview();
    }

    // MARK: Drawing

    private void Refresh()
    {
        foreach (var chip in _chips.Children.OfType<ToggleButton>()) chip.IsChecked = (TransitionStyle)chip.Tag == _choice.Style;
        _detail.Text = FlowText.Detail(_choice.Style);
        var beat = _plan?.Beat is { } b && !NoBeat ? b : 0.5;
        foreach (var button in _lengths.Children.OfType<ToggleButton>())
        {
            var n = (int)button.Tag;
            button.IsChecked = n == _choice.Beats;
            button.IsEnabled = _choice.Style != TransitionStyle.Cut;
            var seconds = (n * beat).ToString("0.0", CultureInfo.CurrentCulture);
            button.Content = NoBeat && _infoA is not null ? F("{0} s", seconds) : $"{FlowText.Beats(n)} · {F("{0} s", seconds)}";
        }
        _tempo.Text = TempoText();
        _where.Text = WhereText();
        _previewButton.IsEnabled = _plan is not null;
        Draw();
    }

    private string TempoText()
    {
        if (_infoA is null || _infoB is null) return T("Measuring…");
        var a = _infoA.Tail is { IsTrusted: true } ga ? FlowText.Bpm(ga.Bpm) : T("no steady beat");
        var b = _infoB.Intro is { IsTrusted: true } gb ? FlowText.Bpm(gb.Bpm) : T("no steady beat");
        var line = $"{_a.Title}: {a}   ·   {_b.Title}: {b}";
        if (NoBeat || _plan is null) return line + "\n" + (_plan is null ? T("These songs can't be mixed here: the song ends too soon.") : T("No steady beat: the songs crossfade."));
        if (Math.Abs(_plan.Rate - 1) < 0.0005) return line + "\n" + T("No tempo bend: the next song plays at its own tempo.");
        var percent = (_plan.Rate * 100).ToString("0.0", CultureInfo.CurrentCulture);
        var bend = ((_plan.Rate - 1) * 100).ToString("+0.0;−0.0", CultureInfo.CurrentCulture);
        return line + "\n" + F("Tempo bend: the next song plays at {0} % ({1} %) to match, then goes back to its own tempo.", percent, bend);
    }

    private string WhereText()
    {
        if (_plan is not { } p) return "";
        var text = F("Starts at {0} in {1}; {2} comes in from {3}. Lasts {4} s.", Clock(p.OutStart), _a.Title, _b.Title, Clock(p.InStart),
            p.Length.ToString("0.0", CultureInfo.CurrentCulture));
        if (_choice.OutShift != 0 || _choice.InShift != 0)
            text += " " + (NoBeat
                ? F("Moved by {0} s and {1} s.", (_choice.OutShift * 0.5).ToString("+0.0;−0.0", CultureInfo.CurrentCulture), (_choice.InShift * 0.5).ToString("+0.0;−0.0", CultureInfo.CurrentCulture))
                : F("Moved by {0} and {1} beats.", _choice.OutShift.ToString("+0;−0", CultureInfo.CurrentCulture), _choice.InShift.ToString("+0;−0", CultureInfo.CurrentCulture)));
        return text;
    }

    private static string Clock(double seconds)
    {
        var m = (int)(seconds / 60);
        return $"{m}:{(seconds - m * 60).ToString("00.0", CultureInfo.CurrentCulture)}";
    }

    private double Px(double x) => (x - _x0) / (_x1 - _x0) * CanvasWidth;

    private void Draw()
    {
        _canvas.Children.Clear();
        var colors = ThemeColors();
        var accent = colors.A;
        var second = colors.B;
        var line = colors.Line;
        var text = colors.Text;
        var lane = colors.Lane;
        foreach (var top in new[] { TopA, TopB })
            Add(new Rectangle { Width = CanvasWidth, Height = LaneHeight, Fill = lane }, 0, top);
        Label(_a.Title, 8, 3, text);
        Label(_b.Title, 8, TopB - 19, text);
        if (_plan is not { } plan || _infoA is null || _infoB is null)
        {
            Label(_infoA is null ? T("Measuring…") : T("These songs can't be mixed here: the song ends too soon."), CanvasWidth / 2 - 100, TopA + LaneHeight + 4, text);
            return;
        }
        var length = Math.Max(plan.Length, 0.5);
        _x0 = -Margin;
        _x1 = length + Margin;

        // The overlap.
        var overlap = new Rectangle
        {
            Width = Math.Max(2, Px(length) - Px(0)),
            Height = TopB + LaneHeight - TopA + 8,
            Fill = accent,
            Opacity = 0.12,
            RadiusX = 4,
            RadiusY = 4,
        };
        Add(overlap, Px(0), TopA - 4);

        // A line every bar (4 beats of the ending song), stronger where the transition starts and ends.
        var bar = 4 * plan.Beat;
        if (!NoBeat)
            for (var k = (int)Math.Floor(_x0 / bar); k * bar <= _x1; k++)
            {
                var x = Px(k * bar);
                Add(new Line { X1 = x, X2 = x, Y1 = TopA - 4, Y2 = TopB + LaneHeight + 4, Stroke = line, StrokeThickness = 1 }, 0, 0);
            }
        foreach (var edge in new[] { 0.0, length })
        {
            var x = Px(edge);
            Add(new Line { X1 = x, X2 = x, Y1 = TopA - 6, Y2 = TopB + LaneHeight + 6, Stroke = accent, StrokeThickness = 2 }, 0, 0);
        }

        // Both songs' loudness per beat, where Flow plays them; brighter where they're heard.
        DrawBars(_infoA.Tail ?? _infoA.Intro, τ => τ - plan.OutStart, t => t < 0 ? 1 : plan.Fx(t).A.Gain, TopA, accent);
        DrawBars(_infoB.Intro ?? _infoB.Tail, τ => (τ - plan.InStart) / plan.Rate, t => t < 0 ? 0 : t > length ? 1 : plan.Fx(t).B.Gain, TopB, second);
        if (NoBeat)
        {
            // No beats to draw: the two volumes, crossing.
            DrawGain(t => t < 0 ? 1 : t > length ? 0 : plan.Fx(t).A.Gain, TopA, accent);
            DrawGain(t => t < 0 ? 0 : t > length ? 1 : plan.Fx(t).B.Gain, TopB, second);
        }

        // Time marks.
        foreach (var mark in new[] { -8.0, -4.0, 0.0, length, length + 4, length + 8 })
        {
            if (mark < _x0 || mark > _x1) continue;
            var label = mark == 0 ? "0" : mark > 0 ? "+" + mark.ToString("0.#", CultureInfo.CurrentCulture) + " s" : "−" + (-mark).ToString("0.#", CultureInfo.CurrentCulture) + " s";
            Label(label, Math.Clamp(Px(mark) - 10, 0, CanvasWidth - 40), AxisTop, text);
        }

        _playhead.Y1 = TopA - 8;
        _playhead.Y2 = TopB + LaneHeight + 8;
        _playhead.Stroke = colors.Playhead;
        Add(_playhead, 0, 0);
    }

    private void DrawBars(BeatGrid? grid, Func<double, double> place, Func<double, double> heard, double top, Brush fill)
    {
        if (grid is null || grid.Energy.Length == 0) return;
        var max = Math.Max(1e-6, grid.Energy.Max());
        var width = Math.Max(2, Px(grid.Period) - Px(0) - 2);
        for (var i = 0; i < grid.Energy.Length; i++)
        {
            var x = place(grid.TimeOfBeat(i));
            if (x < _x0 || x > _x1) continue;
            var h = Math.Max(2, grid.Energy[i] / max * (LaneHeight - 8));
            var gain = Math.Clamp(heard(x), 0, 1);
            var rect = new Rectangle { Width = width, Height = h, Fill = fill, Opacity = 0.18 + 0.82 * gain, RadiusX = 1, RadiusY = 1 };
            Add(rect, Px(x), top + (LaneHeight - h) / 2);
        }
    }

    private void DrawGain(Func<double, double> gain, double top, Brush stroke)
    {
        var points = new PointCollection();
        for (var px = 0.0; px <= CanvasWidth; px += 4)
        {
            var x = _x0 + px / CanvasWidth * (_x1 - _x0);
            points.Add(new Windows.Foundation.Point(px, top + LaneHeight - 4 - Math.Clamp(gain(x), 0, 1) * (LaneHeight - 8)));
        }
        _canvas.Children.Add(new Polyline { Points = points, Stroke = stroke, StrokeThickness = 2 });
    }

    private void Add(UIElement element, double x, double y)
    {
        Canvas.SetLeft(element, x);
        Canvas.SetTop(element, y);
        _canvas.Children.Add(element);
    }

    private void Label(string value, double x, double y, Brush brush) =>
        Add(new TextBlock { Text = value, FontSize = 12, Foreground = brush, MaxWidth = CanvasWidth - x - 4, TextTrimming = TextTrimming.CharacterEllipsis }, x, y);

    // MARK: Dragging

    private sealed record DragState(bool Ending, double StartX, TransitionChoice From, uint Pointer);

    private DragState? _drag;

    private void Canvas_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_plan is null) return;
        var p = e.GetCurrentPoint(_canvas).Position;
        if (p.Y < TopA - 8 || p.Y > TopB + LaneHeight + 8) return;
        _drag = new DragState(p.Y < (TopA + LaneHeight + TopB) / 2, p.X, _choice, e.Pointer.PointerId);
        _canvas.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void Canvas_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_drag is not { } drag || _plan is not { } plan || _infoA is null || _infoB is null) return;
        var dx = (e.GetCurrentPoint(_canvas).Position.X - drag.StartX) / CanvasWidth * (_x1 - _x0);
        if (drag.Ending)
        {
            // The ending song moved right: the transition comes at an earlier point of it.
            var unit = NoBeat ? 0.5 : _infoA.Tail!.Period;
            Shift(outDelta: -(int)Math.Round(dx / unit), from: drag.From);
        }
        else
        {
            var unit = (_infoB.Intro is { IsTrusted: true } gb ? gb.Period : NoBeat ? 0.5 : _infoA.Tail!.Period) / plan.Rate;
            Shift(inDelta: -(int)Math.Round(dx / unit), from: drag.From);
        }
    }

    private void Canvas_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_drag is null) return;
        _drag = null;
        _canvas.ReleasePointerCapture(e.Pointer);
    }

    // MARK: Preview

    private sealed class PreviewRun
    {
        public required MediaPlayer A { get; init; }
        public required MediaPlayer B { get; init; }
        public required FlowPlan Plan { get; init; }
        public MediaSource? SourceA { get; set; }
        public MediaSource? SourceB { get; set; }
        public CancellationTokenSource Cancel { get; } = new();
        public bool BStarted { get; set; }
        public DispatcherQueueTimer? Timer { get; set; }
        public bool Resume { get; init; }
    }

    private PreviewRun? _preview;
    private const int SlotA = 2;
    private const int SlotB = 3;

    private void SetPreviewButton(bool playing)
    {
        var label = playing ? T("Stop") : T("Preview");
        _previewButton.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { new FontIcon { Glyph = playing ? "" : "", FontSize = 13 }, new TextBlock { Text = label } },
        };
        AutomationProperties.SetName(_previewButton, label);
    }

    private static MediaPlayer MakePlayer(int slot)
    {
        var player = new MediaPlayer { AutoPlay = false, AudioCategory = MediaPlayerAudioCategory.Media, IsLoopingEnabled = false, Volume = 0 };
        player.CommandManager.IsEnabled = false;
        EqualizerHost.Attach(player, slot);
        return player;
    }

    /// <summary>Plays the transition: the ending song from about 8 s before it, the next song started (silently, early
    /// where it can) to reach its planned beat on time, both songs' volumes and effects as Flow sets them.</summary>
    private async Task StartPreviewAsync()
    {
        if (_plan is not { } plan) return;
        StopPreview();
        var wasPlaying = S.Player.IsPlaying;
        if (wasPlaying) S.Player.Pause();
        var run = new PreviewRun { A = MakePlayer(SlotA), B = MakePlayer(SlotB), Plan = plan, Resume = wasPlaying };
        _preview = run;
        SetPreviewButton(true);
        var ct = run.Cancel.Token;
        try
        {
            run.SourceA = await OpenAsync(_a, ct);
            run.SourceB = await OpenAsync(_b, ct);
            if (ct.IsCancellationRequested) return;
            await LoadAsync(run.A, run.SourceA, ct);
            await LoadAsync(run.B, run.SourceB, ct);
            if (ct.IsCancellationRequested) return;
            var volume = S.Engine.Volume;
            var runUp = Math.Min(1.5, plan.InStart / plan.Rate);
            var aFrom = Math.Max(0, plan.OutStart - 8);
            run.A.PlaybackSession.Position = TimeSpan.FromSeconds(aFrom);
            run.B.PlaybackSession.Position = TimeSpan.FromSeconds(Math.Max(0, plan.InStart - runUp * plan.Rate));
            run.B.PlaybackSession.PlaybackRate = plan.Rate;
            FlowHost.Control(SlotA).Set(FlowFX.Neutral);
            FlowHost.Control(SlotB).Set(plan.Fx(0).B with { Gain = 0 });
            run.A.Volume = volume;
            run.B.Volume = 0;
            await Task.Delay(250, ct);
            run.A.Play();
            Log.Info(FormattableString.Invariant($"flow: preview {_a.Title} → {_b.Title} from {aFrom:F1} s ({plan.Style.RawValue()}, {plan.Beats} beats, ×{plan.Rate:F3})"));
            _playhead.Visibility = Visibility.Visible;
            var timer = DispatcherQueue.GetForCurrentThread().CreateTimer();
            timer.Interval = TimeSpan.FromMilliseconds(16);
            timer.Tick += (_, _) => PreviewStep(run, runUp, volume);
            run.Timer = timer;
            timer.Start();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            Log.Error("flow: couldn't play the preview", e);
            StopPreview();
            Dialogs.Current?.Hide();
            ShellPage.Current.ShowNotice(T("The preview couldn't play."), InfoBarSeverity.Warning);
        }
    }

    private static async Task<MediaSource> OpenAsync(Track track, CancellationToken ct)
    {
        var stream = await S.Streams.ResolveStreamAsync(track, false, ct);
        return await MediaPlaybackEngine.CreateSourceAsync(stream, ct);
    }

    private static async Task LoadAsync(MediaPlayer player, MediaSource source, CancellationToken ct)
    {
        var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnOpened(MediaPlayer p, object e) => opened.TrySetResult();
        void OnFailed(MediaPlayer p, MediaPlayerFailedEventArgs e) => opened.TrySetException(new InvalidOperationException(e.ErrorMessage));
        player.MediaOpened += OnOpened;
        player.MediaFailed += OnFailed;
        try
        {
            player.Source = new MediaPlaybackItem(source);
            await opened.Task.WaitAsync(TimeSpan.FromSeconds(20), ct);
        }
        finally
        {
            player.MediaOpened -= OnOpened;
            player.MediaFailed -= OnFailed;
        }
    }

    private void PreviewStep(PreviewRun run, double runUp, double volume)
    {
        if (!ReferenceEquals(_preview, run)) return;
        var plan = run.Plan;
        var t = run.A.PlaybackSession.Position.TotalSeconds - plan.OutStart;
        if (!run.BStarted && t >= -runUp - MediaPlaybackEngine.StartLatency - 0.008)
        {
            run.BStarted = true;
            run.B.Play();
        }
        var (fa, fb) = plan.Fx(Math.Max(0, t));
        if (t < 0)
        {
            fa = FlowFX.Neutral;
            fb.Gain = 0;
        }
        run.A.Volume = volume * fa.Gain;
        run.B.Volume = volume * fb.Gain;
        FlowHost.Control(SlotA).Set(fa);
        FlowHost.Control(SlotB).Set(fb);
        if (t > plan.Length && run.A.PlaybackSession.PlaybackState == MediaPlaybackState.Playing) run.A.Pause();
        var x = Math.Clamp(Px(t), 0, CanvasWidth);
        _playhead.X1 = _playhead.X2 = x;
        if (t >= plan.Length + 8 || (t > plan.Length && run.B.PlaybackSession.PlaybackState != MediaPlaybackState.Playing && run.BStarted && t > plan.Length + 1))
            StopPreview();
    }

    private void StopPreview()
    {
        if (_preview is not { } run) return;
        _preview = null;
        run.Cancel.Cancel();
        run.Timer?.Stop();
        foreach (var p in new[] { run.A, run.B })
        {
            p.Pause();
            p.Source = null;
            p.Dispose();
        }
        run.SourceA?.Dispose();
        run.SourceB?.Dispose();
        FlowHost.Control(SlotA).Set(FlowFX.Neutral);
        FlowHost.Control(SlotB).Set(FlowFX.Neutral);
        _playhead.Visibility = Visibility.Collapsed;
        SetPreviewButton(false);
        Log.Info("flow: preview stopped");
        if (run.Resume) S.Player.Resume();
    }

    // MARK: Self-test

#if DEBUG
    /// <summary>"&lt;style&gt;", "beats &lt;n&gt;", "move a|b &lt;steps&gt;", "drag a|b &lt;px&gt;", "preview", "stop", "save",
    /// "reset", "cancel", "snap &lt;file&gt;".</summary>
    internal async Task SelfTestAsync(string[] words)
    {
        for (var i = 0; i < 100 && _infoB is null; i++) await Task.Delay(100);
        switch (words)
        {
            case ["beats", var n]: Change(_choice with { Beats = int.Parse(n, CultureInfo.InvariantCulture) }); break;
            case ["move", "a", var n]: Shift(outDelta: int.Parse(n, CultureInfo.InvariantCulture)); break;
            case ["move", "b", var n]: Shift(inDelta: int.Parse(n, CultureInfo.InvariantCulture)); break;
            case ["drag", var which, var px]:
            {
                // As a drag by that many pixels would move it.
                var from = _choice;
                var dx = double.Parse(px, CultureInfo.InvariantCulture) / CanvasWidth * (_x1 - _x0);
                if (which == "a") Shift(outDelta: -(int)Math.Round(dx / (NoBeat ? 0.5 : _infoA!.Tail!.Period)), from: from);
                else Shift(inDelta: -(int)Math.Round(dx * (_plan?.Rate ?? 1) / (_infoB!.Intro is { IsTrusted: true } gb ? gb.Period : 0.5)), from: from);
                break;
            }
            case ["preview"]: await StartPreviewAsync(); break;
            case ["stop"]: StopPreview(); break;
            case ["save"]: _forced = ContentDialogResult.Primary; _dialog.Hide(); break;
            case ["reset"]: _forced = ContentDialogResult.Secondary; _dialog.Hide(); break;
            case ["cancel"]: _dialog.Hide(); break;
            case ["snap", var file]:
                await Task.Delay(500); // visual states settle (a chip just checked)
                await Snapshotter.Save(_root, System.IO.Path.GetFullPath(file), (int)Math.Ceiling(_root.ActualWidth), (int)Math.Ceiling(_root.ActualHeight), _root.ActualTheme);
                break;
            case [var style] when TransitionStyles.Parse(style) is { } s: Change(_choice with { Style = s }); break;
            default: throw new ArgumentException("unknown flow-editor command " + string.Join(' ', words));
        }
        Log.Info(FormattableString.Invariant($"selftest: editor {_choice.Style.RawValue()} {_choice.Beats} beats, shifts {_choice.OutShift}/{_choice.InShift}, plan {(_plan is { } p ? $"out {p.OutStart:F2}-{p.OutEnd:F2} in {p.InStart:F2} ×{p.Rate:F3}" : "none")}"));
    }
#else
    internal Task SelfTestAsync(string[] words) => Task.CompletedTask;
#endif
}
