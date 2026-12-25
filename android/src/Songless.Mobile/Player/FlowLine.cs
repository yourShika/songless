using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenMusic.Core;
using OpenMusic.Core.Support;
using Songless.Mobile.Audio;

namespace Songless.Mobile.PlayerViews;

// What shows a transition, whichever Flow plans it: all of it reads the one FlowMark the engine keeps in FlowMarker.

/// <summary>The two songs of a mark, and the way to their transition editor.</summary>
internal static class FlowSongs
{
    public static Track? Of(string id)
    {
        var player = AppModel.Current.Player;
        if (player.Current is { } current && current.Id == id) return current;
        return player.Queue.FirstOrDefault(e => e.Track.Id == id)?.Track ?? player.ListeningHistory.FirstOrDefault(p => p.Track.Id == id)?.Track;
    }

    public static void Edit(FlowMark? mark)
    {
        if (mark is null || Of(mark.TrackId) is not { } a || Of(mark.NextId) is not { } b) return;
        Haptics.Selection();
        AppModel.Current.ShowSheet(new TransitionEditor(a, b));
    }

    /// <summary>"Transition at 3:58 · Harmonic Blend · 11 s" (a cut has no length), and shorter for where that doesn't
    /// fit: the words before the time go first, which the wand says too, then the way's name; when and how long stay. One made for the
    /// two songs: "Your Transition at 3:58 · 11 s", and shorter "3:58 · Your Transition · 11 s".</summary>
    public static string[] Words(FlowMark mark)
    {
        var (time, way) = (Ui.Clock(mark.Start), FlowText.Way(mark));
        if (mark.IsOwn)
        {
            var own = L.F("Your Transition at %@", time);
            return mark.Length >= 0.5 && FlowText.Seconds(mark.Length) is var seconds ? [$"{own} · {seconds}", $"{time} · {way} · {seconds}", $"{time} · {way}", time] : [own, $"{time} · {way}", time];
        }
        var at = L.F("Transition at %@", time);
        return mark.Length >= 0.5 && FlowText.Seconds(mark.Length) is var length
            ? [$"{at} · {way} · {length}", $"{time} · {way} · {length}", $"{at} · {length}", $"{time} · {way}", at] : [$"{at} · {way}", $"{time} · {way}", at];
    }
}

/// <summary>The stretch of the progress bar where both songs play: a capsule from the one's colour to the other's. It grows
/// out of the bar's line and goes back into it, glides when the transition is planned anew, and shines once when it begins;
/// the line makes room in step (<see cref="FlowMarkMotion"/>). With Reduce Motion it only fades.</summary>
internal sealed class FlowCapsule
{
    /// <summary>Its room to the line on both sides, and its least width: twice its height, or it looks like a knob.</summary>
    private const double Gap = 1.5, Least = 16;
    /// <summary>More of them at once only where one skips on and on: the oldest, all but gone, makes way.</summary>
    private const int Most = 4;
    /// <summary>How far the glint shines to each side, in widths of the capsule.</summary>
    private const double Reach = 0.4;

    private static readonly IBrush Shine = Across(Colors.White.Fade(0), Colors.White.Fade(0.6), Colors.White.Fade(0));

    private readonly Visual _owner;
    private readonly Action _changed;
    private readonly Func<bool> _seen;
    private readonly List<Piece> _pieces = new(Most + 1);
    private Piece? _here;
    private Song _from, _to;
    private double _width, _length;
    private bool _shown;

    /// <summary>One of the two songs' covers. Known: it was looked at, so no <see cref="Ink"/> means it has none.</summary>
    private readonly record struct Song(string? Id, Color? Ink, bool Known);

    /// <param name="seen">Whether anybody sees the bar now: if not, everything is at its end at once.</param>
    public FlowCapsule(Visual owner, Action changed, Func<bool> seen) => (_owner, _changed, _seen) = (owner, changed, seen);

