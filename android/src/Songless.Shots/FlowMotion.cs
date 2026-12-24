using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using OpenMusic.Core;
using Songless.Mobile.App;
using Songless.Mobile.Audio;
using Songless.Mobile.Design;
using Songless.Mobile.PlayerViews;

/// <summary>How a transition's mark moves on the progress bar, its words between the times and its line in the queue: frame
/// by frame, with a clock of their own (<see cref="Motion.Now"/>), as checks and as pictures (songless-shots folder
/// motion).</summary>
internal static class FlowMotion
{
    private const double Frame = 1 / 60.0;
    private static readonly TimeSpan Zero = TimeSpan.FromHours(1);

    /// <summary>The player paused in the first of two songs with covers of their own, and nothing moving.</summary>
    private sealed class Stage : IDisposable
    {
        private readonly AppModel _model;
        private readonly Shell _shell;
        private readonly Action<double> _pump;
        private double _at;
        private bool _held;

        public Stage(AppModel model, Shell shell, Action<double> pump, IReadOnlyList<Track> songs, PlayerMode mode = PlayerMode.Artwork)
        {
            (_model, _shell, _pump) = (model, shell, pump);
            FlowMarker.Mark = null;
            A = songs[0];
            B = songs.First(t => t.Provider == A.Provider && t.Artwork != A.Artwork);
            C = songs.First(t => t.Provider == A.Provider && t.Artwork != A.Artwork && t.Artwork != B.Artwork);
            model.Play([A, B, C, .. songs.Where(t => t.Id != A.Id && t.Id != B.Id && t.Id != C.Id)], new PlaybackContext(PlaybackContextKind.Playlist, "Late Night Drive"), 0);
            foreach (var track in new[] { A, B, C })
                for (var palette = ArtworkPalette.LoadAsync(track.Artwork); !palette.IsCompleted;) pump(0.02);
            pump(0.6);
            shell.NowPlaying.ShowAtOnce(mode);
            model.Player.Pause();
            Length = model.Player.Duration ?? A.Duration ?? 200;
            model.Player.Seek(Length * 0.4);
            pump(1);
            Bar = Find<SongBar>().FirstOrDefault()!;
            Mark = new FlowMark { TrackId = A.Id, NextId = B.Id, Start = Length * 0.8, End = Length * 0.9, NextStart = 1, NextEnd = 1 + Length * 0.1, Length = Length * 0.1, Blend = FlowBlend.Harmonic };
            Motion.Now = Zero;
        }

        public Track A { get; }
        public Track B { get; }
        public Track C { get; }
        public double Length { get; }
        public FlowMark Mark { get; }
        public SongBar Bar { get; }
        public Scrubber Scrubber => Find<Scrubber>().Single();
        public FlowCapsule Capsule => Scrubber.Flow;
        public IEnumerable<T> Find<T>() => _shell.NowPlaying.GetVisualDescendants().OfType<T>();
        public (Rect Place, double Open)[] Drawn => [.. Capsule.Drawn];

        /// <summary>So much later, with the frames in between: a <see cref="Motion.Clock"/> waits for one that comes late.</summary>
        public void Later(double seconds)
        {
            for (; seconds > Motion.LongestStep && seconds < 1; seconds -= Frame) Next(Frame);
            Next(seconds);
        }

        /// <summary>One frame, so much later.</summary>
        public void Next(double seconds)
        {
            _at += seconds;
            if (_held && _model.Player.IsPlaying) Hold();
            Motion.Now = Zero + TimeSpan.FromSeconds(_at);
            _pump(0.02);
        }

        /// <summary>Something begins: its first frame is the one it starts from.</summary>
        public void Do(Action what)
        {
            what();
            Later(0);
        }

        /// <summary>The next song comes in: the mark first, as the engine does it, then the song.</summary>
        public void Begin(bool marked = true)
        {
            FlowMarker.Mark = marked ? Mark with { Begun = true } : null;
            _model.Jump(_model.Player.UpNext[0].Uid);
            Hold();
        }

        public void Release() => _held = false;

