using System.Text.Json;
using OpenMusic.Core.Library;
using OpenMusic.Core.Suggestions;
using static OpenMusic.Core.Tests.T;
using Kind = OpenMusic.Core.Suggestions.ContinueListening.Kind;
using Place = OpenMusic.Core.Suggestions.ContinueListening.Place;

namespace OpenMusic.Core.Tests;

/// <summary>What Songless suggests and what it shouldn't: blocks, finds, Your Mix, Continue Listening, New Releases. The same
/// cases as Tests/SonglessLogicTests/SuggestionTests.swift (the records' are in SuggestionRecordsTests.swift).</summary>
public sealed class SuggestionTests
{
    private static Track Song(string title, string artist, string? id = null, double? duration = 200, ProviderId provider = ProviderId.YouTubeMusic,
        string? artistId = null, params string[] more) => new()
    {
        ProviderID = id ?? $"{title}-{artist}", Provider = provider, Title = title, Duration = duration,
        Artists = [new ArtistRef(artistId, artist), .. more.Select(m => new ArtistRef(null, m))],
    };

    private static readonly DateTimeOffset Now = new(2026, 3, 14, 18, 0, 0, TimeSpan.Zero);
    private static DateTimeOffset Ago(double days) => Now.AddDays(-days);
    private static readonly HashSet<ProviderId> All = [ProviderId.YouTubeMusic, ProviderId.Spotify, ProviderId.SoundCloud];

    // MARK: Blocks

    [Fact]
    public void ABlockedSongIsKnownOnEveryService()
    {
        var song = Song("Espresso (Official Video)", "Sabrina Carpenter");
        var blocks = new SuggestionBlocks([(SuggestionBlocks.IdOf(song), song)]);
        Assert.Equal("song:youtubeMusic:Espresso (Official Video)-Sabrina Carpenter", SuggestionBlocks.IdOf(song));
        Assert.True(blocks.Blocks(song));
        Assert.True(blocks.Blocks(Song("Espresso", "Sabrina Carpenter", "x", provider: ProviderId.Spotify)));
        Assert.False(blocks.Blocks(Song("Espresso", "Somebody Else")));
        Assert.False(blocks.Blocks(Song("Taste", "Sabrina Carpenter")));
        // A record without its song (from a later version, or damaged) still blocks by its id.
        Assert.True(new SuggestionBlocks([("song:spotify:1", null)]).Blocks(Song("a", "b", "1", provider: ProviderId.Spotify)));
        Assert.False(SuggestionBlocks.None.Blocks(song));
    }

    [Fact]
    public void ABlockedArtistIsBlockedAlsoAsAGuest()
    {
        var blocks = new SuggestionBlocks([(SuggestionBlocks.IdOfArtist("Beyoncé")!, null), (SuggestionBlocks.IdOfArtist("!!!")!, null)]);
        Assert.Equal("artist:beyonce", SuggestionBlocks.IdOfArtist("Beyoncé"));
        Assert.Equal("artist:!!!", SuggestionBlocks.IdOfArtist(" !!! "));
        Assert.Null(SuggestionBlocks.IdOfArtist("  "));
        Assert.True(blocks.Blocks(Song("Halo", "BEYONCE")));
        Assert.True(blocks.Blocks(Song("Telephone", "Lady Gaga", more: "Beyoncé")));
        Assert.True(blocks.BlocksArtist("!!!") && !blocks.BlocksArtist("???"));
        Assert.False(blocks.Blocks(Song("Halo", "Somebody Else")));
    }

    // MARK: Finds

    [Fact]
    public void AFindWasSuggestedHeardAndIsNew()
    {
        Assert.True(Finds.HeardMost(141, 200));
        Assert.False(Finds.HeardMost(139, 200));
        Assert.False(Finds.HeardMost(500, null));
        Assert.False(Finds.HeardMost(20, 20));
        Assert.True(Finds.IsFind(true, new Finds.Known()));
        Assert.False(Finds.IsFind(false, new Finds.Known()));
        Assert.False(Finds.IsFind(true, new Finds.Known(IsListed: true)));
        Assert.False(Finds.IsFind(true, new Finds.Known(IsLiked: true)));
        Assert.False(Finds.IsFind(true, new Finds.Known(IsInPlaylist: true)));
        Assert.False(Finds.IsFind(true, new Finds.Known(IsBlocked: true)));
    }

    // MARK: Continue Listening

