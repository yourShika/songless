using System.Text.Json.Nodes;

namespace OpenMusic.Core.Tests;

/// <summary>The wishes of a party's guests in the queue. The rules have the iPhone's cases (PartyQueueTests.swift).</summary>
public class PartyQueueTests
{
    private static JsonNode Fixture => JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "swift", "party-queue.json")))!;

    [Fact]
    public void ANewWishHasItsPlace()
    {
        foreach (var c in Fixture["place"]!.AsArray())
        {
            var slots = c!["upNext"]!.AsArray().Select(s => Enum.Parse<PartyQueue.Slot>((string)s!, ignoreCase: true)).ToList();
            Assert.Equal((int)c["at"]!, PartyQueue.Place(slots));
        }
    }

    [Fact]
    public void VotesOrderTheWishesAlone()
    {
        foreach (var c in Fixture["sort"]!.AsArray())
        {
            var list = c!["upNext"]!.AsArray().Select(s => (string?)s).ToList();
            var order = c["order"]!.AsArray().Select(s => (string)s!).ToList();
            for (var step = 0; PartyQueue.NextMove(list, order) is { } move; step++)
            {
                Assert.True(step < 20);
                var entry = list[move.From];
                list.RemoveAt(move.From);
                list.Insert(move.To, entry);
            }
            Assert.Equal(c["result"]!.AsArray().Select(s => (string?)s), list);
        }
    }

    private static (PlayerController Player, PartyWishes Party) Make()
    {
        var player = new PlayerController(new ManualScheduler()) { Autoplay = false };
        player.Register(new FakeProvider());
        var party = new PartyWishes(player);
        player.AddChangeHandler(change => { if (change is PlayerChange.Queue or PlayerChange.Track) party.PlayerChanged(); });
        return (player, party);
    }

    private static PartyWishItem Wish(string id, int votes = 1, bool queued = true, bool gone = false, string guest = "Anna") =>
        new(id, guest, T.MakeTracks(1, "wish-" + id)[0], votes, queued, gone);

    private static string[] Next(PlayerController player) => [.. player.UpNext.Select(e => e.Track.ProviderID)];

    [Fact]
    public void WishesPlayNextInTheOrderOfTheirVotes() => T.OnMain(async () =>
    {
        var (player, party) = Make();
        player.Play(T.MakeTracks(3));
        await player.SettleAsync();
        player.PlayNext(T.MakeTracks(1, "own"));
        Assert.True(party.Apply([Wish("1"), Wish("2", queued: false), Wish("3")]));
        var one = Wish("1").Track.ProviderID;
        var three = Wish("3").Track.ProviderID;
        Assert.Equal([T.MakeTracks(1, "own")[0].ProviderID, one, three, "t1", "t2"], Next(player));
        Assert.Equal("Anna", party.WishOf(player.UpNext[1].Uid)?.Guest);
        Assert.Null(party.WishOf(player.UpNext[0].Uid));
        // Nothing new: nothing changes.
        Assert.False(party.Apply([Wish("1"), Wish("2", queued: false), Wish("3")]));
        Assert.True(party.Apply([Wish("1"), Wish("2", queued: false), Wish("3", votes: 2)]));
        Assert.Equal([three, one], Next(player)[1..3]);
        // Moved by the host: it stays until somebody votes again.
        player.MoveUpNext([2], 0);
        party.Apply([Wish("1"), Wish("2", queued: false), Wish("3", votes: 2)]);
        Assert.Equal(one, Next(player)[0]);
        // Taken back.
        party.Apply([Wish("1", gone: true), Wish("3", votes: 2)]);
        Assert.DoesNotContain(one, Next(player));
        // No name is in what is saved.
        Assert.DoesNotContain("Anna", System.Text.Json.JsonSerializer.Serialize(player.Queue.Select(e => e.Context)));
    });

    [Fact]
    public void AWishStartsTheMusicWhenNothingPlays() => T.OnMain(async () =>
    {
        var (player, party) = Make();
        party.Apply([Wish("1"), Wish("2")]);
        await player.SettleAsync();
        Assert.Equal(Wish("1").Track.ProviderID, player.Current?.ProviderID);
        Assert.NotNull(party.WishOf(player.CurrentEntry!.Uid));
        Assert.Equal([Wish("2").Track.ProviderID], Next(player));
        // The one playing is taken out by the host: it plays to its end.
        party.Apply([Wish("1", gone: true), Wish("2")]);
        Assert.Equal(Wish("1").Track.ProviderID, player.Current?.ProviderID);
    });

    [Fact]
    public void AnotherListKeepsTheWishesButNotTheOnesPlayed() => T.OnMain(async () =>
    {
        var (player, party) = Make();
        player.Play(T.MakeTracks(3));
        await player.SettleAsync();
        party.Apply([Wish("1"), Wish("2")]);
        player.Next();
        await player.SettleAsync();
        Assert.Equal(Wish("1").Track.ProviderID, player.Current?.ProviderID);
        player.Play(T.MakeTracks(2, "new"));
        await player.SettleAsync();
        Assert.Equal(Wish("2").Track.ProviderID, Next(player)[0]);
        Assert.Equal(2, player.UpNext.Count);
        // Cleared by hand they're gone.
        player.ClearUpNext();
        Assert.Empty(player.UpNext);
        party.Clear();
        Assert.Null(party.WishOf(player.CurrentEntry!.Uid));
    });

    /// <summary>Autoplay's first song plays, after a playlist.</summary>
    private static async Task<(PlayerController Player, PartyWishes Party)> PlayingAPick()
    {
        var player = new PlayerController(new ManualScheduler());
        player.Register(new FakeProvider { RadioResult = T.MakeTracks(3, "radio") });
        var party = new PartyWishes(player);
        player.AddChangeHandler(change => { if (change is PlayerChange.Queue or PlayerChange.Track) party.PlayerChanged(); });
        player.Play(T.MakeTracks(3), startAt: 2, context: new PlaybackContext(PlaybackContextKind.LikedSongs, "Liked Songs"));
        await player.SettleAsync();
        player.Next();
        await player.SettleAsync();
        Assert.True(player.CurrentEntry!.IsAutoplay);
        return (player, party);
    }

    /// <summary>It leaves a playlist that repeats once the next one starts: no other list started.</summary>
    [Fact]
    public void AWishTakenOutStaysOutWhenAPickLeavesARepeatedPlaylist() => T.OnMain(async () =>
    {
        var (player, party) = await PlayingAPick();
        party.Apply([Wish("1"), Wish("2")]);
        player.Remove(player.UpNext[0].Uid);
        player.RepeatMode = RepeatMode.All;
        player.Next();
        await player.SettleAsync();
        Assert.Equal(Wish("2").Track.ProviderID, player.Current?.ProviderID);
        Assert.DoesNotContain(player.Queue, e => e.IsAutoplay || e.Track.Id == Wish("1").Track.Id);
    });

    [Fact]
    public void AnotherListStartedWhileAPickPlaysKeepsTheWishes() => T.OnMain(async () =>
    {
        var (player, party) = await PlayingAPick();
        party.Apply([Wish("1")]);
        player.Play(T.MakeTracks(2, "new"));
        await player.SettleAsync();
        Assert.Equal(Wish("1").Track.ProviderID, Next(player)[0]);
    });
}