        /// <summary>A song that was jumped to plays once it is loaded: pictures take longer than its transition.</summary>
        private void Hold()
        {
            _held = true;
            _model.Player.Pause();
            _model.Player.Seek(3);
        }

        public void Dispose()
        {
            Later(5);
            Motion.Now = null;
            ShotPlatform.IsCalm = false;
            FlowMarker.Mark = null;
            _pump(0.6);
        }
    }

    private static IReadOnlyList<Track> Songs(AppModel model) => [.. model.Mixes.Sorted.SelectMany(m => m.Tracks).DistinctBy(t => t.Id)];

    public static string? Mark(AppModel model, Shell shell, Action<double> pump)
    {
        using var s = new Stage(model, shell, pump, Songs(model));
        var bar = s.Scrubber.Bounds.Width;
        var whole = new Rect(bar * 0.8, 0, bar * 0.1, 8);
        var said = new List<string>();
        (Rect Place, double Open)[] last = [];

        // Every frame until so many seconds later: no step larger than the curves make them, and never two at one place.
        string? Watch(string what, double seconds, double most = 0.2, int count = 1)
        {
            for (var t = Frame; t < seconds + Frame / 2; t += Frame)
            {
                s.Later(Frame);
                var now = s.Drawn;
                if (now.Length > count) return $"{what}: {now.Length} capsules after {t:F2} s";
                if (now.Length == last.Length)
                    for (var i = 0; i < now.Length; i++)
                    {
                        var (a, b) = (last[i], now[i]);
                        var step = Math.Max(Math.Abs(a.Place.X - b.Place.X), Math.Abs(a.Place.Right - b.Place.Right));
                        if (Math.Abs(a.Open - b.Open) > most || step > bar * 0.02) return $"{what}: a jump after {t:F2} s, {a} to {b}";
                    }
                else if (last.Length > now.Length && last[0].Open > most) return $"{what}: one was gone all at once, {last[0]}";
                last = now;
            }
            return null;
        }
        bool Whole((Rect Place, double Open) p, Rect at) => p.Open == 1 && Math.Abs(p.Place.X - at.X) < 0.01 && Math.Abs(p.Place.Width - at.Width) < 0.01 && Math.Abs(p.Place.Height - 8) < 0.01;

        // It comes out of the line, about its middle.
        s.Do(() => FlowMarker.Mark = s.Mark);
        last = s.Drawn;
        if (last is not [var first] || first.Open != 0 || Math.Abs(first.Place.Height - 4) > 0.01 || Math.Abs(first.Place.Width - whole.Width * 0.35) > 0.01 || Math.Abs(first.Place.Center.X - whole.Center.X) > 0.01) return $"it comes from {string.Join(' ', last)}";
        if (Watch("coming", 0.3) is { } a1) return a1;
        if (Math.Abs(last[0].Open - 0.875) > 0.01 || Math.Abs(last[0].Place.Center.X - whole.Center.X) > 0.01) return $"half way it is {last[0]}";
        // Called off on the way, and planned again before it is gone: the same one, from where it is.
        s.Do(() => FlowMarker.Mark = null);
        if (Watch("called off while coming", 0.2) is { } a2) return a2;
        s.Do(() => FlowMarker.Mark = s.Mark);
        if (Watch("planned again while going", 0.62) is { } a3) return a3;
        if (s.Drawn is not [var there] || !Whole(there, whole)) return $"it came to {string.Join(' ', s.Drawn)}";
        if (s.Capsule.IsMoving) return "it is there, and still something runs";

        // Planned anew: both ends glide; again on the way; and a plan that only trembles starts nothing.
        var other = s.Mark with { Start = s.Length * 0.6, End = s.Length * 0.75 };
        s.Do(() => FlowMarker.Mark = other);
        if (Watch("gliding", 0.25) is { } b1) return b1;
        if (Math.Abs(last[0].Place.X - bar * 0.7) > 1 || last[0].Open != 1) return $"half way to another place it is {last[0]}";
        s.Do(() => FlowMarker.Mark = other with { Start = other.Start + 0.02 });
        if (Watch("trembling", 0.27) is { } b2) return b2;
        if (s.Capsule.IsMoving) return "a trembling plan began the way anew";
        s.Do(() => FlowMarker.Mark = other);
        if (s.Capsule.IsMoving) return "a trembling plan sets it moving";
        s.Do(() => FlowMarker.Mark = s.Mark);
        if (Watch("gliding back", 0.2) is { } b3) return b3;
        s.Do(() => FlowMarker.Mark = other);
        if (Watch("turned round on the way", 0.52) is { } b4) return b4;
        if (s.Drawn is not [var moved] || !Whole(moved, new Rect(bar * 0.6, 0, bar * 0.15, 8))) return $"it glided to {string.Join(' ', s.Drawn)}";
        // Sought: it stays where it is.
        s.Do(() => model.Player.Seek(s.Length * 0.2));
        if (s.Capsule.IsMoving || !Whole(s.Drawn[0], new Rect(bar * 0.6, 0, bar * 0.15, 8))) return "seeking moves it";

        // The next song is there: the old one goes with its bar, the new one grows from its left end, then shines once.
        last = s.Drawn;
        s.Do(() => s.Begin());
        if (s.Drawn is not [var old, var fresh] || old != last[0]) return $"at the beginning there are {string.Join(' ', s.Drawn)}";
        var from = fresh.Place.X;
        if (fresh.Open != 0) return $"the new one begins as {fresh}";
        last = s.Drawn;
        if (Watch("beginning", 0.17, most: 0.35, count: 2) is { } c1) return c1;
        if (s.Drawn is not [var alone]) return "the last song's is still there after 0.17 s";
        if (Math.Abs(alone.Place.X - from) > 0.01) return $"its left end went from {from:F2} to {alone.Place.X:F2}";
        if (Watch("growing", 0.45) is { } c2) return c2;
        if (s.Drawn[0].Open != 1 || !s.Capsule.IsMoving) return "it doesn't shine once it is there";
        if (Watch("shining", 0.95) is { } c3) return c3;
        if (s.Capsule.IsMoving) return "it shines for more than 0.9 s";
        // Over: back into the line, about its middle.
        var middle = s.Drawn[0].Place.Center.X;
        s.Do(() => FlowMarker.Mark = null);
        if (Watch("going", 0.35) is { } d1) return d1;
        if (Math.Abs(s.Drawn[0].Place.Center.X - middle) > 0.01) return "it doesn't go about its middle";
        if (Watch("gone", 0.07) is { } d2) return d2;
        if (s.Drawn.Length != 0 || s.Capsule.IsMoving) return "it isn't gone after 0.4 s";

        // Called off while it shines: nothing goes on running for a glint that isn't there any more.
        var drawn = 0;
        var shining = new FlowCapsule(s.Scrubber, () => { drawn++; s.Scrubber.InvalidateVisual(); }, () => true);
        shining.Update(null, s.B.Id, 3);
        shining.Update(s.Mark with { Begun = true }, s.B.Id, 3);
        s.Later(0);
        s.Later(0.7);
        if (shining.Drawn.ToArray() is not [{ Open: 1 }] || !shining.IsMoving) return $"by itself it doesn't shine, there is {string.Join(' ', shining.Drawn)}";
        shining.Update(null, s.B.Id, 3);
        s.Later(0);
        s.Later(0.45);
        drawn = 0;
        s.Later(0.2);
        if (drawn > 0) return $"it is gone, and the bar is drawn {drawn} times for it";

        // The app hangs for a moment as it comes: it goes on from there and doesn't leap.
        s.Do(() => FlowMarker.Mark = s.Mark with { TrackId = s.B.Id, NextId = s.C.Id });
        s.Next(Frame);
        s.Next(0.4);
        if (s.Drawn is not [{ Open: > 0.1 and < 0.35 }]) return $"after a frame that came late there is {string.Join(' ', s.Drawn)}";
        s.Do(() => FlowMarker.Mark = null);
        s.Later(0.45);

        // Out of sight: no movement, there at once; and the switch in Settings.
        shell.NowPlaying.IsVisible = false;
        s.Do(() => FlowMarker.Mark = s.Mark with { TrackId = s.B.Id, NextId = s.C.Id });
        if (s.Capsule.IsMoving) return "it moves where nobody sees it";
        shell.NowPlaying.IsVisible = true;
        s.Later(Frame);
        if (s.Drawn is not [{ Open: 1 }] || s.Capsule.IsMoving) return "seen again, it isn't simply there";
        s.Do(() => { model.Settings.FlowMarker = false; FlowMarker.Redraw(); });
        last = s.Drawn;
        var problem = Watch("turned off", 0.42);
        model.Settings.FlowMarker = true;
        return problem ?? (s.Drawn.Length == 0 ? null : "turned off, it stays");
    }

