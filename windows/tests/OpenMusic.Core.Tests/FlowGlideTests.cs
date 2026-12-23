using OpenMusic.Core;

namespace OpenMusic.Core.Tests;

/// <summary>A transition cut short (a seek, a pause): the song glides back to how it is. And the limiter of Flow
/// Experimental, and sound that begins in the middle of a transition.</summary>
public class FlowGlideTests
{
    private const int Rate = 48000;

    private static readonly FlowFX Thin = new() { Gain = 0.5f, HighPass = 200, Tone = new FlowTone(0, 0.4f, 1, 1, 1), Width = 0.7f, Room = 0.1f, Body = 0.9f };

    [Fact]
    public void ACutTransitionGlidesToTheSongAsItIs()
    {
        var control = new FlowFXControl();
        control.HoldBack(0.5);
        control.Glide(Thin);
        Assert.Equal(0, control.Delay);
        Assert.Null(control.Hearing);
        var mix = control.Mix;
        Assert.NotNull(mix);
        // Wherever the song plays on.
        var before = mix(93);
        Assert.Equal(Thin.Gain, before.Gain, 3);
        Assert.Equal(Thin.HighPass, before.HighPass, 0);
        for (var at = 93.005; at < 93.08; at += 0.005)
        {
            var now = mix(at);
            Assert.True(now.Gain >= before.Gain && now.Tone.Bass >= before.Tone.Bass && now.HighPass <= before.HighPass);
            Assert.InRange(now.Gain - before.Gain, 0, 0.06);
            before = now;
        }
        Assert.Equal(FlowFX.Neutral, mix(93.001 + FlowFXControl.GlideTime));
    }

    [Fact]
    public void TheGlideBeginsAnewBehindAJump()
    {
        var control = new FlowFXControl();
        control.Glide(Thin);
        var mix = control.Mix!;
        // The effect was still at a block from before the seek.
        mix(40);
        mix(40.05);
        Assert.Equal(Thin.Gain, mix(12).Gain, 3);
        Assert.True(mix(12.04).Gain > Thin.Gain);
        Assert.Equal(FlowFX.Neutral, mix(12.09));
    }

    [Fact]
    public void TheGlideTakesItselfAway()
    {
        var control = new FlowFXControl();
        control.Glide(Thin);
        var mix = control.Mix!;
        for (var at = 5.0; at < 5.55; at += 0.01) mix(at);
        Assert.Same(mix, control.Mix);
        for (var at = 5.55; at < 5.7; at += 0.01) mix(at);
        Assert.Null(control.Mix);

        // But not the mix of a transition planned meanwhile.
        control.Glide(Thin);
        mix = control.Mix!;
        Func<double, FlowFX> next = _ => FlowFX.Neutral;
        control.Mix = next;
        for (var at = 5.0; at < 5.8; at += 0.01) mix(at);
        Assert.Same(next, control.Mix);
    }

    [Fact]
    public void ASongAsItIsHasNothingToGlide()
    {
        var control = new FlowFXControl { Mix = _ => Thin };
        control.Glide(FlowFX.Neutral);
        Assert.Null(control.Mix);
    }

    [Fact]
    public void AFilterThatWasOffStaysOffOnTheWayBack()
    {
        var fx = new FlowFX { Gain = 0.3f }.TowardNeutral(0.5);
        Assert.Equal(0, fx.HighPass);
        Assert.Equal(0, fx.LowPass);
        Assert.InRange(fx.Gain, 0.6f, 0.7f);
        Assert.True(FlowProcessor.IsNeutral(Thin.TowardNeutral(1)));
    }

    [Fact]
    public void AfterASeekTheFirstBlockIsAlreadyMixed()
    {
        // Into the middle of a transition: the song must not flash up at full strength first.
        var quiet = new FlowFX { Gain = 0.1f, Tone = new FlowTone(0.1f, 0.1f, 0.1f, 0.1f, 0.1f) };
        var processor = new FlowProcessor(Rate, 1);
        processor.Reset();
        processor.StartAt(quiet);
        var samples = new float[Rate / 100];
        for (var i = 0; i < samples.Length; i++) samples[i] = 0.5f * MathF.Sin(i * 2 * MathF.PI * 1000 / Rate);
        processor.Process(samples, 60, _ => quiet);
        Assert.True(samples.Max(MathF.Abs) < 0.05f, $"{samples.Max(MathF.Abs)}");
    }

    [Fact]
    public void TheLimiterKeepsPeaksWithoutTouchingWhatFits()
    {
        var limiter = new FlowLimiter(Rate, 2);
        var fits = new float[2 * 480];
        for (var i = 0; i < fits.Length; i++) fits[i] = 0.99f * MathF.Sin(i / 2 * 0.1f);
        var before = fits.ToArray();
        Assert.False(limiter.Process(fits));
        Assert.Equal(before, fits);

        var loud = new float[2 * 4800];
        for (var i = 0; i < loud.Length; i++) loud[i] = (i % 2 == 0 ? 1.4f : 0.7f) * MathF.Sin(i / 2 * 0.1f);
        Assert.True(limiter.Process(loud));
        Assert.True(loud.Max(MathF.Abs) <= 1.00001f);
        // Both channels by the same: the picture stays where it is.
        for (var i = 0; i < loud.Length; i += 2) Assert.Equal(loud[i] / 2, loud[i + 1], 4);

        // And back to the song as it is, soon after.
        for (var k = 0; k < 200; k++) limiter.Process(new float[2 * 480]);
        var after = before.ToArray();
        Assert.False(limiter.Process(after));
    }
}
