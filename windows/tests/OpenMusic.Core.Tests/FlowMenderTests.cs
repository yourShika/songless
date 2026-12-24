using OpenMusic.Core;

namespace OpenMusic.Core.Tests;

/// <summary>Two songs of a transition that came apart because a player was held up (<see cref="FlowWatch"/>,
/// <see cref="FlowMender"/>), and the jump that brings them back (<see cref="FlowDelay"/>).</summary>
public class FlowMenderTests
{
    private const int Rate = 48000;

    // MARK: Watching

    /// <summary>The distances of a watch fed 60 times a second for so long, and what it told.</summary>
    private static List<double> Told(FlowWatch watch, double from, double to, Func<double, double> off, double every = 1 / 60.0)
    {
        var told = new List<double>();
        for (var clock = from; clock < to; clock += every)
            if (watch.Add(clock, off(clock)) is { } apart) told.Add(apart);
        return told;
    }

    [Fact]
    public void TremblingReadingsAreNoReason()
    {
        var random = new Random(1);
        // As read of a player at a bent tempo: a few ms here and there, now and then one far off, a slow drift.
        Assert.Empty(Told(new FlowWatch(), 0, 60, t => (random.NextDouble() - 0.5) * 0.012 + (random.Next(40) == 0 ? 0.09 : 0)));
        Assert.Empty(Told(new FlowWatch(), 0, 16, t => 0.0015 * t));
        // Standing still, a player's distance grows with every look: not known yet by how much.
        Assert.Empty(Told(new FlowWatch(), 0, 5, t => t));
        Assert.Empty(Told(new FlowWatch(), 0, 5, _ => double.NaN));
    }

    [Theory]
    [InlineData(1 / 60.0)]
    [InlineData(0.2)] // the window's thread is busy
    public void AHoldUpIsToldOnceItIsOver(double every)
    {
        foreach (var by in new[] { 0.095, -0.095, 0.035 })
        {
            var watch = new FlowWatch();
            var random = new Random(2);
            double Off(double t) => (t < 3 ? 0 : t < 3.1 ? (t - 3) * 10 * by : by) + (random.NextDouble() - 0.5) * 0.006;
            Assert.Empty(Told(watch, 0, 3, Off, every));
            var clock = 3.0;
            double? told = null;
            for (; told is null && clock < 6; clock += every) told = watch.Add(clock, Off(clock));
            Assert.InRange(told!.Value, by - 0.006, by + 0.006);
            Assert.InRange(clock, 3.3, 3.5 + 6 * every);
        }
    }

    [Fact]
    public void TwiceIsEnough()
    {
        var watch = new FlowWatch();
        for (var i = 0; i < 2; i++)
        {
            Assert.NotEmpty(Told(watch, 10 * i, 10 * i + 1, _ => 0.1));
            watch.Mend(10 * i + 5);
            Assert.Empty(Told(watch, 10 * i + 1, 10 * i + 5, _ => 0.1));
        }
        Assert.Empty(Told(watch, 20, 40, _ => 0.1));
        // Whole beats that stay between them are no distance.
        watch = new FlowWatch();
        watch.Mend(0, 1.5);
        Assert.Empty(Told(watch, 0, 5, _ => 1.51));
        Assert.NotEmpty(Told(watch, 5, 6, _ => 1.6));
    }

    // MARK: Jumping

    [Theory]
    [InlineData(0.5, 0.405)]
    [InlineData(0.5, 0.62)]
    [InlineData(0, 0.095)]
    [InlineData(0.095, 0)]
    public void TheSoundGoesFromOnePlaceToTheOther(double from, double to)
    {
        static float Song(int frame) => (float)(0.5 * Math.Sin(2 * Math.PI * 1000 * frame / Rate));
        var (delay, control) = (new FlowDelay(Rate, 1), new FlowFXControl());
        control.HoldBack(from);
        var sound = new List<float>();
        for (var at = 0; at < 3 * Rate; at += 4800)
        {
            if (at == Rate)
            {
                control.Jump(1.55, to);
                Assert.True(control.Jumps);
            }
            var block = new float[4800];
            for (var i = 0; i < block.Length; i++) block[i] = Song(at + i);
            delay.Process(block, control, at / (double)Rate);
            sound.AddRange(block);
        }
        Assert.False(control.Jumps);
        Assert.Equal(to, control.Delay);
        // What is heard where the player is: before the jump gets there, it is as it was.
        Assert.Equal(from, control.DelayAt(1.5));
        Assert.Equal(to, control.DelayAt(1.6));
        int jump = (int)(1.55 * Rate), time = (int)(FlowDelay.JumpTime * Rate);
        for (var f = Rate; f < jump; f++) Assert.Equal(Song(f - (int)Math.Round(from * Rate)), sound[f]);
        for (var f = jump + time; f < 3 * Rate; f++) Assert.Equal(Song(f - (int)Math.Round(to * Rate)), sound[f]);
        // No click: a 1 kHz tone at this level moves 0.0655 a sample, two of them at equal power 1.41 times that.
        for (var f = jump; f < jump + time; f++) Assert.InRange(Math.Abs(sound[f] - sound[f - 1]), 0, 0.1);
    }