    /// <summary>What was drawn last, for the checks: the capsules (the one that stays last) and how much there is of each.</summary>
    internal IEnumerable<(Rect Place, double Open)> Drawn => _pieces.Select(p => (p.Drawn, p.Open));
    internal bool IsMoving => _pieces.Any(p => p.IsMoving);

    /// <summary>What is to be seen now. The colours come when the covers are known; until then it is white.</summary>
    public void Update(FlowMark? mark, string? song, double position)
    {
        var range = AppModel.Current.Settings.FlowMarker ? mark?.Range(song) : null;
        // Over, and not taken away yet.
        if (mark is { Begun: true } && range is { } r && position >= r.End) range = null;
        // Another song's bar: what still stands of the last one's goes quickly, from where it was.
        for (var i = _pieces.Count - 1; i >= 0; i--) if (_pieces[i].Song != song) _pieces[i].Sweep();
        if (_here is { IsGoing: true }) _here = null;
        if (range is not { } at || song is null || mark is null)
        {
            _here?.Go();
            _here = null;
        }
        else
        {
            if (_here is not null && _here.Begun != mark.Begun)
            {
                // (Repeat One: the same song's bar, back at its start.)
                if (mark.Begun) _here.Sweep(); else _here.Go();
                _here = null;
            }
            // One that was only just going comes back, instead of a second one beside it.
            if (_here is null && !Motion.Calm && _pieces.FindLast(p => p.Song == song && p.Begun == mark.Begun && !p.IsSwept) is { } back) (_here = back).Come();
            if (_here is not null && !_here.Move(at.Start, at.End, _length > 0 ? _width / _length : 0))
            {
                // Reduce Motion: the new place fades in while the old one fades out.
                _here.Go();
                _here = null;
            }
            if (_here is null)
            {
                if (_pieces.Count >= Most) Gone(_pieces[0]);
                _pieces.Add(_here = new Piece(_owner, _changed, Gone, song, mark.Begun, at.Start, at.End));
                _here.Come();
            }
            Colour(mark);
        }
        // The first look at it, or nobody looks.
        if (!_shown || !_seen()) Settle();
        _shown = true;
    }

    /// <summary>Everything at its end.</summary>
    public void Settle()
    {
        if (_pieces.Count == 0) return;
        for (var i = _pieces.Count - 1; i >= 0; i--) if (_pieces[i].IsGoing) Gone(_pieces[i]);
        _here?.Settle();
        _changed();
    }

    private void Gone(Piece piece)
    {
        _pieces.Remove(piece);
        // Its glint or its way may take longer: nothing of it is left to be drawn for.
        piece.Settle();
    }

    private void Colour(FlowMark mark)
    {
        // Both first, then their colours: never one song's with the other's before.
        var (from, to) = (_from.Id != mark.TrackId, _to.Id != mark.NextId);
        if (from) _from = Look(mark.TrackId);
        if (to) _to = Look(mark.NextId);
        Paint();
        if (from && !_from.Known) Load(_from.Id!, true);
        if (to && !_to.Known) Load(_to.Id!, false);

        static Song Look(string id) => ArtworkPalette.Cached(FlowSongs.Of(id)?.Artwork) is { } known ? new(id, Ink(known), true) : new(id, null, false);
    }

    private async void Load(string id, bool from)
    {
        var palette = await ArtworkPalette.LoadAsync(FlowSongs.Of(id)?.Artwork);
        if ((from ? _from : _to).Id != id) return;
        if (from) _from = new(id, Ink(palette), true); else _to = new(id, Ink(palette), true);
        Paint();
        if (!_seen()) Settle();
    }

    private void Paint()
    {
        if (_here is null) return;
        var colored = AppModel.Current.Settings.SongColoredProgress;
        // Another next song: the colours that are there stay until its cover was looked at, not white in between.
        if (colored && _here.IsPainted && !(_from.Known && _to.Known)) return;
        if (colored && _from.Ink is { } a && _to.Ink is { } b) _here.Paint(a, b);
        else _here.Paint(Colors.White.Fade(0.9), Colors.White.Fade(0.8));
    }