    /// <summary>"Remove animations": in its place at once, only fading; a new place is a crossfade; no glint.</summary>
    public static string? Calm(AppModel model, Shell shell, Action<double> pump)
    {
        using var s = new Stage(model, shell, pump, Songs(model));
        ShotPlatform.IsCalm = true;
        var bar = s.Scrubber.Bounds.Width;
        s.Do(() => FlowMarker.Mark = s.Mark);
        s.Later(0.1);
        if (s.Drawn is not [{ Open: > 0 and < 1 } coming] || Math.Abs(coming.Place.Width - bar * 0.1) > 0.01 || Math.Abs(coming.Place.Height - 8) > 0.01) return $"it comes as {string.Join(' ', s.Drawn)}";
        s.Later(0.11);
        if (s.Drawn is not [{ Open: 1 }] || s.Capsule.IsMoving) return "it isn't there after 0.2 s";
        s.Do(() => FlowMarker.Mark = s.Mark with { Start = s.Length * 0.5, End = s.Length * 0.6 });
        s.Later(0.1);
        if (s.Drawn is not [{ Open: > 0 and < 1 } was, { Open: > 0 and < 1 } now] || Math.Abs(was.Place.X - bar * 0.8) > 0.01 || Math.Abs(now.Place.X - bar * 0.5) > 0.01) return $"to a new place there are {string.Join(' ', s.Drawn)}";
        s.Later(0.11);
        s.Do(() => s.Begin());
        s.Later(0.21);
        if (s.Drawn is not [{ Open: 1 }] || s.Capsule.IsMoving) return $"begun, there are {string.Join(' ', s.Drawn)}, or something runs still";
        var words = s.Find<FlowLine>().Single().Words;
        return words.Drawn.ToArray() is [{ Clear: 1, Below: 0 }] ? null : "the words aren't in their place";
    }

