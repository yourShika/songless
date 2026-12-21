namespace OpenMusic.Core.Tests;

// The same cases as Tests/OpenMusicCoreTests/PlayerAdjustmentTests.swift.

/// <summary>An engine that plays songs at their own tempo, from their own start to their own end.</summary>
internal sealed class AdjustingFakeEngine : FakeEngine, ISongAdjustingEngine
{
    public Func<Track, SongAdjustment>? Adjustment { get; set; }
    public bool CanFollowPitch { get; set; } = true;
    public bool KeepsNextReady { get; set; }
    public int Changes { get; private set; }
    /// <summary>The next song is open and can start at once.</summary>
    public bool CanBlend { get; set; }
    public List<string> Blends { get; } = [];

    public void AdjustmentsChanged() => Changes++;

    public bool BlendInto(Track next, double seconds)
    {
        if (!CanBlend) return false;
        Blends.Add(next.Id);
        return true;
    }

    public SongAdjustment Of(string title) => Adjustment!(T.MakeTracks(10).First(t => t.Title == title));
}

public class PlayerAdjustmentTests
{
    private static (PlayerController Player, AdjustingFakeEngine Engine, ManualScheduler Clock) Make()
    {
        var clock = new ManualScheduler();
        var player = new PlayerController(clock) { Autoplay = false };
        var engine = new AdjustingFakeEngine();
        player.Register(new FakeProvider(engine: engine));
        return (player, engine, clock);
    }

    /// <summary>A player whose engine drives another app: no tempo, and starts and ends are the controller's to keep.</summary>
    private static (PlayerController Player, FakeEngine Engine, ManualScheduler Clock) MakePlain()
    {
        var clock = new ManualScheduler();
        var player = new PlayerController(clock) { Autoplay = false };
        var provider = new FakeProvider(ProviderId.Spotify);
        player.Register(provider);
        return (player, provider.Engine, clock);
    }

    /// <summary>The song plays on to <paramref name="until"/>, and as much time goes by.</summary>
    private static void Listen(FakeEngine engine, ManualScheduler clock, double until)
    {
        var now = engine.CurrentTime;
        while (now < until)
        {
            var step = Math.Min(1, until - now);
            clock.Advance(step);
            engine.Tick(now += step);
        }
    }

    /// <summary>Between two ticks the clock says where the song is: a line clicked as the one sung now has to fit.</summary>
    [Fact]
    public void TheExactTimeGoesOnBetweenTicks() => T.OnMain(async () =>
    {
        var (player, engine, clock) = MakePlain();
        player.Play(Spotify(2));
        await player.SettleAsync();
        engine.Emit(new PlaybackEvent.StateChanged(PlaybackState.Playing));
        engine.Tick(10);
        clock.Advance(0.4);
        Assert.Equal(10, player.CurrentTime);
        Assert.Equal(10.4, player.ExactTime, 3);
        // No tick for long: the sound may have stopped.
        clock.Advance(5);
        Assert.Equal(11, player.ExactTime, 3);
        player.Seek(30);
        Assert.Equal(30, player.ExactTime, 3);
        engine.Emit(new PlaybackEvent.StateChanged(PlaybackState.Paused));
        clock.Advance(0.5);
        Assert.Equal(30, player.ExactTime, 3);
    });

    private static List<Track> Spotify(int count) => T.MakeTracks(count, provider: ProviderId.Spotify);

    [Fact]
    public void NothingIsAdjustedUntilSomeoneAsks() => T.OnMain(async () =>
    {
        var (player, engine, _) = Make();
        player.Play(T.MakeTracks(3));
        await player.SettleAsync();
        Assert.Same(SongAdjustment.None, engine.Adjustment!(player.Current!));
        Assert.Equal(SongTempo.Normal, player.Tempo);
        Assert.True(player.CurrentTrim.IsEmpty);
        Assert.False(engine.KeepsNextReady);
        engine.CanBlend = true;
        player.Next();
        await player.SettleAsync();
        Assert.Empty(engine.Blends);
        engine.Tick(10);
        player.Previous();
        Assert.Equal(0, engine.Seeks[^1]);
    });

