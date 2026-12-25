using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using static OpenMusic.Core.Tests.T;

namespace OpenMusic.Core.Tests;

/// <summary>The next song can't be opened while the one before still plays: its copy goes into its entry, or it is passed over
/// and the song after it is prepared, so Flow always has a song that comes.</summary>
public class StandInAheadTests
{
    private sealed class Setup
    {
        public ManualScheduler Scheduler { get; } = new();
        public PlayerController Player { get; }
        public FakeProvider YouTube { get; } = new();
        public FakeProvider SoundCloud { get; }
        public FakeEngine Engine => YouTube.Engine;
        public List<PlayerController.LoadFailure> Ahead { get; } = [];
        public List<PlayerController.LoadFailure> Failed { get; } = [];
        public List<string> Asked { get; } = [];
        public List<string?> Forgotten { get; } = [];
        /// <summary>What a search for the song's copy finds; null: none.</summary>
        public Func<Track, Track?> Copies { get; set; } = _ => null;

        public Setup(bool autoplay = false)
        {
            Player = new PlayerController(Scheduler) { Autoplay = autoplay };
            Player.Register(YouTube);
            Player.Register(SoundCloud = new FakeProvider(ProviderId.SoundCloud, YouTube.Engine));
            Player.Substitute = (track, _) =>
            {
                Asked.Add(track.Id);
                return Task.FromResult(Copies(track));
            };
            Player.OnPassedOver = Ahead.Add;
            Player.OnLoadFailure = Failed.Add;
            Player.ForgetAnswers = song => Forgotten.Add(song?.Id);
        }

        /// <summary>Plays <paramref name="count"/> songs of SoundCloud, of which <paramref name="broken"/> can't be opened.</summary>
        public async Task<List<Track>> PlayAsync(int count, params int[] broken)
        {
            var songs = MakeTracks(count, provider: ProviderId.SoundCloud);
            Break([.. broken.Select(b => songs[b])]);
            Player.Play(songs);
            await Playing(songs[0]);
            return songs;
        }

        public void Break(params Track[] songs)
        {
            Engine.UnpreparableIds.UnionWith(songs.Select(s => s.Id));
            Engine.FailingIds.UnionWith(songs.Select(s => s.Id));
        }

        public async Task Playing(Track song) =>
            Assert.True(await WaitUntil(() => Player.Current?.Id == song.Id && Player.State == PlaybackState.Playing), $"{Player.Current?.Id} {Player.State}");

        public async Task Prepared(string? id) => Assert.True(await WaitUntil(() => Engine.LastPrepared.Id == id), $"{Engine.LastPrepared.Id} instead of {id}");
        public Guid Uid(int index) => Player.Queue[index].Uid;
    }

    private const string Gone = "Can't play this song: gone";

    /// <summary>Time for what mustn't happen.</summary>
    private static Task Settle() => Task.Delay(100);

    private static Track Copy(Track song, string id = "yt-") => new()
    {
        ProviderID = id + song.ProviderID, Provider = ProviderId.YouTubeMusic, Title = song.Title, Artists = song.Artists, Duration = song.Duration,
        Extra = new Dictionary<string, string> { ["substituteFor"] = song.Id, ["substituteFrom"] = song.Provider.RawValue(), ["substituteTitle"] = song.Title },
    };

    [Fact]
    public void TheCopyIsPreparedInPlaceOfASongThatCantBeOpened() => OnMain(async () =>
    {
        var s = new Setup { Copies = t => Copy(t) };
        var heard = new List<(string? For, string Why)>();
        s.Player.OnStandInHeard = (entry, why) => heard.Add((entry.PlaysFor?.Id, why.Message));
        var songs = await s.PlayAsync(3, broken: 1);
        await s.Prepared("youtubeMusic:yt-t1");
        // Quietly: nothing is said until the copy is heard.
        Assert.Equal((songs[1].Id, false), (s.Player.Queue[1].PlaysFor?.Id, s.Player.IsPassedOver(s.Uid(1))));
        Assert.Empty(s.Ahead);
        Assert.Empty(heard);
        // Flow goes into it, and SoundCloud isn't tried again.
        s.Engine.HandOff();
        Assert.True(await WaitUntil(() => s.Player.CurrentIndex == 1 && s.Player.State == PlaybackState.Playing));
        Assert.Equal(["youtubeMusic:yt-t1"], s.Engine.Adopted);
        Assert.Equal([(songs[1].Id, Gone)], heard);
        Assert.Equal([songs[1].Id], s.Asked);
        s.Player.Pause();
        s.Player.Resume();
        Assert.Single(heard);
        Assert.Empty(s.Failed);
    });

    [Fact]
    public void WithoutACopyTheSongAfterItIsPrepared() => OnMain(async () =>
    {
        var s = new Setup();
        var songs = await s.PlayAsync(3, broken: 1);
        await s.Prepared(songs[2].Id);
        var told = Assert.Single(s.Ahead);
        Assert.Equal((songs[1].Id, s.Uid(1), true, true), (told.Track.Id, told.Entry!.Value, told.HasNoCopy, told.Skipped));
        Assert.Equal(Gone, s.Player.WhyPassedOver(s.Uid(1))?.Message);
        s.Engine.Finish();
        await s.Playing(songs[2]);
        // Told once, asked once, never loaded, and Previous goes past it without a try.
        Assert.Equal([songs[1].Id], s.Asked);
        s.Player.Previous();
        await s.Playing(songs[0]);
        s.Player.Next();
        await s.Playing(songs[2]);
        Assert.DoesNotContain(songs[1].Id, s.Engine.Loads.Select(l => l.TrackId));
        Assert.Single(s.Ahead);
        Assert.Empty(s.Failed);
    });

    [Fact]
    public void NoCopiesAllowedIsPassedOverToo() => OnMain(async () =>
    {
        var s = new Setup();
        s.Player.Substitute = null;
        var songs = await s.PlayAsync(3, broken: 1);
        await s.Prepared(songs[2].Id);
        Assert.False(Assert.Single(s.Ahead).HasNoCopy);
    });

