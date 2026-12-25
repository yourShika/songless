using System.Text.Json;
using static OpenMusic.Core.Tests.T;

namespace OpenMusic.Core.Tests;

/// <summary>Repeat All while a playlist plays: only its songs and what the listener queued play (twin of PlaylistRepeatTests.swift
/// and PlaylistRepeatPlayerTests.swift).</summary>
public sealed class PlaylistRepeatTests
{
    // MARK: The rule

    private sealed record EntryCase(string Name, PlaybackContextKind? Kind, string? Id, ProviderId? Provider, bool IsAutoplay, bool IsDiscovery, bool IsUserQueued, string? Origin, string Part)
    {
        public QueueEntry Entry() => new(MakeTracks(1)[0], IsAutoplay, IsUserQueued, Kind is { } kind ? new PlaybackContext(kind, Name, Id, Provider) : null) { IsDiscovery = IsDiscovery, Origin = Origin };
    }

    private sealed record QueueCase(string Name, List<string> Parts, bool Plays);

    private sealed record OrderCase(string Name, List<int> Ranks, int Leading);

    private sealed record Cases(List<EntryCase> Entries, List<QueueCase> Queues, List<OrderCase> Orders);

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private static readonly Cases Shared = JsonSerializer.Deserialize<Cases>(Fixture(Path.Combine("swift", "playlist-repeat")), Web)!;

    [Fact]
    public void EveryEntryIsWhatItIs()
    {
        Assert.NotEmpty(Shared.Entries);
        foreach (var c in Shared.Entries)
        {
            var part = PlaylistRepeat.PartOf(c.Entry());
            Assert.True(part == Named(c.Part), $"{c.Name}: {part}");
            // Another device takes it for the same.
            Assert.Equal(part, PlaylistRepeat.PartOf(new QueueEntry(MakeTracks(1)[0]) { Origin = PlayerController.OriginOf(c.Entry()) }));
        }
    }

    private static PlaylistRepeat.Part Named(string part) => part switch
    {
        "listener" => PlaylistRepeat.Part.Listeners, "pick" => PlaylistRepeat.Part.Pick, "playlist" => PlaylistRepeat.Part.Playlist, _ => PlaylistRepeat.Part.Other,
    };

    [Fact]
    public void APlaylistPlaysWhenMostOfTheQueueIsOne()
    {
        Assert.NotEmpty(Shared.Queues);
        foreach (var c in Shared.Queues)
            Assert.True(c.Plays == PlaylistRepeat.Plays(c.Parts.Select(p => new QueueEntry(MakeTracks(1)[0]) { Origin = p })), c.Name);
    }

    [Fact]
    public void TheSongsBeforeTheShuffleAreStillInOrder()
    {
        Assert.NotEmpty(Shared.Orders);
        foreach (var c in Shared.Orders) Assert.True(c.Leading == PlaylistRepeat.LeadingInOrder(c.Ranks), c.Name);
    }

    // MARK: In the player

    private static readonly PlaybackContext List = new(PlaybackContextKind.Playlist, "Late Night", "PL1", ProviderId.YouTubeMusic);
    private static readonly PlaybackContext Own = new(PlaybackContextKind.Playlist, "Mine", "mix:0A1B");
    private static readonly PlaybackContext Liked = new(PlaybackContextKind.LikedSongs, "Liked Songs");
    private static readonly PlaybackContext Album = new(PlaybackContextKind.Album, "Album", "AL1", ProviderId.YouTubeMusic);

    private static List<Track> Strangers(string name = "new", int count = 14) => [.. Enumerable.Range(0, count).Select(i => new Track
    {
        ProviderID = $"{name}{i}", Provider = ProviderId.YouTubeMusic, Title = $"{name} {i}", Artists = [new ArtistRef(null, $"{name} artist {i}")], Duration = 200,
    })];

    private static (PlayerController Player, FakeProvider Provider) Make(bool autoplay = true)
    {
        var player = new PlayerController { Autoplay = autoplay };
        var provider = new FakeProvider { RadioResult = Strangers() };
        player.Register(provider);
        return (player, provider);
    }

    private static async Task<(PlayerController Player, FakeProvider Provider)> Playing(int startAt, bool shuffled = false, PlaybackContext? context = null, bool autoplay = true, int songs = 10)
    {
        var (player, provider) = Make(autoplay);
        if (shuffled) player.Play(MakeTracks(songs), startAt, true, context ?? List);
        else player.PlayUpTo(MakeTracks(songs), startAt, context ?? List);
        await player.SettleAsync();
        return (player, provider);
    }

