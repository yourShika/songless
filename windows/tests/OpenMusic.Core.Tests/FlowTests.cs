using System.Text.Json;

namespace OpenMusic.Core.Tests;

/// <summary>Flow (port of the iPhone's BeatGrid, FlowPlan and FlowAudio): beats found in synthetic drum tracks at known
/// tempos, the planner's positions, outros, drops and the editor's shifts, the effect curves, the effects themselves,
/// the settings' JSON (the iPhone's shape) and the analyzer's cache.</summary>
[Collection("YouTubeBotCheck")]
public class FlowTests
{
    private const double Rate = FlowAnalyzer.Rate;

    /// <summary>A drum loop at <paramref name="bpm"/>: a kick on every beat (the bar's first one louder), a hat between
    /// beats, from <paramref name="offset"/> s on, with quiet noise under it.</summary>
    internal static float[] Drums(double bpm, double seconds, double offset = 0.25, int accentEvery = 4, double rate = Rate, int seed = 1)
    {
        var n = (int)(seconds * rate);
        var x = new float[n];
        var rng = new Random(seed);
        for (var i = 0; i < n; i++) x[i] = (float)((rng.NextDouble() - 0.5) * 0.004);
        var period = 60 / bpm;
        for (var b = 0; ; b++)
        {
            var t0 = offset + b * period;
            if (t0 >= seconds) break;
            var start = (int)(t0 * rate);
            var accent = b % accentEvery == 0 ? 1.0 : 0.6;
            for (var i = 0; i < (int)(0.12 * rate) && start + i < n; i++)
            {
                var t = i / rate;
                // A falling-pitch kick.
                var f = 50 + 90 * Math.Exp(-t * 30);
                x[start + i] += (float)(accent * 0.7 * Math.Exp(-t * 28) * Math.Sin(2 * Math.PI * f * t));
            }
            var hat = (int)((t0 + period / 2) * rate);
            for (var i = 0; i < (int)(0.03 * rate) && hat + i < n; i++)
                x[hat + i] += (float)(0.15 * Math.Exp(-i / rate * 120) * (rng.NextDouble() * 2 - 1));
        }
        return x;
    }

    [Theory]
    [InlineData(120)]
    [InlineData(124)]
    [InlineData(128)]
    [InlineData(100)]
    [InlineData(140)]
    [InlineData(92)]
    public void FindsTheTempoOfADrumLoop(double bpm)
    {
        var grid = BeatAnalyzer.Analyze(Drums(bpm, 45), Rate);
        Assert.NotNull(grid);
        Assert.InRange(grid.Bpm, bpm - 0.25, bpm + 0.25);
        Assert.True(grid.IsTrusted, $"confidence {grid.Confidence:F2}");
        // The first beat lands on a kick (0.25 s + whole beats), within a hop or two.
        var period = 60 / bpm;
        var off = ((grid.FirstBeat - 0.25) % period + period) % period;
        Assert.True(off < 0.025 || period - off < 0.025, $"first beat {grid.FirstBeat:F3}");
        // The accented kick starts the bar.
        var accented = (int)Math.Round((0.25 - grid.FirstBeat) / period);
        Assert.Equal(((accented % 4) + 4) % 4, grid.BarPhase);
        Assert.Equal((int)((45 - grid.FirstBeat) / period), grid.Energy.Length, 1.0);
    }

    [Fact]
    public void ATailPieceKeepsItsSongTime()
    {
        var grid = BeatAnalyzer.Analyze(Drums(124, 60, offset: 0.1), Rate, startTime: 140);
        Assert.NotNull(grid);
        Assert.InRange(grid.FirstBeat, 140, 140 + 60.0 / 124 + 0.05);
        var period = 60.0 / 124;
        var off = ((grid.FirstBeat - 140.1) % period + period) % period;
        Assert.True(off < 0.025 || period - off < 0.025, $"first beat {grid.FirstBeat:F3}");
    }

    [Fact]
    public void NoiseAndSilenceHaveNoTrustedBeat()
    {
        var rng = new Random(7);
        var noise = new float[(int)(30 * Rate)];
        for (var i = 0; i < noise.Length; i++) noise[i] = (float)((rng.NextDouble() - 0.5) * 0.5);
        var grid = BeatAnalyzer.Analyze(noise, Rate);
        Assert.True(grid is null || !grid.IsTrusted, $"confidence {grid?.Confidence:F2}");
        Assert.Null(BeatAnalyzer.Analyze(new float[(int)(30 * Rate)], Rate));
        // Too short to tell.
        Assert.Null(BeatAnalyzer.Analyze(Drums(120, 6), Rate));
    }

    [Fact]
    public void GridArithmetic()
    {
        var g = new BeatGrid { Bpm = 120, FirstBeat = 1, BarPhase = 2, Confidence = 0.9 };
        Assert.Equal(0.5, g.Period);
        Assert.Equal(3.0, g.TimeOfBeat(4));
        Assert.Equal(4, g.BeatAtOrAfter(2.9));
        Assert.Equal(4, g.BeatAtOrAfter(3.0));
        Assert.Equal(3, g.BeatAtOrBefore(2.9));
        Assert.Equal(4, g.BeatAtOrBefore(3.0));
        Assert.Equal(6, g.BarStartAtOrAfter(3));
        Assert.Equal(2, g.BarStartAtOrBefore(5));
        Assert.Equal(-2, g.BarStartAtOrBefore(1));
        Assert.True(g.IsTrusted);
        Assert.False((g with { Confidence = 0.29 }).IsTrusted);
    }

    // MARK: Planning

