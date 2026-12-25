using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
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

/// <summary>The transition editor with places anywhere in two made-up songs that stream: chosen, stepped, kept, measured, heard
/// and touched.</summary>
internal static class PlaceChecks
{
    private const double BpmA = 124, BpmB = 122, Length = 200;

    public static IEnumerable<(string, Func<string?>)> All(AppModel model, Shell shell, Action<Task> wait) => All(model, shell, wait, Run);

    private static IEnumerable<(string, Func<string?>)> All(AppModel model, Shell shell, Action<Task> wait, Action<double> pump) =>
    [
        ("flow-places", () => Guarded(model, shell, pump, () => Places(model, pump, wait))),
        ("flow-places-measuring", () => Guarded(model, shell, pump, () => Measuring(model, pump, wait))),
        ("flow-places-lookups", () => Lookups(model, pump, wait)),
        ("flow-places-preview", () => Guarded(model, shell, pump, () => Heard(model, shell, pump))),
        ("flow-places-moved", () => Guarded(model, shell, pump, () => MovedBefore(model, pump, wait))),
        ("flow-places-touch", () => Guarded(model, shell, pump, () => Touched(model, shell, pump))),
    ];

    internal static (Track A, Track B) Songs(AppModel model)
    {
        var tracks = model.Providers.OfType<MockProvider>().First(p => p.Id == ProviderId.YouTubeMusic).SampleTracks(5);
        return (tracks[2], tracks[3]);
    }

    internal static string? Guarded(AppModel model, Shell shell, Action<double> pump, Func<string?> check)
    {
        var flow = model.Flow;
        var (was, (a, b)) = (flow.Version, Songs(model));
        try
        {
            FlowVariety.Shared.Clear();
            flow.Version = FlowVersion.Experimental;
            FlowLab.Sample(a, FlowShots.Song(BpmA, 220, Length), streamed: true);
            FlowLab.Sample(b, FlowShots.Song(BpmB, 330, Length), streamed: true);
            return check();
        }
        finally
        {
            FlowLab.MadeUp.Until = Task.CompletedTask;
            FlowLab.Pretended = null;
            shell.CloseOverlays();
            pump(0.4);
            flow.Version = was;
            flow.SetTransition(null, AppModel.FlowId(a), AppModel.FlowId(b));
        }
    }

    /// <summary>How far a place (ms) is off the bars of a made-up song, in ms.</summary>
    private static double OffBar(int place, double bpm)
    {
        var bar = 4 * 60_000 / bpm;
        return Math.Abs(place - Math.Round(place / bar) * bar);
    }