    private static bool IsStranger(QueueEntry e) => e.IsAutoplay || e.IsDiscovery;

    private static List<string> Ids(IEnumerable<QueueEntry> entries) => [.. entries.Select(e => e.Track.ProviderID)];
    private static List<string> ListIds(int songs = 10) => [.. MakeTracks(songs).Select(t => t.ProviderID)];

    /// <summary>What plays in one round from the next song on.</summary>
    private static async Task<List<string>> Round(PlayerController player, int songs = 10)
    {
        List<string> heard = [];
        for (var i = 0; i < songs; i++)
        {
            player.Next();
            await player.SettleAsync();
            heard.Add(player.Current!.ProviderID);
        }
        return heard;
    }

    /// <summary>The user's case: in order, one of the last songs tapped, Autoplay fills up, then Repeat.</summary>
    [Theory]
    [InlineData(9)]
    [InlineData(8)]
    public void RepeatOnTakesAutoplaysSongsOut(int startAt) => OnMain(async () =>
    {
        var (player, provider) = await Playing(startAt);
        Assert.Equal(14, player.UpNext.Count(e => e.IsAutoplay));
        var changes = 0;
        player.AddChangeHandler(c => changes += c == PlayerChange.Queue ? 1 : 0);
        player.RepeatMode = RepeatMode.All;
        Assert.Equal(ListIds(), Ids(player.Queue));
        Assert.Equal(startAt, player.CurrentIndex);
        Assert.True(changes > 0);
        // The engine doesn't keep Autoplay's song prepared.
        Assert.Equal($"youtubeMusic:t{(startAt + 1) % 10}", provider.Engine.LastPrepared.Id);
        Assert.Equal([.. Enumerable.Range(startAt + 1, 10).Select(i => $"t{i % 10}")], await Round(player));
        Assert.Equal(10, player.Queue.Count);
    });

    [Theory]
    [InlineData(9)]
    [InlineData(8)]
    public void ShuffledInBetweenThePlaylistGoesOnShuffled(int startAt) => OnMain(async () =>
    {
        var (player, provider) = await Playing(startAt);
        player.ShuffleMode = ShuffleMode.On;
        Assert.Equal(14, player.UpNext.Count(e => e.IsAutoplay));
        player.RepeatMode = RepeatMode.All;
        Assert.DoesNotContain(player.Queue, IsStranger);
        if (startAt == 9) Assert.Equal(player.Queue[0].Track.Id, provider.Engine.LastPrepared.Id);
        var heard = await Round(player);
        Assert.Equal(ListIds().Order(), heard.Order());
        var inOrder = Enumerable.Range(startAt + 1, 10).Select(i => $"t{i % 10}");
        Assert.NotEqual(inOrder, heard); // 1 in 40,320 that chance keeps the order
        // The second round is the same one, and the list's own order comes back with shuffle off.
        Assert.Equal(heard, await Round(player));
        player.ShuffleMode = ShuffleMode.Off;
        Assert.Equal(ListIds(), Ids(player.Queue));
    });

    [Fact]
    public void ShuffleTurnedOnWhileItRepeatsMixesTheNextRoundToo() => OnMain(async () =>
    {
        var (player, _) = await Playing(9);
        player.RepeatMode = RepeatMode.All;
        player.ShuffleMode = ShuffleMode.On;
        var heard = await Round(player);
        Assert.Equal(ListIds().Order(), heard.Order());
        Assert.NotEqual(ListIds(), heard);
    });

    /// <summary>Also with a few songs still to come: the next round doesn't begin with the ones before, in the list's order.</summary>
    [Fact]
    public void ShuffledInTheMiddleTheNextRoundIsMixedFromItsStart() => OnMain(async () =>
    {
        for (var startAt = 3; startAt < 8; startAt++)
        {
            var (player, _) = await Playing(startAt);
            player.ShuffleMode = ShuffleMode.On;
            player.RepeatMode = RepeatMode.All;
            await Round(player, 10 - startAt);
            Assert.Equal(0, player.CurrentIndex);
            Assert.Equal(ListIds().Order(), Ids(player.Queue).Order());
            Assert.NotEqual(ListIds().Take(startAt + 1), Ids(player.Queue.Take(startAt + 1)));
        }
    });