    private static BeatGrid Grid(double bpm, double first, int beats, float level = 0.5f, int barPhase = 0, double confidence = 0.9) =>
        new() { Bpm = bpm, FirstBeat = first, BarPhase = barPhase, Confidence = confidence, Energy = Enumerable.Repeat(level, beats).ToArray() };

    /// <summary>A 180 s song at 120 BPM (its tail measured from 120 s) into one at 124 BPM that starts at 0.1 s.</summary>
    private static (FlowInfo A, FlowInfo B) Pair() =>
        (new FlowInfo { Intro = Grid(120, 0, 90), Tail = Grid(120, 120, 120), Lead = 0, Length = 180 },
         new FlowInfo { Intro = Grid(124, 0.1, 92), Tail = Grid(124, 150, 120), Lead = 0.1, Length = 200 });

    [Fact]
    public void PlansABlendOnTheBar()
    {
        var (a, b) = Pair();
        var plan = FlowPlanner.Plan(a, b, 180, new TransitionChoice { Style = TransitionStyle.Blend, Beats = 16 });
        Assert.NotNull(plan);
        Assert.Equal(TransitionStyle.Blend, plan.Style);
        // Last beat 119 (179.5 s); 16 beats before that, on a bar: beat 100 = 170 s.
        Assert.Equal(170, plan.OutStart, 6);
        Assert.Equal(178, plan.OutEnd, 6);
        Assert.Equal(0.1, plan.InStart, 6);
        Assert.Equal(120.0 / 124, plan.Rate, 6);
        Assert.Equal(0.5, plan.Beat);
        Assert.Equal(16, plan.Beats);
        Assert.Equal(8, plan.Length, 6);

        var eight = FlowPlanner.Plan(a, b, 180, new TransitionChoice { Style = TransitionStyle.Filter, Beats = 8 })!;
        Assert.Equal(TransitionStyle.Filter, eight.Style);
        // Beat 111 is no bar start: back to 108 (174 s).
        Assert.Equal(174, eight.OutStart, 6);
        Assert.Equal(178, eight.OutEnd, 6);

        var cut = FlowPlanner.Plan(a, b, 180, new TransitionChoice { Style = TransitionStyle.Cut })!;
        Assert.Equal(TransitionStyle.Cut, cut.Style);
        Assert.Equal(1, cut.Beats);
        Assert.Equal(0.03, cut.Length, 6);
        Assert.Equal(120.0 / 124, cut.Rate, 6);

        // Echo and fade don't bend the tempo.
        Assert.Equal(1, FlowPlanner.Plan(a, b, 180, new TransitionChoice { Style = TransitionStyle.Echo })!.Rate);
        Assert.Equal(1, FlowPlanner.Plan(a, b, 180, new TransitionChoice { Style = TransitionStyle.Fade })!.Rate);
    }

    [Fact]
    public void AutoPicksByWhatWasMeasured()
    {
        var (a, b) = Pair();
        Assert.Equal(TransitionStyle.Blend, FlowPlanner.Plan(a, b, 180, new TransitionChoice())!.Style);
        // Tempos too far apart (120 into 150): one of the ways without two beats side by side, no bend (never the full
        // echo unasked).
        var far = b with { Intro = Grid(150, 0.1, 110) };
        var sweep = FlowPlanner.Plan(a, far, 180, new TransitionChoice())!;
        Assert.False(sweep.Recipe!.Value.IsMatched());
        Assert.InRange(sweep.Beats, 1, 4);
        Assert.NotEqual(MixEffect.Echo, sweep.Parts.Effect);
        Assert.Equal(1, sweep.Rate);
        // Half or double tempo counts: 120 into 61 BPM is 120 into 122.
        var half = FlowPlanner.Plan(a, b with { Intro = Grid(61, 0.1, 50) }, 180, new TransitionChoice())!;
        Assert.Equal(TransitionStyle.Blend, half.Style);
        Assert.Equal(120.0 / 122, half.Rate, 6);
        // Blend asked, beats that don't fit: a filter sweep.
        Assert.Equal(TransitionStyle.Filter, FlowPlanner.Plan(a, far, 180, new TransitionChoice { Style = TransitionStyle.Blend })!.Style);
        // Without effects the filter and the echo become a mix or a fade.
        var plain = FlowPlanner.Plan(a, far, 180, new TransitionChoice(), effects: false)!;
        Assert.Equal(plain.Parts.VolumeOnly, plain.Parts);
        Assert.Equal(TransitionStyle.Blend, FlowPlanner.Plan(a, b, 180, new TransitionChoice { Style = TransitionStyle.Echo }, effects: false)!.Style);
        // No trusted beat at A's end: a fade over beats × 0.5 s, beat-bound styles can't be planned.
        var loose = a with { Tail = Grid(120, 120, 120, confidence: 0.1) };
        var fade = FlowPlanner.Plan(loose, b, 180, new TransitionChoice())!;
        Assert.Equal(TransitionStyle.Fade, fade.Style);
        Assert.Equal(172, fade.OutStart, 6);
        Assert.Equal(180, fade.OutEnd, 6);
        Assert.Equal(0.1, fade.InStart, 6);
        Assert.Null(FlowPlanner.Plan(loose, b, 180, new TransitionChoice { Style = TransitionStyle.Echo }));
        Assert.Null(FlowPlanner.Plan(loose, b, 180, new TransitionChoice { Style = TransitionStyle.Cut }));
        // Too little of A measured.
        Assert.Null(FlowPlanner.Plan(a with { Tail = Grid(120, 170, 20) }, b, 180, new TransitionChoice { Beats = 32 }));
    }