    private static string? Places(AppModel model, Action<double> pump, Action<Task> wait)
    {
        var flow = model.Flow;
        var (a, b) = Songs(model);
        foreach (var version in new[] { FlowVersion.Experimental, FlowVersion.Classic })
        {
            flow.Version = version;
            flow.SetTransition(null, AppModel.FlowId(a), AppModel.FlowId(b));
            var read = FlowLab.MadeUp.Read;
            var work = Open();
            pump(0.5);
            if (work.CanReset || work.Choice.HasPlace || work.IsMeasuring || FlowLab.MadeUp.Read != read) return $"{version}: only opened, something was changed or measured";
            var first = work.Plan!;
            // Along the whole song, then let go in its middle: on a bar there, the next song where it was.
            foreach (var at in new[] { 170.0, 140, 120, 101.3 }) work.Slide(true, at);
            if (Math.Abs(work.Place(true) - 101.3) > 0.001) return $"{version}: under the finger the place is {work.Place(true):F2}, not 101.3";
            work.Drop(true);
            if (!Until(() => !work.IsMeasuring)) return $"{version}: the beat in the middle is never known";
            var choice = work.Choice;
            if (OffBar(choice.OutAt!.Value, BpmA) > 15 || Math.Abs(choice.OutAt.Value - 101_300) > 1000) return $"{version}: let go at 101300 it is at {choice.OutAt}, {OffBar(choice.OutAt.Value, BpmA):F0} ms off a bar";
            if (choice.InAt != TransitionPlaces.Ms(first.InStart)) return $"{version}: the next song went from {first.InStart:F3} to {choice.InAt}";
            if ((work.Plan!.Beats, work.Plan.Score?.Blend, work.Plan.Style) != (first.Beats, first.Score?.Blend, first.Style)) return $"{version}: moved, it is another transition";
            // (known by the second round)
            if (FlowLab.MadeUp.Read != read + (version == FlowVersion.Experimental ? 1 : 0)) return $"{version}: {FlowLab.MadeUp.Read - read} pieces read for one place";
            // The next song into its middle, at a bar too: both on the beat.
            work.Slide(false, 80);
            work.Drop(false);
            if (!Until(() => !work.IsMeasuring)) return $"{version}: the next song's middle is never known";
            if (OffBar(work.Choice.InAt!.Value, BpmB) > 15) return $"{version}: the next song comes in {OffBar(work.Choice.InAt.Value, BpmB):F0} ms off a bar";
            if (work.GoesByTime || Math.Abs(work.Plan!.Rate - BpmA / BpmB) > 0.004) return $"{version}: the tempos aren't matched in the middle (x{work.Plan!.Rate:F4})";

            // Whatever else is picked, both stay.
            var (outAt, inAt) = (work.Choice.OutAt!.Value, work.Choice.InAt!.Value);
            bool Stays() => (work.Choice.OutAt, work.Choice.InAt) == (outAt, inAt) && Math.Abs(work.Plan!.OutStart * 1000 - outAt) < 0.5 && Math.Abs(work.Plan.InStart * 1000 - inAt) < 0.5;
            foreach (var beats in new[] { 14, 1, 32, 64, 28, 6 })
            {
                work.Take(beats);
                if (work.Plan!.Beats != beats || !Stays()) return $"{version}: for {beats} beats it takes {work.Plan.Beats}, from {work.Plan.OutStart:F3} and {work.Plan.InStart:F3}";
            }
            work.Use(version == FlowVersion.Classic ? FlowVersion.Experimental : FlowVersion.Classic);
            if (!Stays() || work.Plan!.Beats != 6) return $"{version}: the other Flow has it elsewhere, or for {work.Plan!.Beats} beats";
            if (work.Version == FlowVersion.Experimental) work.NextVariant();
            if (!Stays()) return $"{version}: another variant is elsewhere";
            work.Use(version);
            if (!Stays()) return $"{version}: back again it is elsewhere";
            if (version == FlowVersion.Classic)
                foreach (var style in TransitionStyles.All)
                {
                    work.Pick(style);
                    if (!Stays()) return $"{style} is elsewhere";
                }
            work.Take(14);

            // Steps, and back.
            foreach (var (step, ms) in new[] { (PlaceStep.Bar, 240_000 / BpmA), (PlaceStep.Beat, 60_000 / BpmA), (PlaceStep.Quarter, 15_000 / BpmA), (PlaceStep.Fine, 10) })
            {
                work.Move(true, 1, step);
                if (Math.Abs(work.Choice.OutAt!.Value - outAt - ms) > 2 || work.Choice.InAt != inAt) return $"{version}: a step by {step} went {work.Choice.OutAt - outAt} ms";
                work.Move(true, -1, step);
                if (!Stays()) return $"{version}: a step by {step} and back isn't where it was";
            }
            work.Move(false, 1, PlaceStep.Fine);
            var shown = work.Plan!;
            work.Save();
            var again = Open();
            if (again.IsChanged || again.Version != version || again.Plan!.Beats != shown.Beats || !again.Plan.SameTiming(shown)) return $"{version}: saved and opened again it is another transition";
            again.Reset();
            if (again.Choice.HasPlace || again.CanReset || Math.Abs(again.Plan!.OutStart - first.OutStart) > 4 * 60 / BpmA * 8) return $"{version}: Reset leaves {again.Choice.OutAt} and {again.Choice.InAt}";
            work.Close();
            again.Close();
        }

        // Moved by beats before there were places: opened it is as it was, and any change leaves the songs where they are seen.
        flow.SetTransition(new TransitionChoice { Style = TransitionStyle.Blend, Beats = 16, OutShift = -4, InShift = 3, Version = FlowVersion.Classic }, AppModel.FlowId(a), AppModel.FlowId(b));
        var old = Open();
        var seen = old.Plan!;
        if (old.IsChanged || !old.CanReset) return "a transition moved by beats opens as changed";
        old.Take(12);
        if (old.Choice is not { OutShift: 0, InShift: 0 } || old.Choice.OutAt != TransitionPlaces.Ms(seen.OutStart) || old.Choice.InAt != TransitionPlaces.Ms(seen.InStart)) return "with another length, the songs moved by beats went elsewhere";
        old.Close();
        return null;

        TransitionWork Open()
        {
            var work = new TransitionWork(a, b);
            wait(work.LoadAsync());
            return work;
        }
        bool Until(Func<bool> done) => PlaceChecks.Until(pump, done);
    }

