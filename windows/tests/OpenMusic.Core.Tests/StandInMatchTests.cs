using System.Text.Json;
using OpenMusic.Core.Support;
using OpenMusic.Providers.YouTube;

namespace OpenMusic.Core.Tests;

/// <summary>Which YouTube Music copy stands in for a song (audit 2026-12-20, BUG-09). The Swift twin is
/// Tests/SonglessLogicTests/StandInMatchTests.swift; both read Fixtures/stand-in-matches.json.</summary>
public class StandInMatchTests
{
    private static Track Song(string title, string artist, double? seconds, ProviderId service = ProviderId.YouTubeMusic) => new()
    {
        ProviderID = $"{title}|{artist}|{seconds}", Provider = service, Title = title, Artists = [new ArtistRef(null, artist)], Duration = seconds,
    };

    private static double? Number(JsonElement value) => value.ValueKind == JsonValueKind.Number ? value.GetDouble() : null;

    [Fact]
    public void TheStandInIsTheSameRecording()
    {
        foreach (var test in JsonDocument.Parse(T.Fixture("swift/stand-in-matches")).RootElement.GetProperty("cases").EnumerateArray())
        {
            var song = test.GetProperty("song");
            var target = Song(song[0].GetString()!, "Artist", Number(song[1]), ProviderId.Spotify);
            var candidates = test.GetProperty("candidates").EnumerateArray().Select(c => Song(c[0].GetString()!, c[1].GetString()!, Number(c[2]))).ToList();
            var plays = test.GetProperty("plays");
            var best = SongMatcher.Best(candidates, target, 10);
            Assert.True(best?.Title == (plays.ValueKind == JsonValueKind.Null ? null : plays.GetString()), $"{test.GetProperty("name")}: {best?.Title ?? "none"}");
        }
    }

    [Fact]
    public void EveryVersionCanBeChosen()
    {
        var target = Song("Song", "Artist", 200, ProviderId.Spotify);
        Track[] found = [Song("Song (Live)", "Artist", 260), Song("Other Song", "Artist", 200), Song("Song (Instrumental)", "Artist", 200),
            Song("Song", "Artist", 205), Song("Song", "Somebody", 200)];
        // The same recording first, then the others by length; another song or artist isn't offered.
        Assert.Equal(["Song", "Song (Instrumental)", "Song (Live)"], SongMatcher.Choices(found, target).Select(t => t.Title));
    }
}