    [Fact]
    public void ShiftsMoveThePlanAndClamp()
    {
        var (a, b) = Pair();
        var plan = FlowPlanner.Plan(a, b, 180, new TransitionChoice { Beats = 16, OutShift = -8, InShift = 4 })!;
        Assert.Equal(166, plan.OutStart, 6);
        Assert.Equal(174, plan.OutEnd, 6);
        Assert.Equal(0.1 + 4 * 60.0 / 124, plan.InStart, 6);
        // Later than the song allows: the last place that still fits the transition (beat 119 − 16 = 103).
        var late = FlowPlanner.Plan(a, b, 180, new TransitionChoice { Beats = 16, OutShift = 100 })!;
        Assert.Equal(120 + 103 * 0.5, late.OutStart, 6);
        Assert.Equal(179.5, late.OutEnd, 6);
        // Earlier than what was measured: its first beat.
        Assert.Equal(120, FlowPlanner.Plan(a, b, 180, new TransitionChoice { OutShift = -1000 })!.OutStart, 6);
        // B can't start before its own first beat.
        Assert.Equal(0.1, FlowPlanner.Plan(a, b, 180, new TransitionChoice { InShift = -50 })!.InStart, 6);
        // B without a beat: moved by A's beat; without any beat: half-seconds, and only earlier at A's end.
        var noBeatB = b with { Intro = null };
        Assert.Equal(0.1 + 3 * 0.5, FlowPlanner.Plan(a, noBeatB, 180, new TransitionChoice { Style = TransitionStyle.Fade, InShift = 3 })!.InStart, 6);
        var loose = a with { Tail = null };
        var fade = FlowPlanner.Plan(loose, noBeatB, 180, new TransitionChoice { OutShift = -6, InShift = 2 })!;
        Assert.Equal(180 - 3 - 8, fade.OutStart, 6);
        Assert.Equal(177, fade.OutEnd, 6);
        Assert.Equal(0.1 + 1, fade.InStart, 6);
        Assert.Equal(172, FlowPlanner.Plan(loose, noBeatB, 180, new TransitionChoice { OutShift = 6 })!.OutStart, 6);
    }

    [Fact]
    public void AMissedStartMovesToTheNextBarOrFades()
    {
        var (a, b) = Pair();
        var choice = new TransitionChoice { Beats = 16 }; // a fixed length (automatic would pick its own)
        // Planned at 170 s (beat 100); from 170.2 s on the next bar is beat 104 (172 s), with 15 beats left before beat 119.
        var late = FlowPlanner.Plan(a, b, 180, choice, earliest: 170.2)!;
        Assert.Equal(172, late.OutStart, 6);
        Assert.Equal(15, late.Beats);
        Assert.Equal(179.5, late.OutEnd, 6);
        Assert.Equal(TransitionStyle.Blend, late.Style);
        Assert.Equal(120.0 / 124, late.Rate, 6);
        // An earliest before the planned bar changes nothing.
        Assert.True(FlowPlanner.Plan(a, b, 180, choice)!.SameTiming(FlowPlanner.Plan(a, b, 180, choice, earliest: 100)));
        // Fewer than 4 beats left: no beat-matched transition (the engine fades instead).
        Assert.Null(FlowPlanner.Plan(a, b, 180, choice, earliest: 178.2));
        // A cut only needs a bar before A's last beat.
        Assert.Equal(176, FlowPlanner.Plan(a, b, 180, new TransitionChoice { Style = TransitionStyle.Cut }, earliest: 174.5)!.OutStart, 6);
        Assert.Null(FlowPlanner.Plan(a, b, 180, new TransitionChoice { Style = TransitionStyle.Cut }, earliest: 179.6));
        // No beat at A's end: the fade starts later and gets shorter.
        var loose = a with { Tail = null };
        var fade = FlowPlanner.Plan(loose, b, 180, choice, earliest: 175)!;
        Assert.Equal(175, fade.OutStart, 6);
        Assert.Equal(180, fade.OutEnd, 6);
        Assert.Equal(10, fade.Beats);
        Assert.Null(FlowPlanner.Plan(loose, b, 180, choice, earliest: 179.5));
        // The fallback fade: the last 6 s, or what is left, at least 1 s.
        var fallback = FlowPlanner.FallbackFade(180, 100, 0.1)!;
        Assert.Equal((174.0, 180.0, 0.1, TransitionStyle.Fade), (fallback.OutStart, fallback.OutEnd, fallback.InStart, fallback.Style));
        Assert.Equal(177.5, FlowPlanner.FallbackFade(180, 177.5, 0)!.OutStart, 6);
        Assert.Null(FlowPlanner.FallbackFade(180, 179.2, 0));
    }

    [Fact]
    public void TheWindowIsKnownFromTheEndingSongAlone()
    {
        var (a, b) = Pair();
        // Where the transition leaves A, planned with B still unmeasured (the engines mark that on the progress bar
        // before B is measured).
        static (double, double)? Window(FlowInfo ending, TransitionChoice pick) =>
            FlowPlanner.Plan(ending, FlowPlanner.Unmeasured, 180, pick) is { } p ? (p.OutStart, p.OutEnd) : null;
        // Whatever B turns out to be, the transition leaves A where the window said.
        foreach (var choice in new[]
                 {
                     new TransitionChoice { Style = TransitionStyle.Blend, Beats = 16 }, new TransitionChoice { Style = TransitionStyle.Filter, Beats = 8 },
                     new TransitionChoice { Style = TransitionStyle.Cut }, new TransitionChoice { Style = TransitionStyle.Echo, OutShift = -8 },
                 })
        {
            foreach (var other in new[] { b, b with { Intro = Grid(150, 0.1, 110) }, FlowPlanner.Unmeasured })
            {
                var plan = FlowPlanner.Plan(a, other, 180, choice)!;
                Assert.Equal<(double, double)?>((plan.OutStart, plan.OutEnd), Window(a, choice));
            }
        }
        // A without a beat: the fade's window; a beat-bound style without A's beat: none.
        var loose = a with { Tail = null };
        Assert.Equal<(double, double)?>((172.0, 180.0), Window(loose, new TransitionChoice()));
        Assert.Null(Window(loose, new TransitionChoice { Style = TransitionStyle.Echo }));
        // B unmeasured still gets a plan on A's beat.
        Assert.False(FlowPlanner.Plan(a, FlowPlanner.Unmeasured, 180, new TransitionChoice())!.Recipe!.Value.IsMatched());
    }