    [Fact]
    public void ATempoHoldsForNowOrIsRememberedForOneSong() => T.OnMain(async () =>
    {
        var (player, engine, _) = Make();
        var saved = new List<SongRecords<SongTempo>>();
        player.OnTemposChanged = saved.Add;
        player.Play(T.MakeTracks(3));
        await player.SettleAsync();
        player.SetTempo(new SongTempo(0.8, keepPitch: false));
        Assert.Equal(0.8, player.Rate);
        Assert.Equal(0.8, engine.Of("T 1").Tempo.Rate);
        Assert.Empty(saved);

        // For this song alone: the others are back at their own.
        player.RememberTempo(true);
        Assert.True(player.RemembersTempo);
        Assert.Equal(new SongTempo(0.8, keepPitch: false), engine.Of("T 0").Tempo);
        Assert.Equal(1, engine.Of("T 1").Tempo.Rate);
        Assert.Equal(new SongTempo(0.8, keepPitch: false), saved[^1]["youtubeMusic:t0"]);
        player.SetTempo(new SongTempo(0.7));
        Assert.Equal(new SongTempo(0.7), saved[^1]["youtubeMusic:t0"]);

        player.Next();
        await player.SettleAsync();
        Assert.Equal(1, player.Rate);
        Assert.False(player.RemembersTempo);
        player.Previous();
        await player.SettleAsync();
        Assert.Equal(0.7, player.Rate);

        // Not remembered any more, it goes on as it is; one tap and everything is at 1x.
        player.RememberTempo(false);
        Assert.Equal(0.7, player.Rate);
        Assert.Equal(0.7, engine.Of("T 1").Tempo.Rate);
        player.RememberTempo(true);
        player.ResetTempo();
        Assert.Equal(1, player.Rate);
        Assert.Null(saved[^1]["youtubeMusic:t0"]);
        Assert.Contains("youtubeMusic:t0", saved[^1].Removed);
        Assert.True(engine.Changes > 0);
    });

    [Fact]
    public void ASongFromAnotherServiceKeepsItsOwnSettings() => T.OnMain(async () =>
    {
        var (player, engine, _) = Make();
        player.Play(T.MakeTracks(1));
        await player.SettleAsync();
        player.SetTempo(new SongTempo(1.5));
        player.RememberTempo(true);
        var stand = T.MakeTracks(1, "other")[0] with { Extra = new Dictionary<string, string> { ["substituteFor"] = "youtubeMusic:t0" } };
        Assert.Equal(1.5, engine.Adjustment!(stand).Tempo.Rate);
    });

    [Fact]
    public void ListeningTimeIsTheListenersNotTheSongs() => T.OnMain(async () =>
    {
        var (player, engine, _) = Make();
        var played = 0;
        player.OnTrackPlayed = _ => played++;
        player.Play(T.MakeTracks(2));
        await player.SettleAsync();
        player.SetTempo(new SongTempo(2));
        // Half a second of listening moves the song a whole one.
        engine.PlayUntil(59);
        Assert.Equal(0, played);
        engine.PlayUntil(61);
        Assert.Equal(1, played);
    });