    [Fact]
    public void AJumpIsCalledOffWithTheTransition()
    {
        var (delay, control) = (new FlowDelay(Rate, 1), new FlowFXControl());
        control.HoldBack(0.4);
        control.Jump(1, 0.3);
        control.LetDelayFall();
        Assert.False(control.Jumps);
        control.Jump(1, 0.3);
        control.Clear();
        Assert.False(control.Jumps);
        delay.Process(new float[96000], control, 0);
        Assert.Equal(0, control.Delay);
        Assert.Null(control.JumpedAt);
    }

    // MARK: Mending

    /// <summary>Two players as they are on Windows: their effects work 2.2 s ahead of what is heard, in blocks; the sound is a
    /// click on every beat.</summary>
    private sealed class Pair
    {
        public const double Ahead = 2.2, Block = 0.12;
        public readonly FlowFXControl A = new(), B = new();
        public readonly FlowPlan Plan;
        public readonly double RateA;
        public readonly FlowMender Mender;
        public readonly List<string> Said = [];
        /// <summary>When (by the clock) each song's beats are heard, and how loud.</summary>
        public readonly List<double> BeatsA = [], BeatsB = [];
        public readonly List<(double Clock, double A, double B)> Volumes = [];
        private readonly FlowDelay _delayA = new(1000, 1), _delayB = new(1000, 1);
        private double _doneA, _doneB;

        public Pair(FlowPlan plan, double rateA = 1, double heldBack = 1.5)
        {
            (Plan, RateA) = (plan, rateA);
            B.HoldBack(heldBack);
            Mender = new FlowMender(plan, rateA, A, B);
        }

        /// <summary>From 3 s before the transition to its end. <paramref name="lateA"/>, <paramref name="lateB"/>: by how much a
        /// player is held up by then (s by the clock).</summary>
        public Pair Play(Func<double, double> lateA, Func<double, double> lateB, double tremble = 0)
        {
            var random = new Random(3);
            var hold = B.Delay;
            double AtA(double clock) => Plan.OutStart + (clock - lateA(clock)) * RateA;
            double AtB(double clock) => Plan.InStart + hold + (clock - lateB(clock)) * Plan.Rate;
            (_doneA, _doneB) = (AtA(-3), AtB(-3));
            for (var clock = -3.0; clock < Plan.Length / RateA; clock += 0.016)
            {
                Work(_delayA, A, ref _doneA, AtA(clock) + Ahead * RateA, Plan.OutStart, Plan.Beat, BeatsA, AtA);
                Work(_delayB, B, ref _doneB, AtB(clock) + Ahead * Plan.Rate, Plan.InStart, Plan.Beat / RateA * Plan.Rate, BeatsB, AtB);
                var (a, b) = (AtA(clock), AtB(clock));
                Volumes.Add((clock, Mender.VolumeA, Mender.VolumeB));
                if (clock < 0) continue;
                var t = a - A.DelayAt(a) - Plan.OutStart;
                var off = t / RateA - (b - B.DelayAt(b) - Plan.InStart) / Plan.Rate + (random.NextDouble() - 0.5) * tremble;
                if (Mender.Step(clock, a, b, off) is { } said) Said.Add(said);
            }
            return this;
        }

        private static void Work(FlowDelay line, FlowFXControl control, ref double done, double to, double first, double beat, List<double> beats, Func<double, double> at)
        {
            while (done + Block <= to)
            {
                var block = new float[(int)(Block * 1000)];
                // A click on each beat: 1 in its first 2.5 ms.
                for (var i = 0; i < block.Length; i++)
                {
                    var place = (done + i / 1000.0 - first) / beat;
                    block[i] = place - Math.Floor(place) < 0.0025 / beat ? 1 : 0;
                }
                control.Reached(done + Block);
                line.Process(block, control, done);
                for (var i = 0; i < block.Length; i++)
                    if (block[i] > 0.5 && When(at, done + i / 1000.0) is var when && (beats.Count == 0 || when > beats[^1] + 0.005)) beats.Add(when);
                done += Block;
            }
        }