    [Fact]
    public void AQuietOutroStartsTheMixEarly()
    {
        var (a, b) = Pair();
        // The last 32 beats (from beat 88, 164 s) at a tenth of the song's loudness: the outro is found bar by bar from
        // the end, 92 (166 s) is the first whole quiet bar the search reaches.
        var energy = Enumerable.Repeat(0.5f, 120).ToArray();
        for (var i = 88; i < 120; i++) energy[i] = 0.05f;
        var withOutro = a with { Tail = a.Tail! with { Energy = energy } };
        Assert.Equal(92, FlowPlanner.OutroStart(withOutro.Tail!, 119));
        var plan = FlowPlanner.Plan(withOutro, b, 180, new TransitionChoice { Style = TransitionStyle.Blend })!;
        Assert.Equal(166, plan.OutStart, 6);
        Assert.Equal(174, plan.OutEnd, 6);
        // Automatic doesn't leave a hole: the next song is there before the quiet begins.
        Assert.InRange(FlowPlanner.Plan(withOutro, b, 180, new TransitionChoice())!.OutStart, 130, 164);
        // A short quiet ending (8 beats) isn't an outro.
        var shortEnd = Enumerable.Repeat(0.5f, 120).ToArray();
        for (var i = 112; i < 120; i++) shortEnd[i] = 0.05f;
        Assert.Null(FlowPlanner.OutroStart(a.Tail! with { Energy = shortEnd }, 119));
    }

    [Fact]
    public void ABuildUpLetsTheDropArriveAsTheLastSongLeaves()
    {
        var (a, b) = Pair();
        // B: 32 quiet beats, then the drop at beat 32.
        var energy = Enumerable.Repeat(0.6f, 92).ToArray();
        for (var i = 0; i < 32; i++) energy[i] = 0.1f;
        var grid = b.Intro! with { Energy = energy };
        Assert.Equal(32, FlowPlanner.DropStart(grid, 0));
        var plan = FlowPlanner.Plan(a, b with { Intro = grid }, 180, new TransitionChoice { Beats = 16 })!;
        // 16 beats before the drop: beat 16.
        Assert.Equal(grid.TimeOfBeat(16), plan.InStart, 6);
        // Full from the start: nothing to wait for.
        Assert.Null(FlowPlanner.DropStart(b.Intro!, 0));
    }

    [Fact]
    public void EffectCurves()
    {
        var plan = new FlowPlan(TransitionStyle.Blend, 100, 108, 0, 1, 0.5, 16);
        var (a0, b0) = plan.Fx(0);
        Assert.Equal(1, a0.Gain, 5);
        Assert.Equal(0, b0.Gain, 5);
        Assert.Equal(220, b0.HighPass, 3);
        Assert.Equal(0, a0.HighPass, 3);
        Assert.Equal(0, a0.LowPass);
        var (aMid, bMid) = plan.Fx(4.5); // 9 beats in: the bass lines have swapped
        Assert.Equal(1, bMid.Gain, 5);
        Assert.Equal(0, bMid.HighPass, 3);
        Assert.Equal(220, aMid.HighPass, 3);
        var (aEnd, bEnd) = plan.Fx(8);
        Assert.Equal(0, aEnd.Gain, 5);
        Assert.Equal(2000, aEnd.LowPass, 1);
        Assert.Equal(1, bEnd.Gain, 5);
        Assert.Equal(aEnd, plan.Fx(20).A); // held at the end

        var echo = new FlowPlan(TransitionStyle.Echo, 100, 108, 0, 1, 0.5, 16);
        var (e0, _) = echo.Fx(0.25);
        Assert.Equal(1, e0.EchoSend);
        Assert.Equal(0.5f, e0.EchoDelay);
        Assert.Equal(0.5, e0.Dry, 5);
        var (e1, eb1) = echo.Fx(1);
        Assert.Equal(0, e1.EchoSend);
        Assert.Equal(0, e1.Dry);
        Assert.True(e1.EchoFeedback is > 0.5f and < 0.56f);
        Assert.Equal(1, eb1.Gain, 5);

        var filter = new FlowPlan(TransitionStyle.Filter, 100, 108, 0, 1, 0.5, 16);
        Assert.Equal(18000, filter.Fx(0).A.LowPass, 1);
        Assert.Equal(1800, filter.Fx(0).B.HighPass, 1);
        Assert.Equal(250, filter.Fx(8).A.LowPass, 1);
        Assert.Equal(0, filter.Fx(8).B.HighPass);

        var cut = new FlowPlan(TransitionStyle.Cut, 100, 100.03, 0, 1, 0.5, 1);
        Assert.Equal((0f, 1f), (cut.Fx(0).A.Gain, cut.Fx(0).B.Gain));
        var fade = new FlowPlan(TransitionStyle.Fade, 100, 108, 0, 1, 0.5, 16);
        Assert.Equal(Math.Cos(Math.PI / 4), fade.Fx(4).A.Gain, 5);
        Assert.Equal(Math.Sin(Math.PI / 4), fade.Fx(4).B.Gain, 5);
    }

