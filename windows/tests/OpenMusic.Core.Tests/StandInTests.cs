using OpenMusic.Providers.YouTube;
using static OpenMusic.Core.Tests.T;

namespace OpenMusic.Core.Tests;

/// <summary>A song a service can't play plays another service's copy in its place (iOS PlayerController.substitute),
/// and SongMatcher picks that copy.</summary>
public class StandInTests
{
    private static (PlayerController, FakeProvider, FakeProvider) Make()
    {
        var player = new PlayerController();
        var youtube = new FakeProvider();
        var spotify = new FakeProvider(ProviderId.Spotify);
        player.Register(youtube);
        player.Register(spotify);
        return (player, youtube, spotify);
    }

    private static Track StandIn(Track original) => new()
    {
        ProviderID = "yt-" + original.ProviderID, Provider = ProviderId.YouTubeMusic, Title = original.Title, Artists = original.Artists,
        Duration = original.Duration, Extra = new Dictionary<string, string> { ["substituteFor"] = original.Id, ["substituteFrom"] = "spotify" },
    };

    [Fact]
    public void FailedSongPlaysItsStandInAtTheSamePlace() => OnMain(async () =>
    {
        var (player, youtube, spotify) = Make();
        var tracks = MakeTracks(3, provider: ProviderId.Spotify);
        spotify.Engine.FailingIds = [tracks[0].Id];
        var asked = new List<string>();
        player.Substitute = (track, error) =>
        {
            asked.Add(track.Id);
            return Task.FromResult<Track?>(StandIn(track));
        };
        player.Play(tracks);
        Assert.True(await WaitUntil(() => player.Current?.Provider == ProviderId.YouTubeMusic && player.State == PlaybackState.Playing));
        Assert.Equal(0, player.CurrentIndex);
        Assert.Equal("youtubeMusic:yt-t0", player.Current?.Id);
        Assert.Equal([tracks[0].Id], asked);
        Assert.Single(youtube.Engine.Loads);
        // The rest of the queue stays Spotify's.
        Assert.Equal(ProviderId.Spotify, player.Queue[1].Track.Provider);
    });

    [Fact]
    public void TheNextSongsStandInIsPreparedAhead() => OnMain(async () =>
    {
        var (player, youtube, spotify) = Make();
        var tracks = MakeTracks(3, provider: ProviderId.Spotify);
        spotify.Engine.FailingIds = [tracks[0].Id];
        var substituted = new List<string>();
        player.Substitute = (track, _) =>
        {
            substituted.Add(track.Id);
            return Task.FromResult<Track?>(StandIn(track));
        };
        var askedAhead = new List<(string Next, string Current)>();
        player.StandInAhead = (next, current) =>
        {
            askedAhead.Add((next.Id, current.Id));
            // As the app does: only while the current song plays from its stand-in.
            return Task.FromResult(current.Extra.ContainsKey("substituteFor") ? StandIn(next) : null);
        };
        player.Play(tracks);
        Assert.True(await WaitUntil(() => player.Current?.Provider == ProviderId.YouTubeMusic && player.State == PlaybackState.Playing));
        // The next entry holds its stand-in, and the playing engine prepares that (so Flow can blend into it).
        Assert.True(await WaitUntil(() => youtube.Engine.LastPrepared.Id == "youtubeMusic:yt-t1"));
        Assert.Equal("youtubeMusic:yt-t1", player.Queue[1].Track.Id);
        Assert.Contains((tracks[1].Id, "youtubeMusic:yt-t0"), askedAhead);
        // At the end the controller loads the very song the engine handed over; Spotify isn't tried for it.
        youtube.Engine.Finish();
        Assert.True(await WaitUntil(() => player.CurrentIndex == 1 && player.State == PlaybackState.Playing));
        Assert.Equal("youtubeMusic:yt-t1", youtube.Engine.LastLoad?.TrackId);
        Assert.DoesNotContain(spotify.Engine.Loads, l => l.TrackId == tracks[1].Id);
        Assert.Equal([tracks[0].Id], substituted);
        // And the one after it the same way, each entry asked once.
        Assert.True(await WaitUntil(() => youtube.Engine.LastPrepared.Id == "youtubeMusic:yt-t2"));
        Assert.Single(askedAhead, a => a.Next == tracks[2].Id);
    });

