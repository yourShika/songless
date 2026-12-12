using OpenMusic.Core;

namespace OpenMusic.App.Services;

/// <summary>
/// Flow's effect settings per MediaPlayer, read by each player's <see cref="EqualizerEffect"/> (the same effect as the
/// equalizer: one activation path, one pass over the audio). Slots 0 and 1 are the engine's two players, 2 and 3 the
/// transition editor's preview. A player's effect finds its slot in the configuration it was attached with.
/// </summary>
public static class FlowHost
{
    public const string SlotKey = "flowSlot";
    private static readonly FlowFXControl[] Controls = [new(), new(), new(), new()];

    public static FlowFXControl Control(int slot) => Controls[Math.Clamp(slot, 0, Controls.Length - 1)];

    /// <summary>Whether Flow's filters and echo can run (the effect is attached); otherwise only volume and tempo.</summary>
    public static bool EffectsAvailable => EqualizerHost.IsAvailable;
}