    /// <summary>Moved by beats before there were places, on a phone that shares with an iPhone: counted back from the length the
    /// service says, here as in playback, and moved on from there. The same once the iPhone has written the places down.</summary>
    private static string? MovedBefore(AppModel model, Action<double> pump, Action<Task> wait)
    {
        var flow = model.Flow;
        var (a, b) = Songs(model);
        var (idA, idB) = (AppModel.FlowId(a), AppModel.FlowId(b));
        var moved = new TransitionChoice { Style = TransitionStyle.Blend, Beats = 16, OutShift = -8, InShift = 4, Version = FlowVersion.Classic };
        try
        {
            var elsewhere = 0;
            foreach (var stated in new[] { 199.0, 200, 201, 202 })
            {
                a = a with { Duration = stated };
                double At(bool shares)
                {
                    if (shares) model.Hub.Pretend("me", [], [], null);
                    else model.Hub.StopPretending();
                    var seen = Open();
                    seen.Close();
                    return seen.Place(true);
                }
                flow.SetTransition(moved, idA, idB);
                var (own, shared) = (At(false), At(true));
                var infos = (A: FlowLab.Info(a)!, B: FlowLab.Info(b)!);
                var played = FlowTempo.Plan(infos.A, infos.B, Length, moved, true, null, 1, 1, edges: new FlowEdges(0, Length, 0, Length, false, TransitionPlaces.MovedLength(stated, Length)))!;
                if (Math.Abs(shared - played.OutStart) > 0.0005) return $"stated {stated} s it plays at {played.OutStart:F3}, the editor shows {shared:F3}";
                if (Math.Abs(own - shared) > 0.5) elsewhere++;

                var written = moved with { OutAt = TransitionPlaces.Ms(played.OutStart), InAt = TransitionPlaces.Ms(played.InStart) };
                foreach (var choice in new[] { moved, written })
                {
                    flow.SetTransition(choice, idA, idB);
                    var work = Open();
                    if (work.IsChanged || !work.CanReset) return "it opens as changed";
                    if (Math.Abs(work.Place(true) - shared) > 0.0006 || Math.Abs(work.Place(false) - played.InStart) > 0.0006) return $"with {choice} it is at {work.Place(true):F3}, not {shared:F3}";
                    work.Move(true, -2, PlaceStep.Bar);
                    if (!Until(pump, () => !work.IsMeasuring)) return "the beat there is never known";
                    if (Math.Abs(work.Place(true) - shared + 8 * 60 / BpmA) > 0.003 || Math.Abs(work.Place(false) - played.InStart) > 0.0006)
                        return $"two bars earlier it went from {shared:F3} to {work.Place(true):F3}, the next song from {played.InStart:F3} to {work.Place(false):F3}";
                    work.Save();
                    work.Close();
                    if (flow.TransitionBetween(idA, idB) is not { OutShift: 0, InShift: 0, Beats: 16, Style: TransitionStyle.Blend } saved || saved.OutAt != TransitionPlaces.Ms(work.Place(true)) || saved.InAt != written.InAt)
                        return $"saved: {flow.TransitionBetween(idA, idB)}";
                }
            }
            return elsewhere > 0 ? null : "the stated length never makes a difference";
        }
        finally
        {
            model.Hub.StopPretending();
        }

        TransitionWork Open()
        {
            var work = new TransitionWork(a, b);
            wait(work.LoadAsync());
            return work;
        }
    }

