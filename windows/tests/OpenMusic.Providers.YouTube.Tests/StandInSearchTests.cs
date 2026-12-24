using System.Text.Json.Nodes;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using OpenMusic.Providers.YouTube.InnerTube;
using OpenMusic.Providers.YouTube.Playback;
using Xunit;

namespace OpenMusic.Providers.YouTube.Tests;

/// <summary>Looking for a song's copy on YouTube Music: how often YouTube is asked, what is remembered, and an upload that says
/// only in its text that it is another version.</summary>
[Collection("YouTubeBotCheck")]
public class StandInSearchTests : IDisposable
{
    DateTimeOffset _now = DateTimeOffset.UtcNow;

    public StandInSearchTests()
    {
        YouTubeBotCheck.Reset();
        YouTubeBotCheck.Now = () => _now;
    }

    public void Dispose()
    {
        YouTubeBotCheck.Reset();
        YouTubeBotCheck.Now = () => DateTimeOffset.UtcNow;
    }

    static Track Song(string title, string artist, double duration, ProviderId provider = ProviderId.Spotify) =>
        new() { ProviderID = "s1", Provider = provider, Title = title, Artists = [new ArtistRef(null, artist)], Duration = duration };

    static (YouTubeMusicProvider Provider, FakeHandler Handler) Make(string answer = "{}")
    {
        var handler = new FakeHandler(r => r.Url.AbsolutePath == "/sw.js_data" ? FakeHandler.ServiceWorker() : FakeHandler.Json(answer));
        return (new YouTubeMusicProvider(new YouTubeMusicProviderOptions { Handler = handler }), handler);
    }

    static int Searches(FakeHandler handler) => handler.Seen.Count(r => r.Url.AbsolutePath.EndsWith("/search", StringComparison.Ordinal));

    [Theory]
    [InlineData("Made Up Song", ProviderId.Spotify, 2)]
    // Whether the uploader is the artist isn't known: both ways, then the videos.
    [InlineData("Made Up Song", ProviderId.SoundCloud, 3)]
    public async Task YouTubeIsAskedThreeTimesAtMostAndNotAgain(string title, ProviderId service, int searches)
    {
        var (provider, handler) = Make();
        using var _ = provider;
        var song = Song(title, "Some Artist", 200, service);
        Assert.Null(await provider.MatchSongAsync(song, throwFailed: true));
        Assert.Equal(searches, Searches(handler));
        // Known for half an hour, also while YouTube can't be asked: the look ahead and the song's turn ask once.
        YouTubeBotCheck.Note("Sign in to confirm you’re not a bot");
        Assert.Null(await provider.MatchSongAsync(song, throwFailed: true));
        Assert.Equal(searches, Searches(handler));
        provider.ForgetNoCopy(song.Id);
        await Assert.ThrowsAsync<ProviderException>(() => provider.MatchSongAsync(song, throwFailed: true));
    }

    [Fact]
    public void NoCopyIsForgottenAfterHalfAnHour()
    {
        var known = new NoCopies(() => _now);
        known.Add("a");
        known.Add("b");
        _now = _now.AddMinutes(29);
        Assert.True(known.Has("a"));
        known.Forget("a");
        Assert.Equal((false, true), (known.Has("a"), known.Has("b")));
        _now = _now.AddMinutes(1);
        Assert.False(known.Has("b"));
        known.Add("c");
        known.Forget(null);
        Assert.False(known.Has("c"));
    }

    [Fact]
    public async Task NothingIsAskedWhileYouTubeWantsItsBotCheck()
    {
        var (provider, handler) = Make();
        using var _ = provider;
        YouTubeBotCheck.Note("Sign in to confirm you’re not a bot");
        Assert.True(YouTubeBotCheck.IsPaused);
        var song = Song("Made Up Song", "Some Artist", 200);
        // Not "no copy", and not the song's fault.
        var e = await Assert.ThrowsAsync<ProviderException>(() => provider.MatchSongAsync(song, throwFailed: true));
        Assert.False(LoadFailures.IsFinal(e));
        Assert.Null(await provider.MatchSongAsync(song));
        Assert.Empty(handler.Seen);
    }

