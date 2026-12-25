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
        take("editor-far-set", 0.6, () => { editor ??= Open(FlowVersion.Classic); editor.Work.SetTempo(107); editor.Show(EditorTab.Position); PlaceChecks.Run(0.1); editor.ScrollTo(5000); });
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
        ("editor-tabs", () => Guarded(model, shell, pump, () => Tabs(model, shell, pump))),
    ];

    /// <summary>Sound without a beat.</summary>
    private static float[] Chord()
    {
        var sound = new float[(int)(187 * FlowAnalyzer.Rate)];
        for (var i = 0; i < sound.Length; i++) sound[i] = (float)(Math.Sin(2 * Math.PI * 330 * i / FlowAnalyzer.Rate) * 0.2);
        return sound;
    }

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

    /// <summary>Back closes drawing, then the editor. Another style or Flow ends drawing too, and the screen's edge belongs to the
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
        pump(0.6);
        if (!Soon(pump, () => shell.IsQuiet)) return "Back doesn't close the editor";
        return Soon(pump, () => ShotPlatform.Kept == edge) ? null : $"closed, it still holds the edge at {ShotPlatform.Kept}";
    }

    /// <summary>The Tempo row under a finger, in both Flows: what it and the song's title say, plus held stops where the beats meet and
    /// goes on with a new press, each change is heard by itself, the menu, TalkBack's way, and Reset Positions.</summary>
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
                if (Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(row.Opens!) is not Avalonia.Automation.Provider.IRangeValueProvider { IsReadOnly: false } range) return $"{version}: TalkBack can't move it";
                range.SetValue(range.Value - range.SmallChange);
                if (work.TempoText != "111 BPM" || Math.Abs(range.Value - 111) > 1e-6 || range.Minimum >= 111 || range.Maximum <= 126) return $"{version}: moved by TalkBack it says {Shown()}";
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
