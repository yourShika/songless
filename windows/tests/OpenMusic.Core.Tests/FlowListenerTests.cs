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
