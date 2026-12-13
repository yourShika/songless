using Songless.Hub.Party;
using Songless.Hub.Protocol;
using Songless.Hub.Tests.Support;

namespace Songless.Hub.Tests;

/// <summary>The party's rules: guests, wishes, votes, limits, and that nothing is left after it.</summary>
public sealed class PartyRoomTests
{
    private readonly ManualTime _time = new(new DateTimeOffset(2026, 12, 12, 20, 0, 0, TimeSpan.Zero));

    private PartyRoom Room(PartyOptions? options = null) => new(options ?? new PartyOptions(), _time);

    private static string Refusal(Action act) => Assert.Throws<PartyRefusedException>(act).Code;

    private static PartyQueueEntry Entry(Track track, string? wish = null) => new() { Track = track, WishId = wish };

    /// <summary>The guest searches and wishes for the song.</summary>
    private static string Wish(PartyRoom room, string guest, string song) => room.MakeWish(guest, room.Offer(guest, [Samples.Track(song)])[0].Ref);

    private static Task<PartyView> View(PartyRoom room, string guest) => room.ViewAsync(guest, 0, TimeSpan.Zero, default);

    [Theory]
    [InlineData("  Anna  ", "Anna")]
    [InlineData("Anna\r\n\t<b>", "Anna<b>")]                       // shown as text, never as markup
    [InlineData("A‮nna​", "Anna")]                        // no writing direction, nothing invisible
    [InlineData("Anna    Maria", "Anna Maria")]
    [InlineData("abcdefghijklmnopqrstuvwxyz", "abcdefghijklmnopqrstuvwx")]
    [InlineData("Zażółć 🎉", "Zażółć 🎉")]
    [InlineData("́́", "")]
    [InlineData("   ", "")]
    [InlineData(null, "")]
    public void Names(string? typed, string shown) => Assert.Equal(shown, PartyRoom.CleanName(typed));

    [Fact]
    public void NamesAreNotCutInTheMiddleOfAnEmoji()
    {
        var name = PartyRoom.CleanName("abcdefghijklmnopqrst👨‍👩‍👧‍👦");
        Assert.Equal("abcdefghijklmnopqrst", name);
    }

    [Fact]
    public void TwoGuestsOfOneNameGetANumber()
    {
        var room = Room();
        Assert.Equal("Anna", room.Join("Anna", "192.168.1.5").Name);
        Assert.Equal("anna 2", room.Join("anna", "192.168.1.6").Name);
        Assert.Equal("Anna 3", room.Join("Anna", "192.168.1.7").Name);
        Assert.Equal(PartyRefusals.Name, Refusal(() => room.Join("  ", "192.168.1.8")));
    }

    [Fact]
    public async Task AWishGoesStraightInAndEndsAsPlayed()
    {
        var room = Room();
        var (_, anna, _) = room.Join("Anna", "192.168.1.5");
        var changes = 0;
        room.Changed += () => changes++;
        Assert.Equal(PartyWishStatus.Queued, Wish(room, anna, "a"));
        Assert.Equal(1, changes);
        var wish = Assert.Single(room.State.Wishes);
        Assert.Equal(("Anna", "a", 1), (wish.Guest, wish.Track.Id, wish.Votes));

        // Before the host took it up, what it says changes nothing about the wish.
        room.SetNow(new PartyNow { Current = Entry(Samples.Track("x")), IsPlaying = true });
        Assert.Equal(PartyWishStatus.Queued, room.State.Wishes[0].Status);
        room.SetNow(new PartyNow { Current = Entry(Samples.Track("x")), IsPlaying = true, Queue = [Entry(Samples.Track("a"), wish.Id)] });
        var view = await View(room, anna);
        Assert.Equal(("Anna", true, 1), (view.Queue[0].By, view.Queue[0].Mine, view.Queue[0].Votes));
        room.SetNow(new PartyNow { Current = Entry(Samples.Track("a"), wish.Id), IsPlaying = true });
        Assert.Equal(PartyWishStatus.Playing, room.State.Wishes[0].Status);
        room.SetNow(new PartyNow { Current = Entry(Samples.Track("y")), IsPlaying = true });
        Assert.Equal(PartyWishStatus.Played, room.State.Wishes[0].Status);
        Assert.Equal(PartyWishStatus.Played, (await View(room, anna)).Wishes[0].Status);
    }