        /// <summary>When the player is there.</summary>
        private static double When(Func<double, double> at, double place)
        {
            double low = -4, high = 60;
            for (var i = 0; i < 40; i++)
            {
                var middle = (low + high) / 2;
                if (at(middle) < place) low = middle; else high = middle;
            }
            return high;
        }

        /// <summary>How far B's beats are from the nearest of A's (s), from <paramref name="from"/> to <paramref name="to"/>.</summary>
        public double Clash(double from, double to) => BeatsB.Where(b => b >= from && b < to && b <= BeatsA.Max()).Select(b => BeatsA.Min(a => Math.Abs(a - b))).DefaultIfEmpty(0).Max();
    }

    /// <summary>A blend of 32 beats at 125 BPM: 15.36 s.</summary>
    private static FlowPlan Blend(double rate = 1) => new(TransitionStyle.Blend, 60, 75.36, 4, rate, 0.48, 32);

    private static Func<double, double> Held(double at, double by) => clock => clock < at ? 0 : clock < at + by ? clock - at : by;

    [Fact]
    public void WithoutAHoldUpNothingIsTouched()
    {
        var pair = new Pair(Blend()).Play(_ => 0, _ => 0, tremble: 0.02);
        Assert.Empty(pair.Said);
        Assert.All(pair.Volumes, v => Assert.Equal((1, 1), (v.A, v.B)));
        Assert.Equal((0, 1.5, 0), (pair.A.Delay, pair.B.Delay, pair.Mender.Mended));
        Assert.True(pair.Clash(0, 15) < 0.002);
        // Both held up alike: they are still together.
        Assert.Empty(new Pair(Blend()).Play(Held(5, 0.3), Held(5, 0.3)).Said);
    }

    [Theory]
    [InlineData(1, 0.095, false)] // the next song is quiet still
    [InlineData(1, 0.095, true)]
    [InlineData(4, 0.04, true)]
    [InlineData(6, 0.22, false)] // the last one is the quieter one by now
    [InlineData(9, 0.095, false)]
    public void AHeldUpSongIsBackOnTheBeatWithinSomeSeconds(double at, double by, bool last)
    {
        foreach (var (rateA, rate) in new[] { (1.0, 1.0), (1.0, 0.96), (1.08, 1.05) })
        {
            var pair = new Pair(Blend(rate), rateA).Play(last ? Held(at, by) : _ => 0, last ? _ => 0 : Held(at, by), tremble: 0.006);
            Assert.Single(pair.Said);
            Assert.Equal(1, pair.Mender.Mended);
            Assert.True(pair.Clash(0, at - 0.1) < 0.002, pair.Said[0]);
            Assert.True(pair.Clash(at + by, at + 3.6) > by - 0.01, pair.Said[0]);
            Assert.True(pair.Clash(at + 3.6, 15) < 0.008, $"{pair.Clash(at + 3.6, 15)}: {pair.Said[0]}");
            // No beat was left out and none came twice.
            foreach (var beats in new[] { pair.BeatsA, pair.BeatsB })
                for (var i = 1; i < beats.Count; i++)
                    Assert.InRange(beats[i] - beats[i - 1], 0.48 / rateA - by - 0.01, 0.48 / rateA + by + 0.01);
            // The quieter song was turned down meanwhile, and is back.
            Assert.Contains(pair.Volumes, v => Math.Min(v.A, v.B) <= FlowMender.Low + 0.001);
            Assert.Equal((1, 1), (pair.Volumes[^1].A, pair.Volumes[^1].B));
        }
    }

    [Fact]
    public void ThreeHoldUpsAreMendedTwice()
    {
        double Late(double clock) => 0.1 * (clock < 1 ? 0 : clock < 5.5 ? 1 : clock < 10 ? 2 : 3);
        var pair = new Pair(Blend()).Play(_ => 0, Late);
        Assert.Equal(2, pair.Said.Count);
        Assert.Equal(2, pair.Mender.Mended);
        Assert.True(pair.Clash(9.2, 9.9) < 0.004);
    }

