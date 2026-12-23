using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenMusic.Core;
using OpenMusic.Core.Mock;
using OpenMusic.Core.Support;
using Songless.Mobile.App;
using Songless.Mobile.Design;
using Songless.Mobile.Devices;
using Songless.Mobile.PlayerViews;
using H = Songless.Hub.Protocol;

/// <summary>The lyrics after a jump in the song, watched frame by frame: 80 made-up lines, some of which wrap, some of which
/// are pauses, each with a translation below.</summary>
internal sealed class LyricsChecks(AppModel model, Shell shell, Action<double> pump)
{
    private const int Count = 80;
    private const double Step = 2.4;

    /// <summary>One frame: what is lit, where the list stands and how visible it is.</summary>
    private readonly record struct Frame(double At, double Offset, double Opacity, int Lit, int Bright);

    public static IEnumerable<(string, Func<string?>)> All(AppModel model, Shell shell, Action<double> pump)
    {
        var checks = new LyricsChecks(model, shell, pump);
        return [("lyrics-jump", checks.Shown(checks.Jump)), ("lyrics-jumps-in-a-row", checks.Shown(checks.JumpsInARow)), ("lyrics-steady-line", checks.Shown(checks.SteadyLine)),
            ("lyrics-by-hand", checks.Shown(checks.ByHand)), ("lyrics-jump-reduced", checks.Shown(checks.Reduced)), ("lyrics-jump-remote", checks.Remote)];
    }

    // MARK: The checks

    /// <summary>Near and far, forward and back, playing and paused: one soft movement to the place, never past dozens of lines.</summary>
    private string? Jump()
    {
        var problems = new List<string>();
        foreach (var style in new[] { "classic", "bounce", "wave" })
        {
            model.Settings.LyricsStyle = style;
            Open();
            foreach (var plays in new[] { true, false })
            {
                if (plays) model.Player.Resume(); else model.Player.Pause();
                foreach (var line in new[] { 1, 3, 60, 61, 8, 74, 30, 47, 2 })
                {
                    var frames = Watch(1.5, () => model.Player.Seek(Time(line)));
                    if (Judge(frames, line, plays) is { } wrong) problems.Add($"{style}{(plays ? "" : ", paused")}, to line {line}: {wrong}");
                }
            }
        }
        return problems.Count == 0 ? null : string.Join("; ", problems);
    }

    /// <summary>The last of several counts, however quickly they come.</summary>
    private string? JumpsInARow()
    {
        var problems = new List<string>();
        Open();
        foreach (var gap in new[] { 0.02, 0.08, 0.15, 0.3 })
            foreach (var way in new[] { new[] { 10, 25, 40, 55, 70 }, [70, 5, 66, 12], [30, 60, 30] })
            {
                var frames = Watch(1.5, () => { foreach (var line in way[..^1]) { model.Player.Seek(Time(line)); Pump(gap); } model.Player.Seek(Time(way[^1])); });
                if (Judge(frames, way[^1], true) is { } wrong) problems.Add($"every {gap} s to {string.Join(", ", way)}: {wrong}");
            }
        return problems.Count == 0 ? null : string.Join("; ", problems);
    }

    /// <summary>ExoPlayer after a jump: it loads, plays, and its place is that of the jump for a moment more, while the
    /// player's own clock went on. The line doesn't swing back for that.</summary>
    private string? SteadyLine()
    {
        Open();
        var engine = model.Engine;
        // From here on only what is said below counts.
        model.Player.Pause();
        void Say(PlaybackEvent e) => engine.OnEvent?.Invoke(e);
        foreach (var early in new[] { 0.32, 0.36, 0.4, 0.44 })
        {
            // A little before the next line: the clock running ahead reaches it.
            var from = Time(50) - early;
            model.Player.Seek(Time(10));
            Pump(0.8);
            var lit = new List<int>();
            void Look() { if (Now(0) is { Lit: >= 0 } f && (lit.Count == 0 || lit[^1] != f.Lit)) lit.Add(f.Lit); }
            void For(double seconds) { for (var t = Stopwatch.StartNew(); t.Elapsed.TotalSeconds < seconds;) { Pump(0.01); Look(); } }
            Say(new PlaybackEvent.StateChanged(PlaybackState.Buffering));
            model.Player.Seek(from);
            Say(new PlaybackEvent.Time(from, model.Player.Duration));
            foreach (var _ in new[] { 1, 2 }) { For(0.25); Say(new PlaybackEvent.Time(from, model.Player.Duration)); }
            For(0.2);
            Say(new PlaybackEvent.StateChanged(PlaybackState.Playing));
            For(0.05);
            Say(new PlaybackEvent.Time(from, model.Player.Duration));
            For(0.25);
            Say(new PlaybackEvent.Time(from, model.Player.Duration));
            for (var i = 1; i < 6; i++) { For(0.25); Say(new PlaybackEvent.Time(from + 0.25 * i, model.Player.Duration)); }
            Say(new PlaybackEvent.StateChanged(PlaybackState.Paused));
            lit = [.. lit.SkipWhile(l => l < 40)];
            if (!lit.SequenceEqual(lit.Order())) return $"{early} s before line 50 the lines lit were {string.Join(", ", lit)}";
            if (lit is not [.., 50]) return $"{early} s before line 50, it was never lit: {string.Join(", ", lit)}";
        }
        return null;
    }