    /// <summary>A cover's colour as the bar shows it; null: it has none.</summary>
    public static Color? Ink(ArtworkPalette? palette) => palette is { IsColorful: true } p ? p.Accent.Mix(Colors.White, 0.25) : null;

    private static IBrush Across(params ReadOnlySpan<Color> colors)
    {
        var stops = new ImmutableGradientStop[colors.Length];
        for (var i = 0; i < stops.Length; i++) stops[i] = new(i / (stops.Length - 1.0), colors[i]);
        return new ImmutableLinearGradientBrush(stops, startPoint: new RelativePoint(0, 0.5, RelativeUnit.Relative), endPoint: new RelativePoint(1, 0.5, RelativeUnit.Relative));
    }

    /// <summary>The bar's line, drawn by <paramref name="line"/> around the capsules, and the capsules in it.</summary>
    public void Draw(DrawingContext context, Rect bar, double length, double played, Action line)
    {
        (_width, _length) = (bar.Width, length);
        if (_pieces.Count == 0 || length <= 0) { line(); return; }
        // The line stops short of a capsule, so that it reads as a part of its own: as far as there is one.
        Span<(double From, double To, double Open)> rooms = stackalloc (double, double, double)[_pieces.Count];
        Span<double> edges = stackalloc double[2 * _pieces.Count + 2];
        edges[1] = bar.Width;
        for (var i = 0; i < _pieces.Count; i++)
        {
            var (place, open) = (_pieces[i].Lay(bar, length), _pieces[i].Open);
            rooms[i] = (Math.Max(0, place.X - Gap * open), Math.Min(bar.Width, place.Right + Gap * open), open);
            (edges[2 * i + 2], edges[2 * i + 3]) = (rooms[i].From, rooms[i].To);
        }
        edges.Sort();
        for (var i = 1; i < edges.Length; i++) Part(context, bar, edges[i - 1], edges[i], rooms, line);
        foreach (var piece in _pieces) piece.Draw(context, bar.Width * played);
    }

    /// <summary>One part of the line, between two capsules or under them.</summary>
    private static void Part(DrawingContext context, Rect bar, double from, double to, ReadOnlySpan<(double From, double To, double Open)> rooms, Action line)
    {
        if (to - from <= 0) return;
        var (strength, beside, middle) = (1.0, 0.0, (from + to) / 2);
        foreach (var room in rooms)
        {
            if (middle > room.From && middle < room.To) strength *= 1 - room.Open;
            else if (from == room.To || to == room.From) beside = Math.Max(beside, room.Open);
        }
        // (a sliver left beside a capsule, at the very start or end, would only look like a crumb)
        strength *= 1 - beside * (1 - Math.Clamp((to - from - 2) / 2, 0, 1));
        if (strength <= 0.002) return;
        using (context.PushClip(new Rect(from, bar.Y - 20, to - from, bar.Height + 40)))
        using (context.PushOpacity(strength)) line();
    }

    /// <summary>One capsule from coming to gone. Each of its movements goes on from what is on screen when it begins.</summary>
    private sealed class Piece
    {
        private static readonly FlowMarkMotion.Place Whole = new(0, 1);

        private readonly Motion _open, _glide, _flow, _shine;
        private readonly Action<Piece> _gone;
        /// <summary>How much of it there is, in widths of its own: on the way from one to the other.</summary>
        private FlowMarkMotion.Place _was, _will;
        /// <summary>Where it lies, seconds of the song.</summary>
        private FlowMarkMotion.Place _left, _goal;
        private (Color From, Color To) _ink, _inkWas, _inkWill;
        private IBrush? _brush;
        /// <summary>Its place on the bar, 0…1: of a song that isn't there any more, the last one drawn.</summary>
        private double _x, _wide;
        private bool _calm, _shone;