    [Fact]
    public void TheHostDecides()
    {
        var room = Room(new PartyOptions { Approve = true });
        var (_, anna, _) = room.Join("Anna", "192.168.1.5");
        Assert.Equal(PartyWishStatus.Waiting, Wish(room, anna, "a"));
        Assert.Equal(PartyWishStatus.Waiting, Wish(room, anna, "b"));
        Assert.True(room.Act(PartyActions.Accept, "w1"));
        Assert.False(room.Act(PartyActions.Accept, "w1"));
        Assert.True(room.Act(PartyActions.Decline, "w2"));
        Assert.False(room.Act(PartyActions.Accept, "w9"));
        Assert.False(room.Act("explode", "w1"));
        Assert.Equal([PartyWishStatus.Queued, PartyWishStatus.Declined], room.State.Wishes.Select(w => w.Status));
        // No means no for this party, whoever asks.
        var (_, ben, _) = room.Join("Ben", "192.168.1.6");
        Assert.Equal(PartyRefusals.Declined, Refusal(() => Wish(room, ben, "b")));
        // Taken out again by the host.
        Assert.True(room.Act(PartyActions.Remove, "w1"));
        Assert.Equal(PartyWishStatus.Removed, room.State.Wishes[0].Status);
        // Straight in from now on: what waits goes in too.
        Wish(room, ben, "c");
        room.SetOptions(new PartyOptions { Approve = false });
        Assert.Equal(PartyWishStatus.Queued, room.State.Wishes[2].Status);
    }

    [Fact]
    public async Task AGuestHasSoManyWishesAtOnce()
    {
        var room = Room(new PartyOptions { Limit = 2 });
        var (_, anna, _) = room.Join("Anna", "192.168.1.5");
        Wish(room, anna, "a");
        Wish(room, anna, "b");
        Assert.Equal(0, (await View(room, anna)).Left);
        Assert.Equal(PartyRefusals.Limit, Refusal(() => Wish(room, anna, "c")));
        // One back (or played), and there is room again.
        room.Withdraw(anna, "w1");
        Assert.Equal(PartyWishStatus.Queued, Wish(room, anna, "c"));
        Assert.Equal(PartyWishStatus.Withdrawn, room.State.Wishes[0].Status);
    }

    [Fact]
    public void WithoutALimitThereIsStillOne()
    {
        var room = Room(new PartyOptions { Limit = 0 });
        var (_, anna, _) = room.Join("Anna", "192.168.1.5");
        for (var i = 0; i < PartyRoom.MaxOpenPerGuest; i++)
        {
            Wish(room, anna, "s" + i);
            _time.Advance(TimeSpan.FromSeconds(5));
        }
        Assert.Equal(PartyRefusals.Limit, Refusal(() => Wish(room, anna, "more")));
    }

    [Fact]
    public async Task VotesCountOncePerGuest()
    {
        var room = Room();
        var (_, anna, _) = room.Join("Anna", "192.168.1.5");
        var (_, ben, _) = room.Join("Ben", "192.168.1.6");
        Wish(room, anna, "a");
        room.SetNow(new PartyNow { Queue = [Entry(Samples.Track("a"), "w1")] });
        room.Vote(ben, "w1", true);
        room.Vote(ben, "w1", true);
        Assert.Equal(2, room.State.Wishes[0].Votes);
        Assert.True((await View(room, ben)).Queue[0].Voted);
        room.Vote(ben, "w1", false);
        // The one who wished for it keeps their vote.
        room.Vote(anna, "w1", false);
        Assert.Equal(1, room.State.Wishes[0].Votes);
        // Wishing for the same song is a vote, not a second entry.
        Assert.Equal("vote", Wish(room, ben, "a"));
        Assert.Equal(PartyRefusals.Already, Refusal(() => Wish(room, ben, "a")));
        Assert.Single(room.State.Wishes);
        room.SetOptions(new PartyOptions { Votes = false });
        Assert.Equal(PartyRefusals.Gone, Refusal(() => room.Vote(ben, "w1", false)));
        Assert.Null((await View(room, ben)).Queue[0].Votes);
    }