    // MARK: Effects

    private static float[] Sine(double hz, int frames, int channels = 2, double rate = 44100)
    {
        var x = new float[frames * channels];
        for (var f = 0; f < frames; f++)
            for (var c = 0; c < channels; c++) x[f * channels + c] = (float)(0.5 * Math.Sin(2 * Math.PI * hz * f / rate));
        return x;
    }

    private static double Rms(ReadOnlySpan<float> x)
    {
        double s = 0;
        foreach (var v in x) s += (double)v * v;
        return Math.Sqrt(s / Math.Max(1, x.Length));
    }

    [Fact]
    public void NeutralEffectsLeaveTheSoundAlone()
    {
        var p = new FlowProcessor(44100, 2);
        var block = Sine(440, 4096);
        var copy = block.ToArray();
        Assert.False(p.Process(block, FlowFX.Neutral));
        Assert.Equal(copy, block);
        Assert.True(FlowProcessor.IsNeutral(new FlowFX { LowPass = 19500 }));
        Assert.False(FlowProcessor.IsNeutral(new FlowFX { HighPass = 220 }));
    }

    [Fact]
    public void FiltersAndEchoWork()
    {
        // High-pass at 1 kHz takes most of a 100 Hz tone (24 dB/octave: over 60 dB down).
        var hp = new FlowProcessor(44100, 2);
        var low = Sine(100, 44100);
        Assert.True(hp.Process(low, new FlowFX { HighPass = 1000 }));
        Assert.True(Rms(low.AsSpan(20000)) < 0.5 / Math.Sqrt(2) * 0.01);
        // Low-pass at 250 Hz takes a 5 kHz tone.
        var lp = new FlowProcessor(44100, 1);
        var high = Sine(5000, 44100, channels: 1);
        lp.Process(high, new FlowFX { LowPass = 250 });
        Assert.True(Rms(high.AsSpan(20000)) < 0.001);
        // An echo of a beat (0.25 s) rings on after the song itself is gone.
        var echo = new FlowProcessor(44100, 1);
        var burst = Sine(440, 4410, channels: 1);
        echo.Process(burst, new FlowFX { EchoSend = 1, EchoFeedback = 0.5f, EchoDelay = 0.25f, Dry = 1 });
        var after = new float[44100];
        echo.Process(after, new FlowFX { EchoSend = 0, EchoFeedback = 0.5f, EchoDelay = 0.25f, Dry = 0 });
        Assert.True(Rms(after.AsSpan((int)(0.25 * 44100) - 4410, 4410)) > 0.1, "first repeat");
        Assert.True(Rms(after.AsSpan((int)(0.5 * 44100) - 4410, 4410)) is > 0.05 and < 0.2, "second repeat, half as loud");
    }

    [Fact]
    public void TheControlCarriesTheSettings()
    {
        var control = new FlowFXControl();
        Assert.Equal(FlowFX.Neutral, control.Current);
        Assert.False(control.IsActive);
        var fx = new FlowFX { HighPass = 220, LowPass = 2000, EchoSend = 1, EchoFeedback = 0.55f, EchoDelay = 0.5f, Dry = 0.3f, Gain = 1 };
        control.Set(fx);
        Assert.Equal(fx, control.Current);
        Assert.True(control.IsActive);
        control.CountBlock();
        control.CountBlock();
        Assert.Equal(2, control.RenderedBlocks);
    }

    // MARK: Settings and their JSON

    [Fact]
    public void ChoicesReadAndWriteTheIPhonesJson()
    {
        var old = JsonSerializer.Deserialize("""{"style":"blend","beats":8}""", FlowJsonContext.Default.TransitionChoice)!;
        Assert.Equal(new TransitionChoice { Style = TransitionStyle.Blend, Beats = 8 }, old);
        Assert.Equal(0, old.OutShift);
        Assert.Equal(0, old.InShift);
        Assert.Equal("""{"style":"blend","beats":8}""", JsonSerializer.Serialize(old, FlowJsonContext.Default.TransitionChoice));
        var moved = new TransitionChoice { Style = TransitionStyle.Echo, Beats = 32, OutShift = -4, InShift = 8 };
        var json = JsonSerializer.Serialize(moved, FlowJsonContext.Default.TransitionChoice);
        Assert.Equal("""{"style":"echo","beats":32,"outShift":-4,"inShift":8}""", json);
        Assert.Equal(moved, JsonSerializer.Deserialize(json, FlowJsonContext.Default.TransitionChoice));
        Assert.Equal("""{"style":"cut","beats":0,"inShift":2}""", JsonSerializer.Serialize(new TransitionChoice { Style = TransitionStyle.Cut, InShift = 2 }, FlowJsonContext.Default.TransitionChoice));
        Assert.Equal(["auto", "blend", "filter", "echo", "cut", "fade"], TransitionStyles.All.Select(s => s.RawValue()));
        Assert.Equal(TransitionStyle.Filter, TransitionStyles.Parse("filter"));
        Assert.Null(TransitionStyles.Parse("swirl"));
    }