        public Piece(Visual owner, Action changed, Action<Piece> gone, string song, bool begun, double start, double end)
        {
            (Song, Begun, _gone) = (song, begun, gone);
            _left = _goal = new(start, end);
            _was = _will = FlowMarkMotion.Folded(Whole, begun);
            void Step(double _) => changed();
            _open = new Motion(owner, Step) { Fades = true };
            _flow = new Motion(owner, Step) { Fades = true };
            (_glide, _shine) = (new Motion(owner, Step), new Motion(owner, Step));
            foreach (var clock in new[] { _open, _glide, _flow }) clock.Set(1);
        }

        public string Song { get; }
        public bool Begun { get; }
        public bool IsGoing { get; private set; }
        public bool IsSwept { get; private set; }
        public bool IsPainted => _brush is not null;
        public bool IsMoving => _open.IsRunning || _glide.IsRunning || _flow.IsRunning || _shine.IsRunning;
        public Rect Drawn { get; private set; }

        private FlowMarkMotion.Place Shape => IsGoing ? FlowMarkMotion.Go(_was, _will, _open.Value) : FlowMarkMotion.Come(_was, _will, _open.Value);
        /// <summary>0: only the line. 1: all there.</summary>
        public double Open => Shape.Open;

        public void Come()
        {
            _was = Shape;
            (IsGoing, _will, _calm) = (false, Whole, Motion.Calm);
            _open.Clock(_calm ? FlowMarkMotion.CalmSeconds : FlowMarkMotion.ComeSeconds, Glint);
        }

        /// <summary>Both songs play and it is there: one glint over it.</summary>
        private void Glint()
        {
            if (!Begun || _shone || _calm) return;
            _shone = true;
            _shine.Clock(FlowMarkMotion.GlintSeconds);
        }

        public void Go() => Leave(FlowMarkMotion.GoSeconds);

        /// <summary>Its song's bar is gone: it goes where it was seen last.</summary>
        public void Sweep()
        {
            if (IsSwept) return;
            IsSwept = true;
            Leave(FlowMarkMotion.SkipSeconds);
        }

        private void Leave(double seconds)
        {
            var now = Shape;
            _calm |= Motion.Calm;
            (IsGoing, _was, _will) = (true, now, FlowMarkMotion.Folded(Whole));
            _open.Clock(_calm ? FlowMarkMotion.CalmSeconds : seconds, () => _gone(this));
        }

        /// <param name="scale">Points a second.</param>
        /// <returns>False: it doesn't glide, another one takes its place.</returns>
        public bool Move(double start, double end, double scale)
        {
            // The plan trembles: less than a point is no movement, and none begins anew for it.
            var far = Math.Max(Math.Abs(start - _goal.Start), Math.Abs(end - _goal.End)) * scale >= 1;
            if (far && Motion.Calm) return false;
            if (far)
            {
                _left = Lies;
                _glide.Clock(FlowMarkMotion.MoveSeconds);
            }
            _goal = new(start, end);
            return true;
        }

        private FlowMarkMotion.Place Lies => FlowMarkMotion.Move(_left, _goal, _glide.Value);

        public void Paint(Color from, Color to)
        {
            if (!IsPainted)
            {
                (_inkWas, _inkWill) = ((from, to), (from, to));
                Mix();
                return;
            }
            if (_inkWill == (from, to)) return;
            (_inkWas, _inkWill) = (_ink, (from, to));
            _flow.Clock(Motion.Calm ? FlowMarkMotion.CalmSeconds : FlowMarkMotion.ColorSeconds);
        }

        private IBrush Mix()
        {
            var now = (_inkWas.From.Mix(_inkWill.From, _flow.Value), _inkWas.To.Mix(_inkWill.To, _flow.Value));
            if (_brush is null || now != _ink) (_ink, _brush) = (now, Across(now.Item1, now.Item2));
            return _brush;
        }

