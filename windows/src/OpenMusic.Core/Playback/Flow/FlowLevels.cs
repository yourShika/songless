namespace OpenMusic.Core;

/// <summary>What is heard of one song at a moment of a transition, each 0…1, as the editor draws it.</summary>
public readonly record struct FlowLevels(double Volume, double Bass, double Middle, double Highs)
{
    public static FlowLevels Of(in FlowFX fx)
    {
        // With a room the volume stays up for it, and the song itself goes by its body.
        double volume = fx.Gain * fx.Dry * fx.Body;
        return new FlowLevels(volume, volume * fx.Tone.Bass * FlowLayers.Level(new FlowFX { HighPass = fx.HighPass }),
            volume * fx.Middle, volume * fx.Tone.Air * FlowLayers.Level(new FlowFX { LowPass = fx.LowPass }));
    }

    /// <summary>Both songs from the transition's start to its end, <paramref name="steps"/> steps evenly apart. Asked of the
    /// plan where playback asks it (<see cref="FlowPlan.AtA"/>, <see cref="FlowPlan.AtB"/>), so it is what plays.</summary>
    /// <param name="rateA">The first song's own tempo.</param>
    public static (FlowLevels A, FlowLevels B)[] Of(FlowPlan plan, double rateA = 1, int steps = 120)
    {
        var levels = new (FlowLevels, FlowLevels)[steps + 1];
        for (var i = 0; i <= steps; i++)
        {
            var t = plan.Length * i / steps;
            levels[i] = (Of(plan.AtA(plan.OutStart + t)), Of(plan.AtB(plan.InStart + t / rateA * plan.Rate, rateA)));
        }
        return levels;
    }
}
