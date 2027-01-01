using OpenMusic.Core.Support;
using Xunit;

namespace OpenMusic.Core.Tests;

/// <summary>Coming to the sung line in a list that only guesses the height of the rows it hasn't made.</summary>
public class LineFollowTests
{
    /// <summary>Rows of very different heights; those further than two screens away count with the average of the made
    /// ones, as in a virtualized list, and a change of the offset takes effect with the next frame.</summary>
    private sealed class List(int count)
    {
        public const double Height = 900;
        private readonly double[] _heights = [.. Enumerable.Range(0, count).Select(i => 40.0 + i * 37 % 5 * 55 + (i > count / 2 ? 60 : 0))];
        private int _first, _last;
        public double Offset { get; private set; }
        public int Line { get; set; }

        private double Guess => _heights[_first..(_last + 1)].Average();
        private double Top(int line) => Enumerable.Range(0, line).Sum(i => i >= _first && i <= _last ? _heights[i] : Guess);
        private double End => Math.Max(0, Top(count) - Height);
        public double? Place => Line >= _first && Line <= _last ? Math.Clamp(Top(Line) - Height * 0.4, 0, End) : null;
        public LineFollow.View View => new(Offset, Place, Height, End);

        /// <summary>What a frame's layout does.</summary>
        public void Lay(LineFollow.Frame frame)
        {
            if (frame.NeedsRow) (_first, _last) = (Math.Max(0, Line - 3), Math.Min(count - 1, Line + 6));
            if (frame.Offset is { } offset) Offset = Math.Clamp(offset, 0, End);
            // Rows around what shows are made, the others are let go.
            var before = (_first, _last);
            while (_first > 0 && Top(_first) > Offset - Height) _first--;
            while (_last < count - 1 && Top(_last + 1) < Offset + 2 * Height) _last++;
            if (_last - _first > 60) (_first, _last) = before;
        }
    }

    private static List<(double Off, double Opacity)> Run(LineFollow follow, List list, int most = 400)
    {
        var frames = new List<(double, double)>();
        while (follow.Moves && frames.Count < most)
        {
            var frame = follow.Step(list.View, 1 / 60.0);
            list.Lay(frame);
            frames.Add(((list.Place ?? double.NaN) - list.Offset, frame.Opacity));
        }
        return frames;
    }

    [Fact]
    public void AGlideIsTheWayTheStepsTake()
    {
        var (follow, list) = (new LineFollow(), new List(60));
        Go(follow, list, 3, softly: false);
        Run(follow, list);
        Go(follow, list, 6);
        var glide = Assert.IsType<LineFollow.Glide>(follow.Gliding);
        Assert.Equal(list.Place!.Value - list.Offset, glide.Far, 6);
        Assert.Equal(glide.Far, glide.Left(0), 6);
        Assert.Equal(glide.Far / 2, glide.Left(glide.Seconds / 2), 6);
        Assert.Equal(0, glide.Left(glide.Seconds), 6);
        Assert.Equal(0, glide.Left(glide.Seconds + 1), 6);
        for (var i = 1; i <= 30; i++)
        {
            var frame = follow.Step(list.View, 0.015);
            Assert.Equal(list.Place!.Value - glide.Left(i * 0.015), frame.Offset!.Value, 6);
            list.Lay(frame);
        }
        // It stays the same one until the lines rest there.
        Run(follow, list);
        Assert.Same(glide, follow.Gliding);
    }

    [Fact]
    public void AHeldUpStepIsBehindWhereTheLinesAre()
    {
        var (follow, list) = (new LineFollow(), new List(60));
        Go(follow, list, 3, softly: false);
        Run(follow, list);
        Assert.Equal(list.Offset, follow.Now(list.View, 0.05), 6);
        Go(follow, list, 6);
        list.Lay(follow.Step(list.View, 0.25));
        var now = follow.Now(list.View, 0.05);
        Assert.True(now > list.Offset + 5);
        Assert.Equal(list.Place!.Value - follow.Gliding!.Left(0.3), now, 6);
    }

    [Fact]
    public void NoGlideWhereNoneIsDrawn()
    {
        var (follow, list) = (new LineFollow(), new List(60));
        Go(follow, list, 3, softly: false);
        Assert.Null(follow.Gliding);
        Run(follow, list);
        Go(follow, list, 6);
        Assert.NotNull(follow.Gliding);
        // A far line: the lines fade out first, and only the last bit is glided.
        Go(follow, list, 50);
        Assert.Null(follow.Gliding);
        for (var i = 0; i < 200 && follow.Gliding is null; i++) list.Lay(follow.Step(list.View, 1 / 60.0));
        Assert.Equal(LineFollow.ArriveTime, follow.Gliding!.Seconds);
        // At once, in the middle of it.
        Go(follow, list, 48, softly: false);
        Assert.Null(follow.Gliding);
        Run(follow, list);
        Go(follow, list, 46);
        Assert.NotNull(follow.Gliding);
        follow.Stop();
        Assert.Null(follow.Gliding);
    }

    private static void Go(LineFollow follow, List list, int line, bool softly = true)
    {
        var forward = line > list.Line;
        list.Line = line;
        follow.Go(list.View, forward, softly);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(30)]
    [InlineData(70)]
    [InlineData(99)]
    public void AJumpEndsAtTheLineThereAndBack(int line)
    {
        var (follow, list) = (new LineFollow(), new List(100));
        list.Lay(default);
        foreach (var to in new[] { line, 0, line, Math.Max(0, line - 40) })
        {
            Go(follow, list, to);
            Run(follow, list);
            Assert.False(follow.Moves);
            Assert.Equal(1, follow.Opacity);
            Assert.NotNull(list.Place);
            Assert.InRange(list.Offset - list.Place!.Value, -1, 1);
        }
    }

