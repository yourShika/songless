using System.Text.Json;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using OpenMusic.Providers.YouTube;

namespace OpenMusic.Core.Tests;

/// <summary>Which recording may stand in for a song that can't play. The Swift twin is
/// Tests/SonglessLogicTests/StandInRulesTests.swift; both read Fixtures/stand-in-rules.json.</summary>
public class StandInRulesTests
{
    private static JsonElement Section(string name) => JsonDocument.Parse(T.Fixture("swift/stand-in-rules")).RootElement.GetProperty(name);

    private static List<string> Texts(JsonElement of, string name) =>
        of.TryGetProperty(name, out var list) ? [.. list.EnumerateArray().Select(e => e.GetString()!)] : [];

    /// <summary>A song or a hit as the fixture writes it; an upload named only by its uploader is SoundCloud's.</summary>
    internal static Track Read(JsonElement json, ProviderId service)
    {
        var artists = json.TryGetProperty("artists", out _) ? Texts(json, "artists") : ["Artist"];
        return new Track
        {
            ProviderID = json.GetRawText(), Provider = json.TryGetProperty("uploader", out _) ? ProviderId.SoundCloud : service,
            Title = json.GetProperty("title").GetString()!, Artists = [.. artists.Select(a => new ArtistRef(null, a))],
            Album = json.TryGetProperty("album", out var album) ? new AlbumRef(null, album.GetString()!) : null,
            Duration = json.TryGetProperty("seconds", out var seconds) ? seconds.GetDouble() : null,
            Extra = json.TryGetProperty("type", out var type) ? new Dictionary<string, string> { ["musicVideoType"] = "MUSIC_VIDEO_TYPE_" + type.GetString() } : new Dictionary<string, string>(),
        };
    }

    private static string Line(IEnumerable<SongMatching.Version> versions) => string.Join(",", versions.Select(v => v.RawValue()).Order(StringComparer.Ordinal));

