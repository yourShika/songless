using System.Text.Json;
using System.Text.Json.Nodes;
using static OpenMusic.Core.Tests.T;

namespace OpenMusic.Core.Tests;

/// <summary>The Swift twin is Tests/SonglessLogicTests/SoundPictureTests.swift; both read Fixtures/swift/sound-picture.json.</summary>
public sealed class SoundPictureTests
{
    [Fact]
    public void Frames()
    {
        foreach (var c in JsonNode.Parse(Fixture("swift/sound-picture"))!["cases"]!.AsArray())
        {
            var picture = SoundPicture.Make(c!["head"].Deserialize<BeatGrid>(), c["tail"].Deserialize<BeatGrid>(), (double)c["duration"]!);
            Assert.Equal((bool)c["hasBeat"]!, picture.HasBeat);
            foreach (var f in c["frames"]!.AsArray().Select(f => f!.AsArray().Select(n => (double)n!).ToArray()))
            {
                var frame = picture.Frame(f[0]);
                Assert.Equal(f[1], frame.Pulse, 0.0001);
                Assert.Equal(f[2], frame.Level, 0.0001);
                Assert.Equal(f[3], frame.Drift, 0.0001);
            }
        }
    }

    /// <summary>Whatever was measured, the picture stays within its bounds.</summary>
    [Fact]
    public void StaysInBounds()
    {
        var grid = new BeatGrid { Bpm = 174, FirstBeat = 0.2, BarPhase = 3, Confidence = 1, Energy = [0, 0, 0] };
        var picture = SoundPicture.Make(grid, grid, 90);
        for (var i = 0; i < 1000; i++)
        {
            var frame = picture.Frame(i * 0.1 - 1);
            Assert.InRange(frame.Pulse, 0, 1);
            Assert.InRange(frame.Level, 0, 1);
        }
        Assert.Same(SoundPicture.Calm, SoundPicture.Make(grid, null, double.NaN));
    }
}
