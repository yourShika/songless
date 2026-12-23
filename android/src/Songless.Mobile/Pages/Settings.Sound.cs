using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using OpenMusic.Core;

namespace Songless.Mobile.Pages;

// Settings › Transitions and Settings › Equalizer (SettingsPages.swift, FlowViews.swift, EqualizerPage.swift).
public sealed partial class SettingsSheet
{
    public SettingsSheet ToTransitions() { Open(L.T("Transitions"), Transitions); return this; }
    public SettingsSheet ToEqualizer() { Open(L.T("Equalizer"), EqualizerPage); return this; }

    private static bool PlaysExperimental => Model.TransitionMode == TransitionMode.Flow && Model.Flow.Version == FlowVersion.Experimental;

    /// <summary>What the tile on the first page says. The versions are names: not translated.</summary>
    private static string TransitionsNow() => Model.TransitionMode switch
    {
        TransitionMode.Flow => PlaysExperimental ? $"{L.T("Flow")} · Experimental" : L.T("Flow"),
        TransitionMode.Crossfade => L.F("Crossfade · %lld s", (int)Model.Settings.Crossfade),
        _ => L.T("Off"),
    };

    private static string EqualizerNow()
    {
        var eq = Model.Settings.Equalizer;
        return !eq.IsOn ? L.T("Off") : eq.CurrentPreset is { } preset ? FlowText.Preset(preset) : L.T("Custom");
    }

    /// <summary>A choice with a line of explanation under its name, and something drawn before it.</summary>
    private Control Choice(string title, string detail, bool picked, Action tapped, Control? before = null) => new RowPress
    {
        OnTap = () => { Haptics.Selection(); tapped(); Write(); }, IsChecked = picked,
        Child = Ui.Row(14, before, Ui.Column(2, Ui.Text(title), Ui.Text(detail, Style.Footnote, Look.Secondary, lines: 3)).Grow(), picked ? Ui.Icon("checkmark", 18, Look.Accent) : null).Pad(16, 10, 16, 10),
    }.Named($"{title}, {detail}");

    /// <summary>A row that shows what is picked and opens the choices as a menu.</summary>
    private static Control Pick(string title, string value, Func<IReadOnlyList<MenuLine>> lines)
    {
        Press? row = null;
        row = new RowPress
        {
            Height = 54, OnTap = () => Menus.Show(row!, lines()),
            Child = Ui.Row(8, Ui.Text(title).Grow(), Ui.Text(value, Style.Body, Look.Secondary), Ui.Icon("chevron.up.chevron.down", 13, Look.Tertiary)).PadX(16),
        };
        return row.Named(title);
    }