    /// <summary>Between the times: up from below, past each other when the transition begins, back down.</summary>
    public static string? Words(AppModel model, Shell shell, Action<double> pump)
    {
        using var s = new Stage(model, shell, pump, Songs(model));
        var line = s.Find<FlowLine>().Single();
        var bar = s.Bar.Bounds;
        model.Player.Seek(s.Mark.Start - 5);
        s.Do(() => FlowMarker.Mark = s.Mark);
        if (line.Words.Drawn.ToArray() is not [{ Clear: 0, Below: 6 }]) return "they don't begin clear and 6 below";
        s.Later(0.1);
        if (line.Words.Drawn.ToArray() is not [{ Clear: > 0.5 and < 1, Below: > 0 and < 3 }]) return $"after 0.1 s: {string.Join(' ', line.Words.Drawn)}";
        s.Later(0.26);
        if (line.Words.Drawn.ToArray() is not [{ Clear: 1, Below: 0 } soon]) return "they aren't there after 0.35 s";
        // Another second: only the digits.
        s.Do(() => model.Player.Seek(s.Mark.Start - 3.5));
        if (line.Words.Drawn.ToArray() is not [{ Clear: 1, Below: 0 } later] || later.Text == soon.Text) return "a second later something moves";
        // Called off for a moment: the same words come back, from where they are.
        s.Do(() => FlowMarker.Mark = null);
        s.Later(0.2);
        if (line.Words.Drawn.ToArray() is not [{ Clear: > 0 and < 1, Below: > 0 } leaving]) return $"called off: {string.Join(' ', line.Words.Drawn)}";
        s.Do(() => FlowMarker.Mark = s.Mark);
        if (line.Words.Drawn.ToArray() is not [var back] || Math.Abs(back.Clear - leaving.Clear) > 0.001 || Math.Abs(back.Below - leaving.Below) > 0.001) return $"planned again: {string.Join(' ', line.Words.Drawn)}, not {leaving}";
        s.Later(0.36);
        if (line.Words.Drawn.ToArray() is not [{ Clear: 1, Below: 0 }]) return "planned again, they don't come back";
        // The song follows its mark a frame later: the old words go up all the same, and are gone when the new ones can be read.
        s.Do(() => FlowMarker.Mark = s.Mark with { Begun = true });
        s.Next(Frame);
        s.Do(() => s.Begin());
        for (var t = Frame; t < 0.34; t += Frame)
        {
            s.Next(Frame);
            var both = line.Words.Drawn.ToArray();
            if (both.Length > 2 || both.Count(w => w.Clear > 0.35) > 1) return $"beginning, after {t:F2} s: {string.Join(' ', both)}";
            if (t < 0.15 && (both is not [{ Below: < 0 } old, { Below: > 0 } way] || old.Text != later.Text || !way.Text!.StartsWith(L.T("Flow") + " · "))) return $"beginning: {string.Join(' ', both)}";
        }
        s.Later(0.05);
        if (line.Words.Drawn.ToArray() is not [{ Clear: 1, Below: 0 }]) return "the old words are still there";
        s.Do(() => FlowMarker.Mark = null);
        s.Later(0.25);
        if (line.Words.Drawn.ToArray() is not [{ Clear: > 0 and < 1, Below: > 0 }] || line.IsHitTestVisible) return $"going: {string.Join(' ', line.Words.Drawn)}";
        s.Later(0.11);
        if (line.IsVisible) return "it isn't gone after 0.35 s";
        // Out of sight on the way: they are where they belong.
        var third = s.Mark with { TrackId = s.B.Id, NextId = s.C.Id };
        s.Release();
        model.Player.Seek(third.Start - 5);
        s.Do(() => FlowMarker.Mark = third);
        s.Later(0.1);
        shell.NowPlaying.IsVisible = false;
        var hidden = line.Words.Drawn.ToArray();
        shell.NowPlaying.IsVisible = true;
        if (hidden is not [{ Clear: 1, Below: 0 }]) return $"hidden on the way: {string.Join(' ', hidden)}";
        return s.Bar.Bounds == bar ? null : $"the bar moved from {bar} to {s.Bar.Bounds}";
    }