    /// <summary>The button goes through Repeat All to get to One and off.</summary>
    [Theory]
    [InlineData(RepeatMode.One)]
    [InlineData(RepeatMode.Off)]
    public void PastRepeatAllAutoplaysSongsComeBackAtOnce(RepeatMode mode) => OnMain(async () =>
    {
        var (player, _) = await Playing(9);
        player.RepeatMode = RepeatMode.All;
        Assert.Empty(player.UpNext);
        player.RepeatMode = mode;
        await player.SettleAsync();
        Assert.Equal(14, player.UpNext.Count(e => e.IsAutoplay));
        // Not when the listener turned Autoplay off.
        (player, _) = await Playing(9, autoplay: false);
        player.RepeatMode = RepeatMode.All;
        player.RepeatMode = mode;
        await player.SettleAsync();
        Assert.Empty(player.UpNext);
    });

    [Fact]
    public void RemovingTheCurrentPickStartsThePlaylistOver() => OnMain(async () =>
    {
        var (player, _) = await Playing(9);
        player.Next();
        await player.SettleAsync();
        player.RepeatMode = RepeatMode.All;
        Assert.True(player.CurrentEntry!.IsAutoplay);
        player.Remove(player.CurrentEntry.Uid);
        await player.SettleAsync();
        Assert.Equal(("t0", PlaybackState.Playing), (player.Current!.ProviderID, player.State));
        Assert.Equal(ListIds(), Ids(player.Queue));
    });

    [Fact]
    public void TheSleepTimerEndsAfterThePlaylistsLastSong() => OnMain(async () =>
    {
        var (player, provider) = await Playing(8);
        player.SetSleepTimerEndOfList();
        player.RepeatMode = RepeatMode.All;
        provider.Engine.Finish();
        await player.SettleAsync();
        Assert.Equal(("t9", PlaybackState.Playing), (player.Current!.ProviderID, player.State));
        provider.Engine.Finish();
        await player.SettleAsync();
        Assert.NotEqual(PlaybackState.Playing, player.State);
        Assert.Equal(ListIds(), Ids(player.Queue));
    });

