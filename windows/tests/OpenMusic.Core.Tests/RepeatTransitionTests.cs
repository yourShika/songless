using static OpenMusic.Core.Tests.T;

namespace OpenMusic.Core.Tests;

/// <summary>Repeat One with a crossfade or Flow: the song goes into its own start the way it goes into a next song, and the
/// player stays on its entry (<see cref="RepeatTransition"/>). Without a transition it starts over with a seek, as ever.</summary>
public class RepeatTransitionTests
{
    private static (PlayerController Player, FakeMixingEngine Engine, ManualScheduler Clock) Make()
    {
        var clock = new ManualScheduler();
        var player = new PlayerController(clock) { Autoplay = false };
        var engine = new FakeMixingEngine { PreparesItself = true };
        player.Register(new FakeProvider(engine: engine));
        return (player, engine, clock);
    }

    [Fact]
    public void RepeatOneHandsTheEngineTheSongItself() => OnMain(async () =>
    {
        var (player, engine, _) = Make();
        var tracks = MakeTracks(3);
        player.Play(tracks);
        await player.SettleAsync();
        Assert.Equal((true, tracks[1].Id), engine.LastPrepared);
        Assert.False(engine.LastPreparedRepeats);
        player.RepeatMode = RepeatMode.One;
        Assert.Equal((true, tracks[0].Id), engine.LastPrepared);
        Assert.True(engine.LastPreparedRepeats);
        // Turned off and on while the song plays: the transition goes into the next song again, then into itself.
        player.RepeatMode = RepeatMode.Off;
        Assert.Equal((true, tracks[1].Id), engine.LastPrepared);
        Assert.False(engine.LastPreparedRepeats);
        player.RepeatMode = RepeatMode.One;
        Assert.Equal((true, tracks[0].Id), engine.LastPrepared);
        Assert.True(engine.LastPreparedRepeats);
        player.RepeatMode = RepeatMode.All;
        Assert.Equal((true, tracks[1].Id), engine.LastPrepared);
        Assert.False(engine.LastPreparedRepeats);
    });

    [Fact]
    public void TheSameSongQueuedTwiceIsANextSongLikeAnyOther() => OnMain(async () =>
    {
        // [A, A]: without Repeat One the second A is the next entry (gapless as ever, no "repeat"); with it, the song itself.
        var (player, engine, _) = Make();
        var song = MakeTracks(1)[0];
        player.Play([song, song, MakeTracks(2)[1]]);
        await player.SettleAsync();
        Assert.Equal((true, song.Id), engine.LastPrepared);
        Assert.False(engine.LastPreparedRepeats);
        player.RepeatMode = RepeatMode.All;
        Assert.Equal((true, song.Id), engine.LastPrepared);
        Assert.False(engine.LastPreparedRepeats);
        player.RepeatMode = RepeatMode.One;
        Assert.Equal((true, song.Id), engine.LastPrepared);
        Assert.True(engine.LastPreparedRepeats);
        player.RepeatMode = RepeatMode.Off;
        Assert.Equal((true, song.Id), engine.LastPrepared);
        Assert.False(engine.LastPreparedRepeats);
    });

    [Fact]
    public void AHandoffIntoTheSameSongQueuedTwiceMovesOn() => OnMain(async () =>
    {
        // Repeat off, [A, A]: the engine handed the second entry over without a gap; the player moves to it and adopts it.
        var (player, engine, _) = Make();
        var song = MakeTracks(1)[0];
        player.Play([song, song]);
        await player.SettleAsync();
        var first = player.CurrentEntry!.Uid;
        engine.PlayUntil(200);
        engine.HandOff();
        await player.SettleAsync();
        Assert.Equal(1, player.CurrentIndex);
        Assert.NotEqual(first, player.CurrentEntry!.Uid);
        Assert.Equal([song.Id], engine.Adopted);
        Assert.Single(engine.Loads);
        Assert.Empty(engine.Seeks);
    });

    [Fact]
    public void AnEngineWithoutTransitionsGetsNothing() => OnMain(async () =>
    {
        var (player, engine, _) = Make();
        engine.PreparesItself = false;
        player.Play(MakeTracks(3));
        await player.SettleAsync();
        player.RepeatMode = RepeatMode.One;
        Assert.Equal((true, (string?)null), engine.LastPrepared);
    });