    private static string? Measuring(AppModel model, Action<double> pump, Action<Task> wait)
    {
        var (a, b) = Songs(model);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        FlowLab.MadeUp.Until = gate.Task;
        var work = new TransitionWork(a, b);
        wait(work.LoadAsync());
        var (beats, way) = (work.Plan!.Beats, work.Plan.Score?.Blend);
        work.Slide(true, 100.9);
        work.Drop(true);
        pump(0.6);
        if (!work.IsMeasuring || Math.Abs(work.Place(true) - 100.9) > 0.001) return "while its beat is measured the song isn't where it was put";
        if ((work.Plan.Beats, work.Plan.Score?.Blend) != (beats, way)) return "while the beat is measured it is another transition";
        // Stepped meanwhile: it stays there, no bar pulls at it.
        work.Move(true, 1, PlaceStep.Fine);
        // And one that is no longer needed is let go.
        work.Slide(false, 90);
        pump(0.5);
        work.Slide(false, 150);
        work.Drop(false);
        pump(0.5);
        gate.SetResult();
        if (!Until(pump, () => !work.IsMeasuring)) return "the beat never comes";
        if (work.Choice.OutAt != 100_910) return $"stepped to 100910 while the beat was measured, it is at {work.Choice.OutAt}";
        if (OffBar(work.Choice.InAt!.Value, BpmB) > 15) return "let go before the beat was known, the next song isn't on a bar";
        work.Close();

        // Saved and closed before the beat is known: it is finished all the same.
        var flow = model.Flow;
        foreach (var refuses in new[] { false, true })
        {
            FlowLab.Sample(a, FlowShots.Song(BpmA, 220, Length), streamed: true, refuses: refuses);
            FlowLab.Sample(b, FlowShots.Song(BpmB, 330, Length), streamed: true);
            gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            FlowLab.MadeUp.Until = gate.Task;
            work = new TransitionWork(a, b);
            wait(work.LoadAsync());
            beats = work.Plan!.Beats;
            work.Slide(true, 100.9);
            work.Drop(true);
            pump(0.6);
            if (!work.IsMeasuring) return "it isn't measured";
            work.Save();
            work.Close();
            TransitionChoice? Saved() => flow.TransitionBetween(AppModel.FlowId(a), AppModel.FlowId(b));
            if (Saved()?.OutAt != 100_900) return $"saved before the beat is known it is at {Saved()?.OutAt}";
            gate.SetResult();
            if (refuses)
            {
                pump(1);
                if (Saved()?.OutAt != 100_900) return "saved, and no beat to be had, it went elsewhere";
            }
            else if (!Until(pump, () => Saved()?.OutAt != 100_900) || OffBar(Saved()!.OutAt!.Value, BpmA) > 15) return $"saved before the beat was known, it is {OffBar(Saved()!.OutAt!.Value, BpmA):F0} ms off a bar";
            else if (Saved() is not { Blend: not null } done || done.Beats != beats) return $"saved before the beat was known, its way or length is missing: {Saved()}";
            flow.SetTransition(null, AppModel.FlowId(a), AppModel.FlowId(b));
        }

        // The sound around it can't be had: by time, where it was put.
        FlowLab.Sample(a, FlowShots.Song(BpmA, 220, Length), streamed: true, refuses: true);
        work = new TransitionWork(a, b);
        wait(work.LoadAsync());
        work.Slide(true, 100.9);
        work.Drop(true);
        if (!Until(pump, () => !work.IsMeasuring)) return "refused, it measures on and on";
        if (work.Choice.OutAt != 100_900 || !work.GoesByTime) return $"without a beat it is at {work.Choice.OutAt}, by time: {work.GoesByTime}";
        var read = FlowLab.MadeUp.Read;
        pump(1);
        work.Move(true, 1, PlaceStep.Fine);
        pump(0.6);
        if (FlowLab.MadeUp.Read != read) return "refused, it is asked for again";
        work.Close();
        return null;
    }