    [Fact]
    public void WhatComesUpAnywayIsNotQueuedTwice()
    {
        var room = Room();
        var (_, anna, _) = room.Join("Anna", "192.168.1.5");
        room.SetNow(new PartyNow { Current = Entry(Samples.Track("now")), Queue = [Entry(Samples.Track("next"))] });
        Assert.True(room.Offer(anna, [Samples.Track("next")])[0].Coming);
        Assert.Equal(PartyRefusals.Already, Refusal(() => Wish(room, anna, "now")));
        Assert.Equal(PartyRefusals.Already, Refusal(() => Wish(room, anna, "next")));
        Assert.Equal(PartyWishStatus.Queued, Wish(room, anna, "other"));
    }

    [Fact]
    public void OnlyWhatASearchFoundCanBeWishedFor()
    {
        var room = Room();
        var (_, anna, _) = room.Join("Anna", "192.168.1.5");
        Assert.Equal(PartyRefusals.Gone, Refusal(() => room.MakeWish(anna, "dQw4w9WgXcQ")));
        Assert.Equal(PartyRefusals.Gone, Refusal(() => room.MakeWish(anna, null)));
        // Another party's reference to the same song means nothing here.
        var other = Room();
        var (_, ben, _) = other.Join("Ben", "192.168.1.5");
        var reference = other.Offer(ben, [Samples.Track("a")])[0].Ref;
        Assert.Equal(PartyRefusals.Gone, Refusal(() => room.MakeWish(anna, reference)));
    }

    [Fact]
    public void ABlockedGuestIsOutAndTheirWishesToo()
    {
        var room = Room();
        var (id, anna, _) = room.Join("Anna", "192.168.1.5");
        var (_, ben, _) = room.Join("Ben", "192.168.1.6");
        Wish(room, anna, "a");
        Wish(room, ben, "b");
        room.Vote(anna, "w2", true);
        Assert.True(room.Act(PartyActions.Block, id));
        Assert.Equal([PartyWishStatus.Removed, PartyWishStatus.Queued], room.State.Wishes.Select(w => w.Status));
        Assert.Equal(1, room.State.Wishes[1].Votes);
        Assert.Equal(PartyRefusals.Blocked, Refusal(() => Wish(room, anna, "c")));
        // Not under another name from the same phone either, but someone else may come.
        Assert.Equal(PartyRefusals.Blocked, Refusal(() => room.Join("Hanna", "192.168.1.5")));
        Assert.Equal("Carl", room.Join("Carl", "192.168.1.7").Name);
        Assert.True(room.Act(PartyActions.Unblock, id));
        Assert.Equal(PartyWishStatus.Queued, Wish(room, anna, "c"));
    }

    [Fact]
    public void TheHostTakesAWishOutOfTheQueue()
    {
        var room = Room();
        var (_, anna, _) = room.Join("Anna", "192.168.1.5");
        Wish(room, anna, "a");
        room.SetNow(new PartyNow { Queue = [Entry(Samples.Track("a"), "w1")] });
        room.SetNow(new PartyNow());
        Assert.Equal(PartyWishStatus.Removed, room.State.Wishes[0].Status);
    }

    [Fact]
    public void WrongKeysRunOut()
    {
        var room = Room();
        room.CheckKey(room.Key, "192.168.1.5");
        for (var i = 0; i < PartyRoom.WrongKeysPerAddress; i++) Assert.Equal(PartyRefusals.Link, Refusal(() => room.CheckKey("wrong", "192.168.1.5")));
        Assert.Equal(PartyRefusals.Slow, Refusal(() => room.CheckKey(null, "192.168.1.5")));
        // The right one still works, from there and from elsewhere.
        room.CheckKey(room.Key, "192.168.1.5");
        Assert.Equal(PartyRefusals.Link, Refusal(() => room.CheckKey("wrong", "192.168.1.6")));
        Assert.True(room.Key.Length >= 22);
    }

    [Fact]
    public void TooMuchAtOnceIsRefused()
    {
        var room = Room();
        for (var i = 0; i < PartyRoom.JoinsPerAddress; i++) room.Join("Guest", "192.168.1.5");
        Assert.Equal(PartyRefusals.Slow, Refusal(() => room.Join("Guest", "192.168.1.5")));
        var (_, anna, _) = room.Join("Anna", "192.168.1.6");
        for (var i = 0; i < 8; i++) room.CountSearch(anna);
        Assert.Equal(PartyRefusals.Slow, Refusal(() => room.CountSearch(anna)));
        _time.Advance(TimeSpan.FromSeconds(8));
        room.CountSearch(anna);
        var allowed = Enumerable.Range(0, 100).Count(_ => room.Allows("192.168.1.9"));
        Assert.Equal(60, allowed);
    }

