using OpenMusic.Core.Support;
using static OpenMusic.Core.Tests.T;
using Place = OpenMusic.Core.ShuffleDiscovery.Place;

namespace OpenMusic.Core.Tests;

/// <summary>Shuffle &amp; Discover: which songs it takes and where they go (twin of ShuffleDiscoveryTests.swift), and the
/// player putting them in.</summary>
public sealed class ShuffleDiscoveryTests
{
    private static Track Song(string title, string artist, double? duration = 200, string? id = null) => new()
    {
        ProviderID = id ?? title + artist, Provider = ProviderId.YouTubeMusic, Title = title, Artists = [new ArtistRef(null, artist)], Duration = duration,
    };

    private static Place[] Places(string s) => s.Select(c => c switch { 'q' => Place.Queued, 'd' => Place.Discovery, _ => Place.Own }).ToArray();

    [Theory]
    [InlineData("oooooooo", 1, 1, new[] { 0, 1, 2 })]
    [InlineData("oooooooo", 1, 2, new[] { 1, 3, 5 })]
    [InlineData("oooooooo", 0, 1, new[] { 1, 2, 3 })] // a discovery is playing
    [InlineData("qqoooo", 1, 1, new[] { 2, 3, 4 })] // never between Play Next's songs
    [InlineData("dodooo", 1, 1, new[] { 4 })]
    [InlineData("odododo", 2, 2, new[] { 0 })]
    [InlineData("odoooo", 1, 1, new[] { 3, 4 })] // the one waiting stays the next
    [InlineData("ddd", 1, 1, new int[0])]
    [InlineData("", 2, 1, new int[0])]
    public void SpotsComeAfterOneOrTwoSongs(string upNext, int since, int gap, int[] expected) =>
        Assert.Equal(expected, ShuffleDiscovery.Spots(Places(upNext), since, () => gap));

    [Fact]
    public void TheMostNamedSongComesFirstAndNeverTwice()
    {
        var d = new ShuffleDiscovery();
        Assert.True(d.WantsRadio);
        Assert.Equal(3, d.Add([Song("One", "A"), Song("Two", "B"), Song("Three", "C")]));
        Assert.Equal(2, d.Add([Song("Three (Official Video)", "C", id: "other"), Song("Four", "D")]));
        Assert.Equal("Three", d.Take(null, null, [], [])?.Title);
        Assert.Equal(0, d.Add([Song("Three [Remastered]", "C")])); // taken once, not again
        Assert.Equal("One", d.Take(null, null, [], [])?.Title);
        Assert.False(d.WantsRadio);
        Assert.NotNull(d.Take(null, null, [], []));
        Assert.True(d.WantsRadio); // three taken: the next ones follow another song
    }

    [Fact]
    public void LeavesOutWhatTheListenerHas()
    {
        var d = new ShuffleDiscovery();
        Assert.Equal(1, d.Add([Song("Hour Loop", "A", 3600), Song("Jingle", "A", 12), Song("Fine", "A"), Song("Fine", "A")]));
        d.Add([Song("Queued", "B"), Song("Heard", "C")]);
        Assert.Equal("Fine", d.Take(null, null, [Song("Queued (Lyrics)", "B", id: "x")], [Song("Heard", "C")])?.Title);
        Assert.Null(d.Take(null, null, [], []));
    }

    [Fact]
    public void PrefersAnotherArtistThanTheNeighbors()
    {
        var d = new ShuffleDiscovery();
        d.Add([Song("Same", "A"), Song("After", "B"), Song("Other", "C")]);
        Assert.Equal("Other", d.Take(Song("x", "A"), Song("y", "B"), [], [])?.Title);
        Assert.Equal("Same", d.Take(Song("x", "A"), Song("y", "B"), [], [])?.Title); // nothing else left
    }