    /// <summary>Two streams through the app's own decoder: places in their middles are measured from the links that were asked
    /// for when the editor opened, a minute each, and what the editor's preview asks for is asked once.</summary>
    private static string? Lookups(AppModel model, Action<double> pump, Action<Task> wait)
    {
        var (beats, decoder) = (model.Beats, model.Decoder);
        var (a, b) = Songs(model) is var (x, y) ? (x with { ProviderID = "lookup-a", Duration = Length }, y with { ProviderID = "lookup-b", Duration = Length }) : default;
        try
        {
            var source = new Streams();
            var read = new List<(double From, double? To, bool Exact)>();
            model.Decoder = new SongDecoder(source, (stream, _) => Task.FromResult<ISongAudio?>(new Sound(stream, read)));
            model.Beats = new FlowAnalyzer(null, model.Decoder) { AudioOf = model.Downloads.AudioId };
            var work = new TransitionWork(a, b);
            wait(work.LoadAsync());
            if (work.Plan is null) return "nothing planned";
            pump(0.5);
            var asked = source.Asked;
            if (!read.Any(r => r.From > 0) || read.Any(r => r.From > 0 && !r.Exact)) return $"an end isn't read from exactly where it begins: {string.Join(", ", read)}";
            read.Clear();
            foreach (var (first, at, bpm) in new[] { (true, 101.3, BpmA), (false, 80.2, BpmB), (true, 60.4, BpmA) })
            {
                work.Slide(first, at);
                work.Drop(first);
                if (!Until(pump, () => !work.IsMeasuring)) return "never measured";
                if (OffBar((first ? work.Choice.OutAt : work.Choice.InAt)!.Value, bpm) > 15) return $"put at {at} s it isn't on a bar";
            }
            work.Close();
            if (source.Asked != asked) return $"{source.Asked - asked} links were asked for to measure places";
            return read.Count is 2 or 3 && read.All(r => r.Exact && r.To - r.From <= TransitionPlaces.Stretch + 0.01) ? null : $"read: {string.Join(", ", read)}";
        }
        finally
        {
            (model.Beats, model.Decoder) = (beats, decoder);
        }
    }

    private sealed class Streams : IStreamResolver
    {
        public int Asked;
        public Task<PlayableStream> ResolveStreamAsync(Track track, bool forceRefresh, CancellationToken ct)
        {
            Interlocked.Increment(ref Asked);
            return Task.FromResult(new PlayableStream(new Uri($"https://made.up/{track.ProviderID}")) { AudioId = track.Id, Duration = Length });
        }
    }

    private sealed class Sound(PlayableStream stream, List<(double, double?, bool)> read) : ISongAudio
    {
        private readonly float[] _sound = FlowShots.Song(stream.Url.AbsolutePath.EndsWith('a') ? BpmA : BpmB, 220, Length);
        public float[] Decode(double from, double? to, CancellationToken ct, bool exact = false)
        {
            lock (read) read.Add((from, to, exact));
            return _sound[(int)(from * FlowAnalyzer.Rate)..(int)(Math.Min(to ?? Length, Length) * FlowAnalyzer.Rate)];
        }
        public void Dispose() { }
    }