    [Fact]
    public void ALongMixIsAPlaceOnItsOwn()
    {
        Assert.True(ContinueListening.IsLongPlace(1800, 3600));
        Assert.False(ContinueListening.IsLongPlace(1800, null));
        Assert.False(ContinueListening.IsLongPlace(100, 240)); // a song
        Assert.False(ContinueListening.IsLongPlace(30, 3600)); // just begun
        Assert.False(ContinueListening.IsLongPlace(3570, 3600)); // over
    }

    [Fact]
    public void PlacesAreTheNewestOnceEach()
    {
        Place[] places =
        [
            new(Kind.Now, "album a", Ago(3)),
            new(Kind.Queue, "playlist b", Ago(2)),
            new(Kind.Queue, null, Ago(1)), // a radio
            new(Kind.History, "playlist b", Ago(0.1)), // the kept queue knows the exact place
            new(Kind.History, "album c", Ago(0.5)),
            new(Kind.History, null, Ago(0.2)), // a search
            new(Kind.History, "album c", Ago(0.6)),
            new(Kind.History, "album a", Ago(4)),
            new(Kind.History, "album old", Ago(61)),
        ];
        Assert.Equal([0, 4, 2, 1], ContinueListening.Pick(places, Now));
        Assert.Equal([0, 4], ContinueListening.Pick(places, Now, limit: 2));
        Assert.Empty(ContinueListening.Pick([], Now));
    }

    // MARK: Your Mix

    [Fact]
    public void ADayBeginsAtFour()
    {
        Assert.Equal("2026-03-13", DailyMix.Day(new DateTimeOffset(2026, 3, 14, 3, 59, 0, TimeSpan.FromHours(1))));
        Assert.Equal("2026-03-14", DailyMix.Day(new DateTimeOffset(2026, 3, 14, 4, 0, 0, TimeSpan.FromHours(1))));
        Assert.Equal(0, DayText.Number("1970-01-01"));
        Assert.Equal(20526, DayText.Number("2026-03-14T10:00:00Z"));
        Assert.Equal(19782, DayText.Number("2024-02-29"));
        Assert.Null(DayText.Number("2026"));
        Assert.Null(DayText.Number("2026-13-01"));
    }

    private static DailyMix.Source Listener(int songs) => new(
        Enumerable.Range(0, songs).SelectMany(i => Enumerable.Range(0, 1 + i % 4).Select(n => new DailyMix.Heard(Song($"Heard {i}", $"Artist {i % 12}"), Ago(1 + i + n)))).ToList(),
        Enumerable.Range(0, songs / 2).Select(i => Song($"Liked {i}", $"Singer {i % 9}", provider: ProviderId.Spotify)).ToList(),
        []);

    private static List<IReadOnlyList<Track>> Radios(int count) =>
        Enumerable.Range(0, count).Select(r => (IReadOnlyList<Track>)Enumerable.Range(0, 20).Select(i => Song($"New {r * 5 + i}", $"Band {(r + i) % 15}")).ToList()).ToList();

    [Fact]
    public void AMixIsTwoThirdsKnownAndTheSameAllDay()
    {
        var source = Listener(40);
        var known = DailyMix.Familiar(source, "2026-03-14", Now, All);
        Assert.Equal(DailyMix.Size, known.Count);
        Assert.Equal(known.Count, known.Select(ShuffleDiscovery.Key).Distinct().Count());
        Assert.All(known.Take(30).GroupBy(t => t.Artists[0].Name), g => Assert.InRange(g.Count(), 1, 3));
        Assert.Equal(known, DailyMix.Familiar(source, "2026-03-14", Now, All));
        Assert.NotEqual(known, DailyMix.Familiar(source, "2026-03-15", Now, All));

        var mix = DailyMix.Arrange(known, Radios(6), source.Keys(), "2026-03-14", All)!;
        Assert.Equal(DailyMix.Size, mix.Tracks.Count);
        Assert.Equal(DailyMix.NewSongs, mix.Fresh.Count);
        Assert.DoesNotContain(mix.Tracks[0].Id, mix.Fresh);
        Assert.All(mix.Tracks.Zip(mix.Tracks.Skip(1)), pair => Assert.NotEqual(pair.First.Artists[0].Name, pair.Second.Artists[0].Name));
        Assert.All(mix.Fresh, id => Assert.StartsWith("youtubeMusic:New", id));
        Assert.Equal(mix.Tracks, DailyMix.Arrange(known, Radios(6), source.Keys(), "2026-03-14", All)!.Tracks);
        // The other app makes the same of it (SuggestionTests.swift).
        Assert.Equal("Heard 12,Liked 5,Heard 3,Liked 11,Heard 21,Liked 15", string.Join(",", known.Take(6).Select(t => t.Title)));
        Assert.Equal("Liked 6,Heard 21,New 0,Heard 26,Liked 15,New 10", string.Join(",", mix.Tracks.Take(6).Select(t => t.Title)));
    }