    /// <summary>After a Flow transition the engine may play the song a little off its own tempo (a bend it keeps): the
    /// position moves as it is heard, and whoever carries it on by the clock (the hub's state, the Canvas video) is told
    /// when that changes, while the tempo set for the song stays what the listener chose (merge of audit 2026-12-20).</summary>
    [Fact]
    public void ABendIsHowFastThePositionMoves() => T.OnMain(async () =>
    {
        var (player, engine, clock) = Make();
        var told = 0;
        player.PropertyChanged += (_, e) => told += e.PropertyName == nameof(PlayerController.HeardRate) ? 1 : 0;
        player.Play(T.MakeTracks(2));
        await player.SettleAsync();
        engine.Tick(10);
        Assert.Equal(1, player.HeardRate);
        Assert.Equal(0, told);
        engine.HeardRate = 0.9917;
        engine.Tick(11);
        Assert.Equal(0.9917, player.HeardRate);
        Assert.Equal(1, player.Rate);
        Assert.Equal(SongTempo.Normal, player.Tempo);
        Assert.Equal(1, told);
        clock.Advance(0.5);
        Assert.Equal(11 + 0.5 * 0.9917, player.ExactTime, 6);
        // Ticks at the same rate say nothing new.
        engine.Tick(12);
        engine.Tick(13);
        Assert.Equal(1, told);
        // A pause gives the bend up: the next event says so.
        engine.HeardRate = null;
        engine.Pause();
        Assert.Equal(1, player.HeardRate);
        Assert.Equal(2, told);
        // A tempo set for the song is how fast it moves, when nothing bends it.
        player.SetTempo(new SongTempo(0.8));
        Assert.Equal(0.8, player.HeardRate);
        Assert.Equal(3, told);
    });

    /// <summary>The listening counted for a bent song is the time it was heard (<see cref="ListeningTimeIsTheListenersNotTheSongs"/>).</summary>
    [Fact]
    public void ABentSongCountsTheTimeItWasHeard() => T.OnMain(async () =>
    {
        var (player, engine, _) = Make();
        var played = 0;
        player.OnTrackPlayed = _ => played++;
        player.Play(T.MakeTracks(2));
        await player.SettleAsync();
        engine.HeardRate = 2;
        engine.Tick(0);
        engine.PlayUntil(59);
        Assert.Equal(0, played);
        engine.PlayUntil(61);
        Assert.Equal(1, played);
    });

    [Fact]
    public void AShortPieceCountsFromHalfOfIt() => T.OnMain(async () =>
    {
        var (player, engine, _) = Make();
        var played = 0;
        player.OnTrackPlayed = _ => played++;
        player.SetSongRecords(null, Trims(new SongTrim(100_000, 120_000)));
        player.Play(T.MakeTracks(2));
        await player.SettleAsync();
        engine.Tick(100);
        engine.PlayUntil(109);
        Assert.Equal(0, played);
        engine.PlayUntil(111);
        Assert.Equal(1, played);
    });

    private static SongRecords<SongTrim> Trims(SongTrim trim, string id = "youtubeMusic:t0")
    {
        var trims = new SongRecords<SongTrim>();
        trims.Set(id, trim, 1);
        return trims;
    }

    [Fact]
    public void StartAndEndAreSetWhereTheSongIs() => T.OnMain(async () =>
    {
        var (player, engine, _) = Make();
        SongRecords<SongTrim>? saved = null;
        player.OnTrimsChanged = t => saved = t;
        player.Play(T.MakeTracks(3));
        await player.SettleAsync();
        Assert.Equal(0, engine.LastLoad!.StartAt);
        engine.Tick(12.5);
        player.StartHere();
        engine.Tick(150);
        player.EndHere();
        Assert.Equal(new SongTrim(12_500, 150_000), player.CurrentTrim);
        Assert.Equal(new SongTrim(12_500, 150_000), saved!["youtubeMusic:t0"]);
        Assert.Equal(new SongTrim(12_500, 150_000), engine.Of("T 0").Trim);
        // Nothing jumped, and the song goes on.
        Assert.Empty(engine.Seeks);
        Assert.Equal(0, player.CurrentIndex);

        // Back to the start means its own.
        player.Previous();
        Assert.Equal(12.5, engine.Seeks[^1]);
        // Or at the second the menu opened on.
        player.StartHere(20);
        player.EndHere(100);
        Assert.Equal(new SongTrim(20_000, 100_000), player.CurrentTrim);
        player.SetTrim(player.Current!, SongTrim.None);
        Assert.True(player.CurrentTrim.IsEmpty);
        Assert.Contains("youtubeMusic:t0", saved!.Removed);
        Assert.Same(SongAdjustment.None, engine.Of("T 0"));
    });