    public static TheoryData<Exception> Passing => [ProviderException.Network("offline"), new HttpRequestException("reset"), ProviderException.Unplayable(YouTubeBotCheck.QuietMessage),
        ProviderException.NotSignedIn(), new InvalidOperationException("who knows")];

    /// <summary>A failure that may be over in a moment changes nothing: no search, no mark.</summary>
    [Theory]
    [MemberData(nameof(Passing), DisableDiscoveryEnumeration = true)]
    public void AFailureThatMayPassIsLeftAlone(Exception error) => OnMain(async () =>
    {
        var s = new Setup { Copies = t => Copy(t) };
        s.Engine.PrepareError = error;
        var songs = await s.PlayAsync(3, broken: 1);
        await Settle();
        Assert.Equal(songs[1].Id, s.Engine.LastPrepared.Id);
        Assert.Empty(s.Asked);
        Assert.False(s.Player.IsPassedOver(s.Uid(1)));
    });

    /// <summary>The other service couldn't be asked: once more in a minute, then at the song's turn. That isn't "no copy".</summary>
    [Fact]
    public void AServiceThatCouldntBeAskedIsAskedOnceMore() => OnMain(async () =>
    {
        var s = new Setup();
        s.Player.Substitute = (track, _) =>
        {
            s.Asked.Add(track.Id);
            return s.Asked.Count < 3 ? Task.FromException<Track?>(ProviderException.Network("no answer")) : Task.FromResult<Track?>(Copy(track));
        };
        var songs = await s.PlayAsync(3, broken: 1);
        await s.Prepared(null);
        await Settle();
        Assert.Single(s.Asked);
        s.Scheduler.Advance(61);
        Assert.True(await WaitUntil(() => s.Asked.Count == 2));
        await Settle();
        s.Scheduler.Advance(300);
        await Settle();
        Assert.Equal(2, s.Asked.Count);
        Assert.False(s.Player.IsPassedOver(s.Uid(1)));
        Assert.Null(s.Engine.LastPrepared.Id);
        s.Engine.Finish();
        Assert.True(await WaitUntil(() => s.Player.Current?.Id == "youtubeMusic:yt-t1" && s.Player.State == PlaybackState.Playing));
        Assert.Empty(s.Ahead);
        Assert.Empty(s.Failed);
    });

