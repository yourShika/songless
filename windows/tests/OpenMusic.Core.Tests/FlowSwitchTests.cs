using OpenMusic.Core;

namespace OpenMusic.Core.Tests;

/// <summary>Flow's filters and echo going on and off inside a song (<see cref="FlowProcessor"/>): no click where they do
/// (BUG-02), and a song left as it was once they are off. The music is made up here: a kick, a held bass, a chord and
/// soft hats, about what a pop mix holds.</summary>
public class FlowSwitchTests
{
    private const int Rate = 44100;
    private const double Beat = 0.5;

    private static float[] Music(double from, double to)
    {
        var random = new Random(3);
        var n = (int)((to - from) * Rate);
        var x = new float[n];
        double smooth = 0;
        for (var i = 0; i < n; i++)
        {
            var t = from + i / (double)Rate;
            double b = t / Beat % 1 * Beat, h = t / (Beat / 2) % 1 * Beat / 2;
            var v = 0.35 * Math.Sin(2 * Math.PI * 55 * t) + 0.35 * Math.Exp(-b * 18) * Math.Sin(2 * Math.PI * 60 * b)
                + 0.06 * (Math.Sin(2 * Math.PI * 220 * t) + Math.Sin(2 * Math.PI * 277.2 * t) + Math.Sin(2 * Math.PI * 329.6 * t));
            var noise = random.NextDouble() * 2 - 1;
            smooth += 0.5 * (noise - smooth);
            x[i] = (float)(v + 0.05 * Math.Exp(-h * 60) * (noise - smooth) + 0.004 * noise);
        }
        return x;
    }

    /// <summary>The loudest 2 ms above 2 kHz around <paramref name="at"/> against the loudest 2 ms in the 0.3 s before
    /// and after it (dB; each holds a hat at least): a click stands out from both, a filter that opens only from what
    /// came before.</summary>
    private static double Tick(float[] y, double t0, double at)
    {
        var f = new[] { Biquad.Identity, Biquad.Identity };
        for (var i = 0; i < 2; i++) f[i].Retune(PassKind.HighPass, 2000, Rate);
        var e = new double[y.Length];
        for (var i = 0; i < y.Length; i++) e[i] = Math.Pow(f[1].Run(f[0].Run(y[i])), 2);
        double Loudest(double a, double b)
        {
            double most = 0;
            for (var s = a; s < b; s += 0.0005)
            {
                var k = (int)((s - t0) * Rate);
                if (k < 0) continue;
                double sum = 0;
                for (var i = 0; i < 88 && k + i < e.Length; i++) sum += e[k + i];
                most = Math.Max(most, sum / 88);
            }
            return Math.Sqrt(most);
        }
        return 20 * Math.Log10(Loudest(at - 0.005, at + 0.006) / Math.Max(Loudest(at - 0.31, at - 0.008), Loudest(at + 0.009, at + 0.31)));
    }

    public static TheoryData<FlowRecipe, int, int, bool, double> Switches => new()
    {
        // Where each way switches a filter or the echo on or off (beats from where it begins; A: the song that leaves).
        { FlowRecipe.Drop, 16, 0, false, 15.4545 }, { FlowRecipe.Blend, 16, 0, false, 8.4545 }, { FlowRecipe.Blend, 16, 0, true, 12 },
        { FlowRecipe.Quick, 4, 0, true, 3 }, { FlowRecipe.Handover, 16, 0, false, 16 }, { FlowRecipe.Wash, 16, 0, true, 0 },
        { FlowRecipe.Dive, 4, 4, true, -4 }, { FlowRecipe.Dive, 4, 0, true, 0 }, { FlowRecipe.Sink, 8, 0, true, 0 },
        { FlowRecipe.Trail, 4, 0, true, 0.75 }, { FlowRecipe.Trail, 4, 4, true, -3.25 }, { FlowRecipe.Lift, 4, 0, true, 0.5 },
    };

    [Theory]
    [MemberData(nameof(Switches))]
    public void FiltersAndEchoComeAndGoWithoutAClick(FlowRecipe recipe, int beats, int lead, bool a, double where)
    {
        var ticks = new List<double>();
        // Moved by a fraction of a beat each time, so the place isn't always the same phase of the tones.
        for (var k = 0; k < 8; k++)
        {
            var start = 10 + k * 0.00237;
            var plan = new FlowPlan(recipe.Style(), start, start + beats * Beat, start, 1, Beat, beats, recipe.Mix()) { Recipe = recipe, LeadBeats = lead };
            var y = Music(7, start + beats * Beat + 1.5);
            Func<double, FlowFX> mix = a ? plan.AtA : at => plan.AtB(at);
            new FlowProcessor(Rate, 1).Process(y, 7, mix);
            ticks.Add(Tick(y, 7, start + where * Beat));
        }
        ticks.Sort();
        Console.WriteLine($"{recipe} {lead} {(a ? "A" : "B")} at {where}: median {ticks[4]:F1} dB, worst {ticks[^1]:F1} dB");
        // More top at the switch than in the loudest of the music around it (a hat): a click. Switched in one step, as
        // before: 5 to 11 dB in nine of these; softly: at most 0.5 dB.
        Assert.True(ticks[4] < 2, $"{recipe}: median {ticks[4]:F1} dB at the switch");
        Assert.True(ticks[^1] < 3, $"{recipe}: worst {ticks[^1]:F1} dB at the switch");
    }

    [Fact]
    public void OnceOffTheSongIsAsItWas()
    {
        var processor = new FlowProcessor(Rate, 2);
        var block = new float[2 * 441];
        for (var i = 0; i < block.Length; i++) block[i] = (float)Math.Sin(i * 0.05) * 0.5f;
        Assert.True(processor.Process(block.AsSpan().ToArray(), new FlowFX { HighPass = 400 }));
        // Off: it goes out over 15 ms, still working on the sound (and says so, for a player that would skip it).
        var going = block.AsSpan().ToArray();
        Assert.True(processor.Process(going.AsSpan(0, 2 * 220), FlowFX.Neutral));
        Assert.True(processor.IsSwitching);
        for (var i = 0; i < 4; i++) processor.Process(going.AsSpan().ToArray(), FlowFX.Neutral);
        Assert.False(processor.IsSwitching);
        var after = block.AsSpan().ToArray();
        Assert.False(processor.Process(after, FlowFX.Neutral));
        Assert.Equal(block, after);
    }

    [Fact]
    public void TheEchoGoesWhenTheFilterIsOff()
    {
        // An echo left in its line would sound in the next transition's first beat.
        var processor = new FlowProcessor(Rate, 1);
        var loud = new float[Rate / 10];
        Array.Fill(loud, 0.5f);
        processor.Process(loud, new FlowFX { EchoSend = 1, EchoFeedback = 0.5f, EchoDelay = 0.25f, Dry = 0 });
        for (var i = 0; i < 4; i++) processor.Process(new float[441], FlowFX.Neutral);
        var silence = new float[Rate];
        processor.Process(silence, new FlowFX { EchoSend = 0.01f, EchoFeedback = 0.5f, EchoDelay = 0.25f });
        Assert.All(silence, s => Assert.True(Math.Abs(s) < 1e-6));
    }
}
