using OpenMusic.Core;

namespace OpenMusic.Core.Tests;

/// <summary>Listening to a transition while it is mixed (<see cref="FlowListener"/>): the next song is turned up where
/// the two together would leave a hole, slowly, never more than 6 dB, and back to its own level afterwards.</summary>
public class FlowListenerTests
{
    private const int Rate = 44100;

    private static float[] Noise(int frames, double level, int seed)
    {
        var random = new Random(seed);
        var x = new float[frames * 2];
        for (var i = 0; i < x.Length; i++) x[i] = (float)((random.NextDouble() * 2 - 1) * level);
        return x;
    }

    /// <summary>A sinks from 100 s to 108 s, B comes in at its start: quiet (<paramref name="levelB"/>).</summary>
    private static List<(double At, float Lift)> Run(double levelB, double sinkTo = 0)
    {
        var plan = new FlowPlan(TransitionStyle.Filter, 100, 108, 0, 1, 0.5, 16, FlowRecipe.Sink.Mix()) { Recipe = FlowRecipe.Sink };
        var listener = new FlowListener(plan);
        // A as its player has it, ahead of B: from 90 s on, at full level, then down by the plan's volume.
        const int block = 1024;
        for (var f = 0; f < Rate * 22; f += block)
        {
            var at = 90 + (double)f / Rate;
            var x = Noise(block, 0.2, f);
            var gain = at < 100 ? 1 : at > 108 ? 0 : (float)(sinkTo + (1 - sinkTo) * (108 - at) / 8);
            for (var i = 0; i < x.Length; i++) x[i] *= gain;
            listener.HeardA(at, x, 2, Rate);
        }
        var lifts = new List<(double, float)>();
        for (var f = 0; f < Rate * 14; f += block)
        {
            var at = (double)f / Rate;
            listener.HeardB(at, Noise(block, levelB, f + 7), 2, Rate);
            lifts.Add((at, listener.LiftB(at)));
        }
        return lifts;
    }

    [Fact]
    public void AQuietNextSongIsTurnedUpSlowlyAndBackAfterwards()
    {
        var lifts = Run(0.03);
        Assert.True(lifts.Max(l => l.Lift) > 1.5f);
        Assert.All(lifts, l => Assert.InRange(l.Lift, 1f, FlowListener.MostLift));
        // No more than 0.5 dB a piece (50 ms): no pumping.
        for (var i = 1; i < lifts.Count; i++)
            Assert.True(Math.Abs(20 * Math.Log10(lifts[i].Lift / lifts[i - 1].Lift)) <= 0.5 * (1024.0 / Rate / FlowListener.Bin + 1) + 1e-6, $"{lifts[i].At}");
        // Slowly at first, and back to its own level a few seconds after the transition.
        Assert.True(lifts[0].Lift < 1.1f);
        Assert.Equal(1f, lifts[^1].Lift);
    }

    [Fact]
    public void LoudEnoughTogetherNothingChanges()
    {
        Assert.All(Run(0.2, sinkTo: 0.5), l => Assert.Equal(1f, l.Lift));
    }

    /// <summary>A transition of Flow Experimental from 100 s to 108 s, both songs through their effects, B's player at
    /// <paramref name="balance"/> of A's volume: how much B is turned up, and how loud the two are together at the ear
    /// (dB over A before), each half second.</summary>
    private static List<(double At, float Lift, double Loud)> Heard(double levelA, Func<double, double> levelB, double balance)
    {
        var score = FlowComposer.Make(FlowBlend.Silk, 16, 8, 0.5, 0, new FlowTaste(), true);
        var plan = new FlowPlan(TransitionStyle.Fade, 100, 108, 10, 1, 0.5, 16) { Score = score };
        var listener = new FlowListener(plan, 1, balance);
        FlowProcessor a = new(Rate, 2), b = new(Rate, 2);
        const int block = 1024;
        var all = new List<(double, float, double)>();
        double sum = 0, before = 0;
        int count = 0, next = 0;
        for (var f = 0; f < Rate * 26; f += block)
        {
            var at = 90 + (double)f / Rate;
            float[] x = Noise(block, levelA, f), y = Noise(block, levelB(at - 90), f + 7);
            a.Process(x, at, plan.AtA, listener);
            if (at < 100) b.Process(y, at - 90, s => plan.AtB(s));
            else b.Process(y, at - 90, s => plan.AtB(s), listener, incoming: true);
            for (var i = 0; i < x.Length; i++) sum += Math.Pow(x[i] + y[i] * balance, 2);
            count += x.Length;
            if ((int)(at * 2) == next) continue;
            next = (int)(at * 2);
            if (at < 99) before = sum / count;
            all.Add((at, at < 100 ? 1 : listener.LiftB(at - 90), 10 * Math.Log10(sum / count / before)));
            (sum, count) = (0, 0);
        }
        return all;
    }