    /// <summary>The queue's line: the rows below slide, and stand where they belong before and after.</summary>
    public static string? Queue(AppModel model, Shell shell, Action<double> pump)
    {
        using var s = new Stage(model, shell, pump, Songs(model), PlayerMode.Queue);
        var line = s.Find<FlowQueueLine>().Single();
        var row = (Control)line.GetVisualAncestors().First(v => v.GetType().Name == "QueueRow");
        var rows = ((Panel)row.Parent!).Children;
        var below = rows[rows.IndexOf(row) + 1];
        double Y() => below.TranslatePoint(default, shell)!.Value.Y;
        var closed = Y();
        s.Do(() => FlowMarker.Mark = s.Mark);
        if (Math.Abs(Y() - closed) > 0.01) return $"the rows below jump by {Y() - closed:F1}";
        var was = Y();
        string? Slide(double seconds, int way)
        {
            for (var t = Frame; t < seconds + Frame / 2; t += Frame)
            {
                s.Later(Frame);
                if ((Y() - was) * way is < -0.01 or > 4) return $"the rows below step by {Y() - was:F1} after {t:F2} s";
                was = Y();
            }
            return null;
        }
        if (Slide(0.2, 1) is { } a) return a;
        // Called off on the way: back from there.
        s.Do(() => FlowMarker.Mark = null);
        if (Math.Abs(Y() - was) > 0.01) return "called off, the rows jump";
        if (Slide(0.1, -1) is { } b) return b;
        s.Do(() => FlowMarker.Mark = s.Mark);
        if (Slide(0.37, 1) is { } c) return c;
        if (Math.Abs(Y() - closed - line.Tall) > 0.01 || below.RenderTransform is not null) return $"open, the rows are {Y() - closed:F1} lower, not {line.Tall}";
        s.Do(() => FlowMarker.Mark = null);
        if (Slide(0.37, -1) is { } d) return d;
        if (Math.Abs(Y() - closed) > 0.01 || line.IsVisible || below.RenderTransform is not null) return $"closed again, the rows are {Y() - closed:F1} lower";
        // Taken out of the window while it closes: its room is gone when it is back.
        s.Do(() => FlowMarker.Mark = s.Mark);
        s.Later(0.4);
        s.Do(() => FlowMarker.Mark = null);
        s.Later(0.1);
        var list = (Panel)row.Parent!;
        var at = rows.IndexOf(row);
        list.Children.RemoveAt(at);
        s.Later(0.1);
        list.Children.Insert(at, row);
        s.Later(0.1);
        return !line.IsVisible && Math.Abs(Y() - closed) < 0.01 ? null : $"taken out while it closed, it keeps {Y() - closed:F1}";
    }