    [Fact]
    public void AFullPartyMakesRoomForSomeoneWhoLeft()
    {
        var room = Room();
        for (var i = 0; i < PartyRoom.MaxGuests; i++) room.Join("Guest", "192.168.1." + i);
        Assert.Equal(PartyRefusals.Full, Refusal(() => room.Join("Late", "192.168.1.200")));
        _time.Advance(PartyRoom.AwayAfter);
        room.Sweep();
        Assert.All(room.State.Guests, g => Assert.False(g.Here));
        Assert.Equal("Late", room.Join("Late", "192.168.1.200").Name);
        Assert.Equal(PartyRoom.MaxGuests, room.State.Guests.Count);
    }

    [Fact]
    public async Task APageHearsOfChangesAtOnce()
    {
        var room = Room();
        var (_, anna, _) = room.Join("Anna", "192.168.1.5");
        var first = await View(room, anna);
        var next = room.ViewAsync(anna, first.V, TimeSpan.FromSeconds(30), default);
        Assert.False(next.IsCompleted);
        room.SetNow(new PartyNow { Current = Entry(Samples.Track("a")), IsPlaying = true });
        var view = await next.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("Never Gonna Give You Up", view.Now!.Title);
        // The same again is no change: nobody is woken for it.
        next = room.ViewAsync(anna, view.V, TimeSpan.FromSeconds(30), default);
        room.SetNow(new PartyNow { Current = Entry(Samples.Track("a")), IsPlaying = true });
        Assert.False(next.IsCompleted);
        room.End(PartyEndReasons.Host);
        Assert.Equal(PartyRefusals.Ended, (await Assert.ThrowsAsync<PartyRefusedException>(() => next.WaitAsync(TimeSpan.FromSeconds(5)))).Code);
    }

    [Fact]
    public void AfterTheEndNothingIsLeft()
    {
        var room = Room(new PartyOptions { Hours = 2 });
        var (_, anna, _) = room.Join("Anna", "192.168.1.5");
        Wish(room, anna, "a");
        string? why = null;
        room.Ended += reason => why = reason;
        _time.Advance(TimeSpan.FromHours(2) - TimeSpan.FromSeconds(1));
        room.Sweep();
        Assert.Null(why);
        _time.Advance(TimeSpan.FromSeconds(1));
        room.Sweep();
        Assert.Equal(PartyEndReasons.Time, why);
        Assert.Empty(room.State.Guests);
        Assert.Empty(room.State.Wishes);
        Assert.Equal(PartyRefusals.Ended, Refusal(() => room.CheckKey(room.Key, "192.168.1.5")));
        Assert.Equal(PartyRefusals.Ended, Refusal(() => room.Join("Ben", "192.168.1.6")));
        Assert.Equal(PartyRefusals.Ended, Refusal(() => Wish(room, anna, "b")));
        Assert.False(room.Act(PartyActions.Accept, "w1"));
    }

    [Fact]
    public async Task TheGuestsNeverSeeIdsOrPlainPictures()
    {
        var room = Room();
        var (_, anna, _) = room.Join("Anna", "192.168.1.5");
        var track = Samples.Track("secret-id") with { ArtworkUrl = "http://192.168.1.2/cover.jpg", Extra = new() { ["uri"] = "secret-uri" } };
        room.SetNow(new PartyNow { Current = Entry(track), Queue = [Entry(track)] });
        var found = room.Offer(anna, [track]);
        var json = System.Text.Json.JsonSerializer.Serialize(await View(room, anna)) + System.Text.Json.JsonSerializer.Serialize(found);
        Assert.DoesNotContain("secret", json);
        Assert.DoesNotContain("http:", json);
    }

    // MARK: Searching