    /// <summary>With the timers, which measure and play what was changed.</summary>
    internal static void Run(double seconds)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < end)
        {
            DownloadChecks.Loop(0.02);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }

    internal static bool Until(Action<double> pump, Func<bool> done)
    {
        // A busy PC takes its time.
        for (var i = 0; i < 600 && !done(); i++) pump(0.05);
        return done();
    }

    internal sealed class Preview : ITransitionPreview
    {
        public double? Position => 0;
        public bool IsOver { get; private set; }
        public Task StartAsync(Track a, Track b, CancellationToken ct) => Task.CompletedTask;
        public void Dispose() => IsOver = true;
    }

    /// <summary>Each change plays by itself, once.</summary>
    private static string? Heard(AppModel model, Shell shell, Action<double> pump)
    {
        var (a, b) = Songs(model);
        var plays = 0;
        FlowLab.Pretended = () => { plays++; return new Preview(); };
        var editor = new TransitionEditor(a, b);
        model.ShowSheet(editor);
        var work = editor.Work;
        if (!Until(pump, () => !work.IsLoading && work.Plan is not null)) return "no transition";
        pump(1.2);
        if (plays != 0) return "opening it plays";
        foreach (var (name, change) in new (string, Action)[]
        {
            ("a step", () => work.Move(true, -1)), ("a length", () => work.Take(12)), ("a variant", work.NextVariant), ("Classic", () => work.Use(FlowVersion.Classic)),
            ("a style", () => work.Pick(TransitionStyle.Echo)), ("a part", () => work.SetMix(m => m with { Effect = MixEffect.None })), ("a tempo", () => work.StepTempo(true)), ("Reset", work.Reset),
        })
        {
            plays = 0;
            change();
            pump(1);
            if (plays != 1) return $"{name} played {plays} times";
        }
        FlowLab.Stop();
        plays = 0;
        for (var i = 0; i < 5; i++) { work.Move(true, -1); pump(0.1); }
        pump(1);
        if (plays != 1) return $"five steps in a row played {plays} times";

        // Under a finger and while it is measured: not yet.
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        FlowLab.MadeUp.Until = gate.Task;
        FlowLab.Stop();
        plays = 0;
        work.Slide(true, 90);
        pump(1);
        if (plays != 0) return "it plays under the finger";
        work.Drop(true);
        pump(1);
        if (plays != 0 || !work.IsMeasuring) return "it plays before the beat is known";
        gate.SetResult();
        if (!Until(pump, () => plays > 0)) return "measured, it doesn't play";
        pump(1);
        return plays == 1 ? null : $"measured, it played {plays} times";
    }

    /// <summary>Fingers on the whole songs and on the box, and what TalkBack has of them.</summary>
    private static string? Touched(AppModel model, Shell shell, Action<double> pump)
    {
        var (a, b) = Songs(model);
        var window = (Window)shell.Parent!;
        var editor = new TransitionEditor(a, b);
        model.ShowSheet(editor);
        var work = editor.Work;
        if (!Until(pump, () => !work.IsLoading && work.Plan is not null)) return "no transition";
        pump(0.8);
        editor.Show(EditorTab.Position);
        pump(0.4);
        var strips = editor.GetVisualDescendants().OfType<SongOverview>().ToList();
        if (strips.Count != 2) return $"{strips.Count} whole songs to see";
        // Tapped at three quarters of the first, a quarter of the second.
        foreach (var (strip, first, part) in new[] { (strips[0], true, 0.5), (strips[1], false, 0.25) })
        {
            strip.BringIntoView();
            pump(0.2);
            Point On(double x, double y = 0.5) => strip.TranslatePoint(new Point(strip.Bounds.Width * x, strip.Bounds.Height * y), window)!.Value;
            window.MouseDown(On(part), MouseButton.Left);
            window.MouseUp(On(part), MouseButton.Left);
            pump(0.1);
            if (Math.Abs(work.Place(first) - part * Length) > 1.2) return $"tapped at {part * Length} s, it is at {work.Place(first):F1}";
            if (!Until(pump, () => !work.IsMeasuring)) return "never measured";
            // Up and down is the page's.
            var was = work.Place(first);
            window.MouseDown(On(0.8), MouseButton.Left);
            for (var i = 1; i < 8; i++) window.MouseMove(On(0.8) + new Point(i, 8 * i), RawInputModifiers.LeftMouseButton);
            window.MouseUp(On(0.8) + new Point(8, 64), MouseButton.Left);
            pump(0.3);
            if (Math.Abs(work.Place(first) - was) > 0.001) return "scrolling over it moves the song";
            strip.BringIntoView();
            pump(0.2);
            // Dragged by its frame.
            var at = was / Length;
            window.MouseDown(On(at), MouseButton.Left);
            for (var i = 1; i <= 10; i++) window.MouseMove(On(at + 0.02 * i), RawInputModifiers.LeftMouseButton);
            var under = work.Place(first);
            window.MouseUp(On(at + 0.2), MouseButton.Left);
            if (Math.Abs(under - was - 0.2 * Length) > 1) return $"dragged by {0.2 * Length} s it went {under - was:F1}";
            if (!Until(pump, () => !work.IsMeasuring)) return "never measured";
            // TalkBack.
            var peer = ControlAutomationPeer.CreatePeerForElement(strip);
            if (peer.GetName() != L.T(first ? "Ending song" : "Next song") || peer.GetHelpText() != SongOverview.Clock(work.Place(first))) return $"it is read as \"{peer.GetName()}, {peer.GetHelpText()}\"";
            peer.GetProvider<IRangeValueProvider>()!.SetValue(60);
            if (!Until(pump, () => !work.IsMeasuring) || Math.Abs(work.Place(first) - 60) > 1.2) return $"set to 60 s it is at {work.Place(first):F1}";
        }
        foreach (var (name, first, later) in new[] { ("Ending song", true, true), ("Ending song", true, false), ("Next song", false, true), ("Next song", false, false) })
        {
            var button = Named($"{L.T(name)}, {L.T(later ? "Later" : "Earlier")}");
            if (button is null) return $"no button for {name}";
            var (was, other) = (work.Place(first), work.Place(!first));
            button.OnTap!();
            if (later != work.Place(first) > was || work.Place(!first) != other) return $"{name}: the button went from {was:F2} to {work.Place(first):F2}";
        }
        var beats = work.Plan!.Beats;
        Named(L.T("Longer"))!.OnTap!();
        if (work.Plan!.Beats != beats + 1) return $"longer than {beats} beats is {work.Plan.Beats}";
        Named(L.T("Shorter"))!.OnTap!();
        // The box's edge: from bar to bar.
        work.Take(14);
        var deck = editor.GetVisualDescendants().OfType<TransitionDeck>().Single();
        pump(0.3);
        var plan = work.Plan!;
        var scale = deck.Bounds.Width / (plan.Length + 2 * TransitionDeck.Around(plan));
        var edge = deck.TranslatePoint(new Point(deck.Bounds.Width / 2 + plan.Length / 2 * scale, deck.Bounds.Height / 2), window)!.Value;
        window.MouseDown(edge, MouseButton.Left);
        for (var i = 1; i <= 8; i++) window.MouseMove(edge + new Point(i * plan.Beat * scale * 0.7, 0), RawInputModifiers.LeftMouseButton);
        window.MouseUp(edge + new Point(8 * plan.Beat * scale * 0.7, 0), MouseButton.Left);
        pump(0.2);
        if (work.Plan!.Beats != 20) return $"14 beats, the edge pulled by 5.6: {work.Plan.Beats}, not 20";
        return work.Longest is >= 1 and <= TransitionChoice.MostBeats ? null : $"up to {work.Longest} beats";

        Press? Named(string name) => editor.GetVisualDescendants().OfType<Press>().FirstOrDefault(p => AutomationProperties.GetName(p) == name);
    }
}