    [Fact]
    public void ASongSoundCheckTurnsDownIsNotTooQuiet()
    {
        // The last song is mastered 6 dB louder, and its player turned down by as much: at the ear they are the same.
        foreach (var (level, balance) in new[] { (0.2, 1.0), (0.1, 2.0), (0.4, 0.5) })
        {
            var all = Heard(0.2, _ => level, balance);
            // Neither louder than the songs anywhere, nor falling back after the transition.
            Assert.All(all, m => Assert.InRange(m.Loud, -2.5, 0.8));
            Assert.All(all.Where(m => m.At > 107.8), m => Assert.Equal(1f, m.Lift));
        }
        // Not told of the players' volumes, it turns the next song up for nothing.
        Assert.True(Heard(0.2, _ => 0.1, 1).Max(m => m.Lift) > 1);
    }

    [Fact]
    public void AQuieterSongIsNotLiftedOverItselfUnlessThereIsAHole()
    {
        // 5 dB quieter than the last one: it comes in as loud as it is.
        Assert.All(Heard(0.2, _ => 0.112, 1).Where(m => m.At > 107.8), m => Assert.Equal(1f, m.Lift));
        // 14 dB quieter, breaking into its loud part right after the transition: lifted, but not into that.
        var all = Heard(0.2, at => at < 18.5 ? 0.04 : 0.2, 1);
        Assert.True(all.Max(m => m.Lift) > 1.7f);
        Assert.All(all.Where(m => m.At > 109.7), m => Assert.InRange(m.Loud, -1, 1));
        Assert.Equal(1f, all[^1].Lift);
    }

    [Fact]
    public void OnceItPlaysAloneItOnlyGoesBackDown()
    {
        // 14 dB quieter and staying so: lifted out of the hole, and gone from there within two seconds.
        var all = Heard(0.2, _ => 0.04, 1);
        var after = all.Where(m => m.At >= 108).ToList();
        Assert.True(after[0].Lift > 1.5f);
        for (var i = 1; i < after.Count; i++) Assert.True(after[i].Lift <= after[i - 1].Lift, $"{after[i].At}");
        Assert.All(after.Where(m => m.At > 110), m => Assert.InRange(m.Lift, 1f, 1.01f));
        // As loud as the last one until the end, quiet from there: not turned up at all.
        Assert.All(Heard(0.2, at => at < 18 ? 0.2 : 0.04, 1).Where(m => m.At > 108), m => Assert.Equal(1f, m.Lift));
    }

    [Fact]
    public void ItListensOnForTwoSecondsInFlowExperimentalOnly()
    {
        var plan = new FlowPlan(TransitionStyle.Fade, 100, 108, 10, 1, 0.5, 16);
        Assert.False(new FlowListener(plan).Carries(18.5));
        var listener = new FlowListener(plan with { Score = FlowComposer.Make(FlowBlend.Silk, 16, 8, 0.5, 0, new FlowTaste(), true) });
        Assert.False(listener.Carries(17.9));
        Assert.True(listener.Carries(18) && listener.Carries(19.9));
        Assert.False(listener.Carries(20.1));
        Assert.Null(new FlowHearing(listener, false).After(18.5));
        Assert.Same(listener, new FlowHearing(listener, true).After(18.5));
    }

    [Fact]
    public void TheMixerTurnsTheNextSongUpByWhatItHears()
    {
        var plan = new FlowPlan(TransitionStyle.Fade, 100, 108, 0, 1, 0.5, 16, FlowRecipe.PlayOut.Mix()) { Recipe = FlowRecipe.PlayOut };
        var listener = new FlowListener(plan);
        var a = new FlowProcessor(Rate, 2);
        for (var f = 0; f < Rate * 20; f += 1024) a.Process(Noise(1024, 0.2, f), 90 + (double)f / Rate, plan.AtA, listener);
        var b = new FlowProcessor(Rate, 2);
        double plain = 0, lifted = 0;
        for (var f = 0; f < Rate * 8; f += 1024)
        {
            var x = Noise(1024, 0.02, f);
            var y = x.ToArray();
            new FlowProcessor(Rate, 2).Process(x, (double)f / Rate, s => plan.AtB(s));
            b.Process(y, (double)f / Rate, s => plan.AtB(s), listener, incoming: true);
            plain += x.Sum(v => v * v);
            lifted += y.Sum(v => v * v);
        }
        Assert.True(lifted > plain * 1.5, $"{lifted / plain}");
    }
}