    [Fact]
    public void WhereItCantBeMendedTheLastSongGoesEarly()
    {
        // The last song is behind and the quieter one: it can't jump ahead. Later there is no time left for any jump.
        foreach (var (a, b) in new[] { (Held(8, 0.1), _ => 0), ((Func<double, double>)(_ => 0), Held(12.5, 0.1)) })
        {
            var pair = new Pair(Blend()).Play(a, b);
            Assert.Contains("goes early", Assert.Single(pair.Said));
            Assert.Equal((0, 1), (pair.Mender.VolumeA, pair.Mender.VolumeB));
            Assert.Equal((0, 1.5), (pair.A.Delay, pair.B.Delay));
        }
    }

    [Fact]
    public void TurningASongDownLeavesNoHole()
    {
        // The two together against what they would be without the mending, whichever way they change places and whenever a
        // player is held up: turned down is the one that is quieter at that moment, not the one that will be.
        static double Power(FlowFX fx) => Math.Pow(fx.Gain * fx.Dry * fx.Body, 2);
        List<FlowPlan> plans = [Blend(), Blend() with { Style = TransitionStyle.Filter }, Blend() with { Style = TransitionStyle.Echo },
            .. Enum.GetValues<FlowBlend>().Select(way => Blend() with { Score = FlowComposer.Make(way, 32, 15.36, 0.5, 0, new FlowTaste(), true) })];
        foreach (var plan in plans)
            for (var at = 1; at < 14; at += 2)
                foreach (var last in new[] { true, false })
                {
                    var pair = new Pair(plan).Play(last ? Held(at, 0.1) : _ => 0, last ? _ => 0 : Held(at, 0.1));
                    foreach (var (clock, a, b) in pair.Volumes.Where(v => v.Clock >= 0))
                    {
                        // (0.1 s more or less is nothing to the volumes)
                        var (powerA, powerB) = (Power(plan.AtA(plan.OutStart + clock)), Power(plan.AtB(plan.InStart + clock)));
                        var falls = 10 * Math.Log10((powerA * a * a + powerB * b * b + 1e-6) / (powerA + powerB + 1e-6));
                        Assert.True(falls > -4, $"{plan.Score?.Blend.ToString() ?? plan.Style.ToString()}, held up at {at} s: {falls:F1} dB at {clock:F1} s, {pair.Said.FirstOrDefault()}");
                    }
                }
    }

    [Fact]
    public void ASongStillCatchingUpStaysWhereItIsUnderTheNextTransition()
    {
        var (delay, control) = (new FlowDelay(1000, 1), new FlowFXControl());
        control.HoldBack(0.12);
        control.LetDelayFall();
        delay.Process(new float[5000], control, 0);
        Assert.InRange(control.Delay, 0.099, 0.101);
        control.StopDelayFall();
        var held = control.Delay;
        delay.Process(new float[15000], control, 5);
        Assert.Equal(held, control.Delay);
        control.LetDelayFall();
        delay.Process(new float[5000], control, 20);
        Assert.InRange(control.Delay, held - 0.021, held - 0.019);
    }

    [Fact]
    public void FarApartTheyMeetOnTheNearestBeat()
    {
        // A stream that ran dry for 2 s: four beats and 80 ms.
        var pair = new Pair(Blend()).Play(_ => 0, Held(3, 2));
        Assert.Single(pair.Said);
        Assert.InRange(1.5 - pair.B.Delay + pair.A.Delay, 0.075, 0.085);
        Assert.True(pair.Clash(8.5, 15) < 0.004);
        // Exactly whole beats: nothing to mend.
        pair = new Pair(Blend()).Play(_ => 0, Held(3, 4 * 0.48));
        Assert.Contains("left so", Assert.Single(pair.Said));
        Assert.All(pair.Volumes, v => Assert.Equal((1, 1), (v.A, v.B)));
    }

    [Fact]
    public void OnlySongsOnOneBeatAreLookedAfter()
    {
        static BeatGrid Grid(double bpm, double sure = 0.9) => new() { Bpm = bpm, FirstBeat = 0, Confidence = sure, Energy = new float[64] };
        Assert.True(FlowMender.OnBeat(Blend(125 / 122.0), 1, Grid(125), Grid(122)));
        Assert.True(FlowMender.OnBeat(Blend(), 1, Grid(125), Grid(62.5)));
        Assert.True(FlowMender.OnBeat(Blend(1.08), 1.08, Grid(125), Grid(125)));
        Assert.False(FlowMender.OnBeat(Blend(), 1, Grid(125), Grid(118)));
        Assert.False(FlowMender.OnBeat(Blend(), 1, Grid(125), null));
        Assert.False(FlowMender.OnBeat(Blend() with { Style = TransitionStyle.Fade }, 1, Grid(125), Grid(125)));
    }
}