    [Fact]
    public void TheSleepTimerAtTheSongsEndPreparesNothing() => OnMain(async () =>
    {
        var (player, engine, _) = Make();
        player.Play(MakeTracks(3));
        await player.SettleAsync();
        player.RepeatMode = RepeatMode.One;
        player.SetSleepTimerEndOfTrack();
        Assert.Equal((true, (string?)null), engine.LastPrepared);
    });

    [Fact]
    public void ListeningSyncPreparesNothingForItself() => OnMain(async () =>
    {
        // In sync the group starts Repeat One's song again; once it's over, the song goes into itself again.
        var (player, engine, _) = Make();
        var tracks = MakeTracks(3);
        player.Play(tracks);
        await player.SettleAsync();
        player.RepeatMode = RepeatMode.One;
        Assert.Equal((true, tracks[0].Id), engine.LastPrepared);
        player.StartSync(new QuietGate());
        Assert.Equal((true, (string?)null), engine.LastPrepared);
        player.EndSync(pause: false);
        Assert.Equal((true, tracks[0].Id), engine.LastPrepared);
    });

    /// <summary>A listening session that only watches.</summary>
    private sealed class QuietGate : ISyncGate
    {
        public bool Extends => true;
        public bool IsPrivate => false;
        public void Starts(int index, double position, bool plays, bool atEnd) { }
        public void Loaded() { }
        public void Failed(Exception? error) { }
        public void Resumes() { }
        public void Paused() { }
        public void Seeks(double position) { }
        public void QueueEnded(bool stops) { }
        public void Stopped() { }
    }

    [Fact]
    public void AHandoffIntoItselfStaysOnTheEntryAndAdoptsTheCopy() => OnMain(async () =>
    {
        var (player, engine, clock) = Make();
        var reports = 0;
        player.OnTrackPlayed = _ => reports++;
        var tracks = MakeTracks(3);
        player.Play(tracks);
        await player.SettleAsync();
        var uid = player.CurrentEntry!.Uid;
        var queue = player.Queue.Select(e => e.Uid).ToList();
        player.RepeatMode = RepeatMode.One;
        engine.PlayUntil(190);
        Assert.Equal(1, reports);
        clock.Advance(190);
        // Flow brings the copy in on its beat, a little way into the song.
        engine.HandOff(at: 1.5);
        await player.SettleAsync();
        Assert.Equal(0, player.CurrentIndex);
        Assert.Equal(uid, player.CurrentEntry!.Uid);
        Assert.Equal(queue, player.Queue.Select(e => e.Uid));
        Assert.Equal(RepeatMode.One, player.RepeatMode);
        // No reload, no seek: the copy that plays is adopted.
        Assert.Single(engine.Loads);
        Assert.Empty(engine.Seeks);
        Assert.Equal([tracks[0].Id], engine.Adopted);
        Assert.Null(engine.HandedOffTrackId);
        Assert.Equal(1.5, player.CurrentTime);
        Assert.Equal(PlaybackState.Playing, player.State);
        // Ready for its next end.
        Assert.Equal((true, tracks[0].Id), engine.LastPrepared);
        // A new play: counted again once heard long enough.
        engine.PlayUntil(20);
        Assert.Equal(1, reports);
        engine.PlayUntil(35);
        Assert.Equal(2, reports);
        Assert.Single(player.RecentlyPlayed);
    });

    [Fact]
    public void WithoutATransitionTheSongStartsOverWithASeek() => OnMain(async () =>
    {
        // Transitions off: the engine was handed the song, but nothing came in, and it reports the end as ever.
        var (player, engine, _) = Make();
        var tracks = MakeTracks(3);
        player.Play(tracks);
        await player.SettleAsync();
        player.RepeatMode = RepeatMode.One;
        engine.StartPosition = 2;
        engine.PlayUntil(200);
        engine.Finish();
        await player.SettleAsync();
        Assert.Equal(tracks[0].Id, player.Current?.Id);
        Assert.Single(engine.Loads);
        Assert.Empty(engine.Adopted);
        Assert.Equal([2.0], engine.Seeks);
        Assert.Equal(2, player.CurrentTime);
    });

