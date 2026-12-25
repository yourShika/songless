using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using OpenMusic.Core;
using OpenMusic.Core.Mock;
using Songless.Mobile.App;
using Songless.Mobile.Audio;
using Songless.Mobile.Design;
using Songless.Mobile.PlayerViews;
using Songless.Mobile.Views;

/// <summary>The transition editor, every tab of it: as pictures (songless-shots folder editor-*), and whether what is drawn by
/// hand can be reached on every screen.</summary>
internal static class EditorShots
{
    public static void Run(Action<string, double, Action> take, Action<double> wait, AppModel model, Shell shell, IReadOnlyList<Track> songs, Window window)
    {
        var a = songs[0];
        var b = songs.First(t => t.Provider == a.Provider && t.Artwork != a.Artwork);
        var was = model.Flow.Version;
        FlowLab.Pretends = true;
        FlowLab.Sample(a, FlowShots.Song(124, 220, 214));
        FlowLab.Sample(b, FlowShots.Song(122, 330, 187));
        TransitionEditor? editor = null;
        TransitionEditor Open(FlowVersion version, Track? first = null, Track? second = null, bool loaded = true)
        {
            shell.CloseOverlays(); wait(0.5);
            model.Flow.Version = version;
            editor = new TransitionEditor(first ?? a, second ?? b);
            model.ShowSheet(editor);
            for (var i = 0; loaded && i < 400 && editor.Work.IsLoading; i++) PlaceChecks.Run(0.05);
            wait(0.8);
            return editor;
        }
        foreach (var version in Enum.GetValues<FlowVersion>())
        {
            var name = "editor-" + version.ToString().ToLowerInvariant();
            take(name + "-style", 0.4, () => Open(version));
            take(name + "-style-end", 0.6, () => { editor ??= Open(version); editor.ScrollTo(5000); });
            take(name + "-why", 0.6, () => { editor ??= Open(version); editor.ShowWhy(); PlaceChecks.Run(0.1); editor.ScrollTo(260); });
            take(name + "-why-end", 0.6, () => { editor ??= Open(version); editor.ShowWhy(); PlaceChecks.Run(0.1); editor.ScrollTo(5000); });
            take(name + "-position", 0.6, () => { editor ??= Open(version); editor.Show(EditorTab.Position); });
            take(name + "-position-end", 0.6, () => { editor ??= Open(version); editor.Work.Move(true, -4); editor.Show(EditorTab.Position); PlaceChecks.Run(0.1); editor.ScrollTo(5000); });
            editor = null;
        }
        foreach (var part in Enum.GetValues<TransitionPart>())
        {
            var name = part.ToString().ToLowerInvariant();
            take("editor-sound-" + name, 0.6, () => { Open(FlowVersion.Classic).Show(EditorTab.Sound, part); });
            if (part == TransitionPart.Effect) continue;
            take("editor-draw-" + name, 0.8, () => { editor = Open(FlowVersion.Classic); editor.Show(EditorTab.Sound, part); PlaceChecks.Run(0.4); editor.Work.Customize(part); });
        }
        // On the way there, by the checks' own time.
        foreach (var part in new[] { 1, 2, 3 })
            take($"editor-draw-opening-{part}", 0, () =>
            {
                Motion.Now = null;
                editor = Open(FlowVersion.Classic); editor.Show(EditorTab.Sound); PlaceChecks.Run(0.4);
                Motion.Now = TimeSpan.FromHours(1);
                editor.Work.Customize(TransitionPart.Volume); PlaceChecks.Run(0.1);
                Motion.Now += TimeSpan.FromSeconds(0.075 * part); PlaceChecks.Run(0.1);
            });
        Motion.Now = null;
        take("editor-draw-dragging", 0.3, () =>
        {
            editor = Open(FlowVersion.Classic); editor.Show(EditorTab.Sound, TransitionPart.Filter); PlaceChecks.Run(0.4); editor.Work.Customize(TransitionPart.Filter); PlaceChecks.Run(0.6);
            var deck = editor.GetVisualDescendants().OfType<TransitionDeck>().Single();
            var at = deck.TranslatePoint(deck.PointAt(0, 2)!.Value, window)!.Value;
            window.MouseDown(at, MouseButton.Left);
            for (var i = 1; i <= 8; i++) window.MouseMove(at + new Point(i * 2, i * 5), RawInputModifiers.LeftMouseButton);
        });
        window.MouseUp(new Point(5, 5), MouseButton.Left);
        take("editor-draw-short", 0.8, () => { editor = Open(FlowVersion.Classic); editor.Work.Take(4); editor.Show(EditorTab.Sound); PlaceChecks.Run(0.4); editor.Work.Customize(TransitionPart.Volume); });
        take("editor-custom", 0.8, () => { editor = Open(FlowVersion.Classic); editor.Work.Customize(TransitionPart.Volume); editor.Work.StopDrawing(); PlaceChecks.Run(0.4); });
        take("editor-custom-sound", 0.8, () => { editor = Open(FlowVersion.Classic); editor.Work.Customize(TransitionPart.Volume); editor.Work.StopDrawing(); editor.Show(EditorTab.Sound); });
        take("editor-cut-style", 0.6, () => { editor = Open(FlowVersion.Classic); editor.Work.Pick(TransitionStyle.Cut); });
        take("editor-cut-position", 0.6, () => { editor ??= Open(FlowVersion.Classic); editor.Work.Pick(TransitionStyle.Cut); editor.Show(EditorTab.Position); });
        take("editor-cut-sound", 0.6, () => { editor ??= Open(FlowVersion.Classic); editor.Work.Pick(TransitionStyle.Cut); editor.Show(EditorTab.Sound); });
        // The beat at a new place is on its way.
        var gate = new TaskCompletionSource();
        take("editor-measuring", 0.6, () =>
        {
            FlowLab.Sample(b, FlowShots.Song(122, 330, 187), streamed: true);
            editor = Open(FlowVersion.Classic); editor.Show(EditorTab.Position);
            FlowLab.MadeUp.Until = gate.Task;
            editor.Work.Slide(false, 90); editor.Work.Drop(false); PlaceChecks.Run(0.5);
        });
        take("editor-loading", 0.2, () =>
        {
            // (a place kept before: it waits for the beat there)
            FlowLab.Sample(b, FlowShots.Song(122, 330, 187), streamed: true);
            FlowLab.MadeUp.Until = gate.Task;
            model.Flow.SetTransition(new TransitionChoice { Version = FlowVersion.Classic, OutAt = 101_000, InAt = 90_000 }, AppModel.FlowId(a), AppModel.FlowId(b));
            Open(FlowVersion.Classic, loaded: false);
        });
        model.Flow.SetTransition(null, AppModel.FlowId(a), AppModel.FlowId(b));
        gate.TrySetResult();
        FlowLab.MadeUp.Until = Task.CompletedTask;
        foreach (var version in Enum.GetValues<FlowVersion>())
        {
            var name = version.ToString().ToLowerInvariant();
            // No beat known where it comes in, then not even how long a song is.
            take("editor-no-beat-" + name, 0.6, () => { FlowLab.Sample(b, FlowShots.Song(122, 330, 187), streamed: true, refuses: true); editor = Open(version); editor.Work.Slide(false, 90); editor.Work.Drop(false); PlaceChecks.Run(1); });
            take("editor-no-beat-position-" + name, 0.6, () => editor?.Show(EditorTab.Position));
            take("editor-none-" + name, 0.6, () => Open(version, songs[4] with { ProviderID = "none-a", Duration = null }, songs[5] with { ProviderID = "none-b", Duration = null }));
        }
        take("editor-none-position", 0.6, () => Open(FlowVersion.Classic, songs[4] with { ProviderID = "none-a", Duration = null }, songs[5] with { ProviderID = "none-b", Duration = null }).Show(EditorTab.Position));
        take("editor-none-sound", 0.6, () => Open(FlowVersion.Classic, songs[4] with { ProviderID = "none-a", Duration = null }, songs[5] with { ProviderID = "none-b", Duration = null }).Show(EditorTab.Sound));
        FlowLab.Sample(b, FlowShots.Song(96, 330, 187));
        // Tempos too far apart to be brought together unasked: as Flow leaves them, on the beat, a tempo of one's own, and the menus.
        take("editor-far", 0.6, () => { editor = Open(FlowVersion.Classic); editor.Show(EditorTab.Position); });
        take("editor-far-matched", 0.6, () => { editor ??= Open(FlowVersion.Classic); editor.Work.Take(TempoPick.OnBeat); editor.Show(EditorTab.Position); });
        take("editor-far-set", 0.6, () => { editor ??= Open(FlowVersion.Classic); editor.Work.Take(editor.Work.Tempo.Typed(107)!.Value); editor.Show(EditorTab.Position); PlaceChecks.Run(0.1); editor.ScrollTo(5000); });
        foreach (var name in new[] { "Tempo", "Length" })
            take($"editor-menu-{name.ToLowerInvariant()}", 0.8, () =>
            {
                shell.CloseOverlays(); wait(0.5);
                editor = Open(FlowVersion.Classic);
                editor.Work.Take(TempoPick.OnBeat);
                editor.Show(EditorTab.Position); PlaceChecks.Run(0.6);
                var opens = editor.GetVisualDescendants().OfType<EditorRow>().First(r => r.Opens is { } o && AutomationProperties.GetName(o)!.StartsWith(L.T(name), StringComparison.Ordinal)).Opens!;
                opens.BringIntoView(); PlaceChecks.Run(0.1);
                opens.OnTap!();
            });
        // The next song has no beat at all.
        FlowLab.Sample(b, Chord());
        take("editor-percent", 0.6, () => { editor = Open(FlowVersion.Classic); editor.Work.StepTempo(true); editor.Work.StepTempo(true); editor.Work.StepTempo(true); editor.Show(EditorTab.Position); });
        FlowLab.Sample(b, FlowShots.Song(122, 330, 187));
        // The ending song is left in its quicker part; it has no beat, and an echo fades out for as long as it always does; and the
        // question before changes go.
        FlowLab.Sample(a, TwoTempos());
        take("editor-two-tempos", 0.6, () => { editor = Open(FlowVersion.Classic); editor.Show(EditorTab.Position); });
        take("editor-two-tempos-placed", 0.6, () => { editor ??= Open(FlowVersion.Classic); editor.Work.Slide(true, 70); editor.Work.Drop(true); editor.Show(EditorTab.Position); PlaceChecks.Until(PlaceChecks.Run, () => !editor.Work.IsMeasuring); });
        FlowLab.Sample(a, Chord());
        take("editor-echo-fixed", 0.6, () => { editor = Open(FlowVersion.Classic); editor.Work.Pick(TransitionStyle.Echo); editor.Show(EditorTab.Position); });
        FlowLab.Sample(a, FlowShots.Song(124, 220, 214));
        take("editor-discard", 0.8, () => { editor = Open(FlowVersion.Classic); editor.Work.Take(8); editor.Show(EditorTab.Position); PlaceChecks.Run(0.6); shell.Back(); });
        take("editor-failed", 0.6, () => { FlowLab.Pretended = () => throw new IOException("made up"); editor = Open(FlowVersion.Classic); editor.Preview(); PlaceChecks.Run(0.5); });
        FlowLab.Pretended = null;
        shell.CloseOverlays(); wait(0.5);
        FlowLab.Pretends = false;
        model.Flow.Version = was;
    }