    [Fact]
    public void AFarJumpTakesNoLongerThanANearOneAndShowsOnlyTheLastBit()
    {
        var (follow, list) = (new LineFollow(), new List(100));
        list.Lay(default);
        Go(follow, list, 80);
        var frames = Run(follow, list);
        Assert.InRange(frames.TakeWhile(f => f.Opacity < 1 || Math.Abs(f.Off) > 1).Count(), 20, 50);
        var seen = frames.SkipWhile(f => f.Opacity > 0).SkipWhile(f => f.Opacity <= 0).ToList();
        Assert.All(seen, f => Assert.InRange(f.Off, -1, List.Height * 0.15));
        // One movement: never away from the line again.
        Assert.All(seen.Zip(seen.Skip(1)), pair => Assert.True(pair.Second.Off <= pair.First.Off + 1));
        // From below when the song goes on, from above when it goes back.
        Go(follow, list, 10);
        Assert.All(Run(follow, list).SkipWhile(f => f.Opacity > 0).SkipWhile(f => f.Opacity <= 0), f => Assert.InRange(f.Off, -List.Height * 0.15, 1));
    }

    [Fact]
    public void TheNextLineIsGlidedToAsEver()
    {
        var (follow, list) = (new LineFollow(), new List(100));
        list.Lay(default);
        Go(follow, list, 12, softly: false);
        Run(follow, list);
        Go(follow, list, 13);
        var far = list.Place!.Value - list.Offset;
        var seconds = 0.0;
        while (seconds < LineFollow.GlideTime - 0.02)
        {
            var frame = follow.Step(list.View, 1 / 60.0);
            seconds += 1 / 60.0;
            var t = seconds / LineFollow.GlideTime;
            var eased = t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
            Assert.Equal(1, frame.Opacity);
            list.Lay(frame);
            Assert.InRange(list.Place!.Value - list.Offset - far * (1 - eased), -0.01, 0.01);
        }
    }

    [Fact]
    public void SeveralJumpsInARowEndAtTheLast()
    {
        foreach (var between in new[] { 1, 4, 8, 15, 30 })
        {
            var (follow, list) = (new LineFollow(), new List(100));
            list.Lay(default);
            foreach (var to in new[] { 20, 50, 30, 75, 60 })
            {
                Go(follow, list, to);
                Run(follow, list, between);
            }
            Run(follow, list);
            Assert.False(follow.Moves);
            Assert.Equal(1, follow.Opacity);
            Assert.InRange(list.Offset - list.Place!.Value, -1, 1);
        }
    }

    [Fact]
    public void ALineMovedByRowsMadeLaterIsPutBack()
    {
        var follow = new LineFollow();
        double offset = 0, place = 4000;
        LineFollow.View View() => new(offset, place, 900, 9000);
        follow.Go(View(), true, softly: false);
        for (var i = 0; follow.Moves; i++)
        {
            // Once it lay still, the rows above turn out higher.
            if (i == 15) place += 112;
            offset = follow.Step(View(), 1 / 60.0).Offset ?? offset;
        }
        Assert.Equal(place, offset);
    }

    [Fact]
    public void WithoutMotionTheLineIsThereWithoutFading()
    {
        var (follow, list) = (new LineFollow(), new List(100));
        list.Lay(default);
        Go(follow, list, 70, softly: false);
        var frames = Run(follow, list);
        Assert.All(frames, f => Assert.Equal(1, f.Opacity));
        Assert.All(frames.Skip(4), f => Assert.InRange(f.Off, -1, 1));
    }

    [Fact]
    public void ScrollingByHandStopsIt()
    {
        var (follow, list) = (new LineFollow(), new List(100));
        list.Lay(default);
        Go(follow, list, 70);
        Run(follow, list, 5);
        follow.Stop();
        Assert.False(follow.Moves);
        Assert.Equal(1, follow.Opacity);
    }

    [Theory]
    [InlineData(13)]
    [InlineData(70)]
    public void AskedForAgainAfterAStopItStillArrives(int line)
    {
        // A double click: the second press stops the line on its way, and it is the same line that is wanted.
        foreach (var after in new[] { 1, 5, 12, 25 })
        {
            var (follow, list) = (new LineFollow(), new List(100));
            list.Lay(default);
            Go(follow, list, line);
            Run(follow, list, after);
            follow.Stop();
            Go(follow, list, line);
            Run(follow, list);
            Assert.False(follow.Moves);
            Assert.Equal(1, follow.Opacity);
            Assert.InRange(list.Offset - list.Place!.Value, -1, 1);
        }
    }

    [Fact]
    public void ALineThatNeverGetsARowIsGivenUp()
    {
        var follow = new LineFollow();
        var view = new LineFollow.View(0, null, 900, 5000);
        follow.Go(view, true, true);
        for (var i = 0; i < 200 && follow.Moves; i++) follow.Step(view, 1 / 60.0);
        Assert.False(follow.Moves);
        Assert.Equal(1, follow.Opacity);
    }

    [Fact]
    public void OnlyAJumpIsOne()
    {
        Assert.False(LineFollow.Jumped(10, 10.25));
        Assert.False(LineFollow.Jumped(10, 11));
        Assert.True(LineFollow.Jumped(10, 13));
        Assert.True(LineFollow.Jumped(100, 40));
    }
}