        public void Settle()
        {
            foreach (var clock in (ReadOnlySpan<Motion>)[_open, _glide, _flow, _shine]) if (clock.IsRunning) clock.Set(1);
            // No glint later for a beginning nobody saw.
            _shone = true;
        }

        /// <summary>Where it is on the bar now.</summary>
        public Rect Lay(Rect bar, double length)
        {
            if (!IsSwept && bar.Width > 0)
            {
                var lies = Lies;
                var from = bar.Width * Math.Clamp(lies.Start / length, 0, 1);
                var wide = Math.Max(Least, bar.Width * Math.Clamp(lies.End / length, 0, 1) - from);
                (_x, _wide) = (Math.Clamp(from, 0, Math.Max(0, bar.Width - wide)) / bar.Width, wide / bar.Width);
            }
            var shape = _calm ? Whole : Shape;
            var tall = shape.Height(bar.Height, bar.Height * 2);
            return Drawn = new Rect(bar.Width * (_x + _wide * shape.Start), bar.Center.Y - tall / 2, bar.Width * _wide * shape.Width, tall);
        }

        /// <param name="played">How far the song has played on the bar (points).</param>
        public void Draw(DrawingContext context, double played)
        {
            var (place, open) = (Drawn, Open);
            if (open <= 0 || place.Width <= 0) return;
            var (round, ink) = (new RoundedRect(place, place.Height / 2), Mix());
            // What was played of it at full strength, the rest quieter. (A clip ends at whole pixels: around the capsule it
            // keeps clear of its edges, or they would move in steps.)
            var done = Math.Clamp(played, place.X, place.Right);
            if (done > place.X)
                using (context.PushClip(new Rect(place.X - 1, place.Y - 1, done - place.X + (done < place.Right ? 1 : 2), place.Height + 2)))
                using (context.PushOpacity(open)) context.DrawRectangle(ink, null, round);
            if (done < place.Right)
                using (context.PushClip(new Rect(done > place.X ? done : place.X - 1, place.Y - 1, place.Right - done + (done > place.X ? 1 : 2), place.Height + 2)))
                using (context.PushOpacity(open * 0.55)) context.DrawRectangle(ink, null, round);
            if (!_shine.IsRunning) return;
            var middle = place.X + place.Width * FlowMarkMotion.Glint(_shine.Value, Reach);
            using (context.PushClip(round))
            using (context.PushOpacity(open)) context.DrawRectangle(Shine, null, new Rect(middle - place.Width * Reach, place.Y, 2 * Reach * place.Width, place.Height));
        }
    }
}

/// <summary>The wand and a line of words that comes up into its place and goes back the same way; when it says something
/// else, the old words go up and out while the new ones come from below. Transforms and opacity only.</summary>
internal sealed class FlowWords : Panel
{
    private readonly Func<TextBlock> _make;
    private readonly double _icon;
    private readonly Action _changed;
    private readonly List<Line> _lines = [];
    private Line? _now;

    /// <param name="make">A line's text, with its look.</param>
    /// <param name="changed">The first words came, or the last ones are gone.</param>
    public FlowWords(double icon, Func<TextBlock> make, Action changed) => (_icon, _make, _changed) = (icon, make, changed);

    /// <summary>The words that stay.</summary>
    public TextBlock? Words => _now?.Text;
    /// <summary>Nothing of them is to be seen.</summary>
    public bool IsEmpty => _lines.TrueForAll(l => !l.Row.IsVisible);
    /// <summary>For the checks: how clear each line is, and how far below its place.</summary>
    internal IEnumerable<(string? Text, double Clear, double Below)> Drawn => _lines.Where(l => l.Row.IsVisible).Select(l => (l.Text.Text, l.Row.Opacity, l.Shift.Y));

