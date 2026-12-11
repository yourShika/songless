using System.Text.Json;

namespace OpenMusic.Core.Tests;

/// <summary>Transitions taken apart: the styles sound as before, parts and hand-drawn curves apply, JSON matches the iPhone's.</summary>
public class TransitionMixTests
{
    [Fact]
    public void BlendStillSwapsTheBassInTheMiddle()
    {
        var plan = new FlowPlan(TransitionStyle.Blend, 100, 108, 0, 1, 0.5, 16);
        var before = plan.Fx(3.5); // beat 7
        var after = plan.Fx(4.5);  // beat 9
        Assert.True(before.B.HighPass > 200 && before.A.HighPass < 1);
        Assert.True(after.A.HighPass > 200 && after.B.HighPass < 1);
        Assert.Equal(0, plan.Fx(8).A.Gain, 3);
    }

    [Fact]
    public void ACustomVolumeCurveReplacesThePreset()
    {
        var curve = new CurvePair(
            new TransitionCurve([new(0, 1), new(0.5, 0.2), new(1, 0)]),
            new TransitionCurve([new(0, 0), new(1, 1)]));
        var plan = new FlowPlan(TransitionStyle.Blend, 0, 8, 0, 1, 0.5, 16, new TransitionMix { CustomVolume = curve, EQ = MixEQ.None });
        Assert.Equal(0.2, plan.Fx(4).A.Gain, 3);
        Assert.Equal(0.5, plan.Fx(4).B.Gain, 3);
        Assert.Equal(0, plan.Fx(4).B.HighPass);
    }

    [Fact]
    public void ReadsTheIPhonesJson()
    {
        const string json = """{"style":"blend","beats":8,"mix":{"volume":"overlap","eq":"swapEnd","filter":"lowPassIn","effect":"none","customEQ":{"a":{"points":[{"x":0,"y":1},{"x":1,"y":0}]},"b":{"points":[{"x":0,"y":0},{"x":1,"y":1}]}}}}""";
        var choice = JsonSerializer.Deserialize<TransitionChoice>(json)!;
        Assert.Equal(MixVolume.Overlap, choice.Mix!.Volume);
        Assert.Equal(MixEQ.SwapEnd, choice.Mix.EQ);
        Assert.Equal(2, choice.Mix.CustomEQ!.A.Points.Count);
        var again = JsonSerializer.Deserialize<TransitionChoice>(JsonSerializer.Serialize(choice))!;
        Assert.Equal(choice, again);
    }

    [Fact]
    public void ACurveMapsBackToTheSameLevel()
    {
        Assert.Equal(0.4, FlowLayers.Level(new FlowFX { HighPass = FlowLayers.HighPassForBass(0.4) }), 3);
        Assert.Equal(0.4, FlowLayers.Level(new FlowFX { LowPass = FlowLayers.LowPassForOpen(0.4) }), 3);
    }
}