    [Fact]
    public void SettingsResolveTransitions()
    {
        var saved = 0;
        var s = new FlowSettings { Changed = () => saved++ };
        var playlist = new PlaybackContext(PlaybackContextKind.Playlist, "Mix", "PL1", ProviderId.YouTubeMusic);
        var mix = new PlaybackContext(PlaybackContextKind.Playlist, "Mine", "mix:ABC");
        Assert.Equal("youtubeMusic|PL1", FlowSettings.PlaylistKey(playlist));
        Assert.Equal("|mix:ABC", FlowSettings.PlaylistKey(mix));
        Assert.Null(FlowSettings.PlaylistKey(PlaybackContext.Autoplay));

        Assert.Null(s.ResolvedTransition("a", "b", playlist));
        Assert.False(s.FlowWanted("a", playlist));
        s.SetFlow(true, playlist);
        Assert.True(s.IsFlowOn(playlist));
        Assert.Equal(s.FlowDefault, s.ResolvedTransition("a", "b", playlist));
        Assert.Null(s.ResolvedTransition("a", "b", mix));
        Assert.True(s.FlowWanted("a", playlist));
        s.SetFlow(false, playlist);
        Assert.Empty(s.FlowPlaylists);

        var own = new TransitionChoice { Style = TransitionStyle.Cut };
        s.SetTransition(own, after: "a");
        Assert.Equal(own, s.ResolvedTransition("a", "b", null));
        Assert.True(s.FlowWanted("x", null));
        Assert.True(s.HasOwnTransition("a", null));
        var pair = new TransitionChoice { Style = TransitionStyle.Echo, Beats = 8, OutShift = 2 };
        s.SetTransition(pair, from: "a", to: "b");
        Assert.Equal(pair, s.ResolvedTransition("a", "b", null));
        Assert.Equal(own, s.ResolvedTransition("a", "c", null));
        Assert.Equal("a>b", s.PairTransitions.Keys.Single());
        Assert.True(s.HasPairTransition("a"));
        Assert.False(s.HasPairTransition("b"));
        s.SetTransition(null, after: "a");
        Assert.True(s.FlowWanted("a", null));
        Assert.False(s.FlowWanted("b", null));
        Assert.True(s.HasOwnTransition("a", "b"));
        Assert.False(s.HasOwnTransition("a", "c"));
        s.SetTransition(null, from: "a", to: "b");
        Assert.Null(s.ResolvedTransition("a", "b", null));
        s.Flow = true;
        Assert.Equal(s.FlowDefault, s.ResolvedTransition("a", null, null));
        Assert.Equal(6, saved);
    }

    [Fact]
    public void SettingsRoundTrip()
    {
        var s = new FlowSettings { Flow = true, FlowDefault = new TransitionChoice { Style = TransitionStyle.Filter, Beats = 8 } };
        s.SetTransition(new TransitionChoice { Style = TransitionStyle.Fade, Beats = 4 }, after: "youtubeMusic:x");
        s.SetTransition(new TransitionChoice { Style = TransitionStyle.Blend, Beats = 16, OutShift = -4 }, from: "youtubeMusic:x", to: "youtubeMusic:y");
        s.SetFlow(true, new PlaybackContext(PlaybackContextKind.Playlist, "P", "PL9", ProviderId.YouTubeMusic));
        var json = JsonSerializer.Serialize(s, FlowJsonContext.Default.FlowSettings);
        // Each value in the iPhone's shape (compared parsed: the encoder may escape ">").
        var node = System.Text.Json.Nodes.JsonNode.Parse(json)!;
        Assert.Equal("""{"youtubeMusic:x>youtubeMusic:y":{"style":"blend","beats":16,"outShift":-4}}""",
            JsonSerializer.Serialize(s.PairTransitions, FlowJsonContext.Relaxed.DictionaryStringTransitionChoice));
        Assert.Equal("blend", (string?)node["pairTransitions"]!["youtubeMusic:x>youtubeMusic:y"]!["style"]);
        Assert.Equal(-4, (int)node["pairTransitions"]!["youtubeMusic:x>youtubeMusic:y"]!["outShift"]!);
        Assert.Equal("youtubeMusic|PL9", (string?)node["flowPlaylists"]![0]);
        Assert.Equal("""{"style":"filter","beats":8}""", node["flowDefault"]!.ToJsonString());
        var back = JsonSerializer.Deserialize(json, FlowJsonContext.Default.FlowSettings)!.Normalize();
        Assert.True(back.Flow);
        Assert.Equal(s.FlowDefault, back.FlowDefault);
        Assert.Equal(s.Transitions, back.Transitions);
        Assert.Equal(s.PairTransitions, back.PairTransitions);
        Assert.Equal(s.FlowPlaylists, back.FlowPlaylists);
        // From an older file: everything missing.
        var empty = JsonSerializer.Deserialize("{}", FlowJsonContext.Default.FlowSettings)!.Normalize();
        Assert.False(empty.Flow);
        Assert.Equal(new TransitionChoice(), empty.FlowDefault);
        Assert.Equal(TransitionChoice.AutomaticBeats, JsonSerializer.Deserialize("""{"flowDefault":{"style":"blend","beats":5}}""", FlowJsonContext.Default.FlowSettings)!.Normalize().FlowDefault.Beats);
    }

    // MARK: Analyzer

    private sealed class FakeDecoder(Func<Track, FlowAudio?> make) : IFlowDecoder
    {
        public int Calls;

        public async Task<FlowAudio?> DecodeAsync(Track track, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            await Task.Delay(20, ct);
            return make(track);
        }
    }