    // MARK: Checks

    public static IEnumerable<(string, Func<string?>)> All(AppModel model, Shell shell, Action<double> pump) =>
    [
        ("editor-points", () => Guarded(model, shell, pump, () => Points(model, shell, pump))),
        ("editor-back", () => Guarded(model, shell, pump, () => Back(model, shell, pump))),
        ("editor-words", () => Guarded(model, shell, pump, () => Words(model, shell, pump))),
        ("editor-tempo", () => Guarded(model, shell, pump, () => Tempo(model, shell, PlaceChecks.Run))),
        ("editor-one-accent", () => Guarded(model, shell, pump, () => OneAccent(model, shell, pump))),
        ("editor-ending-beat", () => Guarded(model, shell, pump, () => EndingBeat(model, shell, PlaceChecks.Run))),
        ("editor-length-heard", () => Guarded(model, shell, pump, () => LengthHeard(model, shell, PlaceChecks.Run))),
        ("editor-fingers", () => Guarded(model, shell, pump, () => Fingers(model, shell, pump))),
        ("editor-leaves", () => Guarded(model, shell, pump, () => Leaves(model, shell, pump))),
        ("editor-looks", () => Guarded(model, shell, pump, () => Looks(model, shell, pump))),
        ("editor-back-twice", () => Guarded(model, shell, pump, () => BackTwice(model, shell, pump))),
        ("overlays-closed-at-once", () => Guarded(model, shell, pump, () => ClosedAtOnce(model, shell, pump))),
        ("editor-tabs", () => Guarded(model, shell, pump, () => Tabs(model, shell, pump))),
    ];

    /// <summary>Sound without a beat.</summary>
    private static float[] Chord()
    {
        var sound = new float[(int)(187 * FlowAnalyzer.Rate)];
        for (var i = 0; i < sound.Length; i++) sound[i] = (float)(Math.Sin(2 * Math.PI * 330 * i / FlowAnalyzer.Rate) * 0.2);
        return sound;
    }

    /// <summary>A song that goes on slower: 124 BPM, from 1:30 on 100.</summary>
    private static float[] TwoTempos() => [.. FlowShots.Song(124, 220, 90), .. FlowShots.Song(100, 220, 100)];