    [Fact]
    public void ASongThatEndsAgainAtOnceGivesWayToTheNext() => OnMain(async () =>
    {
        var (player, engine, clock) = Make();
        var tracks = MakeTracks(3);
        player.Play(tracks);
        await player.SettleAsync();
        player.RepeatMode = RepeatMode.One;
        engine.HandOff();
        await player.SettleAsync();
        Assert.Equal(tracks[0].Id, player.Current?.Id);
        clock.Advance(1);
        // The copy came in again at once: it is handed over (HandedOffTrackId is the song), but the player moves on.
        engine.HandOff();
        await player.SettleAsync();
        Assert.Equal(1, player.CurrentIndex);
        Assert.Equal(tracks[1].Id, player.Current?.Id);
        // The next song loads as usual, from its start, playing; the copy handed over isn't adopted for it.
        Assert.Equal(new FakeEngine.LoadCall(tracks[1].Id, 0, true), engine.LastLoad);
        Assert.Equal([tracks[0].Id, tracks[1].Id], engine.Loads.Select(l => l.TrackId));
        Assert.Equal([tracks[0].Id], engine.Adopted);
        Assert.Null(engine.HandedOffTrackId);
        Assert.Empty(engine.Seeks);
        Assert.Equal(PlaybackState.Playing, player.State);
        // The copy was stopped once, before the next song (as the iPhone's dropRepeat).
        Assert.Equal([tracks[0].Id], engine.RepeatDrops);
        // Repeat One still on: the next song is prepared as its own next one.
        Assert.Equal(RepeatMode.One, player.RepeatMode);
        Assert.Equal((true, tracks[1].Id), engine.LastPrepared);
        Assert.True(engine.LastPreparedRepeats);
    });

    [Fact]
    public void ItRepeatsAgainAfterTheGap() => OnMain(async () =>
    {
        var (player, engine, clock) = Make();
        var tracks = MakeTracks(3);
        player.Play(tracks);
        await player.SettleAsync();
        player.RepeatMode = RepeatMode.One;
        engine.HandOff();
        await player.SettleAsync();
        clock.Advance(3);
        engine.HandOff();
        await player.SettleAsync();
        Assert.Equal(tracks[0].Id, player.Current?.Id);
        Assert.Equal([tracks[0].Id, tracks[0].Id], engine.Adopted);
        Assert.Single(engine.Loads);
        // A repeat as it should be: nothing is dropped.
        Assert.Empty(engine.RepeatDrops);
    });

    [Fact]
    public void ASongThatEndsAgainAtOnceWithoutAHandoffDropsNothing() => OnMain(async () =>
    {
        // Transitions off: the song started over with a seek, then ended again at once. Nothing came in, nothing stops.
        var (player, engine, clock) = Make();
        var tracks = MakeTracks(3);
        player.Play(tracks);
        await player.SettleAsync();
        player.RepeatMode = RepeatMode.One;
        engine.PlayUntil(200);
        engine.Finish();
        await player.SettleAsync();
        Assert.Equal([0.0], engine.Seeks);
        clock.Advance(1);
        engine.Finish();
        await player.SettleAsync();
        Assert.Equal(tracks[1].Id, player.Current?.Id);
        Assert.Empty(engine.RepeatDrops);
    });

    [Fact]
    public void AfterADroppedRepeatTheSameSongQueuedNextLoadsAfresh() => OnMain(async () =>
    {
        // [A, A, B] with Repeat One: A came in again twice at once, so the second entry plays. It is a load of its own,
        // not the copy that came in (which stopped).
        var (player, engine, clock) = Make();
        var song = MakeTracks(1)[0];
        player.Play([song, song, MakeTracks(2)[1]]);
        await player.SettleAsync();
        var second = player.Queue[1].Uid;
        player.RepeatMode = RepeatMode.One;
        Assert.Equal((true, song.Id), engine.LastPrepared);
        Assert.True(engine.LastPreparedRepeats);
        engine.HandOff();
        await player.SettleAsync();
        Assert.Equal(0, player.CurrentIndex);
        clock.Advance(1);
        engine.HandOff();
        await player.SettleAsync();
        Assert.Equal(1, player.CurrentIndex);
        Assert.Equal(second, player.CurrentEntry!.Uid);
        Assert.Equal([song.Id], engine.RepeatDrops);
        Assert.Equal([song.Id], engine.Adopted);
        Assert.Equal([new FakeEngine.LoadCall(song.Id, 0, true), new FakeEngine.LoadCall(song.Id, 0, true)], engine.Loads);
    });