    [Fact]
    public void AMixLeavesOutWhatDoesntBelong()
    {
        var blocked = Song("Blocked", "Nobody");
        var source = new DailyMix.Source(
            [new(Song("Set", "DJ", duration: 3600), Ago(1)), new(Song("Jingle", "DJ", duration: 20), Ago(1)), new(blocked, Ago(1)),
             new(Song("Elsewhere", "B", provider: ProviderId.SoundCloud), Ago(1)), new(Song("Fine", "A"), Ago(400)),
             new(Song("Name", "C", id: ImportedSong.IdPrefix + "x"), Ago(1))], [Song("Fine (Lyrics)", "A", id: "other")], []);
        var blocks = new SuggestionBlocks([(SuggestionBlocks.IdOf(blocked), blocked)]);
        var known = DailyMix.Familiar(source, "2026-03-14", Now, new HashSet<ProviderId> { ProviderId.YouTubeMusic }, blocks: blocks);
        Assert.Equal(["Fine"], known.Select(t => t.Title));
        Assert.Null(DailyMix.Arrange(known, [], source.Keys(), "2026-03-14", All));
    }

    [Fact]
    public void WithLittleHistoryTheMixIsShorterAndWithoutRadiosOnlyKnown()
    {
        var known = Enumerable.Range(0, 6).Select(i => Song($"S{i}", $"A{i}")).ToList();
        var small = DailyMix.Arrange(known, Radios(6), new HashSet<string>(), "2026-03-14", All)!;
        Assert.Equal((12, 6), (small.Tracks.Count, small.Fresh.Count));
        Assert.Equal([1, 3, 5, 7, 9, 11], Enumerable.Range(0, 12).Where(i => small.Fresh.Contains(small.Tracks[i].Id)));
        var offline = DailyMix.Arrange(known, [], new HashSet<string>(), "2026-03-14", All)!;
        Assert.Equal((6, 0), (offline.Tracks.Count, offline.Fresh.Count));
        // Nothing the listener has counts as new, and nothing blocked comes in.
        var radio = new List<IReadOnlyList<Track>> { new[] { Song("S1 [Official Audio]", "A1", id: "z"), Song("Nope", "Bad"), Song("Yes", "Good") } };
        var blocks = new SuggestionBlocks([(SuggestionBlocks.IdOfArtist("Bad")!, null)]);
        var mix = DailyMix.Arrange(known, radio, known.Select(ShuffleDiscovery.Key).ToHashSet(), "2026-03-14", All, blocks)!;
        Assert.Equal(["youtubeMusic:Yes-Good"], mix.Fresh);
    }

    [Fact]
    public void YesterdaysSongsStayAwayWhileThereAreOthers()
    {
        var source = Listener(60);
        var yesterday = DailyMix.Familiar(source, "2026-03-13", Now, All).Select(ShuffleDiscovery.Key).ToHashSet();
        Assert.DoesNotContain(DailyMix.Familiar(source, "2026-03-14", Now, All, yesterday), t => yesterday.Contains(ShuffleDiscovery.Key(t)));
        var few = Listener(10);
        var all = DailyMix.Familiar(few, "2026-03-13", Now, All).Select(ShuffleDiscovery.Key).ToHashSet();
        Assert.NotEmpty(DailyMix.Familiar(few, "2026-03-14", Now, All, all));
    }

    [Fact]
    public void RadiosAreAskedOfEveryServiceByTurns()
    {
        List<Track> known =
        [
            Song("a", "A"), Song("b", "A"), Song("c", "C"), Song("d", "D"), Song("e", "E"),
            Song("f", "F", provider: ProviderId.Spotify), Song("g", "G", provider: ProviderId.SoundCloud), Song("h", "H"), Song("i", "I"),
        ];
        Assert.Equal(["a", "f", "g", "c", "d", "e"], DailyMix.Seeds(known, All).Select(t => t.Title));
        Assert.Equal(["f"], DailyMix.Seeds(known, new HashSet<ProviderId> { ProviderId.Spotify }).Select(t => t.Title));
        Assert.Empty(DailyMix.Seeds(known, new HashSet<ProviderId>()));
    }