    /// <param name="what">What they are about. The same: only the digits change. Something else takes the old words' place.</param>
    public void Say(string words, string what, bool seen)
    {
        if (_now is { } old && old.What == what) { old.Text.Text = words; return; }
        // Said again on the way out: they come back from where they are, instead of a second time beside themselves.
        var line = _lines.Find(l => l.Row.IsVisible && l.What == what) ?? _lines.Find(l => !l.Row.IsVisible);
        if (line is null)
        {
            _lines.Add(line = new Line(this, _make(), _icon));
            Children.Add(line.Row);
        }
        // Up and out: also those on their way back down (the song's change comes in two steps, now and then a frame apart).
        var passes = false;
        foreach (var other in _lines)
            if (other != line && other.Row.IsVisible)
            {
                passes = true;
                if (!other.IsPassed) other.Go(-1, seen);
            }
        (line.Text.Text, line.What) = (words, what);
        line.Row.HorizontalAlignment = HorizontalAlignment;
        (_now, var first) = (line, IsEmpty);
        line.Come(seen, passes);
        if (first) _changed();
    }

    public void Quiet(bool seen)
    {
        _now?.Go(1, seen);
        _now = null;
    }

    /// <summary>Everything at its end: nobody looks.</summary>
    public void Settle()
    {
        foreach (var line in _lines) line.Settle();
    }

    private void Gone()
    {
        if (IsEmpty) _changed();
    }

    private sealed class Line
    {
        private readonly FlowWords _all;
        private readonly Motion _clock;
        private (double Clear, double Below) _was = (0, FlowMarkMotion.WordsRise), _will;
        private bool _comes, _passes, _calm;
        private Action? _done;

        public Line(FlowWords all, TextBlock text, double icon)
        {
            (_all, Text) = (all, text);
            Row = Ui.Row(5, Ui.Icon("wand.and.stars", icon, text.Foreground), text);
            (Row.RenderTransform, Row.IsVisible) = (Shift, false);
            _clock = new Motion(all, Place) { Fades = true };
        }

        public TextBlock Text { get; }
        public Stack Row { get; }
        public TranslateTransform Shift { get; } = new();
        /// <summary>What it says now, or said last.</summary>
        public string? What { get; set; }
        /// <summary>On its way up and out, past other words.</summary>
        public bool IsPassed => !_comes && _passes;

        /// <param name="passes">Others are still there.</param>
        public void Come(bool seen, bool passes)
        {
            (double Clear, double Below) here = Row.IsVisible ? (Row.Opacity, Shift.Y) : (0, FlowMarkMotion.WordsRise);
            (_was, _will, _comes, _passes) = (Motion.Calm ? (here.Clear, 0) : here, (1, 0), true, passes && !Row.IsVisible);
            Row.IsVisible = true;
            Run(seen, null);
        }

        /// <param name="way">1: back down, as it came. -1: up, past what comes.</param>
        public void Go(int way, bool seen)
        {
            (_was, _comes, _passes) = ((Row.Opacity, Shift.Y), false, way < 0);
            _will = (0, Motion.Calm ? _was.Below : way * FlowMarkMotion.WordsRise);
            Run(seen, () => { Row.IsVisible = false; _all.Gone(); });
        }

        private void Run(bool seen, Action? done)
        {
            _calm = Motion.Calm;
            Place(0);
            _done = done;
            if (seen) _clock.Clock(Motion.Calm ? FlowMarkMotion.CalmSeconds : FlowMarkMotion.WordsSeconds, done);
            else End();
        }

        public void Settle()
        {
            if (_clock.IsRunning) End();
        }

        private void End()
        {
            _clock.Set(1);
            _done?.Invoke();
        }