    [Fact]
    public void NextAfterTheHandoffGoesToTheNextSong() => OnMain(async () =>
    {
        var (player, engine, clock) = Make();
        var tracks = MakeTracks(3);
        player.Play(tracks);
        await player.SettleAsync();
        player.RepeatMode = RepeatMode.One;
        engine.HandOff();
        await player.SettleAsync();
        player.Next();
        await player.SettleAsync();
        Assert.Equal(RepeatMode.Off, player.RepeatMode);
        Assert.Equal(tracks[1].Id, player.Current?.Id);
        Assert.Equal(tracks[1].Id, engine.LastLoad?.TrackId);
    });

    // MARK: the shared rules (Sources/SonglessLogic/RepeatTransition.swift)

    [Fact]
    public void PreparesItselfOnlyForRepeatOneOnItsOwn()
    {
        Assert.True(RepeatTransition.PreparesItself(repeatOne: true, inSync: false, stopsAfterThisSong: false));
        Assert.False(RepeatTransition.PreparesItself(repeatOne: false, inSync: false, stopsAfterThisSong: false));
        Assert.False(RepeatTransition.PreparesItself(repeatOne: true, inSync: true, stopsAfterThisSong: false));
        Assert.False(RepeatTransition.PreparesItself(repeatOne: true, inSync: false, stopsAfterThisSong: true));
    }

    [Fact]
    public void GoesIntoItselfWithFlowOrACrossfade()
    {
        Assert.True(RepeatTransition.GoesIntoItself(flowForPair: true, crossfadeSeconds: 0));
        Assert.True(RepeatTransition.GoesIntoItself(flowForPair: false, crossfadeSeconds: 10));
        Assert.True(RepeatTransition.GoesIntoItself(flowForPair: false, crossfadeSeconds: 1));
        // A crossfade under a second is none: the song starts over at its end.
        Assert.False(RepeatTransition.GoesIntoItself(flowForPair: false, crossfadeSeconds: 0.5));
        Assert.False(RepeatTransition.GoesIntoItself(flowForPair: false, crossfadeSeconds: 0));
    }

    [Fact]
    public void EndedAtOnceWithinTheGap()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        Assert.False(RepeatTransition.EndedAtOnce(null, now));
        Assert.True(RepeatTransition.EndedAtOnce(now.AddSeconds(-1.9), now));
        Assert.False(RepeatTransition.EndedAtOnce(now.AddSeconds(-2), now));
    }

    [Fact]
    public void TheLogNamesARepeat()
    {
        Assert.Equal("Song (repeat)", RepeatTransition.Incoming("Song", repeat: true));
        Assert.Equal("Song", RepeatTransition.Incoming("Song", repeat: false));
        Assert.True(RepeatTransition.IsRepeat("youtube:a", "youtube:a"));
        Assert.False(RepeatTransition.IsRepeat("youtube:a", "youtube:b"));
    }

    [Fact]
    public void ASongFollowedByItselfIsNeverKeptTogether()
    {
        var album = new AlbumRef("album", "Album");
        var song = MakeTracks(1)[0] with { Album = album, TrackNumber = 3 };
        var next = MakeTracks(2)[1] with { Album = album, TrackNumber = 4 };
        var style = new CrossfadeStyle(GaplessAlbums: true);
        Assert.True(style.KeepsTogether(song, next, inOrder: true));
        Assert.False(style.KeepsTogether(song, song, inOrder: true, repeating: true));
        Assert.False(style.KeepsTogether(song, song, inOrder: false, repeating: true));
        Assert.True(style.Blends(song, song, 6, 200, inOrder: true, repeating: true));
        Assert.False(style.Blends(song, next, 6, 200, inOrder: true));
        // The same song queued twice in a row, on an album that plays in its order: two of its songs, as ever.
        Assert.True(style.KeepsTogether(song, song, inOrder: true));
        Assert.False(style.KeepsTogether(song, song, inOrder: false));
        Assert.False(style.Blends(song, song, 6, 200, inOrder: true));
    }
}