    // MARK: New Releases

    private static ArtistRelease Album(string title, string? date, string? id = null, ProviderId provider = ProviderId.YouTubeMusic) =>
        new(MediaItem.Of(new Album { ProviderID = id ?? title, Provider = provider, Title = title }), date);

    private static readonly ReleaseRadar.Artist Queen = new("Queen", ProviderId.YouTubeMusic, "UCq");

    [Fact]
    public void TheFirstAnswerOnlySaysWhatIsOut()
    {
        var radar = new ReleaseRadar();
        Assert.Empty(radar.Learn([Album("Old", "1975"), Album("This Year", "2026")], Queen, "2026-03-14"));
        var found = radar.Learn([Album("Brand New", "2026"), Album("Older", "1980"), Album("Undated", null), Album("This Year", "2026")], Queen, "2026-03-15");
        Assert.Equal(["Brand New"], found.Select(r => r.Item.Title));
        Assert.Equal("2026-03-15", found[0].Day);
        Assert.Empty(radar.Learn([Album("Brand New", "2026")], Queen, "2026-03-16"));
        // Also after it is saved and read.
        radar.Finish("2026-03-16");
        var json = JsonSerializer.Serialize(radar.Save(), ReleaseRadar.Json.Default.State);
        var again = new ReleaseRadar(JsonSerializer.Deserialize(json, ReleaseRadar.Json.Default.State));
        Assert.True(again.IsDone("2026-03-16") && !again.IsDone("2026-03-17"));
        Assert.Equal(["Brand New"], again.Shown("2026-03-16").Select(r => r.Item.Title));
        Assert.Empty(again.Learn([Album("Brand New", "2026")], Queen, "2026-03-17"));
    }

    [Fact]
    public void AServiceThatNamesTheDaySaysItAtOnce()
    {
        var radar = new ReleaseRadar();
        var artist = new ReleaseRadar.Artist("Queen", ProviderId.Spotify, "1");
        var found = radar.Learn([Album("Fresh", "2026-03-01"), Album("Winter", "2026-01-02"), Album("Soon", "2026-04-01")], artist, "2026-03-14");
        Assert.Equal([("Fresh", "2026-03-01")], found.Select(r => (r.Item.Title, r.Day)));
        // The same single on another service is no second release.
        radar.Learn([], Queen, "2026-03-14");
        Assert.Empty(radar.Learn([Album("Fresh (Deluxe)", "2026", "yt")], Queen, "2026-03-15"));
        Assert.Empty(radar.Shown("2026-07-01"));
        Assert.Empty(radar.Shown("2026-03-15", new SuggestionBlocks([("artist:queen", null)])));
        // In January last year's still counts, later it doesn't.
        radar.Learn([Album("New Year", "2026")], Queen, "2027-01-10");
        Assert.Equal(["New Year"], radar.Shown("2027-01-10").Select(r => r.Item.Title));
        Assert.Empty(radar.Learn([Album("Late", "2026")], Queen, "2027-03-10"));
    }

    [Fact]
    public void EveryArtistGetsATurn()
    {
        var radar = new ReleaseRadar();
        var artists = Enumerable.Range(0, 30).Select(i => new ReleaseRadar.Artist($"A{i}", i % 2 == 0 ? ProviderId.YouTubeMusic : ProviderId.Spotify, $"{i}")).ToList();
        var first = radar.Due(artists, "2026-03-14");
        Assert.Equal(artists.Take(ReleaseRadar.PerDay), first);
        radar.Learn([], first[0], "2026-03-14");
        radar.Missed(first[1], "2026-03-14");
        Assert.Equal(artists.Skip(2).Take(ReleaseRadar.PerDay - 2), radar.Due(artists, "2026-03-14"));
        radar.StopYouTube("2026-03-14");
        Assert.All(radar.Due(artists, "2026-03-14"), a => Assert.Equal(ProviderId.Spotify, a.Provider));
        foreach (var artist in first.Skip(2)) radar.Learn([], artist, "2026-03-14");
        Assert.Empty(radar.Due(artists, "2026-03-14"));
        // Tomorrow the ones that waited come first.
        Assert.Equal(artists.Skip(ReleaseRadar.PerDay).Concat(artists.Take(ReleaseRadar.PerDay - 6)), radar.Due(artists, "2026-03-15"));
    }