    /// <summary>A touch that scrolls nothing doesn't count as looking around. Scrolling does, for four seconds; then the
    /// lines go to the song again. A tap on a line goes there at once.</summary>
    private string? ByHand()
    {
        Open();
        var (window, scroll) = (TopLevel.GetTopLevel(shell)!, Scroll);
        var at = scroll.TranslatePoint(new Point(scroll.Bounds.Width - 12, scroll.Bounds.Height * 0.6), window)!.Value;
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        foreach (var line in new[] { 1, 3, 40 })
            if (Judge(Watch(1.5, () => model.Player.Seek(Time(line))), line, true) is { } wrong) return $"touched without scrolling, then to line {line}: {wrong}";

        void Turn(double by) { window.MouseDown(at, MouseButton.Left); window.MouseUp(at, MouseButton.Left); window.MouseWheel(at, new Vector(0, by)); Pump(0.1); }
        model.Player.Pause();
        Turn(-4);
        var left = scroll.Offset.Y;
        if (Math.Abs(left - Goal(40)) < 40) return "the wheel scrolled nothing: nothing was checked";
        model.Player.Seek(Time(60));
        Pump(2);
        if (Math.Abs(scroll.Offset.Y - left) > 1) return "the lines moved under the listener's finger";
        if (Now(0) is { Lit: not 60 } other) return $"looked around, line {other.Lit} was lit, not 60";
        Pump(4);
        if (Math.Abs(scroll.Offset.Y - Goal(60)) > 1.5) return $"four seconds later the lines stood {scroll.Offset.Y - Goal(60):F0} from their place";

        Turn(3);
        var row = Rows.Index().First(r => r.Index is > 50 and < 60 && r.Item.TranslatePoint(new Point(20, r.Item.Bounds.Height / 2), scroll) is { Y: > 150 } p && p.Y < scroll.Bounds.Height - 150);
        var tapped = row.Item.TranslatePoint(new Point(20, row.Item.Bounds.Height / 2), window)!.Value;
        return Judge(Watch(1.5, () => { window.MouseDown(tapped, MouseButton.Left); window.MouseUp(tapped, MouseButton.Left); }), row.Index, true) is { } missed ? $"a tap on line {row.Index}: {missed}" : null;
    }

    /// <summary>With the phone's animations off: straight there, nothing on the way.</summary>
    private string? Reduced()
    {
        Open();
        Motion.Reduced = true;
        try
        {
            foreach (var line in new[] { 60, 62, 4 })
            {
                var frames = Watch(0.6, () => model.Player.Seek(Time(line)));
                if (Judge(frames, line, true, leaps: true) is { } wrong) return $"to line {line}: {wrong}";
                if (frames.Select(f => f.Offset).Distinct().Count() > 2 || frames.Any(f => f.Opacity < 1)) return $"to line {line}: it moved";
            }
            return null;
        }
        finally { Motion.Reduced = false; }
    }