    private void Transitions(Stack into)
    {
        var s = Model.Settings;
        var mode = Model.TransitionMode;
        Control Mode(TransitionMode which, string title, string detail) => Choice(L.T(title), L.T(detail), mode == which, () => Model.TransitionMode = which);
        Section(into, L.T("Transition"), null,
            Mode(TransitionMode.None, "None", "The next song starts when this one is over."),
            Mode(TransitionMode.Crossfade, "Crossfade", "The end of one song overlaps the start of the next."),
            Mode(TransitionMode.Flow, "Flow", "Songs flow into each other like a mix, on the beat."));
        if (mode == TransitionMode.Flow) FlowSection(into);
        if (mode == TransitionMode.Crossfade)
        {
            var value = Ui.Text(L.F("%lld s", (int)s.Crossfade), Style.Body, Look.Secondary);
            var slider = new Views.Slider(s.Crossfade, 1, 12, 1) { Changed = v => { value.Text = L.F("%lld s", (int)v); s.Crossfade = v; Sound(); } };
            Section(into, null, L.T("How long the end of one song overlaps the start of the next."),
                Ui.Column(6, Ui.Row(8, Ui.Text(L.T("Length")).Grow(), value),
                    Ui.Row(10, Ui.Text(L.F("%lld s", 1), Style.Caption, Look.Secondary), slider.Named(L.T("Crossfade")).Grow(), Ui.Text(L.F("%lld s", 12), Style.Caption, Look.Secondary))).Pad(16, 14, 16, 12));
            Section(into, L.T("Style"), null, [.. CrossfadeCurves.All.Select(curve =>
            {
                var (title, detail) = curve switch
                {
                    CrossfadeCurve.Linear => ("Linear", "A straight fade, a little quieter in the middle."),
                    CrossfadeCurve.Gentle => ("Gentle", "The next song eases in slowly, then takes over."),
                    CrossfadeCurve.Dip => ("Fade Out, Then In", "One song fades out before the next fades in."),
                    _ => ("Smooth", "Both songs blend at an even loudness."),
                };
                return Choice(L.T(title), L.T(detail), CrossfadeCurves.Parse(s.CrossfadeCurve) == curve, () => { s.CrossfadeCurve = curve.RawValue(); Sound(); }, new CurvePreview(curve) { Width = 44, Height = 28 });
            })]);
        }
        // Flow Experimental has it among its own switches.
        if (mode != TransitionMode.None && !(mode == TransitionMode.Flow && Model.Flow.Version == FlowVersion.Experimental))
            Section(into, null, L.T("An album that plays in its order runs from song to song, as the record was made. Crossfade works for songs from YouTube Music; Spotify uses its own setting in the Spotify app."),
                Switch(L.T("Don't Crossfade Within Albums"), s.GaplessAlbums, on => { s.GaplessAlbums = on; Sound(); }));
        Section(into, null, L.T("Softens starting and stopping."), Switch(L.T("Fade on Play & Pause"), s.FadeOnPause, on => { s.FadeOnPause = on; Sound(); }));
        Section(into, null, L.T("Songs start where their sound starts, and the next song (or the crossfade) begins where a long quiet ending starts. Works for YouTube Music, SoundCloud and downloaded songs; songs playing in Spotify aren't affected."),
            Switch(L.T("Skip Silence"), s.SkipSilence, on => { s.SkipSilence = on; Sound(); }));
        var soft = L.T("Next fades the next song in over two seconds when it is already loaded. Otherwise it changes at once.");
        if (mode == TransitionMode.Flow) soft += " " + L.T("With Flow, the song you leave goes out through a filter while the next one opens up.");
        Section(into, null, soft, Switch(L.T("Soft Next"), s.SoftNext, on => { s.SoftNext = on; Sound(); }));
    }

    private static void Sound()
    {
        Model.ApplySound();
        Keep();
    }

    private void FlowSection(Stack into)
    {
        var flow = Model.Flow;
        Control Version(FlowVersion which) => Choice(FlowText.Title(which), flow.Version == which, () =>
        {
            if (flow.Version == which) return;
            flow.Version = which;
            flow.Changed?.Invoke();
        });
        Section(into, L.T("Flow Version"), FlowText.Detail(flow.Version), Version(FlowVersion.Classic), Version(FlowVersion.Experimental));
        if (flow.Version == FlowVersion.Experimental) ExperimentalFlow(into);
        else ClassicFlow(into);
    }

    private bool _advancedFlow;

    /// <summary>For the screenshots.</summary>
    internal SettingsSheet WithAdvancedFlow() { _advancedFlow = true; Write(); return this; }
    internal void ScrollTo(double y) => _scroll.Offset = new Vector(0, y);