    [Fact]
    public void TheHeardArtistsComeFirst()
    {
        PlayLog.Play Play(Track track, double days) => new() { Track = track, At = Ago(days), Seconds = 200 };
        var queen = Song("a", "Queen", artistId: "UCq");
        var spotify = Song("a", "QUEEN", artistId: "sp", provider: ProviderId.Spotify);
        var abba = Song("b", "ABBA", artistId: "UCa");
        var nameless = Song("c", "Upload");
        var plays = new[] { queen, spotify, spotify, abba, abba, abba, abba, nameless, nameless, nameless }.Select((t, i) => Play(t, i + 1))
            .Concat(Enumerable.Range(0, 5).Select(_ => Play(Song("d", "Long Ago", artistId: "UCl"), 400))).Concat([Play(Song("e", "Once", artistId: "UCo"), 1)]).ToList();
        List<ReleaseRadar.Artist> followed = [new("Followed", ProviderId.SoundCloud, "9"), new("Abba", ProviderId.Spotify, "x"), new("Blocked", ProviderId.Spotify, "b")];
        var artists = ReleaseRadar.Artists(plays, followed, Now, new SuggestionBlocks([("artist:blocked", null)]));
        Assert.Equal(["youtubeMusic:UCa", "spotify:sp", "soundcloud:9"], artists.Select(a => $"{a.Provider.RawValue()}:{a.Id}"));
    }

    // MARK: Records

    [Fact]
    public void TheRecordsAreReadForgivingly()
    {
        var store = new SharedRecordStore(null, now: () => 1000);
        store.Adopt("hub", seen: 0);
        var song = Song("Espresso", "Sabrina Carpenter");
        Assert.True(store.Get(SuggestionSpecs.Block).Set(SuggestionBlocks.IdOf(song), new BlockRecord { Track = song, At = 5 }).IsDone());
        Assert.True(store.Get(SuggestionSpecs.Find).Set(song.Id, new FindRecord { Track = song, At = 7, State = FindState.Gone }).IsDone());
        Assert.True(store.Get(SuggestionSpecs.Daily).Set("2026-03-14", new DailyMixRecord { Tracks = [song], Fresh = [song.Id], At = 9 }).IsDone());
        var sent = store.Pending(1000, limit: int.MaxValue).ToDictionary(r => r.Collection + "/" + r.Id, r => r.Data!.ToJsonString());
        Assert.Contains("\"state\":\"gone\"", sent["find/" + song.Id]);
        Assert.Contains("\"fresh\":[\"youtubeMusic:Espresso-Sabrina Carpenter\"]", sent["daily/2026-03-14"]);

        var other = new SharedRecordStore(null, now: () => 1000);
        other.Adopt("hub", seen: 0);
        other.Apply(store.Pending(1000, limit: int.MaxValue));
        Assert.Equal("Espresso", other.Get(SuggestionSpecs.Find).Get(song.Id)!.Track!.Title);
        Assert.Equal(FindState.Gone, other.Get(SuggestionSpecs.Find).Get(song.Id)!.State);
        Assert.Equal([song.Id], other.Get(SuggestionSpecs.Daily).Get("2026-03-14")!.Fresh);

        // What a later version writes: a song of an unknown service, a state nobody knows, a wrong time.
        var find = JsonSerializer.Deserialize("""{"track":{"id":"1","provider":"tape","title":"T"},"at":"soon","state":"archived"}""", SuggestionJson.Default.FindRecord)!;
        Assert.Equal((null, 0, FindState.Kept), (find.Track, find.At, find.State));
        var block = JsonSerializer.Deserialize("""{"track":7,"name":{},"at":1e300}""", SuggestionJson.Default.BlockRecord)!;
        Assert.Equal((null, null, 0), (block.Track, block.Name, block.At));
    }

    [Fact]
    public void APrivateSessionRemembersNothing()
    {
        var store = new SharedRecordStore(null, now: () => 1000) { IsPrivate = () => true };
        var song = Song("a", "b");
        Assert.Equal(SharedWrite.Paused, store.Get(SuggestionSpecs.Find).Set(song.Id, new FindRecord { Track = song, At = 1 }));
        Assert.Equal(SharedWrite.Paused, store.Get(SuggestionSpecs.Daily).Set("d", new DailyMixRecord { Tracks = [song], At = 1 }));
        // Blocking is the listener's own doing.
        Assert.True(store.Get(SuggestionSpecs.Block).Set("song:x", new BlockRecord { Track = song, At = 1 }).IsDone());
    }