    [Fact]
    public async Task ARefusedCopyIsLeftOut()
    {
        var (provider, _) = Make(Fixture.Text("search_songs.json"));
        using var p = provider;
        var song = Song("Instant Crush", "Daft Punk", 338);
        var first = (await provider.MatchSongAsync(song))!;
        Assert.Equal(("khnokW3Mw24", "spotify:s1"), (first.ProviderID, first.Extra["substituteFor"]));
        var second = await provider.MatchSongAsync(song, refused: new HashSet<string> { first.Id });
        Assert.NotEqual(first.Id, second?.Id);
        // It may play again later: that isn't "no copy".
        Assert.Equal(first.Id, (await provider.MatchSongAsync(song))?.Id);
    }

    /// <summary>A copy of another song that didn't play says nothing about this one: that it has none is remembered.</summary>
    [Fact]
    public async Task ACopyRefusedForAnotherSongDoesntAskAgainAndAgain()
    {
        var (provider, _) = Make();
        using var p = provider;
        var song = Song("Made Up Song", "Some Artist", 200);
        var refused = new HashSet<string> { "youtubeMusic:another" };
        Assert.Null(await provider.MatchSongAsync(song, throwFailed: true, refused: refused));
        // Nobody can be asked now (and the answers kept by the client count for nothing): it is known.
        YouTubeBotCheck.Note("Sign in to confirm you’re not a bot");
        Assert.Null(await provider.MatchSongAsync(song, throwFailed: true, refused: refused));
    }