    private void ExperimentalFlow(Stack into)
    {
        var flow = Model.Flow;
        void Taste(FlowTaste taste)
        {
            flow.Taste = taste;
            flow.Changed?.Invoke();
        }
        Section(into, L.T("Character"), null, [.. Enum.GetValues<FlowCharacter>().Select(c =>
            Choice(FlowText.Title(c), FlowText.Detail(c), flow.Taste.Character == c, () => Taste(flow.Taste with { Character = c })))]);

        static string Percent(double value) => $"{(int)value} %";
        var intensity = Ui.Text(Percent(flow.Taste.Intensity), Style.Body, Look.Secondary);
        // Saved when the finger lets go: nothing is planned anew on the way.
        var slider = new Views.Slider(flow.Taste.Intensity, 0, 100, 5) { Changed = v => intensity.Text = Percent(v) };
        // The buttons are for TalkBack above all, which can't move a slider: each is named by what it sets.
        Press Step(string symbol, int by) => new() { Shrink = 0.86, Width = 44, Height = 44, Child = Ui.Icon(symbol, 20, Look.Accent).Center(), OnTap = () => slider.Take(slider.Value + by) };
        var (less, more) = (Step("minus", -5), Step("plus", 5));
        void Steps()
        {
            foreach (var (button, by) in new[] { (less, -5), (more, 5) }) button.Named($"{L.T("Effect Intensity")}, {Percent(Math.Clamp(slider.Value + by, slider.From, slider.To))}");
        }
        Steps();
        slider.Done = () =>
        {
            Steps();
            if ((int)slider.Value != flow.Taste.Intensity) Taste(flow.Taste with { Intensity = (int)slider.Value });
        };
        Section(into, null, L.T("How far apart top, middle and bass change over, and how much room a song leaves in. At 0 % only the volumes move.").Replace("0 %", "0\u00a0%"),
            Pick(L.T("Length"), FlowText.Title(flow.Taste.Length), () => [.. Enum.GetValues<FlowLength>().Select(length => new MenuLine(FlowText.Title(length), null,
                () => { Taste(flow.Taste with { Length = length }); Write(); }, Checked: flow.Taste.Length == length))]),
            Ui.Column(6, Ui.Row(8, Ui.Text(L.T("Effect Intensity"), lines: 2).Grow(), intensity), Ui.Row(4, less, slider.Named(L.T("Effect Intensity")).Grow(), more)).Pad(16, 14, 16, 12));

        var advanced = new RowPress
        {
            MinHeight = 54, OnTap = () => { _advancedFlow = !_advancedFlow; Write(); }, IsChecked = _advancedFlow,
            Child = Ui.Row(12, Ui.Text(L.T("Advanced")).Grow(), Ui.Icon(_advancedFlow ? "chevron.up" : "chevron.down", 15, Look.Tertiary)).PadX(16),
        }.Named(L.T("Advanced"));
        var s = Model.Settings;
        Section(into, null, null, !_advancedFlow ? [advanced] :
        [
            advanced,
            Switch(L.T("Smart Bass Handover"), L.T("Only one song has the bass at a time."), flow.Taste.BassHandover, on => Taste(flow.Taste with { BassHandover = on })),
            Switch(L.T("Protect Vocals"), L.T("Doesn't cut lines off or let two voices sing at once. Needs synced lyrics."), flow.Taste.ProtectVocals, on => Taste(flow.Taste with { ProtectVocals = on })),
            Switch(L.T("Mind the Harmony"), L.T("Songs whose keys clash are together only briefly."), flow.Taste.Harmony, on => Taste(flow.Taste with { Harmony = on })),
            Switch(L.T("Even Out Loudness"), L.T("Looks for places where the music goes on without a dip or a jump."), flow.Taste.EvenLoudness, on => Taste(flow.Taste with { EvenLoudness = on })),
            Switch(L.T("Prefer Natural Endings"), L.T("An ending that dies away is heard almost to its end."), flow.Taste.NaturalOutros, on => Taste(flow.Taste with { NaturalOutros = on })),
            Switch(L.T("Don't Crossfade Within Albums"), L.T("An album that plays in its order runs from song to song, as the record was made. Crossfade works for songs from YouTube Music; Spotify uses its own setting in the Spotify app."),
                s.GaplessAlbums, on => { s.GaplessAlbums = on; Sound(); }),
        ]);
        Section(into, null, s.FlowMarker ? L.T("The progress bar marks where the next song comes in and how long both play together.") : null, MarkerSwitch());
    }

    private Control MarkerSwitch() => Switch(L.T("Show Transitions on the Progress Bar"), Model.Settings.FlowMarker, on => { Model.Settings.FlowMarker = on; Keep(); Write(); Audio.FlowMarker.Redraw(); });

    private void ClassicFlow(Stack into)
    {
        var flow = Model.Flow;
        var picked = flow.FlowDefault;
        void Take(TransitionChoice choice)
        {
            flow.FlowDefault = choice;
            flow.Changed?.Invoke();
            Write();
        }
        var words = new List<string>
        {
            L.T("Songs flow into each other like a mix: Flow finds the beat at the end of one song and the start of the next, lines them up, bends the tempo a little and blends with filters. Each song can have its own transition in Playing Next."),
            FlowText.Detail(picked.Style),
        };
        if (picked.IsAutomaticLength && picked.Style is not (TransitionStyle.Auto or TransitionStyle.Cut)) words.Add(L.T("Flow picks how many beats each transition takes, to fit the two songs."));
        if (Model.Settings.FlowMarker) words.Add(L.T("The progress bar marks where the next song comes in and how long both play together."));
        Section(into, L.T("Flow"), string.Join("\n\n", words),
            Pick(L.T("Style"), FlowText.Title(picked.Style), () => [.. TransitionStyles.All.Select(style => new MenuLine(FlowText.Title(style), FlowText.Symbol(style),
                // Flow (Automatic) picks the length too.
                () => Take(picked with { Style = style, Beats = style == TransitionStyle.Auto ? TransitionChoice.AutomaticBeats : picked.Beats }), Checked: picked.Style == style))]),
            picked.Style == TransitionStyle.Cut ? null : Pick(L.T("Length"), FlowText.Length(picked.Beats), () => [.. TransitionChoice.LengthOptions.Select(beats => new MenuLine(FlowText.Length(beats), null,
                () => Take(picked with { Beats = beats }), Checked: beats == TransitionChoice.AutomaticBeats ? picked.IsAutomaticLength : picked.Beats == beats))]),
            MarkerSwitch());
    }