        private void Place(double at)
        {
            // They pass each other in the same line: the old words are all but gone when the new ones can be read (the same
            // shares on Windows).
            if (_passes && !_calm) at = _comes ? (at - 0.35) / 0.65 : at / 0.6;
            var part = _comes || _passes ? FlowMarkMotion.EaseOut(at) : FlowMarkMotion.EaseIn(at);
            Row.Opacity = _was.Clear + (_will.Clear - _was.Clear) * part;
            Shift.Y = _was.Below + (_will.Below - _was.Below) * part;
        }
    }
}

/// <summary>Between the two times under the progress bar: a countdown shortly before a transition, and which way it goes
/// while both play. Nothing else moves for it; a tap opens the two songs' transition.</summary>
internal sealed class FlowLine : Panel
{
    private readonly FlowWords _words;
    private readonly Action _seen;
    private string? _said;
    private bool _told;

    /// <param name="seen">It came or went.</param>
    public FlowLine(Action seen)
    {
        _seen = seen;
        _words = new FlowWords(Scrubber.TimeSize + 1, () => new TextBlock
        {
            FontSize = Scrubber.TimeSize, FontWeight = FontWeight.Medium, Foreground = Look.White(0.85), VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, FontFeatures = [FontFeature.Parse("tnum")],
        }, () => IsVisible = !_words!.IsEmpty) { HorizontalAlignment = HorizontalAlignment.Center };
        Children.Add(new Press
        {
            Shrink = 0.96, OnTap = () => FlowSongs.Edit(FlowMarker.Mark),
            // What can be touched reaches down to the buttons, not up: there the bar is dragged.
            Child = _words.Frame(height: 22).Pad(0, 0, 0, 10),
        });
        (IsVisible, IsHitTestVisible) = (false, false);
    }

    public bool Shows => _said is not null;
    internal FlowWords Words => _words;

    /// <param name="seen">Whether anybody sees it come or go.</param>
    /// <param name="between">How much room the two times leave: asked only while it is shown.</param>
    public void Update(FlowMark? mark, string? song, double position, double rate, bool allowed, bool seen, Func<double> between)
    {
        var now = mark?.At(song, position, rate) ?? default;
        var shows = Shows;
        // The first look: it stands there already.
        (seen, _told) = (seen && _told, true);
        if (allowed && now.Moment is FlowMoment.Soon or FlowMoment.Running)
        {
            // The next song is the one the player shows by then: its title stands right above.
            var words = now.Moment == FlowMoment.Soon ? L.F("Flow in %@", Ui.Clock(Math.Ceiling(now.Seconds - 0.001))) : $"{L.T("Flow")} · {FlowText.Way(mark!)}";
            MaxWidth = Math.Max(0, between());
            if (words != _said)
            {
                _words.Say(words, now.Moment == FlowMoment.Soon ? "soon" : words, seen);
                AutomationProperties.SetName(Children[0], words);
                _said = words;
            }
        }
        else if (shows)
        {
            _words.Quiet(seen);
            _said = null;
        }
        if (Shows == shows) return;
        IsHitTestVisible = Shows;
        _seen();
    }
}

/// <summary>Under the next song's artist: where the transition into it lies, which way it goes and how long. The list opens
/// for it and closes behind it (<see cref="Opened"/>).</summary>
internal sealed class FlowQueueLine : Panel
{
    private readonly string _song, _title;
    private readonly FlowWords _words;
    private readonly Motion _open;
    private double _was, _will;
    private string[] _ways = [];
    private bool _shows, _told;

