using OpenMusic.Core;

namespace OpenMusic.Core.Tests;

/// <summary>The way back from a transition's tempo: how far ahead the second player will be where the sound moves over
/// (<see cref="FlowTempo.LeadAt"/>).</summary>
public class FlowTempoReturnTests
{
    /// <summary>Two players, the second <paramref name="ahead"/> s ahead at 0, read every 15 ms from 0.25 s to 0.5 s.</summary>
    private static List<(double At, double Ahead)> Read(double ahead, double drift, Random random, double heldUp = 0)
    {
        var readings = new List<(double, double)>();
        for (var t = 0.25; t < 0.5; t += 0.015) readings.Add((t, ahead + drift * t + (random.NextDouble() - 0.5) * 0.008));
        // Now and then one is read much too late (a busy PC).
        if (heldUp != 0) for (var i = 2; i < readings.Count; i += 5) readings[i] = (readings[i].Item1, readings[i].Item2 + heldUp);
        return readings;
    }

    [Theory]
    [InlineData(1, 0.9831)]
    [InlineData(1, 1.0172)]
    [InlineData(1.25, 1.17)]
    [InlineData(1, 1)]
    public void TheSoundsMeetHoweverLateTheSecondPlayerBegan(double own, double bent)
    {
        var random = new Random(3);
        for (var n = 0; n < 200; n++)
        {
            var (ahead, meet) = (random.NextDouble() * 0.5, 1.5 + random.NextDouble());
            var lead = FlowTempo.LeadAt(meet, Read(ahead, own - bent, random, heldUp: n % 2 * 0.04), own - bent);
            // Held back by that much, it is where the first one is.
            Assert.InRange(ahead + (own - bent) * meet - lead, -0.004, 0.004);
        }
    }
}