    /// <summary>The lines of a song another device plays: that device answers a jump late, and from where it was.</summary>
    private string? Remote()
    {
        var song = Song();
        Teach(song);
        model.Player.Pause();
        H.DeviceView Device(string id, string kind) => new() { Id = id, Name = id, Kind = kind, Online = true, Commands = [.. H.CommandKinds.Announced] };
        void Says(double seconds, bool plays = true) => model.Hub.Pretend("me", [Device("me", H.DeviceKinds.Android), Device("pc", H.DeviceKinds.Pc)],
            [new("pc", new H.PlaybackState { Track = HubTracks.ToHub(song), PositionMs = (long)(seconds * 1000), PositionAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), IsPlaying = plays, Rate = 1 })], "pc");
        try
        {
            Says(Time(4));
            Pump(0.4);
            shell.NowPlaying.ShowAtOnce(PlayerMode.Lyrics);
            Pump(1.5);
            if (shell.NowPlaying.GetVisualDescendants().OfType<RemoteLyricsView>().FirstOrDefault() is null || Rows.Count != Count) return "the other device's lines aren't there";
            foreach (var line in new[] { 60, 62, 6 })
            {
                var frames = Watch(1.6, () => Says(Time(line)));
                if (Judge(frames, line, true) is { } wrong) return $"moved there, to line {line}: {wrong}";
            }
            return null;
        }
        finally
        {
            model.Hub.Pretend("me", [Device("me", H.DeviceKinds.Android)], [], null);
            shell.NowPlaying.Show(false);
            Pump(1);
        }
    }

    // MARK: What they need

    /// <summary>Without a job of its own the headless dispatcher looks at no timer while nothing moves.</summary>
    private void Pump(double seconds)
    {
        var clock = Stopwatch.StartNew();
        do
        {
            Dispatcher.UIThread.Post(static () => { });
            pump(0.004);
        }
        while (clock.Elapsed.TotalSeconds < seconds);
    }

    private ScrollViewer Scroll => shell.NowPlaying.GetVisualDescendants().OfType<ScrollViewer>().Last(s => s.IsEffectivelyVisible && s.Content is Stack { Children.Count: >= Count });
    private List<Press> Rows => [.. ((Stack)Scroll.Content!).Children.OfType<Press>()];

    /// <summary>In the middle of nothing: a little after the line begins, so it is the line for two seconds.</summary>
    private static double Time(int line) => 4 + line * Step;

    private double Goal(int line) => Math.Clamp(Rows[line].Bounds.Center.Y + 140 - Scroll.Bounds.Height * 0.32, 0, Scroll.Extent.Height - Scroll.Viewport.Height);

    private Track Song() => model.Providers.OfType<MockProvider>().First(p => p.Id == ProviderId.YouTubeMusic).SampleTracks(12).First(t => t.Duration > 4 + Count * Step);

    private void Teach(Track song)
    {
        string Words(int i) => i % 11 == 5 ? "" : i % 7 == 3 ? $"Made-up line {i} that goes on for so long that it needs three or even four rows on a phone" : i % 5 == 1 ? $"Made-up line {i} with a second row" : $"Line {i}";
        var text = string.Join('\n', Enumerable.Range(0, Count).Select(i => TimeSpan.FromSeconds(Time(i))).Select((t, i) => string.Create(CultureInfo.InvariantCulture, $"[{(int)t.TotalMinutes:00}:{t.Seconds:00}.{t.Milliseconds / 10:00}]{Words(i)}")));
        model.Lyrics.Choose(song, new LyricsChoice(900), new LrcLibClient.Record { Id = 900, TrackName = song.Title, SyncedLyrics = text });
    }

    private Func<string?> Shown(Func<string?> check) => () =>
    {
        var (style, translates, adds) = (model.Settings.LyricsStyle, model.Settings.LyricsTranslate, model.Player.Autoplay);
        model.Settings.LyricsTranslate = true;
        try { return check(); }
        finally
        {
            (model.Settings.LyricsStyle, model.Settings.LyricsTranslate) = (style, translates);
            shell.NowPlaying.Show(false);
            model.Player.Pause();
            Pump(1);
        }
    };

    private void Open()
    {
        var song = Song();
        Teach(song);
        model.Player.Play(song, new PlaybackContext(PlaybackContextKind.Search, "love"));
        Pump(0.5);
        shell.NowPlaying.ShowAtOnce(PlayerMode.Artwork);
        shell.NowPlaying.ShowAtOnce(PlayerMode.Lyrics);
        Pump(1.5);
        if (Rows.Count != Count) throw new InvalidOperationException($"{Rows.Count} lines, not {Count}");
    }

    private Frame Now(double at)
    {
        var shown = Rows.Select(r => r.Child!.Opacity).ToList();
        var most = shown.Max();
        return new(at, Scroll.Offset.Y, Scroll.Opacity, shown.IndexOf(most), shown.Count(o => o > 0.95));
    }

    /// <summary>For so long, and long enough for a busy PC: an animation goes on by at most 0.05 s a frame.</summary>
    private List<Frame> Watch(double seconds, Action act)
    {
        act();
        var frames = new List<Frame>();
        for (var clock = Stopwatch.StartNew(); clock.Elapsed.TotalSeconds < seconds || frames.Count < seconds * 25;)
        {
            frames.Add(Now(clock.Elapsed.TotalSeconds));
            Pump(0.004);
        }
        return frames;
    }

    /// <summary>What is wrong with the way to <paramref name="line"/>.</summary>
    private string? Judge(List<Frame> frames, int line, bool plays, bool leaps = false)
    {
        var (last, goal, screen) = (frames[^1], Goal(line), Scroll.Bounds.Height);
        if (last.Lit != line) return $"line {last.Lit} is lit";
        if (last.Bright != 1) return $"{last.Bright} lines are lit";
        if (Math.Abs(last.Offset - goal) > 1.5) return $"it stands {last.Offset - goal:F0} from its place";
        if (last.Opacity < 1) return $"the lines stay at {last.Opacity:F2}";
        // How far it runs in sight, against a screen of lines.
        var (seen, blank) = (0.0, 0);
        for (var i = 1; i < frames.Count; i++)
        {
            var moved = frames[i].Offset - frames[i - 1].Offset;
            if (frames[i - 1].Opacity > 0.05 && frames[i].Opacity > 0.05) seen += Math.Abs(moved);
            if (frames[i].Opacity < 0.05) blank++;
        }
        if (seen > screen * 1.05 && !leaps) return $"it ran past {seen / screen:F1} screens of lines";
        if (blank > 8) return $"nothing was there for {blank} frames";
        return frames.Skip(25).FirstOrDefault(f => f.At > 1, last) is var late && Math.Abs(late.Offset - goal) > 6 && plays ? $"after a second it was still {late.Offset - goal:F0} away" : null;
    }
}