    [Fact]
    public void AnEngineThatOnlyPlaysWholeSongsIsStartedAndEndedByThePlayer() => T.OnMain(async () =>
    {
        var (player, engine, clock) = MakePlain();
        player.SetSongRecords(null, Trims(new SongTrim(30_000, 60_000), "spotify:t0"));
        player.Play(Spotify(3));
        await player.SettleAsync();
        Assert.Equal(new FakeEngine.LoadCall("spotify:t0", 30, true), engine.LastLoad);
        Assert.False(player.CanSetTempo);
        player.SetTempo(new SongTempo(0.5));
        Assert.Equal(1, player.Rate);
        engine.Tick(30);
        engine.PlayUntil(59);
        Assert.Equal(0, player.CurrentIndex);
        engine.PlayUntil(60);
        await player.SettleAsync();
        Assert.Equal(1, player.CurrentIndex);
        Assert.Equal(new FakeEngine.LoadCall("spotify:t1", 0, true), engine.LastLoad);

        // Where the listener goes past the end on purpose, the song plays on.
        player.Previous();
        await player.SettleAsync();
        player.Seek(100);
        engine.PlayUntil(120);
        Assert.Equal(0, player.CurrentIndex);
        // And over again from its start.
        player.RepeatMode = RepeatMode.One;
        player.Seek(40);
        Listen(engine, clock, 60);
        Assert.Equal(0, player.CurrentIndex);
        Assert.Equal(30, engine.Seeks[^1]);
        Listen(engine, clock, 60);
        Assert.Equal(30, engine.Seeks[^1]);
        Assert.Equal(2, engine.Seeks.Count(s => s == 30));
    });

    [Fact]
    public void AnOldPlaceToldAfterAJumpDoesNotEndTheSong() => T.OnMain(async () =>
    {
        var (player, engine, clock) = MakePlain();
        player.SetSongRecords(null, Trims(new SongTrim(30_000, 60_000), "spotify:t0"));
        player.Play(Spotify(3));
        await player.SettleAsync();
        // Past the end on purpose, and back: Spotify still tells the old place, also after the new one was told once.
        player.Seek(100);
        Listen(engine, clock, 105);
        player.Seek(40);
        engine.Tick(105.5);
        engine.Tick(40.2);
        clock.Advance(3);
        engine.Tick(108);
        Assert.Equal(0, player.CurrentIndex);
        engine.Tick(44);
        // The end counts as ever.
        Listen(engine, clock, 60);
        await player.SettleAsync();
        Assert.Equal(1, player.CurrentIndex);

        // Repeat One: over once, not again for each old place told.
        player.Previous();
        await player.SettleAsync();
        player.RepeatMode = RepeatMode.One;
        engine.Tick(30);
        Listen(engine, clock, 60);
        var again = engine.Seeks.Count;
        engine.Tick(60.5);
        clock.Advance(1);
        engine.Tick(61.5);
        Assert.Equal(again, engine.Seeks.Count);
        // A jump that never arrived: the song is over after all.
        clock.Advance(10);
        engine.Tick(71.5);
        Assert.Equal(again + 1, engine.Seeks.Count);
    });

    [Fact]
    public void AnEngineThatAnswersAJumpAtOncePlaysOnPastTheEnd() => T.OnMain(async () =>
    {
        var clock = new ManualScheduler();
        var player = new PlayerController(clock) { Autoplay = false };
        var engine = new AnsweringFakeEngine();
        player.Register(new FakeProvider(ProviderId.Spotify, engine));
        player.SetSongRecords(null, Trims(new SongTrim(null, 60_000), "spotify:t0"));
        player.Play(Spotify(3));
        await player.SettleAsync();
        player.Seek(100);
        await player.SettleAsync();
        Assert.Equal(0, player.CurrentIndex);
        Assert.Equal(100, player.CurrentTime);
    });