    // MARK: In the player

    private static (PlayerController, FakeProvider) Player(params string[] radio)
    {
        var player = new PlayerController(new ManualScheduler()) { Autoplay = false };
        var provider = new FakeProvider { RadioResult = radio.Select(n => Song(n, "Artist " + n, id: n)).ToList() };
        player.Register(provider);
        return (player, provider);
    }

    [Fact]
    public void RadioAndAutoplayLeaveOutWhatIsBlocked() => OnMain(async () =>
    {
        var (player, _) = Player("a", "bad", "c", "d");
        player.Autoplay = true;
        var blocked = new HashSet<string> { "bad" };
        player.IsBlocked = t => blocked.Contains(t.ProviderID);
        // The song the listener chose plays, blocked or not.
        await player.PlayRadioAsync(Song("bad", "x", id: "bad"));
        await player.SettleAsync();
        Assert.Equal(["bad", "a", "c", "d"], player.Queue.Select(e => e.Track.ProviderID));
        player.Play([Song("bad", "x", id: "bad"), Song("own", "x", id: "own")]);
        player.Next();
        await player.SettleAsync();
        Assert.Equal(["bad", "own", "a", "c", "d"], player.Queue.Select(e => e.Track.ProviderID));

        // Blocked later: the waiting suggestion goes and can come back, what the listener queued stays.
        player.PlayNext([Song("c", "Artist c", id: "c")]);
        blocked.Add("c");
        var taken = player.RemoveBlockedSuggestions()!;
        Assert.Equal(["bad", "own", "c", "a", "d"], player.Queue.Select(e => e.Track.ProviderID));
        player.RestoreUpNext(taken);
        Assert.Equal(["bad", "own", "c", "a", "c", "d"], player.Queue.Select(e => e.Track.ProviderID));
        blocked.Clear();
        Assert.Null(player.RemoveBlockedSuggestions());

        // An artist's radio with nothing else in it still plays.
        blocked.UnionWith(["a", "bad", "c", "d"]);
        await player.PlayRadioAsync("seed", ProviderId.YouTubeMusic, "Artist");
        await player.SettleAsync();
        Assert.Equal(4, player.Queue.Count);
        player.Pause();
    });

    [Fact]
    public void DiscoveriesLeaveOutWhatIsBlocked() => OnMain(async () =>
    {
        var (player, _) = Player([.. Enumerable.Range(0, 25).Select(i => $"n{i}")]);
        player.IsBlocked = t => t.ProviderID is "n0" or "n1";
        player.Play(MakeTracks(20), shuffled: true);
        player.ShuffleMode = ShuffleMode.Discover;
        for (var i = 0; i < 8; i++)
        {
            await player.SettleAsync();
            player.Next();
        }
        Assert.Contains(player.Queue, e => e.IsDiscovery);
        Assert.DoesNotContain(player.Queue, e => e.Track.ProviderID is "n0" or "n1");
        player.IsBlocked = t => t.ProviderID.StartsWith('n');
        player.RemoveBlockedSuggestions();
        Assert.DoesNotContain(player.UpNext, e => e.IsDiscovery);
        player.Pause();
    });

    [Fact]
    public void ASongHeardToTheEndIsToldOnce() => OnMain(async () =>
    {
        var (player, provider) = Player();
        var heard = new List<string>();
        player.OnHeardMost = e => heard.Add(e.Track.Title);
        player.Play([Song("One", "A"), Song("Two", "A"), Song("Three", "A")]);
        await player.SettleAsync();
        provider.Engine.PlayUntil(139);
        Assert.Empty(heard);
        provider.Engine.PlayUntil(200);
        Assert.Equal(["One"], heard);
        provider.Engine.Finish();
        await player.SettleAsync();
        // Skipping ahead isn't listening.
        provider.Engine.Tick(190);
        provider.Engine.Finish();
        await player.SettleAsync();
        Assert.Equal(["One"], heard);
        player.RepeatMode = RepeatMode.One;
        provider.Engine.PlayUntil(200);
        provider.Engine.Finish();
        provider.Engine.CurrentTime = 0;
        provider.Engine.PlayUntil(200);
        Assert.Equal(["One", "Three", "Three"], heard);
        player.IsPrivate = true;
        provider.Engine.Finish();
        provider.Engine.CurrentTime = 0;
        provider.Engine.PlayUntil(200);
        Assert.Equal(3, heard.Count);
    });
}