    [Fact]
    public async Task TheSameWordsAreAskedOnce()
    {
        var asked = new List<string>();
        var search = new PartySearch((query, _) =>
        {
            lock (asked) asked.Add(query);
            return Task.FromResult<IReadOnlyList<Track>>([Samples.Track("a")]);
        }, _time);
        Assert.Single(await search.FindAsync("Daft Punk"));
        await search.FindAsync("daft punk");
        Assert.Single(asked);
        _time.Advance(TimeSpan.FromMinutes(31));
        await search.FindAsync("daft punk");
        Assert.Equal(2, asked.Count);
    }

    [Fact]
    public async Task AllSearchesTogetherHaveALimit()
    {
        var search = new PartySearch((_, _) => Task.FromResult<IReadOnlyList<Track>>([]), _time);
        for (var i = 0; i < PartySearch.PerMinute; i++) await search.FindAsync("word " + i);
        Assert.Equal(PartyRefusals.Slow, (await Assert.ThrowsAsync<PartyRefusedException>(() => search.FindAsync("one more"))).Code);
        await search.FindAsync("word 0"); // known already: asks nobody
        _time.Advance(TimeSpan.FromSeconds(4));
        await search.FindAsync("one more");
    }

    [Fact]
    public async Task AFailedSearchIsNotKept()
    {
        var fails = true;
        var search = new PartySearch((_, _) => fails ? throw new InvalidOperationException() : Task.FromResult<IReadOnlyList<Track>>([Samples.Track()]), _time);
        Assert.Equal(PartyRefusals.Search, (await Assert.ThrowsAsync<PartyRefusedException>(() => search.FindAsync("abc"))).Code);
        fails = false;
        Assert.Single(await search.FindAsync("abc"));
    }

    /// <summary>The phone with the party was away for a moment (the hub refuses in its name), or gave up.</summary>
    [Fact]
    public async Task ARefusedSearchIsNotKept()
    {
        Exception? fails = new PartyRefusedException(PartyRefusals.Ended);
        var asked = 0;
        var search = new PartySearch((_, _) =>
        {
            asked++;
            return fails is null ? Task.FromResult<IReadOnlyList<Track>>([Samples.Track()]) : Task.FromException<IReadOnlyList<Track>>(fails);
        }, _time);
        Assert.Equal(PartyRefusals.Ended, (await Assert.ThrowsAsync<PartyRefusedException>(() => search.FindAsync("queen"))).Code);
        fails = new TaskCanceledException();
        Assert.Equal(PartyRefusals.Search, (await Assert.ThrowsAsync<PartyRefusedException>(() => search.FindAsync("queen"))).Code);
        fails = null;
        Assert.Single(await search.FindAsync("queen"));
        await search.FindAsync("queen");
        Assert.Equal(3, asked);
    }

    [Theory]
    [InlineData(" a ", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    [InlineData("  daft \n punk ", "daft punk")]
    public void Words(string? typed, string? asked) => Assert.Equal(asked, PartySearch.Clean(typed));

    // MARK: Addresses

    [Theory]
    [InlineData("192.168.1.20", true)]
    [InlineData("10.1.2.3", true)]
    [InlineData("172.16.0.1", true)]
    [InlineData("172.32.0.1", false)]
    [InlineData("169.254.3.4", true)]
    [InlineData("127.0.0.1", true)]
    [InlineData("100.64.0.1", false)]
    [InlineData("8.8.8.8", false)]
    [InlineData("::1", true)]
    [InlineData("fe80::1", true)]
    [InlineData("fd00::1", true)]
    [InlineData("2001:db8::1", false)]
    [InlineData("::ffff:192.168.1.2", true)]
    [InlineData("::ffff:8.8.8.8", false)]
    public void PrivateAddresses(string address, bool isPrivate) => Assert.Equal(isPrivate, PrivateNetwork.Contains(System.Net.IPAddress.Parse(address)));

    [Theory]
    [InlineData("192.168.1.20:7847", true)]
    [InlineData("192.168.1.20:7848", false)]
    [InlineData("192.168.1.20", false)]
    [InlineData("evil.example:7847", false)]
    [InlineData("localhost:7847", false)]
    [InlineData("8.8.8.8:7847", false)]
    [InlineData("10.1:7847", false)]
    [InlineData("0x7f000001:7847", false)]
    [InlineData("[fe80::1]:7847", true)]
    [InlineData("[2001:db8::1]:7847", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Hosts(string? host, bool ok) => Assert.Equal(ok, PrivateNetwork.IsHost(host, 7847));
}