    /// <summary>Tells the new place while it is asked to go there, as Spotify's engine on the iPhone.</summary>
    private sealed class AnsweringFakeEngine : FakeEngine
    {
        public override void Seek(double seconds)
        {
            base.Seek(seconds);
            Tick(seconds);
        }
    }

    [Fact]
    public void StartHereAndEndHereSayWhereItReallyIs() => T.OnMain(async () =>
    {
        var (player, engine, _) = Make();
        player.Play(T.MakeTracks(3));
        await player.SettleAsync();
        Assert.Null(player.StartHere());
        engine.Tick(2);
        Assert.Equal(5, player.EndHere());
        Assert.Null(player.EndHere());
        engine.Tick(199);
        Assert.Equal(195, player.StartHere());
        Assert.Equal(new SongTrim(195_000), player.CurrentTrim);
        // Back at the song's own start and end.
        Assert.Equal(0, player.StartHere(0));
        player.EndHere(100);
        Assert.Equal(200, player.EndHere(200));
        Assert.True(player.CurrentTrim.IsEmpty);
    });

    [Fact]
    public void ASongResumedInTheMiddleStaysThere() => T.OnMain(async () =>
    {
        var (player, engine, _) = MakePlain();
        player.SetSongRecords(null, Trims(new SongTrim(30_000), "spotify:t0"));
        player.Restore(new PlayerSnapshot { Queue = [new QueueEntry(Spotify(1)[0])], CurrentIndex = 0, Position = 90 });
        player.Resume();
        await player.SettleAsync();
        Assert.Equal(90, engine.LastLoad!.StartAt);
    });

    [Fact]
    public void ASoftNextBlendsOnlyWhenTheNextSongIsReady() => T.OnMain(async () =>
    {
        var (player, engine, _) = Make();
        player.SoftNext = true;
        Assert.True(engine.KeepsNextReady);
        player.Play(T.MakeTracks(6));
        await player.SettleAsync();
        player.Next();
        await player.SettleAsync();
        Assert.Empty(engine.Blends);
        Assert.Equal(1, player.CurrentIndex);

        engine.CanBlend = true;
        player.Next();
        Assert.Equal(["youtubeMusic:t2"], engine.Blends);
        // The song is loaded as ever (the engine takes over what already plays), and a second Next right away cuts.
        player.Next();
        await player.SettleAsync();
        Assert.Equal(3, player.CurrentIndex);
        Assert.Single(engine.Blends);
        Assert.Equal(new FakeEngine.LoadCall("youtubeMusic:t3", 0, true), engine.LastLoad);

        // Paused: the next song waits, as ever. Going back never blends.
        player.Pause();
        player.Next();
        player.Resume();
        await player.SettleAsync();
        player.Previous();
        await player.SettleAsync();
        Assert.Single(engine.Blends);
        player.SoftNext = false;
        Assert.False(engine.KeepsNextReady);
    });

    [Fact]
    public void AFileOfTemposAndTrimsComesBack()
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var store = SongRecordStore.Trims(Path.Combine(folder, "trim.json"));
            Assert.Empty(store.Load().Records);
            store.Save(Trims(new SongTrim(5, 9000)));
            store.Flush();
            Assert.Equal(new SongTrim(5, 9000), SongRecordStore.Trims(Path.Combine(folder, "trim.json")).Load()["youtubeMusic:t0"]);
            File.WriteAllText(Path.Combine(folder, "speed.json"), "nonsense");
            var tempos = SongRecordStore.Tempos(Path.Combine(folder, "speed.json"));
            Assert.Empty(tempos.Load().Records);
            Assert.NotNull(tempos.Problem);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}