    private static (Track A, Track B) Songs(AppModel model)
    {
        var tracks = model.Providers.OfType<MockProvider>().First(p => p.Id == ProviderId.YouTubeMusic).SampleTracks(5);
        return (tracks[2], tracks[3]);
    }

    private static string? Guarded(AppModel model, Shell shell, Action<double> pump, Func<string?> check)
    {
        var window = (Window)shell.Parent!;
        var (version, size, text, (a, b)) = (model.Flow.Version, new Size(window.Width, window.Height), Ui.TextScale, Songs(model));
        try
        {
            model.Flow.Version = FlowVersion.Classic;
            FlowLab.Sample(a, FlowShots.Song(124, 220));
            FlowLab.Sample(b, FlowShots.Song(122, 330));
            return check();
        }
        finally
        {
            shell.CloseOverlays();
            pump(0.4);
            (window.Width, window.Height, Ui.TextScale, model.Flow.Version, ShotPlatform.IsCalm) = (size.Width, size.Height, text, version, false);
            model.Flow.SetTransition(null, AppModel.FlowId(a), AppModel.FlowId(b));
            pump(0.2);
        }
    }

    private static TransitionEditor? Open(AppModel model, Shell shell, Action<double> pump)
    {
        shell.CloseOverlays();
        pump(0.4);
        var (a, b) = Songs(model);
        var editor = new TransitionEditor(a, b);
        model.ShowSheet(editor);
        for (var i = 0; i < 200 && (editor.Work.IsLoading || editor.Work.Plan is null); i++) pump(0.05);
        Settle(editor, pump);
        return editor.Work.Plan is null ? null : editor;
    }

    /// <summary>Until the songs stay where they are: a busy PC takes its time.</summary>
    private static void Settle(TransitionEditor editor, Action<double> pump)
    {
        var deck = editor.GetVisualDescendants().OfType<TransitionDeck>().Single();
        (Point?, Size) Place() => (deck.TranslatePoint(default, (Visual)TopLevel.GetTopLevel(editor)!), deck.Bounds.Size);
        pump(0.3);
        for (var (i, still, last) = (0, 0, Place()); i < 200 && still < 4; i++)
        {
            pump(0.05);
            (still, last) = (Place() == last ? still + 1 : 0, Place());
        }
    }

    private static bool Soon(Action<double> pump, Func<bool> done)
    {
        for (var i = 0; i < 200 && !done(); i++) pump(0.05);
        return done();
    }

    private static Press? Named(TransitionEditor editor, string name) => editor.GetVisualDescendants().OfType<Press>().FirstOrDefault(p => p.IsEffectivelyVisible && AutomationProperties.GetName(p) == name);

    /// <summary>Tapped where it is on the screen, as a finger would.</summary>
    private static string? Tap(Window window, TransitionEditor editor, string name)
    {
        if (Named(editor, name) is not { } press) return $"no \"{name}\"";
        // (half a screen: scrolled to first)
        press.BringIntoView();
        PlaceChecks.Run(0.05);
        var at = press.TranslatePoint(new Point(press.Bounds.Width / 2, press.Bounds.Height / 2), window)!.Value;
        if (!new Rect(window.ClientSize).Contains(at) || (window.InputHitTest(at) as Visual)?.GetSelfAndVisualAncestors().Contains(press) != true) return $"\"{name}\" can't be tapped at {at}: {(press.IsEffectivelyEnabled ? window.InputHitTest(at) : "disabled")}";
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        return null;
    }

    /// <summary>After Customize the whole box with every point is on the screen and nothing lies over it, a dragged point changes
    /// its curve, and Done can be tapped: on every screen, at every text size, for every part, and with Reduce Motion.</summary>
    private static string? Points(AppModel model, Shell shell, Action<double> pump)
    {
        var window = (Window)shell.Parent!;
        var checkedPoints = 0;
        foreach (var (wide, high) in new[] { (360, 640), (412, 915), (320, 568), (480, 1040), (800, 1280), (640, 360), (915, 412), (360, 400) })
        foreach (var text in new[] { 1.0, 1.3 })
        {
            (window.Width, window.Height, Ui.TextScale) = (wide, high, text);
            ShotPlatform.IsCalm = wide == 412 && text > 1;
            pump(0.2);
            foreach (var part in new[] { TransitionPart.Volume, TransitionPart.EQ, TransitionPart.Filter })
            {
                var here = $"{wide}x{high}, text {text}, {part}";
                if (Open(model, shell, pump) is not { } editor) return $"{here}: no transition";
                var work = editor.Work;
                // (short: its points lie closest together)
                if (part == TransitionPart.EQ) work.Take(4);
                editor.Show(EditorTab.Sound, part);
                pump(0.5);
                if (Tap(window, editor, L.T("Customize")) is { } missing) return $"{here}: {missing}";
                Settle(editor, pump);
                if (work.Editing != part || work.Drawn is not { } drawn) return $"{here}: nothing is drawn";
                var deck = editor.GetVisualDescendants().OfType<TransitionDeck>().Single();
                var screen = new Rect(window.ClientSize).Deflate(new Thickness(0, Shell.Current.Safe.Top, 0, Shell.Current.Safe.Bottom));
                var box = new Rect(deck.TranslatePoint(default, window)!.Value, deck.Bounds.Size);
                if (!screen.Inflate(0.5).Contains(box)) return $"{here}: the songs are at {box}, off the screen {screen}";
                // (what takes no finger isn't found by a hit)
                foreach (var other in editor.GetVisualChildren().Where(v => v.IsVisible && v.Opacity > 0.01 && !v.GetVisualDescendants().Contains(deck)))
                    if (other.Bounds.Intersect(deck.GetVisualAncestors().First(v => v.GetVisualParent() == editor).Bounds) is { Width: > 1, Height: > 1 } lies) return $"{here}: something else lies on the songs at {lies}";
                if (box.Height < 100) return $"{here}: the songs are only {box.Height:F0} high";
                foreach (var (song, points) in new[] { (0, drawn.A.Points), (1, drawn.B.Points) })
                    for (var i = 0; i < points.Count; i++)
                    {
                        var at = deck.TranslatePoint(deck.PointAt(song, i)!.Value, window)!.Value;
                        if (!box.Deflate(6).Contains(at)) return $"{here}: point {i} of song {song + 1} is at {at}, outside {box}";
                        if ((window.InputHitTest(at) as Visual)?.GetSelfAndVisualAncestors().Contains(deck) != true) return $"{here}: something lies over point {i} of song {song + 1}";
                        checkedPoints++;
                    }
                // Each song's first, a middle and its last point, pulled towards the middle of its half.
                foreach (var song in new[] { 0, 1 })
                    foreach (var i in new[] { 0, 2, 4 })
                    {
                        TransitionCurve Curve(int of) => of == 0 ? work.Drawn!.A : work.Drawn!.B;
                        var (before, other) = (Curve(song), Curve(1 - song));
                        var from = deck.TranslatePoint(deck.PointAt(song, i)!.Value, window)!.Value;
                        var up = before.Points[i].Y < 0.5;
                        // (one song's points are drawn from the top, the other's from the bottom: up is up for both)
                        var by = box.Height * 0.2 * (up ? -1 : 1);
                        window.MouseDown(from, MouseButton.Left);
                        for (var step = 1; step <= 6; step++) window.MouseMove(from + new Point(0, by * step / 6), RawInputModifiers.LeftMouseButton);
                        window.MouseUp(from + new Point(0, by), MouseButton.Left);
                        pump(0.05);
                        var moved = Curve(song).Points[i].Y - before.Points[i].Y;
                        if (up ? moved < 0.2 : moved > -0.2) return $"{here}: point {i} of song {song + 1} dragged by {by:F0}, its level went by {moved:F2}";
                        if (!Curve(1 - song).Equals(other) || Curve(song).Points.Count != before.Points.Count) return $"{here}: dragging point {i} of song {song + 1} changed something else";
                        if (work.Editing != part) return $"{here}: dragging ends drawing";
                    }
                if (part == TransitionPart.Volume)
                {
                    if (Tap(window, editor, L.T("Reset")) is { } none) return $"{here}: {none}";
                    pump(0.1);
                    if (work.Editing != part || TransitionWork.Curves(work.Mix, part) is not null || work.CanRestore) return $"{here}: Reset doesn't bring back the preset";
                }
                if (part == TransitionPart.Volume || wide == 360)
                {
                    // The points lie on the line that is heard then, however far Automatic closed its filters.
                    work.Restore();
                    double Line(double x) => work.Plan!.Layers(x * work.Plan.Length) is var l ? part == TransitionPart.Volume ? l.VolumeA : FlowLayers.Level(part == TransitionPart.EQ ? l.EqA : l.FilterA) : 0;
                    if (work.Drawn!.A.Points.FirstOrDefault(p => Math.Abs(p.Y - Line(p.X)) > 0.02) is { } off) return $"{here}: after Reset a point lies at {off.Y:F2}, the line at {Line(off.X):F2}";
                }
                if (Tap(window, editor, L.T("Done")) is { } stuck) return $"{here}: {stuck}";
                if (!Soon(pump, () => work.Editing is null && Named(editor, L.T("Customize")) is not null)) return $"{here}: after Done the panel isn't back";
            }
        }
        return checkedPoints == 8 * 2 * 3 * 10 ? null : $"{checkedPoints} points checked";
    }

