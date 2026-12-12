using System.Text.Json.Nodes;
using OpenMusic.Core.Support;

namespace OpenMusic.Core.Tests;

/// <summary>Which video becomes a song's Canvas: the cases the Swift tests read too (canvas-matching.json).</summary>
public class CanvasMatchingTests
{
    private static Track Track(JsonNode n) => new()
    {
        ProviderID = (string)n["id"]!, Provider = ProviderIdExtensions.Parse((string)n["provider"]!)!.Value, Title = (string)n["title"]!,
        Artists = [.. n["artists"]!.AsArray().Select(a => new ArtistRef(null, (string)a!))], Duration = (double)n["duration"]!, IsPlayable = true,
        Extra = n["kind"] is { } kind ? new Dictionary<string, string> { ["musicVideoType"] = (string)kind! } : [],
    };

    public static TheoryData<string> Cases => [.. Read().Select(c => (string)c!["name"]!)];

    private static JsonArray Read() => JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "swift", "canvas-matching.json")))!.AsArray();

    [Theory]
    [MemberData(nameof(Cases))]
    public void PicksTheSameVideosAsTheIPhone(string name)
    {
        var c = Read().Single(x => (string)x!["name"]! == name)!;
        var song = Track(c["song"]!);
        Assert.Equal(c["queries"]!.AsArray().Select(q => (string)q!), CanvasMatching.Queries(song));
        var videos = c["videos"]!.AsArray().Select(v => Track(v!)).ToList();
        var (picks, rejected) = CanvasMatching.Rank(videos, song);
        Assert.True(c["picks"]!.AsArray().Select(p => (string)p!).SequenceEqual(picks.Select(p => p.Video.ProviderID)),
            string.Join("; ", picks.Select(p => $"{p.Video.ProviderID}: {p.Why}").Concat(rejected.Select(r => $"not {r.Video.ProviderID}: {r.Why}"))));
        // The chooser: those first, nothing lost.
        var sorted = CanvasMatching.Sorted(videos, song);
        Assert.Equal(picks.Select(p => p.Video), sorted.Take(picks.Count));
        Assert.Equal(videos.Count, sorted.Count);
    }

    private static byte[] Frame(int seed, int size = CanvasStill.FrameWidth * CanvasStill.FrameHeight)
    {
        var bytes = new byte[size];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    [Fact]
    public void AStillPictureMakesNoCanvas()
    {
        Assert.Null(CanvasStill.Clip([Frame(1), Frame(2), Frame(3), Frame(4)]));
        Assert.Contains("still", CanvasStill.Clip([Frame(1), Frame(1), Frame(1), Frame(1)]));
        Assert.Contains("black", CanvasStill.Clip([.. Enumerable.Range(0, 4).Select(_ => new byte[64 * 36])]));
        // A sheet of 4 × 3 thumbnails: all alike, then all different.
        byte[] Sheet(Func<int, int> seed)
        {
            var sheet = new byte[80 * 4 * 45 * 3];
            for (var i = 0; i < 12; i++)
            {
                var tile = Frame(seed(i), 80 * 45);
                for (var y = 0; y < 45; y++) tile.AsSpan(y * 80, 80).CopyTo(sheet.AsSpan((i / 4 * 45 + y) * 320 + i % 4 * 80));
            }
            return sheet;
        }
        Assert.Contains("still", CanvasStill.Storyboard(Sheet(_ => 7), 320, 135, 80, 45, 4, 3, 12));
        Assert.Null(CanvasStill.Storyboard(Sheet(i => i), 320, 135, 80, 45, 4, 3, 12));
    }
}