    [Fact]
    public void AServiceThatOnlyShowsSongsIsNeverAsked() => OnMain(async () =>
    {
        var (player, youtube, spotify) = Make();
        var tracks = MakeTracks(3, provider: ProviderId.Spotify);
        var substituted = new List<string>();
        var failed = new List<string>();
        player.Substitute = (track, _) =>
        {
            substituted.Add(track.Id);
            return Task.FromResult<Track?>(track.Id == tracks[2].Id ? null : StandIn(track));
        };
        player.PlaysElsewhere = track => track.Provider == ProviderId.Spotify;
        player.OnLoadFailure = f => failed.Add(f.Track.Id);
        player.Play(tracks);
        Assert.True(await WaitUntil(() => player.Current?.Id == "youtubeMusic:yt-t0" && player.State == PlaybackState.Playing));
        Assert.Empty(spotify.Engine.Loads);
        // Skipping on: the next one the same way, the song before goes quiet first.
        player.Next();
        Assert.True(await WaitUntil(() => player.Current?.Id == "youtubeMusic:yt-t1" && player.State == PlaybackState.Playing));
        Assert.Empty(spotify.Engine.Loads);
        Assert.Equal([tracks[0].Id, tracks[1].Id], substituted);
        // One without a copy is skipped as one that can't play.
        player.Next();
        Assert.True(await WaitUntil(() => failed.Count == 1));
        Assert.Equal([tracks[2].Id], failed);
        Assert.Empty(spotify.Engine.Loads);
    });

    [Fact]
    public void NoStandInAheadLeavesTheEntryAlone() => OnMain(async () =>
    {
        var (player, youtube, _) = Make();
        var mixed = new List<Track> { MakeTracks(1)[0], MakeTracks(2, provider: ProviderId.Spotify)[1] };
        var asked = 0;
        player.StandInAhead = (_, _) =>
        {
            asked++;
            return Task.FromResult<Track?>(null);
        };
        player.Play(mixed);
        Assert.True(await WaitUntil(() => player.State == PlaybackState.Playing && asked == 1));
        Assert.Equal(mixed[1].Id, player.Queue[1].Track.Id);
        Assert.Null(youtube.Engine.LastPrepared.Id);
        // Asked once, not on every queue change.
        player.Volume = 0.5f;
        player.Seek(10);
        Assert.Equal(1, asked);
    });

    [Fact]
    public void NoStandInSkipsAsBefore() => OnMain(async () =>
    {
        var (player, _, spotify) = Make();
        var tracks = MakeTracks(3, provider: ProviderId.Spotify);
        spotify.Engine.FailingIds = [tracks[0].Id];
        var failed = new List<string>();
        player.Substitute = (_, _) => Task.FromResult<Track?>(null);
        player.OnLoadFailure = f => failed.Add(f.Track.Id);
        player.Play(tracks);
        Assert.True(await WaitUntil(() => player.Current?.Id == tracks[1].Id && player.State == PlaybackState.Playing));
        Assert.Equal([tracks[0].Id], failed);
    });

    [Fact]
    public void AFailingStandInIsNotAskedAgain() => OnMain(async () =>
    {
        var (player, youtube, spotify) = Make();
        var tracks = MakeTracks(2, provider: ProviderId.Spotify);
        spotify.Engine.FailingIds = [tracks[0].Id];
        youtube.Engine.FailingIds = ["youtubeMusic:yt-t0"];
        var asked = 0;
        player.Substitute = (track, _) =>
        {
            asked++;
            return Task.FromResult<Track?>(StandIn(track));
        };
        player.Play(tracks);
        Assert.True(await WaitUntil(() => player.CurrentIndex == 1 && player.State == PlaybackState.Playing));
        // t0 → stand-in (failed, not asked again) → skipped to t1, which plays.
        Assert.Equal(1, asked);
        Assert.Equal(tracks[1].Id, player.Current?.Id);
    });

    private static Track Song(string title, string artist, double? duration, ProviderId provider = ProviderId.YouTubeMusic) => new()
    {
        ProviderID = title + artist, Provider = provider, Title = title, Artists = [new ArtistRef(null, artist)], Duration = duration,
    };

    [Fact]
    public void MatcherWantsTitleAndArtist()
    {
        var target = Song("Krzyż", "Kaśka Sochacka", 200, ProviderId.Spotify);
        var right = Song("Krzyz (Official Video)", "Kaska Sochacka", 202);
        var otherArtist = Song("Krzyż", "Someone Else", 200);
        var longer = Song("Krzyż", "Kaśka Sochacka", 260);
        Assert.Equal("krzyz", SongMatcher.Normalize("Krzyż (Official Video)"));
        Assert.Equal("song", SongMatcher.Normalize("Song feat. Guest"));
        Assert.Same(right, SongMatcher.Best([otherArtist, longer, right], target, 10));
        Assert.Null(SongMatcher.Best([otherArtist], target, 10));
        // Same title and artist but a minute longer: 4 + 3 - 3 = 4, below the minimum.
        Assert.Null(SongMatcher.Best([longer], target, 10));
    }
}