    /// <summary>A long playlist arrives in pieces, the last known song already plays.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PiecesOfALongPlaylistAreAddedWhileItRepeats(bool shuffled) => OnMain(async () =>
    {
        var (player, provider) = Make();
        player.PlayUpTo(MakeTracks(3), 2, List);
        var list = player.Started;
        await player.SettleAsync();
        if (shuffled) player.ShuffleMode = ShuffleMode.Discover;
        player.RepeatMode = RepeatMode.All;
        Assert.True(player.Append([.. MakeTracks(10).Skip(3)], list, List));
        await player.SettleAsync();
        Assert.Equal(ListIds().Order(), Ids(player.Queue).Order());
        if (!shuffled) Assert.Equal(ListIds(), Ids(player.Queue));
        // The rest, each once. The songs before are mixed with the last one of these, so a round counts from its start.
        var rest = await Round(player, 7);
        Assert.Equal(ListIds().Skip(3).Order(), rest.Order());
        Assert.Equal(ListIds().Order(), (await Round(player)).Order());
        Assert.Equal(ListIds().Order(), (await Round(player)).Order());
    });

    [Fact]
    public void UndoBringsNoPicksBackWhileItRepeats() => OnMain(async () =>
    {
        var (player, _) = await Playing(8);
        player.AddToQueue(MakeTracks(1, "q"));
        var cleared = player.ClearUpNext(includingAutoplay: true)!;
        Assert.Empty(player.UpNext);
        player.RepeatMode = RepeatMode.All;
        player.RestoreUpNext(cleared);
        await player.SettleAsync();
        Assert.Equal(ListIds().Append("q0").Order(), Ids(player.Queue).Order());
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PicksThatPlayedAlreadyDontComeBack(bool discover) => OnMain(async () =>
    {
        var (player, _) = await Playing(discover ? 0 : 9, shuffled: discover, autoplay: !discover);
        if (discover) player.ShuffleMode = ShuffleMode.Discover;
        await player.SettleAsync();
        for (var i = 0; i < 5; i++)
        {
            player.Next();
            await player.SettleAsync();
        }
        Assert.Contains(player.PreviousEntries, IsStranger);
        for (var i = 0; i < 5 && IsStranger(player.CurrentEntry!) == discover; i++)
        {
            player.Next();
            await player.SettleAsync();
        }
        var current = player.CurrentEntry!;
        player.RepeatMode = RepeatMode.All;
        // The song that plays stays, whatever it is.
        Assert.Equal(current.Uid, player.CurrentEntry!.Uid);
        Assert.All(player.Queue.Where(IsStranger), e => Assert.Equal(current.Uid, e.Uid));
        Assert.Equal(ListIds().Order(), Ids(player.Queue.Where(e => !IsStranger(e))).Order());
    });

    [Fact]
    public void TheCurrentPickGoesWhenTheNextSongStarts() => OnMain(async () =>
    {
        var (player, provider) = await Playing(9);
        player.Next();
        await player.SettleAsync();
        Assert.True(player.CurrentEntry!.IsAutoplay);
        player.RepeatMode = RepeatMode.All;
        Assert.Equal(11, player.Queue.Count);
        Assert.Equal("youtubeMusic:t0", provider.Engine.LastPrepared.Id);
        provider.Engine.Finish();
        await player.SettleAsync();
        Assert.Equal(("t0", 0), (player.Current!.ProviderID, player.CurrentIndex));
        Assert.Equal(ListIds(), Ids(player.Queue));

        // The other way round: back from the song after it.
        (player, _) = await Playing(9);
        player.Next();
        await player.SettleAsync();
        player.RepeatMode = RepeatMode.All;
        player.Previous();
        await player.SettleAsync();
        Assert.Equal(("t9", 9), (player.Current!.ProviderID, player.CurrentIndex));
        Assert.Equal(10, player.Queue.Count);
    });

    [Fact]
    public void TheSongEngineWentIntoByItselfTakesThePickAlong() => OnMain(async () =>
    {
        var (player, provider) = await Playing(9);
        player.Next();
        await player.SettleAsync();
        player.RepeatMode = RepeatMode.All;
        provider.Engine.HandOff(at: 3);
        await player.SettleAsync();
        Assert.Equal("t0", player.Current!.ProviderID);
        Assert.Equal(["youtubeMusic:t0"], provider.Engine.Adopted);
        Assert.Equal(ListIds(), Ids(player.Queue));
        Assert.Equal("youtubeMusic:t1", provider.Engine.LastPrepared.Id);
    });

    [Theory]
    [InlineData("own")]
    [InlineData("liked")]
    [InlineData("service")]
    public void EveryKindOfPlaylistCounts(string kind) => OnMain(async () =>
    {
        var (player, _) = await Playing(9, context: kind switch { "own" => Own, "liked" => Liked, _ => List });
        player.RepeatMode = RepeatMode.All;
        Assert.Equal(10, player.Queue.Count);
    });

    [Fact]
    public void DiscoverAddsNothingWhileThePlaylistRepeats() => OnMain(async () =>
    {
        var (player, provider) = Make();
        player.RepeatMode = RepeatMode.All;
        player.Play(MakeTracks(10), shuffled: true, context: List);
        player.ShuffleMode = ShuffleMode.Discover;
        await player.SettleAsync();
        Assert.Equal(ShuffleMode.Discover, player.ShuffleMode);
        Assert.True(player.DiscoverRests);
        // Another playlist, with Discover still chosen.
        player.Play(MakeTracks(12, "u"), context: Own);
        await player.SettleAsync();
        Assert.Equal(ListIds(12).Select(id => id.Replace('t', 'u')).Order(), (await Round(player, 12)).Order());
        Assert.Equal(12, player.Queue.Count);
        // YouTube isn't asked for songs that wouldn't be used.
        Assert.Empty(provider.RadioCalls);
    });

    [Fact]
    public void RepeatOffBringsDiscoverAndAutoplayBack() => OnMain(async () =>
    {
        var (player, _) = await Playing(0, shuffled: true);
        player.RepeatMode = RepeatMode.All;
        player.ShuffleMode = ShuffleMode.Discover;
        await player.SettleAsync();
        Assert.DoesNotContain(player.Queue, IsStranger);
        player.RepeatMode = RepeatMode.Off;
        Assert.False(player.DiscoverRests);
        await player.SettleAsync();
        Assert.Contains(player.UpNext, e => e.IsDiscovery);

        (player, _) = await Playing(8);
        player.RepeatMode = RepeatMode.All;
        player.RepeatMode = RepeatMode.Off;
        player.Next();
        await player.SettleAsync();
        Assert.Contains(player.UpNext, e => e.IsAutoplay);
    });

    [Fact]
    public void WhatTheListenerQueuedOrMovedStays() => OnMain(async () =>
    {
        var (player, _) = await Playing(9);
        player.AddToQueue(MakeTracks(1, "q"));
        var moved = player.UpNext[5];
        Assert.True(moved.IsAutoplay);
        player.MoveUpNext([5], 0);
        player.RepeatMode = RepeatMode.All;
        Assert.Equal([.. ListIds(), moved.Track.ProviderID, "q0"], Ids(player.Queue));
        // Also after a restart.
        var saved = JsonSerializer.Deserialize<PlayerSnapshot>(JsonSerializer.Serialize(player.Snapshot()))!;
        var (again, _) = Make();
        again.Restore(saved);
        Assert.Equal(Ids(player.Queue), Ids(again.Queue));
    });

    [Fact]
    public void AMovedDiscoveryStays() => OnMain(async () =>
    {
        var (player, _) = await Playing(0, shuffled: true, autoplay: false);
        player.ShuffleMode = ShuffleMode.Discover;
        await player.SettleAsync();
        var at = player.UpNext.ToList().FindIndex(e => e.IsDiscovery);
        var moved = player.UpNext[at].Uid;
        player.MoveUpNext([at], at == 0 ? 3 : 0);
        player.RepeatMode = RepeatMode.All;
        Assert.Equal(moved, Assert.Single(player.Queue, IsStranger).Uid);
    });

    [Fact]
    public void ItsStillThePlaylistWhileAQueuedSongPlays() => OnMain(async () =>
    {
        var (player, _) = await Playing(9);
        player.PlayNext(MakeTracks(1, "q"), Album);
        player.Next();
        await player.SettleAsync();
        Assert.Equal("q0", player.Current!.ProviderID);
        player.RepeatMode = RepeatMode.All;
        Assert.Equal([.. ListIds(), "q0"], Ids(player.Queue));
        Assert.Equal(10, player.CurrentIndex);
    });

    [Fact]
    public void ARestoredQueueIsKeptToThePlaylist() => OnMain(async () =>
    {
        var (player, _) = await Playing(9);
        for (var i = 0; i < 2; i++)
        {
            player.Next();
            await player.SettleAsync();
        }
        player.PlayNext(MakeTracks(1, "q"));
        player.Next();
        await player.SettleAsync();
        // As the version before saved it.
        var saved = player.Snapshot() with { RepeatMode = RepeatMode.All };
        Assert.Contains(saved.Queue, IsStranger);
        var (again, provider) = Make();
        again.RepeatMode = RepeatMode.All;
        again.Restore(saved);
        Assert.Equal([.. ListIds(), "q0"], Ids(again.Queue));
        Assert.Equal("q0", again.Current!.ProviderID);
        again.Next();
        Assert.Equal("t0", again.Current!.ProviderID);
        again.Resume();
        await again.SettleAsync();
        Assert.Equal(11, again.Queue.Count);
        Assert.Empty(provider.RadioCalls);
    });

    [Fact]
    public void AnEarlierQueueIsKeptToThePlaylist() => OnMain(async () =>
    {
        var (player, _) = await Playing(9);
        player.Play(MakeTracks(4, "other"), context: Album);
        await player.SettleAsync();
        player.RepeatMode = RepeatMode.All;
        Assert.True(player.RestoreEarlierQueue(player.EarlierQueues[0].Id));
        await player.SettleAsync();
        Assert.Equal(ListIds(), Ids(player.Queue));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SongsAskedForBeforeRepeatDontComeAnyMore(bool discover) => OnMain(async () =>
    {
        var (player, provider) = Make(autoplay: !discover);
        provider.HoldRadio = true;
        if (discover) player.Play(MakeTracks(10), 0, true, List);
        else player.PlayUpTo(MakeTracks(10), 9, List);
        if (discover) player.ShuffleMode = ShuffleMode.Discover;
        Assert.True(await WaitUntil(() => provider.RadioCalls.Count == 1));
        player.RepeatMode = RepeatMode.All;
        provider.HoldRadio = false;
        provider.ReleaseRadio();
        await player.SettleAsync();
        Assert.Equal(10, player.Queue.Count);
        player.Next();
        await player.SettleAsync();
        Assert.False(IsStranger(player.CurrentEntry!));
        Assert.Single(provider.RadioCalls);
    });

    [Fact]
    public void AQueueThatWaitsForAutoplayStartsOver() => OnMain(async () =>
    {
        var (player, provider) = Make();
        provider.HoldRadio = true;
        player.PlayUpTo(MakeTracks(10), 9, List);
        Assert.True(await WaitUntil(() => provider.RadioCalls.Count == 1));
        provider.Engine.Finish();
        Assert.Equal("t9", player.Current!.ProviderID);
        player.RepeatMode = RepeatMode.All;
        provider.HoldRadio = false;
        provider.ReleaseRadio();
        await player.SettleAsync();
        Assert.Equal("t0", player.Current!.ProviderID);
        Assert.Equal(PlaybackState.Playing, player.State);
        Assert.Equal(10, player.Queue.Count);
    });

    [Fact]
    public void AQueueFromAnotherDeviceIsKeptToItsPlaylist() => OnMain(async () =>
    {
        // What an iPhone sends of it: songs without a context, with what they are there.
        var (there, _) = await Playing(9);
        List<QueueEntry> sent = [.. there.Queue.Select(e => new QueueEntry(e.Track) { Origin = PlayerController.OriginOf(e) })];
        var (player, provider) = Make();
        player.Play(MakeTracks(3, "old"), context: Album);
        player.ShuffleMode = ShuffleMode.Discover;
        await player.SettleAsync();
        provider.RadioCalls.Clear();
        player.Load(sent, 9, 20, shuffle: true, RepeatMode.All, autoplay: true);
        await player.SettleAsync();
        Assert.Equal(ListIds(), Ids(player.Queue));
        Assert.True(player.DiscoverRests);
        Assert.Empty(provider.RadioCalls);
        // Without it (an older app or hub) all is as it was.
        player.Load([.. sent.Select(e => e with { Origin = null })], 9, 20, shuffle: false, RepeatMode.All, autoplay: true);
        await player.SettleAsync();
        Assert.Equal(24, player.Queue.Count);
    });

    // MARK: Everything else stays as it was

    [Theory]
    [InlineData("album")]
    [InlineData("radio")]
    [InlineData("search")]
    [InlineData("downloads")]
    [InlineData("history")]
    [InlineData("none")]
    public void OtherListsKeepAutoplaysSongs(string kind) => OnMain(async () =>
    {
        var context = kind switch
        {
            "album" => Album,
            "radio" => PlaybackContext.Radio("Song", "t0", ProviderId.YouTubeMusic),
            "search" => new PlaybackContext(PlaybackContextKind.Search, "words"),
            "downloads" or "history" => new PlaybackContext(PlaybackContextKind.Playlist, kind, kind),
            _ => null,
        };
        var (player, provider) = Make();
        player.PlayUpTo(MakeTracks(10), 9, context);
        await player.SettleAsync();
        var before = Ids(player.Queue);
        Assert.Equal(24, before.Count);
        player.RepeatMode = RepeatMode.All;
        Assert.Equal(before, Ids(player.Queue));
        provider.RadioResult = Strangers("find");
        player.ShuffleMode = ShuffleMode.Discover;
        Assert.False(player.DiscoverRests);
        await player.SettleAsync();
        Assert.Contains(player.UpNext, e => e.IsDiscovery);
    });

    [Theory]
    [InlineData(RepeatMode.Off)]
    [InlineData(RepeatMode.One)]
    public void WithoutRepeatAllAPlaylistKeepsThem(RepeatMode mode) => OnMain(async () =>
    {
        var (player, provider) = await Playing(9);
        player.RepeatMode = mode;
        provider.RadioResult = Strangers("find");
        player.ShuffleMode = ShuffleMode.Discover;
        await player.SettleAsync();
        Assert.Equal(14, player.Queue.Count(e => e.IsAutoplay));
        Assert.Contains(player.UpNext, e => e.IsDiscovery);
        Assert.False(player.DiscoverRests);
        // The songs before the current one stay in the list's order.
        Assert.Equal(ListIds(), Ids(player.Queue.Take(10)));
    });

    [Fact]
    public void AShuffledPlaylistIsNotMixedAgain() => OnMain(async () =>
    {
        // From a song in the middle: a shuffle that begins with the list's first ones may be mixed once more.
        var (player, _) = await Playing(5, shuffled: true);
        player.RepeatMode = RepeatMode.All;
        var order = Ids(player.Queue);
        await Round(player, 9);
        Assert.Equal(order, Ids(player.Queue));
        Assert.Equal(order, await Round(player));
    });

    [Fact]
    public void TheSavedQueueStaysAsOlderVersionsKnowIt()
    {
        Assert.DoesNotContain("origin", JsonSerializer.Serialize(new QueueEntry(MakeTracks(1)[0], context: List)));
        Assert.Contains("\"origin\":\"pick\"", JsonSerializer.Serialize(new QueueEntry(MakeTracks(1)[0]) { Origin = PlaylistRepeat.Picked }));
    }
}