    /// <summary>A copy that can't play either is left out of one more search; the second one was the last.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASecondCopyIsTheLast(bool secondPlays) => OnMain(async () =>
    {
        var s = new Setup();
        s.Copies = t => s.Player.RefusedCopies.Contains("youtubeMusic:one-t1") ? Copy(t, "two-") : Copy(t, "one-");
        s.Engine.UnpreparableIds.Add("youtubeMusic:one-t1");
        if (!secondPlays) s.Engine.UnpreparableIds.Add("youtubeMusic:two-t1");
        var songs = await s.PlayAsync(3, broken: 1);
        await s.Prepared(secondPlays ? "youtubeMusic:two-t1" : songs[2].Id);
        Assert.Equal([songs[1].Id, songs[1].Id], s.Asked);
        Assert.Equal(!secondPlays, s.Player.IsPassedOver(s.Uid(1)));
        if (secondPlays) return;
        // The listener reads why their own song can't play, and finds it in the queue, not its copy.
        Assert.Equal((songs[1].Id, Gone), (Assert.Single(s.Ahead).Track.Id, s.Ahead[0].Message));
        Assert.Equal(songs[1].Id, s.Player.Queue[1].Track.Id);
    });

    /// <summary>The search takes longer than the song before it: its end waits for the same search.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheEndOfTheSongWaitsForTheSearchThatRuns(bool found) => OnMain(async () =>
    {
        var s = new Setup();
        var search = new TaskCompletionSource<Track?>();
        s.Player.Substitute = (track, _) =>
        {
            s.Asked.Add(track.Id);
            return search.Task;
        };
        var songs = await s.PlayAsync(3, broken: 1);
        Assert.True(await WaitUntil(() => s.Asked.Count == 1));
        s.Engine.Finish();
        Assert.True(await WaitUntil(() => s.Player.CurrentIndex == 1 && s.Player.State == PlaybackState.Loading));
        await Settle();
        Assert.Single(s.Asked);
        search.SetResult(found ? Copy(songs[1]) : null);
        Assert.True(await WaitUntil(() => s.Player.State == PlaybackState.Playing));
        Assert.Equal(found ? "youtubeMusic:yt-t1" : songs[2].Id, s.Player.Current?.Id);
        Assert.Single(s.Asked);
        Assert.Equal(found ? 0 : 1, s.Failed.Count + s.Ahead.Count);
    });

    [Fact]
    public void AfterThreeTheNextOneWaitsForItsTurn() => OnMain(async () =>
    {
        var s = new Setup();
        var songs = await s.PlayAsync(6, 1, 2, 3, 4);
        Assert.True(await WaitUntil(() => s.Ahead.Count == PlayerController.MaxPassedAhead));
        await s.Prepared(null);
        await Settle();
        Assert.Equal([true, true, true, false], Enumerable.Range(1, 4).Select(i => s.Player.IsPassedOver(s.Uid(i))));
        Assert.Equal(3, s.Asked.Count);
        // At its turn it fails as before, and the last one plays.
        s.Engine.Finish();
        await s.Playing(songs[5]);
        Assert.Equal([songs[4].Id], s.Failed.Select(f => f.Track.Id));
        Assert.Equal(3, s.Ahead.Count);
    });

    [Fact]
    public void NothingElsePlaysAndRepeatAllStartsTheSongOver() => OnMain(async () =>
    {
        var s = new Setup();
        s.Player.RepeatMode = RepeatMode.All;
        var songs = await s.PlayAsync(3, 1, 2);
        Assert.True(await WaitUntil(() => s.Ahead.Count == 2));
        await s.Prepared(null);
        for (var round = 0; round < 3; round++)
        {
            var loads = s.Engine.Loads.Count;
            s.Engine.Finish();
            Assert.True(await WaitUntil(() => s.Engine.Loads.Count == loads + 1));
            await s.Playing(songs[0]);
        }
        Assert.Equal(2, s.Ahead.Count);
        // Then that one breaks, too: it ends instead of going round and round.
        s.Break(songs[0]);
        s.Engine.Finish();
        Assert.True(await WaitUntil(() => s.Player.State == PlaybackState.Failed));
        await Settle();
        Assert.True(s.Engine.Loads.Count < 12, $"{s.Engine.Loads.Count} loads");
    });

    [Fact]
    public void RepeatAllGoesRoundPastTheMarks() => OnMain(async () =>
    {
        var s = new Setup();
        s.Player.RepeatMode = RepeatMode.All;
        var songs = MakeTracks(3, provider: ProviderId.SoundCloud);
        s.Break(songs[0]);
        s.Player.Play(songs, startAt: 2);
        await s.Playing(songs[2]);
        await s.Prepared(songs[1].Id);
        s.Engine.Finish();
        await s.Playing(songs[1]);
    });

    /// <summary>What a song's menu, the queue's symbol and Stream Info name the transition into.</summary>
    [Fact]
    public void WithRepeatAllTheLastSongIsFollowedByTheFirstThatPlays() => OnMain(async () =>
    {
        var s = new Setup();
        var songs = await s.PlayAsync(4, broken: 1);
        await s.Prepared(songs[2].Id);
        string? After(int index) => s.Player.EntryAfter(s.Uid(index))?.Track.Id;
        Assert.Equal((songs[2].Id, songs[2].Id, songs[3].Id, null), (s.Player.NextEntry?.Track.Id, After(1), After(2), After(3)));
        Assert.Null(s.Player.EntryAfter(Guid.NewGuid()));
        s.Player.RepeatMode = RepeatMode.All;
        Assert.Equal((songs[2].Id, songs[0].Id), (s.Player.NextEntry?.Track.Id, After(3)));

        // At the last song the first one can't be opened any more.
        s.Break(songs[0]);
        s.Player.Next();
        await s.Playing(songs[2]);
        s.Player.Next();
        await s.Playing(songs[3]);
        await s.Prepared(songs[2].Id);
        Assert.Equal((songs[2].Id, songs[2].Id), (s.Player.NextEntry?.Track.Id, After(3)));
        s.Player.RepeatMode = RepeatMode.Off;
        Assert.Equal((null, null), (s.Player.NextEntry, After(3)));
    });

    [Fact]
    public void ASongThatRepeatsAloneIsNotFollowedByItself() => OnMain(async () =>
    {
        var s = new Setup();
        s.Player.RepeatMode = RepeatMode.All;
        await s.PlayAsync(1);
        Assert.Equal((null, null), (s.Player.NextEntry, s.Player.EntryAfter(s.Uid(0))));
    });

    // MARK: While a playlist repeats: what comes instead is its copy or a song of the playlist, never one of Autoplay's.

    private static readonly PlaybackContext List = new(PlaybackContextKind.Playlist, "Late Night", "PL1", ProviderId.SoundCloud);

    /// <summary>Autoplay is on and has songs to offer; the playlist is played from <paramref name="startAt"/> and repeats.</summary>
    private static async Task<(Setup S, List<Track> Songs)> Repeating(int count, int startAt, int broken, bool copies = false)
    {
        var s = new Setup(autoplay: true);
        if (copies) s.Copies = t => Copy(t);
        s.SoundCloud.RadioResult = MakeTracks(14, prefix: "new", provider: ProviderId.SoundCloud);
        var songs = MakeTracks(count, provider: ProviderId.SoundCloud);
        s.Break(songs[broken]);
        s.Player.PlayUpTo(songs, startAt, List);
        await s.Playing(songs[startAt]);
        s.Player.RepeatMode = RepeatMode.All;
        return (s, songs);
    }

    private static void OnlyThePlaylist(Setup s, List<Track> songs)
    {
        Assert.DoesNotContain(s.Player.Queue, e => e.IsAutoplay || e.IsDiscovery);
        Assert.Equal(songs.Count, s.Player.Queue.Count);
    }

    /// <summary>In the middle, as the last song before the start and as the first one after it; the round before and the one after.</summary>
    [Theory]
    [InlineData(3, 0, 1, false)]
    [InlineData(3, 0, 1, true)]
    [InlineData(4, 2, 3, false)]
    [InlineData(4, 2, 3, true)]
    [InlineData(4, 3, 0, false)]
    [InlineData(4, 3, 0, true)]
    public void ARepeatingPlaylistGoesOnWithItsOwnSongs(int count, int startAt, int broken, bool copies) => OnMain(async () =>
    {
        var (s, songs) = await Repeating(count, startAt, broken, copies);
        for (var n = 1; n <= 2 * count; n++)
        {
            var at = (startAt + n) % count;
            if (at == broken && !copies) continue;
            var expected = at == broken ? Copy(songs[at]) : songs[at];
            await s.Prepared(expected.Id);
            OnlyThePlaylist(s, songs);
            s.Engine.Finish();
            await s.Playing(expected);
        }
        OnlyThePlaylist(s, songs);
        Assert.Equal(copies ? 0 : 1, s.Ahead.Count);
        Assert.Empty(s.Failed);
    });

    /// <summary>Repeat turned on in the playlist's last song, with Autoplay's songs behind it and a first song that can't play.</summary>
    [Fact]
    public void RepeatTurnedOnAtTheEndGoesPastASongThatCantPlay() => OnMain(async () =>
    {
        var s = new Setup(autoplay: true);
        s.SoundCloud.RadioResult = MakeTracks(14, prefix: "new", provider: ProviderId.SoundCloud);
        var songs = MakeTracks(4, provider: ProviderId.SoundCloud);
        s.Break(songs[0]);
        s.Player.PlayUpTo(songs, 3, List);
        await s.Playing(songs[3]);
        Assert.True(await WaitUntil(() => s.Player.UpNext.Any(e => e.IsAutoplay)));
        s.Player.RepeatMode = RepeatMode.All;
        await s.Prepared(songs[1].Id);
        OnlyThePlaylist(s, songs);
        s.Engine.Finish();
        await s.Playing(songs[1]);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AShuffledPlaylistThatRepeatsDoesToo(bool copies) => OnMain(async () =>
    {
        var s = new Setup(autoplay: true);
        if (copies) s.Copies = t => Copy(t);
        s.SoundCloud.RadioResult = MakeTracks(14, prefix: "new", provider: ProviderId.SoundCloud);
        var songs = MakeTracks(6, provider: ProviderId.SoundCloud);
        s.Player.Play(songs, 0, shuffled: true, context: List);
        s.Player.RepeatMode = RepeatMode.All;
        await s.Playing(s.Player.Queue[0].Track);
        // The last one before the start.
        var order = s.Player.Queue.Select(e => e.Track).ToList();
        s.Break(order[5]);
        for (var i = 0; i < 4; i++) s.Player.Next();
        await s.Playing(order[4]);
        if (!copies) Assert.True(await WaitUntil(() => s.Player.IsPassedOver(s.Uid(5))));
        // (The start of the queue is mixed again when chance left it in the list's order.)
        var next = copies ? Copy(order[5]) : s.Player.Queue[0].Track;
        await s.Prepared(next.Id);
        OnlyThePlaylist(s, songs);
        s.Engine.Finish();
        await s.Playing(next);
    });

    /// <summary>Shuffle turned on in the middle mixes the songs before it once nothing else comes before the start, also when
    /// songs that will be skipped stand there.</summary>
    [Fact]
    public void ThePlayedPartIsMixedBeforeSongsThatAreSkipped() => OnMain(async () =>
    {
        var (s, songs) = await Repeating(10, 7, 9);
        s.Player.ShuffleMode = ShuffleMode.On;
        Assert.Equal(songs.Take(7).Select(t => t.Id), s.Player.Queue.Take(7).Select(e => e.Track.Id));
        while (s.Player.Queue[9].Track.Id != songs[9].Id) { s.Player.ShuffleMode = ShuffleMode.Off; s.Player.ShuffleMode = ShuffleMode.On; }
        s.Player.Jump(s.Uid(8));
        Assert.True(await WaitUntil(() => s.Player.IsPassedOver(s.Uid(9))));
        Assert.NotEqual(songs.Take(7).Select(t => t.Id), s.Player.Queue.Take(7).Select(e => e.Track.Id));
        OnlyThePlaylist(s, songs);
        await s.Prepared(s.Player.Queue[0].Track.Id);
    });

    [Fact]
    public void RemovingTheSongThatPlaysGoesPastOnesThatAreSkipped() => OnMain(async () =>
    {
        var s = new Setup();
        var songs = await s.PlayAsync(4, broken: 1);
        await s.Prepared(songs[2].Id);
        s.Player.Remove(s.Uid(0));
        await s.Playing(songs[2]);
        Assert.Empty(s.Failed);
    });

    /// <summary>A copy that stands ready is told of when it is heard, also after a tap on it and when the connection came back.</summary>
    [Theory]
    [InlineData("tap")]
    [InlineData("connection")]
    public void ACopyThatStandsReadyIsStillToldOf(string how) => OnMain(async () =>
    {
        var s = new Setup();
        s.Copies = t => t.ProviderID == "t2" ? Copy(t) : null;
        var heard = new List<string>();
        s.Player.OnStandInHeard = (entry, _) => heard.Add(entry.Track.Id);
        var songs = await s.PlayAsync(4, 1, 2);
        var copy = Copy(songs[2]);
        await s.Prepared(copy.Id);
        if (how == "tap") s.Player.Jump(s.Uid(2));
        else
        {
            s.Engine.UnpreparableIds.Remove(songs[1].Id);
            s.Player.ConnectionChanged();
            await s.Prepared(songs[1].Id);
            s.Player.Jump(s.Uid(2));
        }
        await s.Playing(copy);
        Assert.Equal([copy.Id], heard);
    });

    [Theory]
    [InlineData("repeat one")]
    [InlineData("end of song")]
    [InlineData("offline")]
    public void NothingIsPassedOverWhenNobodyGoesOnToIt(string why) => OnMain(async () =>
    {
        var s = new Setup();
        var songs = await s.PlayAsync(3);
        await s.Prepared(songs[1].Id);
        if (why == "repeat one") s.Player.RepeatMode = RepeatMode.One;
        if (why == "end of song") s.Player.SetSleepTimerEndOfTrack();
        if (why == "offline") s.Player.IsOnline = () => false;
        s.Engine.OnPrepareFailed!(songs[1].Id, ProviderException.Unplayable("gone"));
        await Settle();
        Assert.Empty(s.Asked);
        Assert.False(s.Player.IsPassedOver(s.Uid(1)));
    });

    /// <summary>What an engine says late, about a song that isn't next any more, counts for nothing.</summary>
    [Fact]
    public void OnlyTheNextSongCounts() => OnMain(async () =>
    {
        var s = new Setup();
        var songs = await s.PlayAsync(4);
        await s.Prepared(songs[1].Id);
        s.Engine.OnPrepareFailed!(songs[2].Id, ProviderException.Unplayable("gone"));
        await Settle();
        Assert.Empty(s.Asked);
    });

    [Fact]
    public void TheMarkEndsAfterHalfAnHour() => OnMain(async () =>
    {
        var s = new Setup();
        var songs = await s.PlayAsync(3, broken: 1);
        await s.Prepared(songs[2].Id);
        s.Engine.UnpreparableIds.Clear();
        s.Engine.FailingIds.Clear();
        s.Scheduler.Advance(29 * 60);
        s.Player.AddToQueue(MakeTracks(1, prefix: "more"));
        Assert.True(s.Player.IsPassedOver(s.Uid(1)));
        s.Scheduler.Advance(61);
        s.Player.AddToQueue(MakeTracks(1, prefix: "evenmore"));
        Assert.False(s.Player.IsPassedOver(s.Uid(1)));
        Assert.Equal(songs[1].Id, s.Engine.LastPrepared.Id);
    });

    /// <summary>Tapping it is a fresh try: whoever remembers that it can't play forgets it.</summary>
    [Fact]
    public void TappingItTriesItAgain() => OnMain(async () =>
    {
        var s = new Setup();
        var songs = await s.PlayAsync(3, broken: 1);
        await s.Prepared(songs[2].Id);
        s.Forgotten.Clear();
        s.Engine.UnpreparableIds.Clear();
        s.Engine.FailingIds.Clear();
        s.Player.Jump(s.Uid(1));
        await s.Playing(songs[1]);
        Assert.Equal([songs[1].Id], s.Forgotten);
        Assert.False(s.Player.IsPassedOver(s.Uid(1)));
    });

    [Fact]
    public void AChosenCopyTakesItsPlace() => OnMain(async () =>
    {
        var s = new Setup();
        var songs = await s.PlayAsync(3, broken: 1);
        await s.Prepared(songs[2].Id);
        var loads = s.Engine.Loads.Count;
        s.Player.ChooseCopy(Copy(songs[1], "chosen-"), songs[1]);
        Assert.Equal("youtubeMusic:chosen-t1", s.Engine.LastPrepared.Id);
        Assert.Equal((songs[1].Id, false), (s.Player.Queue[1].PlaysFor?.Id, s.Player.IsPassedOver(s.Uid(1))));
        // What plays goes on.
        Assert.Equal((songs[0].Id, loads), (s.Player.Current?.Id, s.Engine.Loads.Count));
        s.Player.ChooseCopy(null, s.Player.Queue[1].Track);
        Assert.Equal((songs[1].Id, null), (s.Player.Queue[1].Track.Id, s.Player.Queue[1].PlaysFor));
    });

    [Theory]
    [InlineData("sources")]
    [InlineData("queue")]
    [InlineData("online")]
    public void MarksGoWithWhatTheyWereMadeFor(string why) => OnMain(async () =>
    {
        var s = new Setup();
        var songs = await s.PlayAsync(3, broken: 1);
        await s.Prepared(songs[2].Id);
        var uid = s.Uid(1);
        s.Engine.UnpreparableIds.Clear();
        // Whoever shows the queue hears of it.
        var shown = 0;
        s.Player.AddChangeHandler(change => shown += change == PlayerChange.Queue ? 1 : 0);
        if (why == "sources") s.Player.SourcesChanged();
        if (why == "online") s.Player.ConnectionChanged();
        if (why == "queue") s.Player.Play(MakeTracks(2, prefix: "new"));
        Assert.False(s.Player.IsPassedOver(uid));
        Assert.True(shown > 0);
        if (why == "queue") return;
        Assert.Equal(songs[1].Id, s.Engine.LastPrepared.Id);
        if (why == "sources") Assert.Contains(null, s.Forgotten);
    });

    [Fact]
    public void MovingAndRemovingKeepTheMark() => OnMain(async () =>
    {
        var s = new Setup();
        var songs = await s.PlayAsync(4, broken: 1);
        await s.Prepared(songs[2].Id);
        var uid = s.Uid(1);
        s.Player.Move([1], 4);
        Assert.Equal((uid, true), (s.Uid(3), s.Player.IsPassedOver(uid)));
        Assert.Equal(songs[2].Id, s.Engine.LastPrepared.Id);
        s.Player.Remove(s.Uid(1));
        Assert.True(s.Player.IsPassedOver(uid));
        Assert.Equal(songs[3].Id, s.Engine.LastPrepared.Id);
        // It is the last one, and nothing plays after the one before it.
        s.Player.Remove(s.Uid(1));
        Assert.Null(s.Engine.LastPrepared.Id);
    });

    /// <summary>A search for a song that isn't next any more only puts the copy into its entry.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ASearchForASongThatMovedAwaySaysNothing(bool found) => OnMain(async () =>
    {
        var s = new Setup();
        var search = new TaskCompletionSource<Track?>();
        s.Player.Substitute = (_, _) => search.Task;
        var songs = await s.PlayAsync(4, broken: 1);
        await s.Prepared(null);
        var uid = s.Uid(1);
        s.Player.Move([1], 4);
        await s.Prepared(songs[2].Id);
        search.SetResult(found ? Copy(songs[1]) : null);
        await Settle();
        Assert.Equal(found ? "youtubeMusic:yt-t1" : songs[1].Id, s.Player.Queue.Single(e => e.Uid == uid).Track.Id);
        Assert.False(s.Player.IsPassedOver(uid));
        Assert.Empty(s.Ahead);
        Assert.Equal(songs[2].Id, s.Engine.LastPrepared.Id);
    });

    [Fact]
    public void TheEndOfTheListIsTheLastSongThatPlays() => OnMain(async () =>
    {
        var s = new Setup();
        var songs = await s.PlayAsync(2, broken: 1);
        Assert.True(await WaitUntil(() => s.Ahead.Count == 1));
        s.Player.SetSleepTimerEndOfList();
        s.Engine.Finish();
        Assert.Equal(SleepTimer.Off, s.Player.SleepTimer);
    });

    /// <summary>Autoplay brings songs when what follows won't play, and the end of the song waits for it.</summary>
    [Fact]
    public void AutoplayCountsOnlySongsThatPlay() => OnMain(async () =>
    {
        var s = new Setup(autoplay: true);
        s.YouTube.HoldRadio = true;
        s.YouTube.RadioResult = MakeTracks(3, prefix: "radio");
        var songs = MakeTracks(3);
        s.Break(songs[1], songs[2]);
        s.Player.Play(songs);
        await s.Playing(songs[0]);
        Assert.True(await WaitUntil(() => s.Ahead.Count == 2));
        Assert.NotEmpty(s.YouTube.RadioCalls);
        s.Engine.Finish();
        await Settle();
        Assert.NotEqual(PlaybackState.Ended, s.Player.State);
        s.YouTube.ReleaseRadio();
        Assert.True(await WaitUntil(() => s.Player.Current?.ProviderID.StartsWith("radio", StringComparison.Ordinal) == true && s.Player.State == PlaybackState.Playing));
        Assert.Empty(s.Failed);
    });

    /// <summary>Set to play from YouTube Music, which has none: passed over with that as the reason, never "only shows songs
    /// here".</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ASongSetToPlayElsewhereWithoutACopy(bool ahead) => OnMain(async () =>
    {
        var s = new Setup();
        s.Player.PlaysElsewhere = track => track.Provider == ProviderId.SoundCloud;
        s.Player.PlaysItself = _ => false;
        if (ahead) s.Player.StandInAhead = (_, _) => Task.FromResult<Track?>(null);
        List<Track> songs = [MakeTracks(1)[0], MakeTracks(2, provider: ProviderId.SoundCloud)[1], MakeTracks(3)[2]];
        s.Player.Play(songs);
        await s.Playing(songs[0]);
        if (ahead) await s.Prepared(songs[2].Id);
        s.Engine.Finish();
        await s.Playing(songs[2]);
        var told = Assert.Single(ahead ? s.Ahead : s.Failed);
        Assert.Empty(ahead ? s.Failed : s.Ahead);
        Assert.Equal((songs[1].Id, "No YouTube Music copy of this song was found.", true), (told.Track.Id, told.Message, told.HasNoCopy));
    });

    /// <summary>The other service couldn't be asked at the song's turn either: nobody says that there is no copy.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OnlyAnAnswerMeansNoCopy(bool answers) => OnMain(async () =>
    {
        var s = new Setup();
        if (!answers) s.Player.Substitute = (_, _) => Task.FromException<Track?>(ProviderException.Server(500, "busy"));
        var songs = MakeTracks(2, provider: ProviderId.SoundCloud);
        s.Break(songs[0]);
        s.Player.Play(songs);
        await s.Playing(songs[1]);
        Assert.Equal((songs[0].Id, answers), (Assert.Single(s.Failed).Track.Id, s.Failed[0].HasNoCopy));
    });

    /// <summary>A copy that fails at its turn: the song is named with its own reason, and isn't tried a third time.</summary>
    [Fact]
    public void AFailedCopyDoesntGoBackToAServiceThatFailed() => OnMain(async () =>
    {
        var s = new Setup { Copies = t => Copy(t) };
        s.Player.PlaysItself = _ => true;
        s.Engine.FailingIds.Add("youtubeMusic:yt-t0");
        var songs = MakeTracks(2, provider: ProviderId.SoundCloud);
        s.Engine.FailingIds.Add(songs[0].Id);
        s.Player.Play(songs);
        await s.Playing(songs[1]);
        Assert.Equal([songs[0].Id, "youtubeMusic:yt-t0", songs[1].Id], s.Engine.Loads.Select(l => l.TrackId));
        var told = Assert.Single(s.Failed);
        Assert.Equal((songs[0].Id, $"Can't play this song: fake failure for {songs[0].Id}"), (told.Track.Id, told.Message));
    });

    // MARK: The network goes in the middle

    /// <summary>The search for the copy fell into a dropout. Back online it is looked for at once, so the song before can still
    /// go into it: it doesn't wait for its turn.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AfterADropoutTheCopyIsLookedForAgain(bool answersNone) => OnMain(async () =>
    {
        var s = new Setup();
        var search = new TaskCompletionSource<Track?>();
        var online = true;
        s.Player.IsOnline = () => online;
        s.Player.Substitute = (track, _) =>
        {
            s.Asked.Add(track.Id);
            return s.Asked.Count == 1 ? search.Task : Task.FromResult<Track?>(Copy(track));
        };
        var songs = await s.PlayAsync(3, broken: 1);
        Assert.True(await WaitUntil(() => s.Asked.Count == 1));
        online = false;
        s.Player.ConnectionChanged();
        if (answersNone) search.SetResult(null);
        else search.SetException(ProviderException.Network("lost"));
        await Settle();
        // The one try after a minute finds no network either.
        s.Scheduler.Advance(61);
        await Settle();
        Assert.Single(s.Asked);
        online = true;
        s.Player.ConnectionChanged();
        await s.Prepared("youtubeMusic:yt-t1");
        Assert.Equal([songs[1].Id, songs[1].Id], s.Asked);
        // The minute that ran is over: nobody asks a third time.
        s.Scheduler.Advance(61);
        await Settle();
        Assert.Equal(2, s.Asked.Count);
    });

    /// <summary>The same for a song that is set to play from another service.</summary>
    [Fact]
    public void AfterADropoutASongSetToPlayElsewhereIsLookedForAgain() => OnMain(async () =>
    {
        var s = new Setup();
        var online = true;
        var asked = 0;
        s.Player.IsOnline = () => online;
        s.Player.PlaysElsewhere = track => track.Provider == ProviderId.SoundCloud;
        s.Player.PlaysItself = _ => false;
        s.Player.StandInAhead = (next, _) => ++asked == 1 ? Task.FromException<Track?>(ProviderException.Network("lost")) : Task.FromResult<Track?>(Copy(next));
        List<Track> songs = [MakeTracks(1)[0], MakeTracks(2, provider: ProviderId.SoundCloud)[1]];
        s.Player.Play(songs);
        await s.Playing(songs[0]);
        Assert.True(await WaitUntil(() => asked == 1));
        await Settle();
        online = false;
        s.Player.ConnectionChanged();
        online = true;
        s.Player.ConnectionChanged();
        await s.Prepared("youtubeMusic:yt-t1");
        Assert.Equal(2, asked);
    });

    /// <summary>Nobody could be asked for a copy, and before the minute is over the listener chose one: that one isn't looked
    /// for.</summary>
    [Fact]
    public void AChosenCopyEndsTheWait() => OnMain(async () =>
    {
        var s = new Setup();
        s.Player.Substitute = (track, _) =>
        {
            s.Asked.Add(track.Id);
            return Task.FromException<Track?>(ProviderException.Network("lost"));
        };
        var songs = await s.PlayAsync(3, broken: 1);
        await s.Prepared(null);
        await Settle();
        s.Player.ChooseCopy(Copy(songs[1], "chosen-"), songs[1]);
        s.Scheduler.Advance(61);
        await Settle();
        Assert.Equal([songs[1].Id], s.Asked);
        Assert.Equal("youtubeMusic:chosen-t1", s.Engine.LastPrepared.Id);
    });

    // MARK: What is ready is what comes

    /// <summary>The mark runs out while the song before still plays: the one after it stands ready, so that one plays.</summary>
    [Fact]
    public void AMarkThatRunsOutDoesntChangeWhatComes() => OnMain(async () =>
    {
        var s = new Setup();
        var songs = await s.PlayAsync(3, broken: 1);
        await s.Prepared(songs[2].Id);
        s.Scheduler.Advance(31 * 60);
        s.Engine.Finish();
        await s.Playing(songs[2]);
        Assert.DoesNotContain(songs[1].Id, s.Engine.Loads.Select(l => l.TrackId));
    });

    /// <summary>The queue is over and its first song can't play: Play starts at the first one that does.</summary>
    [Fact]
    public void StartingOverGoesPastTheFirstSongThatCantPlay() => OnMain(async () =>
    {
        var s = new Setup();
        s.Player.RepeatMode = RepeatMode.All;
        var songs = MakeTracks(3, provider: ProviderId.SoundCloud);
        s.Break(songs[0]);
        s.Player.PlayUpTo(songs, 2);
        await s.Playing(songs[2]);
        await s.Prepared(songs[1].Id);
        s.Player.RepeatMode = RepeatMode.Off;
        s.Engine.Finish();
        Assert.Equal(PlaybackState.Ended, s.Player.State);
        s.Player.Resume();
        await s.Playing(songs[1]);
        Assert.DoesNotContain(songs[0].Id, s.Engine.Loads.Select(l => l.TrackId));
    });

    // MARK: One question

    /// <summary>Its copy is still being looked for when its turn comes: that search is waited for, the other service isn't asked
    /// a second time.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ASongSetToPlayElsewhereIsLookedForOnce(bool found) => OnMain(async () =>
    {
        var s = new Setup();
        var search = new TaskCompletionSource<Track?>();
        var ahead = 0;
        s.Player.PlaysElsewhere = track => track.Provider == ProviderId.SoundCloud;
        s.Player.PlaysItself = _ => false;
        s.Player.StandInAhead = (_, _) =>
        {
            ahead++;
            return search.Task;
        };
        List<Track> songs = [MakeTracks(1)[0], MakeTracks(2, provider: ProviderId.SoundCloud)[1], MakeTracks(3)[2]];
        s.Player.Play(songs);
        await s.Playing(songs[0]);
        Assert.True(await WaitUntil(() => ahead == 1));
        s.Engine.Finish();
        Assert.True(await WaitUntil(() => s.Player.CurrentIndex == 1 && s.Player.State == PlaybackState.Loading));
        await Settle();
        Assert.Empty(s.Asked);
        search.SetResult(found ? Copy(songs[1]) : null);
        Assert.True(await WaitUntil(() => s.Player.State == PlaybackState.Playing));
        Assert.Equal(found ? "youtubeMusic:yt-t1" : songs[2].Id, s.Player.Current?.Id);
        Assert.Equal((1, 0), (ahead, s.Asked.Count));
        Assert.Equal(found ? 0 : 1, s.Failed.Count + s.Ahead.Count);
    });

    // MARK: One notice

    /// <summary>With Repeat All a song that can't play is told of once, not in every round, also when it was left for its turn.
    /// Asked for by the listener it is told of again.</summary>
    [Fact]
    public void EveryRoundSkipsItWithoutAnotherWord() => OnMain(async () =>
    {
        var s = new Setup();
        s.Player.RepeatMode = RepeatMode.All;
        var songs = await s.PlayAsync(6, 1, 2, 3, 4);
        Assert.True(await WaitUntil(() => s.Ahead.Count == 3));
        for (var round = 0; round < 3; round++)
        {
            s.Engine.Finish();
            await s.Playing(songs[5]);
            await Settle();
            s.Engine.Finish();
            await s.Playing(songs[0]);
            await Settle();
        }
        Assert.Equal(4, s.Ahead.Count + s.Failed.Count);
        s.Player.Jump(s.Uid(4));
        await s.Playing(songs[5]);
        Assert.Equal(5, s.Ahead.Count + s.Failed.Count);
    });

    /// <summary>Copies saved by an older version: an 8D edit gives its place back, the listener's own choice and the right
    /// ones stay.</summary>
    [Fact]
    public void SavedQueuesLoseWrongCopies() => OnMain(async () =>
    {
        static Track Saved(string id, string own, string? title) => new()
        {
            ProviderID = id, Provider = ProviderId.YouTubeMusic, Title = "Made Up Song", Artists = [new ArtistRef(null, "Some Artist")], Duration = 200,
            Extra = title is null ? new Dictionary<string, string> { ["substituteFor"] = own, ["substituteFrom"] = "spotify" }
                : new Dictionary<string, string> { ["substituteFor"] = own, ["substituteFrom"] = "spotify", ["substituteTitle"] = title },
        };
        var song = new Track { ProviderID = "s1", Provider = ProviderId.Spotify, Title = "Made Up Song", Artists = [new ArtistRef(null, "Some Artist")], Duration = 201 };
        List<QueueEntry> queue =
        [
            new() { Track = Saved("wrong", "spotify:s1", "Made Up Song (8D Audio)"), PlaysFor = song },
            new() { Track = Saved("older", "spotify:s2", "Made Up Song (8D Audio)") },
            new() { Track = Saved("chosen", "spotify:s3", "Made Up Song (8D Audio)") },
            new() { Track = Saved("right", "spotify:s1", "Made Up Song"), PlaysFor = song },
            new() { Track = Saved("untold", "spotify:s5", null) },
        ];
        var store = new QueueStore(Path.Combine(Path.GetTempPath(), "songless-tests", Guid.NewGuid().ToString("N"), "queue.json"));
        store.Save(new PlayerSnapshot { Queue = queue, CurrentIndex = 0 }, 1);
        var player = new PlayerController(new ManualScheduler()) { ChosenCopy = id => id == "spotify:s3" ? queue[2].Track : null };
        Assert.True(await new QueuePersistence(player, store).RestoreAsync());
        Assert.Equal(["spotify:s1", "spotify:s2", "youtubeMusic:chosen", "youtubeMusic:right", "youtubeMusic:untold"], player.Queue.Select(e => e.Track.Id));
        Assert.Equal(queue.Select(e => e.Uid), player.Queue.Select(e => e.Uid));
        // Whoever uploaded the edit isn't the song's artist.
        Assert.Equal(("Made Up Song", 0), (player.Queue[1].Track.Title, player.Queue[1].Track.Artists.Count));
        Assert.Equal([null, null, null, song.Id, null], player.Queue.Select(e => e.PlaysFor?.Id));
    });

    /// <summary>A queue saved before entries kept the song they play for: the song that gets its place back from an 8D edit
    /// still finds its own recording, else it is passed over in every round.</summary>
    [Fact]
    public void ASongThatGotItsPlaceBackFindsItsCopy()
    {
        var saved = new Track
        {
            ProviderID = "wrong", Provider = ProviderId.YouTubeMusic, Title = "Made Up Song", Artists = [new ArtistRef(null, "Some Uploader")], Duration = 204,
            Extra = new Dictionary<string, string> { ["substituteFor"] = "spotify:s2", ["substituteFrom"] = "spotify", ["substituteTitle"] = "Some Artist - Made Up Song (8D Audio)" },
        };
        var player = new PlayerController(new ManualScheduler());
        var song = Assert.Single(player.WithoutWrongCopies([new QueueEntry { Track = saved }])).Track;
        Assert.Equal("spotify:s2", song.Id);
        var original = new Track
        {
            ProviderID = "right", Provider = ProviderId.YouTubeMusic, Title = "Made Up Song", Artists = [new ArtistRef(null, "Some Artist")], Duration = 201,
            Extra = new Dictionary<string, string> { ["kind"] = "song" },
        };
        Assert.Equal(original, StandInRules.Best([original], song with { Artists = [new ArtistRef(null, "Some Artist")] })); // the hit itself is fine
        Assert.Equal(original, StandInRules.Best([original], song));
    }

    [Fact]
    public void ADownloadOfAnotherVersionIsntPlayed()
    {
        var folder = Directory.CreateTempSubdirectory("songless-downloads-").FullName;
        try
        {
            static Track Song(string id, string title = "Made Up Song", ProviderId provider = ProviderId.Spotify, params (string, string)[] extra) => new()
            {
                ProviderID = id, Provider = provider, Title = title, Artists = [new ArtistRef(null, "Some Artist")], Duration = 200, Extra = extra.ToDictionary(e => e.Item1, e => e.Item2),
            };
            DownloadedSong Saved(string id, Track source)
            {
                File.WriteAllText(Path.Combine(folder, id + ".m4a"), "x");
                return new DownloadedSong { Track = Song(id), Source = source, File = id + ".m4a", Bytes = 1 };
            }
            var right = Saved("right", Song("a", provider: ProviderId.YouTubeMusic));
            var wrong = Saved("wrong", Song("b", "Made Up Song (8D Audio)", ProviderId.YouTubeMusic));
            var marked = Saved("marked", Song("c", provider: ProviderId.YouTubeMusic, extra: ("substituteTitle", "Made Up Song (Slowed)")));
            var chosen = Saved("chosen", Song("d", "Made Up Song (8D Audio)", ProviderId.YouTubeMusic));
            File.WriteAllText(Path.Combine(folder, DownloadStore.IndexFileName), DownloadStore.Encode([right, wrong, marked, chosen]));

            var store = new DownloadStore(folder, chosen: id => id == "spotify:chosen" ? chosen.Source : null);
            Assert.Equal([true, false, false, true], new[] { right, wrong, marked, chosen }.Select(d => store.IsDownloaded(d.Track)));
            Assert.Equal([false, true, true, false], new[] { right, wrong, marked, chosen }.Select(d => store.HoldsAnotherVersion(d.Id)));
            Assert.Null(store.PlayableFile(wrong.Track));
            // Not deleted: the row says so, and downloading it again clears it.
            Assert.Equal(4, store.Count);
            Assert.True(File.Exists(store.PathOf(wrong)));
            store.Save(wrong with { Source = Song("e", provider: ProviderId.YouTubeMusic) });
            Assert.True(store.IsDownloaded(wrong.Track));
            Assert.NotNull(store.PlayableFile(wrong.Track));

            // Now Playing says which version a download plays.
            Assert.Equal("8D", StandIns.VersionLabel(chosen.PlayableTrack, chosen.Track));
            Assert.Equal("Slowed", StandIns.VersionLabel(marked.PlayableTrack, marked.Track));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    public static TheoryData<Exception?, bool> Failures => new()
    {
        { null, false }, { ProviderException.Network("x"), false }, { new HttpRequestException("x"), false }, { ProviderException.Unplayable(YouTubeBotCheck.QuietMessage), false },
        { ProviderException.NotSignedIn(), false }, { new InvalidOperationException("x"), false },
        { ProviderException.Unplayable("x"), true }, { new AggregateException(ProviderException.Unplayable("x")), true },
        { new Providers.SoundCloud.SoundCloudUnavailable(Providers.SoundCloud.SoundCloudUnavailableReason.Protected), true },
    };

    [Theory]
    [MemberData(nameof(Failures), DisableDiscoveryEnumeration = true)]
    public void WhatIsFinal(Exception? error, bool final) => Assert.Equal(final, LoadFailures.IsFinal(error));

    [Fact]
    public void EveryKindIsFinalOrNot()
    {
        ProviderException[] all = [ProviderException.NotSignedIn(), ProviderException.NotSupported("x"), ProviderException.NotFound(), ProviderException.RateLimited(),
            ProviderException.Unplayable("x"), ProviderException.Network("x"), ProviderException.Decoding("x"), ProviderException.Server(500, "x")];
        Assert.Equal(Enum.GetValues<ProviderErrorKind>().Length, all.DistinctBy(e => e.Kind).Count());
        Assert.Equal([ProviderErrorKind.NotSupported, ProviderErrorKind.NotFound, ProviderErrorKind.Unplayable], all.Where(LoadFailures.IsFinal).Select(e => e.Kind));
    }
}