    [Fact]
    public void TitleChannelAndAlbumSayWhichVersionItIs()
    {
        var wrong = new List<string>();
        foreach (var test in Section("versions").EnumerateArray())
        {
            var have = Line(StandInRules.Versions(Read(test, ProviderId.YouTubeMusic)));
            var want = string.Join(",", Texts(test, "versions").Order(StringComparer.Ordinal));
            if (have != want) wrong.Add($"{test}: {have}");
        }
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    [Fact]
    public void TheSearchesNameTheSong()
    {
        static string Plain(string query) => string.Join(' ', SongMatching.Words(SongMatching.Fold(query)));
        var wrong = new List<string>();
        foreach (var test in Section("queries").EnumerateArray())
        {
            var have = StandInRules.Queries(Read(test.GetProperty("song"), ProviderId.Spotify)).Select(Plain).ToList();
            if (!have.SequenceEqual(Texts(test, "queries").Select(Plain))) wrong.Add($"{test.GetProperty("name")}: {string.Join(" | ", have)}");
        }
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    [Fact]
    public void OnlyTheSameRecordingStandsIn()
    {
        var wrong = new List<string>();
        foreach (var test in Section("matches").EnumerateArray())
        {
            var hits = test.GetProperty("hits").EnumerateArray().Select(h => Read(h, ProviderId.YouTubeMusic)).ToList();
            var song = Read(test.GetProperty("song"), ProviderId.Spotify);
            var have = StandInRules.Best(hits, song) is { } best ? hits.IndexOf(best) : (int?)null;
            var plays = test.GetProperty("plays");
            var want = plays.ValueKind == JsonValueKind.Null ? (int?)null : plays.GetInt32();
            if (have != want) wrong.Add($"{test.GetProperty("name")}: {have?.ToString() ?? "none"}");
            // The apps ask by this name.
            if (SongMatcher.Best(hits, song, 10) != (have is { } at ? hits[at] : null)) wrong.Add($"{test.GetProperty("name")}: SongMatcher differs");
        }
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    [Fact]
    public void TheTextUnderAnUploadIsReadCarefully()
    {
        var wrong = Section("descriptions").EnumerateArray()
            .Where(test => Line(StandInRules.SaidBy(test.GetProperty("text").GetString())) != string.Join(",", Texts(test, "versions").Order(StringComparer.Ordinal)))
            .Select(test => test.ToString()).ToList();
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    /// <summary>й and ブ lose their marks in <see cref="SongMatching.Fold"/>, so the version words have to lose them, too.</summary>
    [Fact]
    public void MarkedLettersAreFoldedOnBothSides()
    {
        Assert.Contains(SongMatching.Version.Live, SongMatching.Parts("Песня (вживую)").Versions);
        Assert.Contains(SongMatching.Version.Live, SongMatching.Parts("歌 (ライブ)").Versions);
        Assert.Contains(SongMatching.Version.Cover, SongMatching.Parts("歌 (カバー)").Versions);
        Assert.Contains(SongMatching.Version.Instrumental, SongMatching.Parts("노래 (노래방)").Versions);
    }

    [Theory]
    [InlineData("Suite - Prelude", "Suite - Allegro", false)] // two movements, not one song with two notes
    [InlineData("Song - 2011 Remaster", "Song", true)]
    [InlineData("Song (Somebody Mix)", "Song", false)]
    [InlineData("Song (Remix)", "Song (Somebody Remix)", true)]
    [InlineData("Song 2", "Song", false)]
    [InlineData("Song (Slowed + Reverb)", "Song (slowed)", true)]
    [InlineData("Song (Brazilian Phonk)", "Song (Brazil Phonk)", true)]
    public void SameRecording(string copy, string song, bool same)
    {
        Track Of(string title) => new() { ProviderID = title, Provider = ProviderId.Spotify, Title = title, Artists = [new ArtistRef(null, "Artist")], Duration = 200 };
        Assert.Equal(same, StandInRules.IsSameRecording(Of(copy), Of(song)));
    }

    [Fact]
    public void AVideoMayBeALittleLonger()
    {
        var song = new Track { ProviderID = "s", Provider = ProviderId.Spotify, Title = "Song", Artists = [new ArtistRef(null, "Artist")], Duration = 200 };
        Track Hit(string type, double seconds) => song with { ProviderID = type, Provider = ProviderId.YouTubeMusic, Duration = seconds, Extra = new Dictionary<string, string> { ["musicVideoType"] = type } };
        Assert.True(StandInRules.IsSameRecording(Hit("MUSIC_VIDEO_TYPE_OMV", 214), song));
        Assert.False(StandInRules.IsSameRecording(Hit("MUSIC_VIDEO_TYPE_OMV", 216), song));
        Assert.False(StandInRules.IsSameRecording(Hit("MUSIC_VIDEO_TYPE_ATV", 211), song));
    }

    /// <summary>The picker offers what never plays by itself, also for an upload that names its artist only in the title.</summary>
    [Fact]
    public void EveryVersionOfAnUploadCanBeChosen()
    {
        Track Hit(string title, string artist, double seconds) => new() { ProviderID = title + artist, Provider = ProviderId.YouTubeMusic, Title = title, Artists = [new ArtistRef(null, artist)], Duration = seconds };
        var upload = new Track { ProviderID = "1", Provider = ProviderId.SoundCloud, Title = "Artist - Some Song", Artists = [new ArtistRef("7", "user 123")], Duration = 200 };
        var found = SongMatcher.Choices([Hit("Some Song (8D Audio)", "Artist", 200), Hit("Some Song", "Artist", 202), Hit("Some Song", "Somebody", 200)], upload);
        Assert.Equal(["Some Song", "Some Song (8D Audio)"], found.Select(t => t.Title));
        // Without an artist anywhere every song of that name is offered, though none is taken.
        var bare = upload with { Title = "Some Song" };
        Assert.Equal(3, SongMatcher.Choices([Hit("Some Song (8D Audio)", "Artist", 200), Hit("Some Song", "Artist", 230), Hit("Some Song", "Somebody", 190)], bare).Count);
    }

    [Fact]
    public void TheVersionMarkReadsTheCopysChannelAndAlbum()
    {
        var song = new Track { ProviderID = "s", Provider = ProviderId.Spotify, Title = "Song", Artists = [new ArtistRef(null, "Artist")] };
        var copy = song with { ProviderID = "y", Provider = ProviderId.YouTubeMusic };
        string? Mark(Track from) => StandIns.VersionLabel(StandIns.StandIn(from, song), song);
        Assert.Null(Mark(copy));
        Assert.Equal("8D", Mark(copy with { Artists = [new ArtistRef(null, "8D Tunes")] }));
        Assert.Equal("Bass Boosted", Mark(copy with { Title = "Song (Bass Boosted)" }));
        Assert.Equal("Slowed", Mark(copy with { Album = new AlbumRef(null, "Slowed & Reverb Hits") }));
        // What only the half with the artist says, and a style, count too: neither is the original.
        Track[] uploads = [copy with { Title = "Song - Artist cover", Artists = [new ArtistRef(null, "Fan Uploads")] }, copy with { Title = "Song (Phonk)" }, copy with { Title = "Song (8-bit)" }];
        Assert.Equal(["Cover", "Phonk", "8-Bit"], uploads.Select(Mark));
        // A band's own name says nothing of the recording.
        var band = song with { Artists = [new ArtistRef(null, "Loop Garden")] };
        Assert.Null(StandIns.VersionLabel(StandIns.StandIn(copy with { Title = "Loop Garden - Song", Artists = [new ArtistRef(null, "Loop Garden")] }, band), band));
    }
}