    [Fact]
    public void AsksEverySongOnceBeforeAgain()
    {
        var d = new ShuffleDiscovery();
        Track[] seeds = [Song("a", "A"), Song("b", "B")];
        Assert.Equal("a", d.NextSeed(seeds)?.Title);
        Assert.Equal("b", d.NextSeed(seeds)?.Title);
        Assert.Null(d.NextSeed(seeds));
        Assert.Equal("a", d.NextSeed(seeds)?.Title);
        // Its copy plays for it by now: the same song.
        var copy = Song("a", "A", id: "copy") with { Extra = new Dictionary<string, string> { ["substituteFor"] = seeds[0].Id } };
        Assert.Equal("b", d.NextSeed([copy, seeds[1]])?.Title);
    }

    // MARK: In the player

    private static (PlayerController, FakeProvider) Make()
    {
        var player = new PlayerController { Autoplay = false };
        var provider = new FakeProvider(ProviderId.YouTubeMusic) { RadioResult = Enumerable.Range(0, 25).Select(i => Song($"New {i}", $"Artist {i}", id: $"new{i}")).ToList() };
        player.Register(provider);
        return (player, provider);
    }

    private static void CheckGaps(PlayerController player)
    {
        // One or two songs of the list between discoveries, from the current song on.
        var since = player.CurrentEntry!.IsDiscovery ? 0 : 1;
        foreach (var entry in player.UpNext.TakeWhile((_, i) => player.UpNext.Skip(i).Any(e => e.IsDiscovery)))
        {
            if (entry.IsDiscovery) Assert.InRange(since, 1, 2);
            since = entry.IsDiscovery ? 0 : since + 1;
        }
    }

    [Fact]
    public void DiscoverPutsFittingSongsBetweenTheListsOwn() => OnMain(async () =>
    {
        var (player, provider) = Make();
        var list = MakeTracks(20);
        player.Play(list, shuffled: true);
        await player.SettleAsync();
        Assert.Equal(ShuffleMode.On, player.ShuffleMode);
        Assert.Empty(provider.RadioCalls);

        player.ShuffleMode = ShuffleMode.Discover;
        await player.SettleAsync();
        Assert.True(player.Shuffle);
        Assert.Equal(3, player.UpNext.Count(e => e.IsDiscovery));
        CheckGaps(player);
        Assert.Equal(list.Select(t => t.Id).ToHashSet(), player.Queue.Where(e => !e.IsDiscovery).Select(e => e.Track.Id).ToHashSet());

        // As it plays on, new ones follow, each only once.
        for (var i = 0; i < 12; i++)
        {
            player.Next();
            await player.SettleAsync();
            CheckGaps(player);
        }
        Assert.Equal(player.Queue.Count, player.Queue.Select(e => e.Track.Id).Distinct().Count());
        Assert.InRange(provider.RadioCalls.Count, 2, 8);

        // Off again: what's still waiting goes, the list's own order comes back.
        player.ShuffleMode = ShuffleMode.Off;
        Assert.DoesNotContain(player.UpNext, e => e.IsDiscovery);
        Assert.Equal(list.Count, player.Queue.Count(e => !e.IsDiscovery));
        Assert.False(player.Shuffle);
        player.Pause();
    });