    // MARK: Equalizer

    private void EqualizerPage(Stack into)
    {
        var eq = Model.Settings.Equalizer;
        var heading = Ui.Text("", Style.Headline, Look.Secondary).Pad(16, 0, 16, 8);
        var curve = new EqualizerCurve { Height = 64 };
        var chips = new Dictionary<EqualizerPreset, Press>();
        var sliders = new List<(TextBlock Gain, Views.Slider Slider)>();
        var bands = new Stack();

        void Show()
        {
            heading.Text = eq.CurrentPreset is { } now ? FlowText.Preset(now) : L.T("Custom");
            curve.Gains = eq.Gains;
            foreach (var (preset, chip) in chips)
            {
                var on = eq.CurrentPreset == preset;
                var pill = (Border)chip.Child!;
                pill.Background = on ? Look.Accent : Look.Fill;
                ((TextBlock)pill.Child!).Foreground = on ? Look.OnAccent : Look.Label;
            }
            for (var i = 0; i < sliders.Count; i++)
            {
                sliders[i].Gain.Text = eq.Gains[i] == 0 ? "0" : eq.Gains[i].ToString("+0.0;−0.0", L.Culture);
                sliders[i].Slider.Value = eq.Gains[i];
            }
            bands.Opacity = eq.IsOn ? 1 : 0.45;
            bands.IsEnabled = eq.IsOn;
        }

        Section(into, null, L.T("Works for YouTube Music, SoundCloud and downloaded songs. Spotify's audio is protected and plays as it comes."),
            Switch(L.T("Equalizer"), eq.IsOn, on => { eq.IsOn = on; Show(); Sound(); }));
        EqualizerSharing(into);
        Section(into, null, L.T("Headphones, speakers and the car each keep their own equalizer settings."),
            Switch(L.T("Remember per Output Device"), Model.Settings.RememberPerOutput, on =>
            {
                Model.Settings.RememberPerOutput = on;
                // From now on: the output playing now keeps what it sounds like.
                Model.Outputs?.Changed();
                Keep();
            }));

        var row = Ui.Row(8);
        foreach (var preset in EqualizerPresets.All)
        {
            var name = FlowText.Preset(preset);
            row.Children.Add(chips[preset] = new Press
            {
                Shrink = 0.95, OnTap = () => { Haptics.Selection(); eq.Pick(preset); Sound(); Write(); },
                Child = Ui.Rounded(Ui.Text(name, Style.Subheadline, weight: FontWeight.SemiBold), Look.Fill, 17, new Thickness(14, 7)),
            }.Named(name));
        }
        var across = new ScrollViewer { Content = row.Pad(16, 14, 16, 14), HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
        across.ScrollChanged += (_, _) => _presetsAt = across.Offset;
        across.AttachedToVisualTree += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() => across.Offset = _presetsAt, Avalonia.Threading.DispatcherPriority.Loaded);
        Section(into, L.T("Preset"), null, across);

        into.Children.Add(heading);
        var columns = new Grid { ColumnDefinitions = new ColumnDefinitions(string.Join(',', Enumerable.Repeat("*", Equalizer.BandCount))) };
        for (var i = 0; i < Equalizer.BandCount; i++)
        {
            var band = i;
            var label = Equalizer.Label(Equalizer.Frequencies[i]);
            var gain = Ui.Text("", Style.Caption2, Look.Secondary).Centered();
            gain.LetterSpacing = -0.4;
            var slider = new Views.Slider(eq.Gains[i], Equalizer.MinGain, Equalizer.MaxGain, Equalizer.Step)
            {
                Upright = true, Origin = 0, Height = 170, Changed = v => { eq.Set(band, v); Show(); Model.ApplySound(); }, Done = Keep,
            };
            sliders.Add((gain, slider));
            var column = Ui.Column(6, gain, slider.Named(label + "Hz"), Ui.Text(label, Style.Caption2, Look.Secondary, FontWeight.SemiBold).Centered());
            Grid.SetColumn(column, i);
            columns.Children.Add(column);
        }
        bands.Children.Add(Ui.Column(12, curve, columns).Pad(10, 16, 10, 16));
        Section(into, null, L.T("Boosts lower the whole song a little first, so it doesn't distort."), bands);
        Show();
    }