    // MARK: Pictures

    /// <summary>Each movement as a strip of its frames, three times as large.</summary>
    public static void Pictures(string folder, Action<double> pump, AppModel model, Shell shell, IReadOnlyList<Track> songs, Window window)
    {
        const double scale = 3;
        // From one picture straight to the next.
        var longest = Motion.LongestStep;
        Motion.LongestStep = 1;
        window.SetRenderScaling(scale);
        using (var s = new Stage(model, shell, pump, songs))
        {
            Control Bar() => s.Bar;
            Console.WriteLine($"one frame of the bar: {Cost(s)} bytes without a mark");
            s.Do(() => FlowMarker.Mark = s.Mark);
            Strip("1-comes", Bar, 0, 0.05, 0.1, 0.2, 0.35, 0.6);
            Console.WriteLine($"one frame of the bar: {Cost(s)} bytes at rest");
            s.Do(() => FlowMarker.Mark = s.Mark with { Start = s.Length * 0.55, End = s.Length * 0.72 });
            s.Later(0.001);
            Console.WriteLine($"one frame of the bar: {Cost(s)} bytes while it glides");
            s.Later(-0.001);
            Strip("2-glides", Bar, 0, 0.1, 0.2, 0.25, 0.3, 0.4, 0.5);
            s.Do(() => FlowMarker.Mark = s.Mark with { Start = s.Length * 0.55, End = s.Length * 0.72, NextId = s.C.Id });
            Strip("3-colors", Bar, 0, 0.12, 0.25, 0.38, 0.5);
            s.Do(() => FlowMarker.Mark = null);
            Strip("4-goes", Bar, 0, 0.1, 0.2, 0.28, 0.34, 0.38, 0.41);
            var near = s.Mark with { Start = s.Length * 0.8, End = s.Length * 0.9 };
            model.Player.Seek(near.Start - 0.6);
            s.Do(() => FlowMarker.Mark = near);
            Strip("5-words-come", Bar, 0, 0.05, 0.1, 0.2, 0.35, 0.6);
            s.Do(() => s.Begin());
            Strip("6-begins", Bar, 0, 0.05, 0.1, 0.15, 0.2, 0.25, 0.3, 0.35, 0.6);
            Strip("7-glint", Bar, 0.62, 0.66, 0.7, 0.76, 0.84, 0.95, 1.1, 1.51);
            s.Do(() => FlowMarker.Mark = null);
            Strip("8-over", Bar, 0, 0.1, 0.2, 0.28, 0.34, 0.38, 0.41);
            s.Do(() => FlowMarker.Mark = s.Mark with { TrackId = s.B.Id, NextId = s.C.Id });
            s.Later(2);
            s.Do(() => s.Begin(marked: false));
            Strip("9-skipped", Bar, 0, 0.05, 0.08, 0.11, 0.13, 0.16);

            void Strip(string name, Func<Control> of, params double[] times) => Draw(s, name, of, times);
        }
        using (var s = new Stage(model, shell, pump, songs, PlayerMode.Queue))
        {
            s.Do(() => FlowMarker.Mark = s.Mark);
            Draw(s, "queue-1-comes", Queue, [0, 0.05, 0.1, 0.2, 0.35]);
            s.Do(() => FlowMarker.Mark = null);
            Draw(s, "queue-2-goes", Queue, [0, 0.15, 0.25, 0.31, 0.36]);
            Control Queue() => s.Find<FlowQueueLine>().Single().GetVisualAncestors().OfType<Panel>().First(v => v.GetType().Name == "QueueRow");
        }
        using (var s = new Stage(model, shell, pump, songs))
        {
            ShotPlatform.IsCalm = true;
            s.Do(() => FlowMarker.Mark = s.Mark);
            Draw(s, "calm-1-comes", () => s.Bar, [0, 0.05, 0.1, 0.15, 0.2]);
            s.Do(() => FlowMarker.Mark = s.Mark with { Start = s.Length * 0.55, End = s.Length * 0.72 });
            Draw(s, "calm-2-new-place", () => s.Bar, [0, 0.05, 0.1, 0.15, 0.2]);
        }

        // The phone on its side: the same bar.
        var (wide, tall) = (window.Width, window.Height);
        (window.Width, window.Height) = (tall, wide);
        pump(0.3);
        using (var s = new Stage(model, shell, pump, songs))
        {
            model.Player.Seek(s.Mark.Start - 5);
            s.Do(() => FlowMarker.Mark = s.Mark);
            Draw(s, "sideways-comes", () => s.Bar, [0, 0.1, 0.2, 0.6]);
            var path = Path.Combine(folder, "sideways.png");
            using var all = window.CaptureRenderedFrame()!;
            all.Save(path);
            Console.WriteLine(path);
        }
        (window.Width, window.Height) = (wide, tall);
        pump(0.3);
        window.SetRenderScaling(1);
        Motion.LongestStep = longest;

        // What drawing it once leaves for the garbage collector.
        static long Cost(Stage s)
        {
            var bar = s.Scrubber;
            using var bitmap = new RenderTargetBitmap(new PixelSize(400, 50));
            using var into = bitmap.CreateDrawingContext();
            bar.Render(into);
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 100; i++) bar.Render(into);
            return (GC.GetAllocatedBytesForCurrentThread() - before) / 100;
        }