    [Fact]
    public void MeasuresAWholeSongAndItsPieces()
    {
        // 90 s: 120 BPM, then 124 BPM from 45 s on, after 0.5 s of silence.
        var song = Drums(120, 90, offset: 0.5);
        var second = Drums(124, 45, offset: 0.0);
        Array.Copy(second, 0, song, (int)(45 * Rate), second.Length);
        Array.Clear(song, 0, (int)(0.45 * Rate));
        var info = FlowAnalyzer.MeasureWhole(song);
        // Its loudness too, for Sound Check (a song twice as loud reads 6 dB louder).
        Assert.NotNull(info.Loudness);
        var louder = FlowAnalyzer.MeasureWhole([.. song.Select(s => s * 2)]);
        Assert.InRange(louder.Loudness!.Value - info.Loudness!.Value, 5.5, 6.5);
        Assert.Equal(90, info.Length!.Value, 3);
        Assert.InRange(info.Lead, 0.44, 0.51);
        Assert.InRange(info.Intro!.Bpm, 119.75, 120.25);
        Assert.InRange(info.Tail!.Bpm, 123.75, 124.25);
        Assert.InRange(info.Tail.FirstBeat, 30, 31);
        Assert.Equal((120, 124), (Math.Round(info.Tempo!.Value.Start), Math.Round(info.Tempo.Value.End!.Value)));

        var pieces = FlowAnalyzer.MeasurePieces(Drums(128, 45), Drums(128, 60), 140, 200);
        Assert.InRange(pieces.Tail!.FirstBeat, 140, 141);
        Assert.Equal(200, pieces.Length);
        // A short song's intro piece is all of it.
        var shortSong = FlowAnalyzer.MeasurePieces(Drums(100, 40), null, null, 40);
        Assert.Same(shortSong.Intro, shortSong.Tail);
        Assert.Null(FlowAnalyzer.MeasurePieces(Drums(100, 45), null, null, 200).Tail);
    }

    /// <summary>A stream is measured in the whole segments the iPhone fetches, and ends where its audio does.</summary>
    [Fact]
    public void AStreamIsMeasuredInWholeSegments()
    {
        // Ten seconds each and a rest, 160.07 s; its service says 161.
        double[] segments = [.. Enumerable.Repeat(10.0, 16), 0.07];
        var (intro, tail, length) = FlowAudio.PiecesOf(segments, 161);
        Assert.Equal(50, intro);
        Assert.Equal(100, tail!.Value, 6);
        Assert.Equal(160.07, length!.Value, 6);
        // Fewer than are needed for both: the tail begins at the start.
        Assert.Equal((50, 0.0, 50.0), FlowAudio.PiecesOf([.. Enumerable.Repeat(10.0, 5)], 51));
        // So short that its start is all of it.
        Assert.Equal((40, null, 40.0), FlowAudio.PiecesOf([.. Enumerable.Repeat(10.0, 4)], 41));
        // Nothing known of its segments: by the service's length, as before.
        Assert.Equal((45, 101.0, 161.0), FlowAudio.PiecesOf(null, 161));
        Assert.Equal((45, null, 46.0), FlowAudio.PiecesOf([], 46));
        Assert.Equal((45, null, null), FlowAudio.PiecesOf(null, null));
    }

    /// <summary>One song's end, once as its service says it (a second too late), once as the player finds it: the editor
    /// planned with the first, the player with the second, a bar apart.</summary>
    [Fact]
    public async Task TheEditorPlansWithTheEndThePlayerFound()
    {
        var track = T.MakeTracks(1)[0];
        var sound = Drums(120, 160.07);
        const double stated = 161;
        var (introEnd, tailStart, _) = FlowAudio.PiecesOf(null, stated);
        float[] Cut(double from, double to) => sound[(int)(from * FlowAnalyzer.Rate)..Math.Min(sound.Length, (int)(to * FlowAnalyzer.Rate))];
        var analyzer = new FlowAnalyzer(null, new FakeDecoder(_ => new FlowAudio.Pieces(Cut(0, introEnd), Cut(tailStart!.Value, stated), tailStart, stated)));
        var info = (await analyzer.InfoAsync(track))!;
        Assert.Equal(stated, analyzer.LengthOf(track.Id));
        var choice = new TransitionChoice { Style = TransitionStyle.Blend, Beats = 16, OutShift = -8 };
        var next = FlowAnalyzer.MeasureWhole(Drums(120, 100));
        double Start(double end) => FlowPlanner.Plan(info, next, end, choice)!.OutStart;
        Assert.InRange(Start(stated) - Start(160.07), 1.9, 2.1);

        analyzer.Lasts(track.Id, 160.07);
        Assert.Equal(160.07, analyzer.LengthOf(track.Id));
        Assert.Equal(160.07, analyzer.Cached(track.Id)!.Length);
        Assert.Equal(Start(160.07), Start(analyzer.LengthOf(track.Id)!.Value));
        // What says nothing changes nothing.
        analyzer.Lasts(track.Id, 0);
        analyzer.Lasts(track.Id, double.NaN);
        Assert.Equal(160.07, analyzer.LengthOf(track.Id));
        // A song that was only opened so far.
        analyzer.Lasts("other", 200.5);
        Assert.Equal(200.5, analyzer.LengthOf("other"));
        Assert.Null(analyzer.LengthOf("unknown"));
    }

    /// <summary>The line two devices' logs are compared by: word for word as the iPhone's (FlowTests.swift).</summary>
    [Fact]
    public void ThePlansTraceReadsTheSameOnEveryDevice()
    {
        BeatGrid Grid(double bpm, double first, int bar) => new() { Bpm = bpm, FirstBeat = first, BarPhase = bar, Confidence = 1, Energy = [] };
        var plan = new FlowPlan(TransitionStyle.Blend, 100.5, 108.5, 12.25, 1.0157, 0.5, 16, TransitionMix.Of(TransitionStyle.Blend));
        var a = new FlowInfo { Tail = Grid(120, 100.125, 2) };
        Assert.Equal("from A's end at 160.070 s (120.000 BPM, beat 0 at 100.125 s, bar on 2) and B (no beat), moved -64 and 31 beats: A 100.500 s, B 12.250 s, ×1.01570",
            FlowPlanner.Trace(plan, 160.07, a, null, new TransitionChoice { OutShift = -64, InShift = 31 }));
    }