    /// <param name="arrives">The row is new only because the song before it will be skipped: the line opens as it does for a
    /// transition that is planned now.</param>
    public FlowQueueLine(string song, string title, bool arrives = false)
    {
        (_song, _title) = (song, title);
        _words = new FlowWords(12 * Ui.TextScale, () => Ui.Text("", Style.Caption, Look.White(0.55)), Close) { HorizontalAlignment = HorizontalAlignment.Left };
        _open = new Motion(this, _ => Opened?.Invoke(Open));
        Children.Add(new Press { Shrink = 0.97, HorizontalAlignment = HorizontalAlignment.Left, OnTap = () => FlowSongs.Edit(FlowMarker.Mark), Child = _words }.Reach(0, 7));
        IsVisible = false;
        if (!arrives) Now();
        this.While(() =>
        {
            FlowMarker.Changed += Now;
            if (arrives) Dispatcher.UIThread.Post(() => { _told = true; Now(); }, DispatcherPriority.Loaded);
            else Now();
            _told = true;
        }, () => { FlowMarker.Changed -= Now; _told = false; Settle(); });
    }

    public double Tall => IsVisible ? Math.Round(16 * Ui.TextScale) + 2 : 0;
    public Action? Resized { get; set; }
    /// <summary>How far the list has opened for it, 0…1. Its room is there from the first moment to the last (one layout
    /// each); what lies around it slides.</summary>
    public Action<double>? Opened { get; set; }
    internal FlowWords Words => _words;

    private double Open => _was + (_will - _was) * (_will > _was ? FlowMarkMotion.EaseOut(_open.Value) : FlowMarkMotion.EaseIn(_open.Value));

    private void Now()
    {
        var mark = FlowMarker.Mark;
        var shows = mark is { Begun: false } && mark.NextId == _song && mark.TrackId == AppModel.Current.Player.Current?.Id;
        // A row made anew has it from the start.
        var seen = _told && Platform.Current.IsInForeground && this.GetVisualParent()?.IsEffectivelyVisible == true;
        if (shows)
        {
            var ways = FlowSongs.Words(mark!);
            if (!_shows || ways[0] != _ways[0])
            {
                _ways = ways;
                _words.Say(ways[0], ways[0], seen);
                AutomationProperties.SetName(Children[0], ways[0]);
                InvalidateMeasure();
            }
        }
        else if (_shows) _words.Quiet(seen);
        // TalkBack: the row says it too, and has a button more or less in it.
        Children[0].IsHitTestVisible = shows;
        if (shows != _shows)
        {
            _shows = shows;
            if (shows && !IsVisible)
            {
                IsVisible = true;
                Resized?.Invoke();
            }
            (_was, _will) = (Open, shows ? 1 : 0);
            // Reduce Motion: the room is there at once, and until the words have faded.
            if (Motion.Calm) { (_was, _will) = (1, 1); _open.Set(1); }
            else if (seen) { _open.Clock(FlowMarkMotion.WordsSeconds, Close); Opened?.Invoke(Open); }
            else _open.Set(1);
            Close();
            if (this.FindAncestorOfType<Press>() is { } told) (ControlAutomationPeer.FromElement(told) as PressPeer)?.Refresh();
        }
        if (this.FindAncestorOfType<Press>() is { } row) AutomationProperties.SetName(row, shows ? $"{_title}, {_ways[0]}" : _title);
    }

    /// <summary>Taken out of the window on the way: at its end, or a line half gone would keep its room.</summary>
    private void Settle()
    {
        if (_open.IsRunning) _open.Set(1);
        _words.Settle();
        Close();
    }

    /// <summary>Its room goes once the words are gone and the list has closed.</summary>
    private void Close()
    {
        if (_shows || !IsVisible || !_words.IsEmpty || _open.IsRunning) return;
        IsVisible = false;
        (_was, _will) = (0, 0);
        Resized?.Invoke();
        Opened?.Invoke(1);
    }

    /// <summary>With large text on a small phone it says less instead of breaking off.</summary>
    protected override Size MeasureOverride(Size available)
    {
        var room = available.Width - 12 * Ui.TextScale - 6;
        if (_ways.Length > 0 && _words.Words is { } words) words.Text = _ways.FirstOrDefault(w => Scrubber.WidthOf(w, words.FontSize) <= room) ?? _ways[^1];
        return base.MeasureOverride(available);
    }
}
