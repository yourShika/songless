using System.Text.Json;
using OpenMusic.Core.Support;

namespace OpenMusic.Core.Tests;

/// <summary>
/// <see cref="TitleNoise"/>: upload noise out of shown titles. The cases live in <c>Fixtures/title-noise-cases.json</c>,
/// which the Swift <c>TitleNoiseTests</c> read too, so both platforms clean every title the same way.
/// </summary>
public sealed class TitleNoiseTests
{
    public static TheoryData<string, string> Cases()
    {
        var data = new TheoryData<string, string>();
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "title-noise-cases.json")));
        foreach (var c in doc.RootElement.GetProperty("cases").EnumerateArray())
        {
            var title = c.GetProperty("title").GetString()!;
            data.Add(title, c.TryGetProperty("clean", out var clean) ? clean.GetString()! : title);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void CleansLikeTheSharedCases(string title, string expected) => Assert.Equal(expected, TitleNoise.Clean(title));

    [Fact]
    public void SharedCasesAreMany()
    {
        Assert.True(Cases().Count >= 40);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void CleaningTwiceChangesNothingMore(string title, string expected)
    {
        _ = title;
        Assert.Equal(expected, TitleNoise.Clean(expected));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void NeverEmptyUnlessTheTitleWas(string title, string expected)
    {
        _ = expected;
        Assert.Equal(title.Length == 0, TitleNoise.Clean(title).Length == 0);
    }

    [Fact]
    public void DisplayTitleFollowsTheSettingAndTheTitleStays()
    {
        var track = new Track { ProviderID = "dQw4w9WgXcQ", Provider = ProviderId.YouTubeMusic, Title = "Never Gonna Give You Up (Official Music Video)" };
        var changes = 0;
        void Count() => changes++;
        TitleNoise.EnabledChanged += Count;
        try
        {
            TitleNoise.Enabled = true;
            Assert.Equal("Never Gonna Give You Up", track.DisplayTitle);
            Assert.Equal("Never Gonna Give You Up (Official Music Video)", track.Title);

            TitleNoise.Enabled = false;
            Assert.Equal("Never Gonna Give You Up (Official Music Video)", track.DisplayTitle);
            Assert.Equal(1, changes);
            TitleNoise.Enabled = false;
            Assert.Equal(1, changes);
        }
        finally
        {
            TitleNoise.Enabled = true;
            TitleNoise.EnabledChanged -= Count;
        }
        Assert.Equal(2, changes);
    }

    [Fact]
    public void DisplayTitleIsNotSerialized()
    {
        var track = new Track { ProviderID = "x", Provider = ProviderId.YouTubeMusic, Title = "Song (Official Video)" };
        var json = OpenMusicJson.Serialize(track, OpenMusicJsonContext.Default.Track);
        Assert.DoesNotContain("displayTitle", json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Song (Official Video)", json, StringComparison.Ordinal);
    }

    [Fact]
    public void MediaItemDisplayTitleCleansOnlySongs()
    {
        // Same class as the toggle test: xunit runs one class's tests one at a time, so Enabled is true here.
        var song = MediaItem.Of(new Track { ProviderID = "x", Provider = ProviderId.YouTubeMusic, Title = "Song (Official Video)" });
        Assert.Equal("Song", song.DisplayTitle);
        Assert.Equal("Song (Official Video)", song.Title);
        var album = MediaItem.Of(new Album { ProviderID = "a", Provider = ProviderId.YouTubeMusic, Title = "Live (Official Video)" });
        Assert.Equal("Live (Official Video)", album.DisplayTitle);
        var json = OpenMusicJson.Serialize(song, OpenMusicJsonContext.Default.MediaItem);
        Assert.DoesNotContain("displayTitle", json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Song (Official Video)", json, StringComparison.Ordinal);
    }
}