    [Fact]
    public void AutoplaysSongsGetDiscoveriesToo() => OnMain(async () =>
    {
        // One song and what Autoplay put after it: nothing of a playlist's own is left.
        var (player, provider) = Make();
        player.Autoplay = true;
        provider.RadioResult = Enumerable.Range(0, 12).Select(i => Song($"Auto {i}", $"Auto Artist {i}", id: $"auto{i}")).ToList();
        player.Play(MakeTracks(1));
        await player.SettleAsync();
        Assert.Equal(12, player.UpNext.Count(e => e.IsAutoplay));
        var order = player.UpNext.Select(e => e.Uid).ToList();

        provider.RadioResult = Enumerable.Range(0, 25).Select(i => Song($"New {i}", $"Artist {i}", id: $"new{i}")).ToList();
        player.ShuffleMode = ShuffleMode.On;
        Assert.NotEqual(order, player.UpNext.Select(e => e.Uid)); // 1 in 479 million that chance keeps the order
        player.ShuffleMode = ShuffleMode.Discover;
        await player.SettleAsync();
        Assert.Equal(3, player.UpNext.Count(e => e.IsDiscovery));
        CheckGaps(player);
        for (var i = 0; i < 6; i++)
        {
            player.Next();
            await player.SettleAsync();
            Assert.Equal(3, player.UpNext.Count(e => e.IsDiscovery));
            CheckGaps(player);
        }

        // A discovery may play: then the order goes on after the last of Autoplay's songs heard before it.
        var last = player.Queue.Take(player.CurrentIndex!.Value + 1).Last(e => order.Contains(e.Uid)).Uid;
        player.ShuffleMode = ShuffleMode.Off;
        Assert.DoesNotContain(player.UpNext, e => e.IsDiscovery);
        var left = player.UpNext.Select(e => e.Uid).ToList();
        // Autoplay's own order is back: on from the playing song, then the ones before it that weren't reached.
        var place = order.IndexOf(last);
        Assert.Equal(order.Skip(place + 1).Concat(order.Take(place + 1)).Where(left.Contains), left);
        player.Pause();
    });

    [Fact]
    public void ARadioThatFailsIsAskedAgainWithTheNextSong() => OnMain(async () =>
    {
        var (player, provider) = Make();
        var songs = provider.RadioResult;
        provider.RadioResult = [];
        player.Play(MakeTracks(10), shuffled: true);
        player.ShuffleMode = ShuffleMode.Discover;
        for (var i = 0; i < 4; i++) await player.SettleAsync();
        Assert.DoesNotContain(player.Queue, e => e.IsDiscovery);
        provider.RadioResult = songs;
        player.Next();
        for (var i = 0; i < 4; i++) await player.SettleAsync();
        Assert.Contains(player.UpNext, e => e.IsDiscovery);
        player.Pause();
    });

    [Fact]
    public void BackToPlainShuffleKeepsTheShuffledOrder() => OnMain(async () =>
    {
        var (player, _) = Make();
        player.Play(MakeTracks(12), shuffled: true);
        await player.SettleAsync();
        var order = player.Queue.Select(e => e.Uid).ToList();
        player.ShuffleMode = ShuffleMode.Discover;
        await player.SettleAsync();
        Assert.Contains(player.UpNext, e => e.IsDiscovery);
        player.ShuffleMode = ShuffleMode.On;
        Assert.Equal(order, player.Queue.Select(e => e.Uid));
        player.Pause();
    });

    [Fact]
    public void NoRadioChangesNothingAndStopsAsking() => OnMain(async () =>
    {
        var (player, provider) = Make();
        provider.RadioResult = [];
        player.Play(MakeTracks(10), shuffled: true);
        player.ShuffleMode = ShuffleMode.Discover;
        await player.SettleAsync();
        await player.SettleAsync();
        Assert.Equal(10, player.Queue.Count);
        Assert.InRange(provider.RadioCalls.Count, 1, 3);
        player.Pause();
    });

    [Fact]
    public void ANewPlainPlayEndsItAndASnapshotKeepsIt() => OnMain(async () =>
    {
        var (player, _) = Make();
        player.Play(MakeTracks(8), shuffled: true);
        player.ShuffleMode = ShuffleMode.Discover;
        await player.SettleAsync();
        var saved = player.Snapshot();
        Assert.True(saved.Discover);

        var (again, _) = Make();
        again.Restore(saved);
        Assert.Equal(ShuffleMode.Discover, again.ShuffleMode);
        Assert.Contains(again.UpNext, e => e.IsDiscovery);
        again.Restore(saved with { Discover = null });
        Assert.Equal(ShuffleMode.On, again.ShuffleMode);

        player.Play(MakeTracks(4, prefix: "n"), shuffled: true);
        Assert.Equal(ShuffleMode.Discover, player.ShuffleMode); // another list, shuffled too
        player.Play(MakeTracks(4, prefix: "m"), shuffled: false);
        Assert.Equal(ShuffleMode.Off, player.ShuffleMode);
        player.Pause();
    });
}