    /// <summary>A bent player sounds behind the place it gives, one at its own tempo doesn't: the numbers were measured at
    /// what the players hand to Windows. A bend too small to hear isn't given to it at all.</summary>
    [Fact]
    public void ABentPlayerIsAllowedItsDelay()
    {
        Assert.Equal(0, FlowTempo.Behind(1));
        Assert.Equal(1, FlowTempo.Playable(0.9998));
        Assert.Equal(1, FlowTempo.Playable(1.0005));
        Assert.Equal(1.0157, FlowTempo.Playable(1.0157));
        Assert.Equal(0.998, FlowTempo.Playable(0.998));
        // Rate, and how late it was heard (ms), the player at ×1 beside it being on time.
        foreach (var (rate, late) in new[] { (0.93, 40.0), (0.97, 36), (0.999, 37), (1.005, 48), (1.0157, 48), (1.04, 50) })
            Assert.InRange(FlowTempo.Behind(rate) / rate * 1000 - late, -3, 3);
        // Far from its own tempo, by clicks on the other song's beat.
        foreach (var (rate, late) in new[] { (0.714, 54.0), (0.8, 55), (1.2, 38), (1.389, 34), (1.4, 37) })
            Assert.InRange(FlowTempo.Behind(rate) / rate * 1000 - late, -5, 5);
    }

    [Fact]
    public async Task TheAnalyzerMeasuresOnceAndKeepsIt()
    {
        var folder = Path.Combine(Path.GetTempPath(), "flow-test-" + Guid.NewGuid().ToString("N"));
        var file = Path.Combine(folder, "flow-beats.json");
        try
        {
            var track = T.MakeTracks(1)[0];
            var decoder = new FakeDecoder(_ => new FlowAudio.Whole(Drums(124, 70)));
            var analyzer = new FlowAnalyzer(file, decoder) { SaveDelay = TimeSpan.FromMilliseconds(10) };
            var measured = 0;
            analyzer.Measured += (_, _) => Interlocked.Increment(ref measured);
            var first = analyzer.InfoAsync(track);
            var again = analyzer.InfoAsync(track);
            Assert.True(analyzer.IsMeasuring(track));
            var info = await first;
            Assert.Same(info, await again);
            Assert.Equal(1, decoder.Calls);
            Assert.Equal(1, measured);
            Assert.Same(info, analyzer.Cached(track));
            Assert.Same(info, await analyzer.InfoAsync(track));
            Assert.Equal(1, decoder.Calls);
            for (var i = 0; i < 100 && !File.Exists(file); i++) await Task.Delay(20);
            await Task.Delay(50);
            var reopened = new FlowAnalyzer(file, null);
            Assert.Equal(info, reopened.Cached(track));
            // Nothing to decode with: nothing measured.
            Assert.Null(await reopened.InfoAsync(T.MakeTracks(2, "u")[1]));
            // A decoder that fails measures nothing and caches nothing.
            var failing = new FlowAnalyzer(null, new FakeDecoder(_ => throw new InvalidOperationException("no audio")));
            Assert.Null(await failing.InfoAsync(track));
            Assert.Null(failing.Cached(track));
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>Measuring is background work (it never takes YouTube's one try during a bot-check pause), and a song not
    /// measured because of the bot check is rested only until the pause is over, not for half an hour like one that
    /// failed; meanwhile it isn't decoded again (the player asks every 250 ms near a transition).</summary>
    [Fact]
    public async Task TheBotCheckPauseIsNotTheSongsFailure()
    {
        YouTubeBotCheck.Reset();
        try
        {
            var track = T.MakeTracks(1)[0];
            var background = false;
            var refuse = true;
            var decoder = new FakeDecoder(_ =>
            {
                background = YouTubeBotCheck.InBackground;
                return refuse ? throw ProviderException.Unplayable(YouTubeBotCheck.QuietMessage) : new FlowAudio.Whole(Drums(124, 70));
            });
            YouTubeBotCheck.Note("Sign in to confirm you're not a bot");
            var analyzer = new FlowAnalyzer(null, decoder);
            Assert.Null(await analyzer.InfoAsync(track));
            Assert.True(background);
            Assert.False(YouTubeBotCheck.InBackground);
            refuse = false;
            Assert.Null(await analyzer.InfoAsync(track)); // the pause still runs: not decoded again
            Assert.Equal(1, decoder.Calls);
            YouTubeBotCheck.NoteAnswered();
            Assert.NotNull(await analyzer.InfoAsync(track));
            Assert.Equal(2, decoder.Calls);

            // Any other failure rests the song, also one while the pause runs.
            YouTubeBotCheck.Note("Sign in to confirm you're not a bot");
            var failing = new FakeDecoder(_ => throw ProviderException.Unplayable("Video unavailable"));
            var other = new FlowAnalyzer(null, failing);
            Assert.Null(await other.InfoAsync(track));
            YouTubeBotCheck.NoteAnswered();
            Assert.Null(await other.InfoAsync(track));
            Assert.Equal(1, failing.Calls);
        }
        finally
        {
            YouTubeBotCheck.Reset();
        }
    }
}
