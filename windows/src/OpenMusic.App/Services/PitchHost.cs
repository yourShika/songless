using OpenMusic.Core;

namespace OpenMusic.App.Services;

/// <summary>How far each of the engine's two players (and the transition editor's, 2 and 3) moves its song's pitch ("pitch follows the tempo"), read by its
/// <see cref="EqualizerEffect"/> (<see cref="PitchProcessor"/>). 1: not at all.</summary>
internal static class PitchHost
{
    private static readonly long[] Factors = [.. Enumerable.Repeat(BitConverter.DoubleToInt64Bits(1), 4)];

    /// <summary>The effect can run; otherwise the pitch always stays.</summary>
    public static bool IsAvailable => EqualizerHost.IsAvailable;

    public static double Factor(int slot) => slot is >= 0 and < 4 ? BitConverter.Int64BitsToDouble(Volatile.Read(ref Factors[slot])) : 1;

    public static void Set(int slot, SongTempo tempo) =>
        Volatile.Write(ref Factors[slot], BitConverter.DoubleToInt64Bits(tempo.KeepPitch ? 1 : tempo.Rate));
}