        // From the whole player, so that what is behind and around it is in the picture too.
        void Draw(Stage s, string name, Func<Control> of, double[] times)
        {
            var control = of();
            var place = new Rect(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);
            place = new Rect(0, place.Y - 6, window.Width, Math.Max(place.Height, 46) + (name.StartsWith("queue") ? 90 : 6));
            var frames = new List<WriteableBitmap>();
            var at = times[0] >= 0.61 ? 0.6 : 0.0;
            foreach (var time in times)
            {
                s.Later(time - at);
                at = time;
                frames.Add(window.CaptureRenderedFrame()!);
            }
            using var strip = new RenderTargetBitmap(new PixelSize((int)((place.Width + 60) * scale), (int)((place.Height + 4) * scale * times.Length)), new Vector(96 * scale, 96 * scale));
            using (var context = strip.CreateDrawingContext())
            {
                context.FillRectangle(Brushes.Black, new Rect(0, 0, 10000, 10000));
                for (var i = 0; i < times.Length; i++)
                {
                    var y = i * (place.Height + 4);
                    context.DrawImage(frames[i], place * scale, new Rect(60, y, place.Width, place.Height));
                    context.DrawText(new FormattedText($"{times[i]:0.00} s", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("fonts:Inter#Inter"), 13, Brushes.White), new Point(8, y + place.Height / 2 - 8));
                }
            }
            var path = Path.Combine(folder, name + ".png");
            strip.Save(path);
            foreach (var frame in frames) frame.Dispose();
            Console.WriteLine(path);
        }
    }
}