    /// <summary>In German and Polish, on small screens and at every text size, nothing the editor says is cut off, and nothing that is
    /// tapped is narrower than its words.</summary>
    private static string? Words(AppModel model, Shell shell, Action<double> pump)
    {
        var window = (Window)shell.Parent!;
        try
        {
            foreach (var language in new[] { "de", "pl" })
            foreach (var (wide, high) in new[] { (360, 640), (320, 568), (412, 915), (640, 360), (740, 360), (360, 300), (412, 330) })
            foreach (var text in new[] { 1.0, 1.3 })
            {
                L.Apply(language);
                (window.Width, window.Height, Ui.TextScale) = (wide, high, text);
                pump(0.2);
                if (Open(model, shell, pump) is not { } editor) return "no transition";
                foreach (var version in new[] { FlowVersion.Experimental, FlowVersion.Classic })
                {
                    editor.Work.Use(version);
                    foreach (var tab in Enum.GetValues<EditorTab>())
                    {
                        if (tab == EditorTab.Sound && version == FlowVersion.Experimental) continue;
                        foreach (var part in tab == EditorTab.Sound ? Enum.GetValues<TransitionPart>() : [TransitionPart.Volume])
                        {
                            editor.Show(tab, part);
                            pump(0.4);
                            if (!Soon(pump, () => Cut(editor) is null)) return $"{language}, {wide}x{high}, text {text}, {version}, {tab} {part}: {Cut(editor)}";
                            // Two chips beside each other at the usual size.
                            if (text == 1 && wide >= 360 && high >= 560 && editor.GetVisualDescendants().OfType<ChipGrid>().FirstOrDefault(g => g.IsEffectivelyVisible) is { } grid
                                && grid.Children.Count(c => c.IsVisible && c.Bounds.Y == 0) != 2) return $"{language}, {wide}x{high}, {tab} {part}: the chips stand in one column";
                            // Customize is there without scrolling.
                            if (tab == EditorTab.Sound && part != TransitionPart.Effect && high >= 560 && !Seen(window, Named(editor, L.T("Customize")))) return $"{language}, {wide}x{high}, text {text}, {part}: Customize has to be scrolled to";
                        }
                    }
                }
                // The longest there is to read in the table and beside a title.
                editor.Work.Take(new TempoPick(false, 1.2));
                editor.Show(EditorTab.Position);
                pump(0.4);
                if (!Soon(pump, () => Cut(editor) is null)) return $"{language}, {wide}x{high}, text {text}, another tempo: {Cut(editor)}";
                editor.Show(EditorTab.Sound, TransitionPart.Filter);
                editor.Work.Customize(TransitionPart.Filter);
                Settle(editor, pump);
                if (Cut(editor) is { } drawing) return $"{language}, {wide}x{high}, text {text}, drawing: {drawing}";
            }
            return null;
        }
        finally { L.Apply("en"); }
    }

    /// <summary>All of it is on the screen.</summary>
    private static bool Seen(Window window, Press? press) => press?.TranslatePoint(new Point(0, press.Bounds.Height), window) is { } foot && foot.Y <= window.ClientSize.Height - Shell.Current.Safe.Bottom + 1;