    private Vector _presetsAt;

    /// <summary>"Same Equalizer on All Devices", once a hub is paired.</summary>
    private void EqualizerSharing(Stack into)
    {
        if (!Model.Hub.IsPaired && !Model.Settings.SameEqualizer || Model.EqualizerSharing is not { } sharing) return;
        var same = Switch(L.T("Same Equalizer on All Devices"), Model.Settings.SameEqualizer, on =>
        {
            Model.Settings.SameEqualizer = on;
            if (on) sharing.TurnedOn();
            Keep();
            Write();
        });
        // It travels with the shared library.
        same.IsEnabled = Model.Hub.SharesLibrary || Model.Settings.SameEqualizer;
        same.Opacity = same.IsEnabled ? 1 : 0.45;
        var note = L.T("What you change here also changes on your other devices that have this switched on, and the other way round. Leave it off if you listen with different headphones or speakers.");
        Section(into, null, Model.Hub.SharesLibrary ? note : L.T("For this, “Share Playlists, Plays and More” has to be on in Settings › Devices & Hub.") + "\n" + note, same);
    }
}

/// <summary>The curve drawn small: the outgoing song in gray, the incoming one in the accent color.</summary>
internal sealed class CurvePreview(CrossfadeCurve curve) : Control
{
    public override void Render(DrawingContext context)
    {
        Draw(p => curve.Gains(p).Outgoing, Look.Tertiary);
        Draw(p => curve.Gains(p).Incoming, Look.Accent);

        void Draw(Func<double, double> value, IBrush ink)
        {
            var line = new StreamGeometry();
            using (var pen = line.Open())
            {
                for (var i = 0; i <= 24; i++)
                {
                    var x = i / 24.0;
                    var at = new Point(x * Bounds.Width, (1 - value(x)) * (Bounds.Height - 3) + 1.5);
                    if (i == 0) pen.BeginFigure(at, false);
                    else pen.LineTo(at);
                }
                pen.EndFigure(false);
            }
            context.DrawGeometry(null, new Pen(ink, 2, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), line);
        }
    }
}

/// <summary>The gains as a smooth line over the bands, with the 0 dB line.</summary>
internal sealed class EqualizerCurve : Control
{
    private double[] _gains = new double[Equalizer.BandCount];
    public IReadOnlyList<double> Gains { set { _gains = [.. value]; InvalidateVisual(); } }

    public override void Render(DrawingContext context)
    {
        var (w, mid) = (Bounds.Width, Bounds.Height / 2);
        context.DrawLine(new Pen(Look.Tertiary, 1, new DashStyle([3, 3], 0)), new Point(0, mid), new Point(w, mid));
        var points = _gains.Select((g, i) => new Point(w * (i + 0.5) / _gains.Length, mid - g / 12 * (mid - 4))).ToArray();
        StreamGeometry Shape(bool closed)
        {
            var shape = new StreamGeometry();
            using var pen = shape.Open();
            pen.BeginFigure(new Point(0, closed ? mid : points[0].Y), closed);
            if (closed) pen.LineTo(new Point(0, points[0].Y));
            pen.LineTo(points[0]);
            for (var i = 1; i < points.Length; i++)
            {
                var c = (points[i - 1].X + points[i].X) / 2;
                pen.CubicBezierTo(new Point(c, points[i - 1].Y), new Point(c, points[i].Y), points[i]);
            }
            pen.LineTo(new Point(w, points[^1].Y));
            if (closed) pen.LineTo(new Point(w, mid));
            pen.EndFigure(closed);
            return shape;
        }
        context.DrawGeometry(Look.Solid(Color.FromArgb(0x2E, Look.Accent.Color.R, Look.Accent.Color.G, Look.Accent.Color.B)), null, Shape(true));
        context.DrawGeometry(null, new Pen(Look.Accent, 2.5, lineCap: PenLineCap.Round), Shape(false));
    }
}