    /// <summary>The copy the listener chose turned out not to play: another one is found, not the same again.</summary>
    [Fact]
    public async Task AChosenCopyThatDoesntPlayIsLeftOut()
    {
        var folder = Directory.CreateTempSubdirectory("songless-choices-").FullName;
        try
        {
            var (provider, _) = Make(Fixture.Text("search_songs.json"));
            using var p = provider;
            provider.StandInChoices = new StandInChoices(Path.Combine(folder, "choices.json"));
            var song = Song("Instant Crush", "Daft Punk", 338);
            var chosen = Song("Instant Crush", "Daft Punk", 338, ProviderId.YouTubeMusic) with { ProviderID = "chosen1" };
            Assert.True(provider.StandInChoices.Set(chosen, song.Id));
            Assert.Equal("chosen1", (await provider.MatchSongAsync(song))?.ProviderID);
            Assert.Equal("khnokW3Mw24", (await provider.MatchSongAsync(song, refused: new HashSet<string> { chosen.Id }))?.ProviderID);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>YouTube wants its bot check in the middle of the three searches: the others aren't sent any more, and that isn't
    /// "no copy".</summary>
    [Fact]
    public async Task ABotCheckInTheMiddleEndsTheSearch()
    {
        var handler = new FakeHandler(r => r.Url.AbsolutePath == "/sw.js_data" ? FakeHandler.ServiceWorker()
            : FakeHandler.Json("""{"error":{"code":400,"message":"Sign in to confirm you’re not a bot"}}""", System.Net.HttpStatusCode.BadRequest));
        using var provider = new YouTubeMusicProvider(new YouTubeMusicProviderOptions { Handler = handler });
        var song = Song("Made Up Song", "Some Artist", 200, ProviderId.SoundCloud);
        var e = await Assert.ThrowsAsync<ProviderException>(() => provider.MatchSongAsync(song, throwFailed: true));
        Assert.False(LoadFailures.IsFinal(e));
        Assert.Equal((1, true), (Searches(handler), YouTubeBotCheck.IsPaused));
    }

    /// <summary>The version picker, opened while an 8D copy plays, searches the song, not that copy.</summary>
    [Fact]
    public async Task ThePickerSearchesTheSongNotTheCopyThatPlays()
    {
        var (provider, handler) = Make();
        using var _ = provider;
        var song = Song("Made Up Song", "Some Artist", 200);
        var edit = Song("Made Up Song (8D Audio)", "Some Artist", 200, ProviderId.YouTubeMusic) with { ProviderID = "vid8" };
        await provider.StandInVersionsAsync(StandIns.StandIn(edit, song));
        var searched = handler.Seen.Where(r => r.Url.AbsolutePath.EndsWith("/search", StringComparison.Ordinal)).Select(r => r.Json!["query"]!.GetValue<string>()).ToList();
        Assert.NotEmpty(searched);
        Assert.All(searched, q => Assert.DoesNotContain("8D", q, StringComparison.OrdinalIgnoreCase));
    }

    static Track Copy(string type) => Song("Made Up Song", "Some Channel", 321, ProviderId.YouTubeMusic) with
    {
        ProviderID = "vid1", Extra = new Dictionary<string, string> { ["substituteFor"] = "spotify:s1", ["substituteFrom"] = "spotify", ["substituteTitle"] = "Made Up Song", ["musicVideoType"] = type },
    };

    const string Upload = "MUSIC_VIDEO_TYPE_UGC";

    [Theory]
    [InlineData(Upload, "Made Up Song in 8D Audio", true)]
    [InlineData(Upload, "Hello there\n\nSlowed + Reverb", true)]
    [InlineData(Upload, "Made Up Song by Some Artist", false)]
    // Not of this upload: the third line, a link, hashtags.
    [InlineData(Upload, "one\ntwo\n8D Audio", false)]
    [InlineData(Upload, "8D Audio: https://example.com\n#8d #slowed", false)]
    // The artist's own song says what it is in its title.
    [InlineData("MUSIC_VIDEO_TYPE_ATV", "Made Up Song in 8D Audio", false)]
    public async Task AnUploadThatSaysItIsAnotherVersionIsNoStandIn(string type, string text, bool another)
    {
        var handler = Described(text);
        var resolver = new YouTubeStreamResolver(new InnerTubeClient(handler: handler));
        var copy = Copy(type);
        if (another)
        {
            var e = await Assert.ThrowsAsync<ProviderException>(() => resolver.ResolveStreamAsync(copy));
            Assert.True(LoadFailures.IsFinal(e));
        }
        else Assert.NotNull(await resolver.ResolveStreamAsync(copy));
        // Played as itself, or chosen by the listener: it is what they want.
        Assert.NotNull(await resolver.ResolveStreamAsync(copy with { Extra = new Dictionary<string, string> { ["musicVideoType"] = type } }));
        // The match of one of the listener's files plays as it is, too.
        Assert.NotNull(await resolver.ResolveStreamAsync(copy with { Extra = new Dictionary<string, string>(copy.Extra) { ["substituteFor"] = "local:0a", ["substituteFrom"] = "local" } }));
        resolver.IsChosen = track => track.Id == copy.Id;
        Assert.NotNull(await resolver.ResolveStreamAsync(copy));
        // Its text came with the stream: one question in all.
        Assert.Single(handler.Seen, r => r.Url.AbsolutePath == "/youtubei/v1/player");
    }

    static FakeHandler Described(string text) => new(r => r.Url.AbsolutePath switch
    {
        "/sw.js_data" => FakeHandler.ServiceWorker(),
        "/youtubei/v1/player" => FakeHandler.Json(new JsonObject
        {
            ["playabilityStatus"] = new JsonObject { ["status"] = "OK" },
            ["videoDetails"] = new JsonObject { ["videoId"] = "vid1", ["lengthSeconds"] = "321", ["shortDescription"] = text },
            ["streamingData"] = new JsonObject
            {
                ["expiresInSeconds"] = "21540",
                ["adaptiveFormats"] = new JsonArray(new JsonObject
                {
                    ["itag"] = 140, ["mimeType"] = "audio/mp4; codecs=\"mp4a.40.2\"", ["bitrate"] = 130000, ["url"] = "https://rr1.googlevideo.com/140/vid1",
                }),
            },
        }),
        _ => FakeHandler.Status(System.Net.HttpStatusCode.PartialContent),
    });

    /// <summary>The provider asks the listener's choices.</summary>
    [Fact]
    public async Task AChosenCopyIsNeverChecked()
    {
        var file = Path.Combine(Directory.CreateTempSubdirectory("songless-choices-").FullName, "choices.json");
        try
        {
            using var provider = new YouTubeMusicProvider(new YouTubeMusicProviderOptions { Handler = Described("8D Audio") }) { StandInChoices = new StandInChoices(file) };
            var copy = Copy(Upload);
            await Assert.ThrowsAsync<ProviderException>(() => provider.StreamResolver.ResolveStreamAsync(copy, false, CancellationToken.None));
            Assert.True(provider.StandInChoices.Set(copy, "spotify:s1"));
            Assert.NotNull(await provider.StreamResolver.ResolveStreamAsync(copy, false, CancellationToken.None));
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(file)!, recursive: true);
        }
    }
}