    /// <summary>The first words that end in "…" or are pressed out of their button, but for the songs' titles.</summary>
    private static string? Cut(TransitionEditor editor)
    {
        foreach (var words in editor.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && t.Text is { Length: > 0 } && t.GetSelfAndVisualAncestors().TakeWhile(v => v != editor).All(v => v.Opacity > 0.01)))
        {
            if (words.Text == editor.Work.A.DisplayTitle || words.Text == editor.Work.B.DisplayTitle) continue;
            if (words.TextLayout.TextLines.Any(l => l.HasCollapsed)) return $"\"{words.Text}\" is cut off";
            if (words.FindAncestorOfType<Press>() is not { } press) continue;
            var at = new Rect(words.Bounds.Size).TransformToAABB(words.TransformToVisual(press)!.Value);
            if (at.X < -0.5 || at.Right > press.Bounds.Width + 0.5) return $"\"{words.Text}\" is wider than its button";
        }
        return null;
    }

    /// <summary>Back closes drawing, then the editor (<see cref="Leaves"/>). Another style or Flow ends drawing too, and the screen's edge belongs to the
    /// songs only as long as the editor is there.</summary>
    private static string? Back(AppModel model, Shell shell, Action<double> pump)
    {
        shell.NowPlaying.Show(false);
        pump(0.6);
        var edge = ShotPlatform.Kept;
        if (Open(model, shell, pump) is not { } editor) return "no transition";
        var work = editor.Work;
        var deck = editor.GetVisualDescendants().OfType<TransitionDeck>().Single();
        bool Kept() => ShotPlatform.Kept is { } kept && Math.Abs(kept.Y - deck.TranslatePoint(default, (Visual)shell)!.Value.Y) < 1.5 && Math.Abs(kept.Height - deck.Bounds.Height) < 1.5;
        if (!Soon(pump, Kept)) return $"at the songs' edge Android goes back: {ShotPlatform.Kept}";
        editor.Show(EditorTab.Sound, TransitionPart.EQ);
        pump(0.4);
        foreach (var (name, end) in new (string, Action)[] { ("Back", () => shell.Back()), ("a style", () => work.Pick(TransitionStyle.Echo)), ("a way", () => work.SetMix(m => m with { EQ = MixEQ.None })), ("the other Flow", () => work.Use(FlowVersion.Experimental)) })
        {
            work.Customize(TransitionPart.EQ);
            pump(0.6);
            if (work.Editing is null) return $"{name}: nothing to end";
            if (!Soon(pump, Kept)) return $"while drawing Android goes back at the songs' edge: {ShotPlatform.Kept}";
            end();
            pump(0.6);
            if (work.Editing is not null) return $"{name} doesn't end drawing";
            if (shell.IsQuiet) return $"{name} closes the editor";
        }
        if (!shell.Back()) return "Back leaves the app";
        if (Answer(shell, pump, "Discard") is { } silent) return silent;
        if (!Soon(pump, () => shell.IsQuiet)) return "Back doesn't close the editor";
        return Soon(pump, () => ShotPlatform.Kept == edge) ? null : $"closed, it still holds the edge at {ShotPlatform.Kept}";
    }

    /// <summary>The Tempo row under a finger, in both Flows: what it and the song's title say, plus held stops where the beats meet and
    /// goes on with a new press, each change is heard by itself, the menu, and Reset Positions. To TalkBack the value is a button as Length's is: Avalonia's
    /// Android side doesn't move a range.</summary>
    private static string? Tempo(AppModel model, Shell shell, Action<double> pump)
    {
        var window = (Window)shell.Parent!;
        var (a, b) = Songs(model);
        var plays = 0;
        try
        {
            FlowLab.Pretended = () => { plays++; return new PlaceChecks.Preview(); };
            FlowLab.Sample(a, FlowShots.Song(126, 220));
            FlowLab.Sample(b, FlowShots.Song(112, 330));
            L.Apply("de");
            foreach (var version in Enum.GetValues<FlowVersion>())
            {
                model.Flow.Version = version;
                if (Open(model, shell, pump) is not { } editor) return $"{version}: no transition";
                var work = editor.Work;
                editor.Show(EditorTab.Position);
                pump(0.5);
                var row = editor.GetVisualDescendants().OfType<EditorRow>().Last();
                bool Says(string value, string spoken, string title) => row.Value == value && AutomationProperties.GetName(row.Opens!) == "Tempo, " + spoken
                    && editor.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == title && t.IsEffectivelyVisible);
                string Shown() => $"\"{row.Value}\", \"{AutomationProperties.GetName(row.Opens!)}\", \"{work.BpmOf(first: false)}\"";
                if (!Says("Automatisch · 112 BPM", "112 BPM, Automatisch", "112 BPM")) return $"{version}: opened it says {Shown()}";
                var before = plays;

                var plus = Named(editor, "Tempo, Schneller")!;
                plus.BringIntoView();
                pump(0.1);
                var at = plus.TranslatePoint(new Point(20, 18), window)!.Value;
                window.MouseDown(at, MouseButton.Left);
                if (!Soon(pump, () => work.Tempo.Mode == TempoMode.Match)) return $"{version}: plus held comes to {Shown()}";
                pump(0.6);
                window.MouseUp(at, MouseButton.Left);
                pump(0.1);
                if (!Says("126 BPM", "126 BPM, An Beat angleichen", "112 → 126 BPM")) return $"{version}: plus held says {Shown()}";
                if (!Soon(pump, () => plays == before + 1)) return $"{version}: plus held is heard {plays - before} times";
                if (Tap(window, editor, "Tempo, Schneller") is { } missing) return $"{version}: {missing}";
                if (!Says("127 BPM", "127 BPM", "112 → 127 BPM")) return $"{version}: one more says {Shown()}";
                if (!Soon(pump, () => plays == before + 2)) return $"{version}: one more isn't heard";
                if (Tap(window, editor, "Tempo, Langsamer") is { } none) return $"{version}: {none}";
                if (work.Tempo.Mode != TempoMode.Match) return $"{version}: back down it says {Shown()}";

                var lines = TransitionSteps.Tempos(work);
                if (string.Join(", ", lines.Select(l => $"{l.Text}{(l.Checked ? "*" : "")}{(l.IsOff ? "-" : "")}")) != "Automatisch, An Beat angleichen*, Eigenes Tempo") return $"{version}: the menu has {string.Join(", ", lines)}";
                lines[2].Act!();
                if (!Says("112 BPM", "112 BPM, Eigenes Tempo", "112 BPM")) return $"{version}: Own Tempo says {Shown()}";
                if (Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(row.Opens!) is not PressPeer peer || peer is Avalonia.Automation.Provider.IRangeValueProvider
                    || peer.GetAutomationControlType() != Avalonia.Automation.Peers.AutomationControlType.Button || peer.GetProvider<Avalonia.Automation.Provider.IInvokeProvider>() is null) return $"{version}: to TalkBack its value is no button";
                work.Reset();
                if (!Says("Automatisch · 112 BPM", "112 BPM, Automatisch", "112 BPM")) return $"{version}: reset it says {Shown()}";
                if (version == FlowVersion.Experimental) continue;
                work.Pick(TransitionStyle.Cut);
                if (row.Opens!.IsEnabled || plus.IsEnabled) return "a cut's tempo can be changed";
            }
            return null;
        }
        finally { L.Apply("en"); }
    }

    /// <summary>Whatever is open or drawn, Save is the only filled button.</summary>
    private static string? OneAccent(AppModel model, Shell shell, Action<double> pump)
    {
        if (Open(model, shell, pump) is not { } editor) return "no transition";
        editor.Work.Take(8);
        string? Wrong()
        {
            var filled = editor.GetVisualDescendants().OfType<Border>().Where(b => b.IsEffectivelyVisible && b.Opacity > 0.3 && b.Background == Look.AccentOnDark && b.FindAncestorOfType<Press>() is not null).ToList();
            return filled.Count == 1 && AutomationProperties.GetName(filled[0].FindAncestorOfType<Press>()!) == L.T("Save") ? null
                : $"filled: {string.Join(", ", filled.Select(f => AutomationProperties.GetName(f.FindAncestorOfType<Press>()!)))}";
        }
        foreach (var tab in Enum.GetValues<EditorTab>())
        {
            editor.Show(tab);
            pump(0.5);
            if (Wrong() is { } wrong) return $"{tab}, {wrong}";
        }
        editor.Work.Customize(TransitionPart.Volume);
        pump(0.6);
        if (Wrong() is { } drawing) return $"drawing, {drawing}";
        editor.Work.StopDrawing();
        editor.Work.Use(FlowVersion.Experimental);
        pump(0.6);
        return Wrong() is { } other ? $"Flow Experimental, {other}" : null;
    }

    /// <summary>Beside the ending song stands the beat of the place where it is left, not the one of its end.</summary>
    private static string? EndingBeat(AppModel model, Shell shell, Action<double> pump)
    {
        FlowLab.Sample(Songs(model).A, TwoTempos());
        foreach (var version in Enum.GetValues<FlowVersion>())
        {
            model.Flow.Version = version;
            if (Open(model, shell, pump) is not { } editor) return $"{version}: no transition";
            bool Says(string bpm) => editor.Work.BpmOf(first: true) == bpm && editor.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == bpm && t.IsEffectivelyVisible);
            if (!Says("100 BPM")) return $"{version}: at its end it says {editor.Work.BpmOf(first: true)}";
            editor.Work.Slide(true, 70);
            editor.Work.Drop(true);
            if (!Soon(pump, () => !editor.Work.IsMeasuring && Says("124 BPM"))) return $"{version}: at 1:10 it says {editor.Work.BpmOf(first: true)}";
            editor.Work.Reset();
            pump(0.2);
            if (!Says("100 BPM")) return $"{version}: put back it says {editor.Work.BpmOf(first: true)}";
        }
        return null;
    }

    /// <summary>Minus, plus, the menu and the box's edge are there only where another length is heard: not for a cut, nor for an echo
    /// that has no beat and is the plain fade over the last seconds.</summary>
    private static string? LengthHeard(AppModel model, Shell shell, Action<double> pump)
    {
        var window = (Window)shell.Parent!;
        FlowLab.Sample(Songs(model).A, Chord());
        if (Open(model, shell, pump) is not { } editor) return "no transition";
        var work = editor.Work;
        editor.Show(EditorTab.Position);
        pump(0.5);
        var row = editor.GetVisualDescendants().OfType<EditorRow>().First();
        var deck = editor.GetVisualDescendants().OfType<TransitionDeck>().Single();
        string? Wrong(string what, bool takes)
        {
            Settle(editor, pump);
            var on = (Named(editor, L.T("Shorter"))!.IsEnabled, Named(editor, L.T("Longer"))!.IsEnabled, row.Opens!.IsEnabled);
            if (on != (takes, takes, takes)) return $"{what}: shorter, longer and the menu are {on}";
            // The box's right edge, pulled out by a finger.
            var (from, plan) = (deck.TranslatePoint(new Point(deck.EdgeAt, deck.Bounds.Height / 2), window)!.Value, work.Plan!);
            window.MouseDown(from, MouseButton.Left);
            for (var step = 1; step <= 6; step++) window.MouseMove(from + new Point(-8 * step, 0), RawInputModifiers.LeftMouseButton);
            var changed = work.Plan!.Beats != plan.Beats;
            window.MouseUp(from + new Point(-48, 0), MouseButton.Left);
            pump(0.1);
            return changed == takes ? null : $"{what}: its edge {(changed ? "changes" : "doesn't change")} the length";
        }
        work.Pick(TransitionStyle.Fade);
        work.Take(16);
        if (Wrong("a fade", true) is { } fade) return fade;
        work.Reset();
        work.Take(16);
        var before = work.Heard;
        if (Tap(window, editor, L.T("Shorter")) is { } missing) return missing;
        if (Math.Abs(before - work.Heard - 0.5) > 0.01) return $"a fade one shorter goes from {before} to {work.Heard} s";
        work.Pick(TransitionStyle.Echo);
        if (work.Plan is not { Style: TransitionStyle.Fade, Length: 6 }) return $"without a beat an echo is {work.Plan?.Style}, {work.Plan?.Length} s";
        if (Wrong("an echo without a beat", false) is { } echo) return echo;
        work.Reset();
        work.Pick(TransitionStyle.Cut);
        if (Wrong("a cut", false) is { } cut) return cut;
        // At a chosen place it fades for as long as is picked.
        work.Pick(TransitionStyle.Echo);
        work.Take(16);
        work.Slide(true, 90);
        work.Drop(true);
        if (!Soon(pump, () => !work.IsMeasuring)) return "the place isn't measured";
        return Wrong("an echo without a beat, at a place", true);
    }

    /// <summary>Every row's value takes a finger as high as its minus and plus: 48 at least, and nothing else lies there.</summary>
    private static string? Fingers(AppModel model, Shell shell, Action<double> pump)
    {
        var window = (Window)shell.Parent!;
        foreach (var (wide, text) in new[] { (412, 1.0), (412, 1.3), (320, 1.3) })
        {
            (window.Width, window.Height, Ui.TextScale) = (wide, 915, text);
            pump(0.2);
            if (Open(model, shell, pump) is not { } editor) return "no transition";
            editor.Show(EditorTab.Position);
            Settle(editor, pump);
            var rows = editor.GetVisualDescendants().OfType<EditorRow>().Where(r => r.Opens is not null).ToList();
            if (rows.Count != 2) return $"{rows.Count} rows open a menu";
            foreach (var row in rows)
            {
                var (value, here) = (row.Opens!, $"{wide} wide, text {text}, \"{row.Value}\"");
                value.BringIntoView();
                pump(0.1);
                if (value.Bounds.Height < 48) return $"{here}: {value.Bounds.Height:F0} high";
                foreach (var y in new[] { 1, value.Bounds.Height - 1 })
                    if ((window.InputHitTest(value.TranslatePoint(new Point(value.Bounds.Width / 2, y), window)!.Value) as Visual)?.GetSelfAndVisualAncestors().Contains(value) != true) return $"{here}: at {y:F0} it isn't touched";
                if (row.Bounds.Height < 36) return $"{here}: the row is {row.Bounds.Height:F0} high";
            }
        }
        return null;
    }

    private static Ask? Question(Shell shell) => shell.GetVisualDescendants().OfType<Ask>().FirstOrDefault(q => q.IsHitTestVisible);

    /// <summary>Taps an answer of the question that is there.</summary>
    private static string? Answer(Shell shell, Action<double> pump, string text)
    {
        if (!Soon(pump, () => Question(shell) is not null)) return "it doesn't ask";
        pump(0.4);
        var words = Question(shell)!.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        if (!words.SequenceEqual([L.T("Discard your changes to this transition?"), L.T("Discard"), L.T("Cancel")])) return $"it asks \"{string.Join(", ", words)}\"";
        var window = (Window)shell.Parent!;
        var press = Question(shell)!.GetVisualDescendants().OfType<Press>().First(p => p.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == L.T(text)));
        var at = press.TranslatePoint(new Point(press.Bounds.Width / 2, press.Bounds.Height / 2), window)!.Value;
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        pump(0.4);
        return Soon(pump, () => !shell.GetVisualDescendants().OfType<Ask>().Any()) ? null : "the question stays";
    }

    /// <summary>Unchanged the editor closes at once, by the X, Back, a swipe down or a tap beside it. With changes each of them asks,
    /// once: Cancel leaves all as it was, Discard closes without saving. Save and Back to Automatic don't ask.</summary>
    private static string? Leaves(AppModel model, Shell shell, Action<double> pump)
    {
        var window = (Window)shell.Parent!;
        shell.NowPlaying.Show(false);
        pump(0.6);
        var (a, b) = Songs(model);
        TransitionChoice? Saved() => model.Flow.TransitionBetween(AppModel.FlowId(a), AppModel.FlowId(b));
        string? Swipe()
        {
            var from = new Point(window.ClientSize.Width / 2, Shell.Current.Safe.Top + 8 + 10);
            window.MouseDown(from, MouseButton.Left);
            for (var i = 1; i <= 10; i++) { window.MouseMove(from + new Point(0, i * window.ClientSize.Height * 0.06), RawInputModifiers.LeftMouseButton); pump(0.02); }
            window.MouseUp(from + new Point(0, window.ClientSize.Height * 0.6), MouseButton.Left);
            return null;
        }
        string? Beside()
        {
            var at = new Point(window.ClientSize.Width / 2, 3);
            window.MouseDown(at, MouseButton.Left);
            window.MouseUp(at, MouseButton.Left);
            return null;
        }
        foreach (var (name, leave) in new (string, Func<TransitionEditor, string?>)[]
            { ("the X", e => Tap(window, e, L.T("Cancel"))), ("Back", _ => shell.Back() ? null : "leaves the app"), ("a swipe down", _ => Swipe()), ("a tap beside it", _ => Beside()) })
        {
            if (Open(model, shell, pump) is not { } editor) return "no transition";
            var work = editor.Work;
            // Looked at the other Flow and back again: nothing was changed.
            work.Use(FlowVersion.Experimental);
            work.Use(FlowVersion.Classic);
            pump(0.2);
            if (leave(editor) is { } none) return $"{name}: {none}";
            pump(0.1);
            if (Question(shell) is not null) return $"{name} asks though nothing was changed";
            if (!Soon(pump, () => shell.IsQuiet)) return $"{name} doesn't close it";

            if (Open(model, shell, pump) is not { } changed) return "no transition";
            changed.Work.Pick(TransitionStyle.Echo);
            changed.Work.Take(8);
            pump(0.3);
            var choice = changed.Work.Choice;
            if (leave(changed) is { } missing) return $"{name}: {missing}";
            if (Answer(shell, pump, "Cancel") is { } first) return $"{name}: {first}";
            Settle(changed, pump);
            if (shell.IsQuiet || changed.Work.Choice != choice) return $"{name}: after Cancel the changes are gone";
            if (leave(changed) is { } gone) return $"{name}, again: {gone}";
            if (Answer(shell, pump, "Discard") is { } second) return $"{name}, again: {second}";
            if (!Soon(pump, () => shell.IsQuiet)) return $"{name}: Discard doesn't close it";
            if (Saved() is not null) return $"{name}: Discard saves";
        }
        // Changed in the other Flow only, or being drawn.
        if (Open(model, shell, pump) is not { } looked) return "no transition";
        looked.Work.Use(FlowVersion.Experimental);
        looked.Work.Take(8);
        looked.Work.Use(FlowVersion.Classic);
        if (!looked.Work.IsEdited) return "what was picked in the other Flow is no change";
        if (Open(model, shell, pump) is not { } drawn) return "no transition";
        drawn.Work.Customize(TransitionPart.Volume);
        pump(0.6);
        shell.Back();
        pump(0.4);
        if (Question(shell) is not null || drawn.Work.Editing is not null) return "Back asks before it leaves drawing";
        // Saved, and put back to Automatic.
        drawn.Work.StopDrawing();
        Settle(drawn, pump);
        if (Tap(window, drawn, L.T("Save")) is { } unsaved) return unsaved;
        pump(0.1);
        if (Question(shell) is not null) return "Save asks";
        if (!Soon(pump, () => shell.IsQuiet) || Saved() is null) return "Save doesn't save";
        if (Open(model, shell, pump) is not { } kept) return "no transition";
        if (kept.Work.IsEdited) return "what was saved counts as a change";
        kept.Work.Take(12);
        kept.Lines().First(l => l.Text == L.T("Back to Automatic")).Act!();
        pump(0.1);
        if (Question(shell) is not null) return "Back to Automatic asks";
        return Soon(pump, () => shell.IsQuiet) && Saved() is null ? null : "Back to Automatic keeps it";
    }

    /// <summary>Only looking at the other Flow is no change: a variant and a length stay with the Flow they are of, and closing doesn't
    /// ask. A length that was picked goes along; one that a moved song only wrote down doesn't replace a kept one.</summary>
    private static string? Looks(AppModel model, Shell shell, Action<double> pump)
    {
        var (a, b) = Songs(model);
        var (from, to, was) = (AppModel.FlowId(a), AppModel.FlowId(b), model.Flow.FlowDefault);
        try
        {
            var own = new TransitionChoice { Version = FlowVersion.Experimental, Blend = FlowBlend.Silk };
            foreach (var (name, saved, on, beats) in new (string, TransitionChoice?, FlowVersion, int)[]
            {
                ("a kept variant", own, FlowVersion.Classic, 0), ("a kept variant, Classic with 16 beats", own, FlowVersion.Experimental, 16),
                ("automatic, Classic with 16 beats", null, FlowVersion.Experimental, 16), ("Classic with 16 beats", null, FlowVersion.Classic, 16),
                ("moved by beats once", new TransitionChoice { Style = TransitionStyle.Blend, Beats = 16, OutShift = -8, InShift = 4 }, FlowVersion.Classic, 0),
            })
            {
                (model.Flow.Version, model.Flow.FlowDefault) = (on, was with { Beats = beats });
                model.Flow.SetTransition(saved, from, to);
                if (Open(model, shell, pump) is not { } editor) return "no transition";
                var (work, version) = (editor.Work, editor.Work.Version);
                (double, double, int, FlowBlend?)? Plays() => work.Plan is { } p ? (p.OutStart, p.InStart, p.Beats, p.Score?.Blend) : null;
                var (choice, plays) = (work.Choice, Plays());
                for (var i = 0; i < 2; i++)
                {
                    work.Use(version == FlowVersion.Classic ? FlowVersion.Experimental : FlowVersion.Classic);
                    pump(0.1);
                    if (work.Version == FlowVersion.Classic && work.Choice.Beats != beats) return $"{name}: Classic has {work.Choice.Beats} beats";
                    work.Use(version);
                    pump(0.1);
                }
                if (work.Choice != choice || Plays() != plays) return $"{name}: {choice} is {work.Choice} after looking at the other Flow";
                shell.Back();
                pump(0.1);
                if (Question(shell) is not null) return $"{name}: closing asks though nothing was changed";
                if (!Soon(pump, () => shell.IsQuiet)) return $"{name}: Back doesn't close it";
            }
            if (Open(model, shell, pump) is not { } picked) return "no transition";
            picked.Work.Take(8);
            picked.Work.Use(FlowVersion.Experimental);
            if (picked.Work.Choice.Beats != 8) return "a picked length doesn't go along";
            model.Flow.SetTransition(new TransitionChoice { Style = TransitionStyle.Blend, Beats = 32, OutAt = 90_000, InAt = 12_000, Version = FlowVersion.Classic }, from, to);
            if (Open(model, shell, pump) is not { } moved) return "no transition";
            var kept = moved.Work;
            kept.Use(FlowVersion.Experimental);
            pump(0.1);
            if (!kept.Choice.IsAutomaticLength || !Soon(pump, () => !kept.IsMeasuring)) return $"Experimental begins with {kept.Choice}";
            kept.Move(true, 1);
            pump(0.1);
            if (kept.Choice.IsAutomaticLength || kept.Choice.OutAt == 90_000) return $"the song isn't moved: {kept.Choice}";
            var there = kept.Choice.OutAt;
            kept.Use(FlowVersion.Classic);
            if (kept.Choice.Beats != 32 || kept.Choice.OutAt != there) return $"32 beats are {kept.Choice.Beats} after a song was moved in the other Flow";
            // Picked, then given back with Automatic: what the move writes down is nobody's pick.
            kept.Take(8);
            kept.Pick(TransitionStyle.Auto);
            kept.Move(true, 1);
            if (kept.Choice.IsAutomaticLength) return "the moved song's length isn't written down";
            var written = kept.Choice.Beats;
            kept.Use(FlowVersion.Experimental);
            pump(0.1);
            kept.Take(written == 20 ? 24 : 20);
            kept.Use(FlowVersion.Classic);
            return kept.Choice.Beats == (written == 20 ? 24 : 20) ? null : "a length picked after a move doesn't go along";
        }
        finally
        {
            model.Flow.FlowDefault = was;
        }
    }

    /// <summary>Back twice before the next picture: the question opens and is closed again, and the editor goes on.</summary>
    private static string? BackTwice(AppModel model, Shell shell, Action<double> pump)
    {
        if (Open(model, shell, pump) is not { } editor) return "no transition";
        editor.Work.Take(8);
        pump(0.3);
        shell.Back();
        if (Question(shell) is null) return "Back doesn't ask";
        shell.Back();
        if (!Soon(pump, () => !shell.GetVisualDescendants().OfType<Ask>().Any())) return "the question stays";
        if (shell.IsQuiet || !editor.Work.IsEdited) return "the editor went with it";
        shell.Back();
        return Answer(shell, pump, "Discard") ?? (Soon(pump, () => shell.IsQuiet) ? null : "Discard doesn't close it");
    }

    /// <summary>Whatever lies over the app goes also when it is closed before it began to open.</summary>
    private static string? ClosedAtOnce(AppModel model, Shell shell, Action<double> pump)
    {
        shell.NowPlaying.Show(false);
        shell.CloseOverlays();
        if (!Soon(pump, () => shell.IsQuiet)) return "something is open";
        foreach (var (name, open) in new (string, Action)[]
        {
            ("a question", () => Ask.Show("?", null, (L.T("Cancel"), false, null))), ("a question for a name", () => Ask.ForText("?", "", "", L.T("Done"), _ => { })),
            ("a menu", () => shell.Present(new GlassMenu(shell.Bar, [new MenuLine("1"), new MenuLine("2")]))),
            ("a sheet", () => shell.Present(new Sheet(new Border()))), ("a short sheet", () => shell.Present(new Sheet(new Border { Height = 200 }, asHighAsContent: true))),
            ("Auto Mode", () => shell.Present(new AutoModeView(model))),
            ("the recap", () => shell.Present(new Songless.Mobile.Pages.RecapView(OpenMusic.Core.Library.RecapSpan.Year(DateTime.Now.Year)))),
        })
        {
            open();
            shell.Back();
            for (var i = 0; i < 40 && !shell.IsQuiet; i++) pump(0.05);
            if (!shell.IsQuiet) return $"{name} stays";
        }
        return null;
    }

    /// <summary>It opens on Style; each tab shows its own page and only that, keeps its place and part, and each Flow has its
    /// own tabs.</summary>
    private static string? Tabs(AppModel model, Shell shell, Action<double> pump)
    {
        var window = (Window)shell.Parent!;
        if (Open(model, shell, pump) is not { } editor) return "no transition";
        bool Seen(string name) => Named(editor, L.T(name)) is not null;
        if (!Seen("Why This Transition") || Seen("Longer") || Seen("Filter")) return "it doesn't open on Style";
        if (Tap(window, editor, L.T("Position")) is { } a) return a;
        pump(0.5);
        if (!Soon(pump, () => Seen("Longer") && !Seen("Why This Transition") && !Seen("Filter"))) return "Position doesn't show its page";
        if (Tap(window, editor, L.T("Sound")) is { } b) return b;
        pump(0.5);
        if (!Soon(pump, () => Seen("Customize") && !Seen("Longer"))) return "Sound doesn't show its page";
        if (Tap(window, editor, L.T("Filter")) is { } c) return c;
        pump(0.4);
        if (editor.Work.Part != TransitionPart.Filter) return "Filter isn't turned to";
        foreach (var name in new[] { "Style", "Sound" }) { if (Tap(window, editor, L.T(name)) is { } d) return d; pump(0.5); }
        if (!Soon(pump, () => editor.Work.Part == TransitionPart.Filter && Named(editor, L.T("Filter")) is { IsChecked: true })) return "back at Sound it isn't Filter any more";
        editor.Work.Pick(TransitionStyle.Cut);
        pump(0.3);
        if (!Soon(pump, () => !Seen("Customize"))) return "a cut can be customized";
        editor.Work.Use(FlowVersion.Experimental);
        pump(0.6);
        if (!Soon(pump, () => !Seen("Sound") && Seen("Style") && Seen("Another Variant"))) return "Flow Experimental has the wrong tabs";
        editor.Work.Use(FlowVersion.Classic);
        pump(0.6);
        return Soon(pump, () => Seen("Sound")) ? null : "back in Flow Classic there is no Sound";
    }
}
