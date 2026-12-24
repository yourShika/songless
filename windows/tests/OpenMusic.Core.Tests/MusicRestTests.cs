using static OpenMusic.Core.Tests.T;

namespace OpenMusic.Core.Tests;

/// <summary>The music while the transition editor is open: silent, and back afterwards if it played before.</summary>
public class MusicRestTests
{
    private static (PlayerController Player, FakeProvider Provider, ManualScheduler Clock) Make(bool autoplay = false)
    {
        var clock = new ManualScheduler();
        var player = new PlayerController(clock);
        var provider = new FakeProvider();
        player.Register(provider);
        player.Autoplay = autoplay;
        return (player, provider, clock);
    }

    /// <summary>A song that plays at 40 s, the editor opened over it. <c>Plays</c> counts how often a preview had to end.</summary>
    private static async Task<(PlayerController Player, FakeProvider Provider, ManualScheduler Clock, MusicRest Editor, List<PlaybackState> Plays)> Open()
    {
        var (player, provider, clock) = Make();
        player.Play(MakeTracks(4));
        await player.SettleAsync();
        provider.Engine.Tick(40);
        var plays = new List<PlaybackState>();
        var rest = new MusicRest(player, () => plays.Add(player.State));
        rest.Begin();
        return (player, provider, clock, rest, plays);
    }

    [Fact]
    public void TheMusicRestsAndGoesOnWhereItWas() => OnMain(async () =>
    {
        var (player, provider, _, rest, plays) = await Open();
        Assert.Equal(PlaybackState.Paused, player.State);
        // One preview after the other: nothing in between.
        for (var i = 0; i < 3; i++)
        {
            rest.PreviewStarts();
            rest.PreviewEnded();
        }
        await player.SettleAsync();
        Assert.Equal(PlaybackState.Paused, player.State);
        Assert.Equal((1, 0), (provider.Engine.Pauses, provider.Engine.Plays));
        rest.End();
        Assert.Equal(PlaybackState.Playing, player.State);
        Assert.Equal(40, player.CurrentTime);
        Assert.Equal((1, 1), (provider.Engine.Pauses, provider.Engine.Plays));
        Assert.Single(provider.Engine.Loads);
        Assert.Empty(plays);
        // Over: nothing is left of it.
        player.Pause();
        rest.End();
        Assert.Equal(PlaybackState.Paused, player.State);
    });

    [Fact]
    public void PausedBeforeStaysPaused() => OnMain(async () =>
    {
        var (player, provider, _) = Make();
        player.Play(MakeTracks(2));
        await player.SettleAsync();
        player.Pause();
        var rest = new MusicRest(player, () => Assert.Fail("nothing plays"));
        rest.Begin();
        rest.PreviewStarts();
        rest.PreviewEnded();
        rest.End();
        Assert.Equal(PlaybackState.Paused, player.State);
        Assert.Equal(0, provider.Engine.Plays);
    });

    [Fact]
    public void PlayMeanwhileEndsThePreviewAndPlays() => OnMain(async () =>
    {
        var (player, provider, _, rest, plays) = await Open();
        rest.PreviewStarts();
        player.TogglePlayPause();
        Assert.NotEmpty(plays);
        rest.PreviewEnded();
        // Theirs from here on: the next song comes by itself.
        provider.Engine.Finish();
        await player.SettleAsync();
        Assert.Equal((1, PlaybackState.Playing), (player.CurrentIndex, player.State));
        rest.End();
        Assert.Equal(1, provider.Engine.Plays);
        Assert.Equal(PlaybackState.Playing, player.State);
    });

    /// <summary>The listener let the music play, then plays the preview again: silence after it, the music at the end.</summary>
    [Fact]
    public void APreviewAfterThatPausesItAgain() => OnMain(async () =>
    {
        var (player, _, _, rest, _) = await Open();
        player.Resume();
        rest.PreviewStarts();
        Assert.Equal(PlaybackState.Paused, player.State);
        rest.PreviewEnded();
        Assert.Equal(PlaybackState.Paused, player.State);
        rest.End();
        Assert.Equal(PlaybackState.Playing, player.State);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PauseMeanwhileStaysAPause(bool afterPlay) => OnMain(async () =>
    {
        var (player, _, _, rest, _) = await Open();
        if (afterPlay) player.Resume();
        player.Pause();
        rest.PreviewStarts();
        rest.PreviewEnded();
        rest.End();
        Assert.Equal(PlaybackState.Paused, player.State);
    });

    [Fact]
    public void TheSleepTimerIsAPauseToo() => OnMain(async () =>
    {
        var (player, _, clock, rest, _) = await Open();
        player.SetSleepTimer(5);
        clock.Advance(301);
        rest.End();
        Assert.Equal(PlaybackState.Paused, player.State);
    });

    [Fact]
    public void AnotherSongMeanwhilePlaysAndStays() => OnMain(async () =>
    {
        var other = MakeTracks(3, "o");
        foreach (var (choose, id) in new (Action<PlayerController>, string)[]
                 {
                     (p => p.Play(other, startAt: 1), "o1"), (p => p.Next(), "t1"), (p => p.Jump(p.Queue[3].Uid), "t3"),
                     (p => p.PlayNow(other[2]), "o2"), (p => p.Load([.. other.Select(t => new QueueEntry(t))], 2, 9, false, RepeatMode.Off, true), "o2"),
                 })
        {
            var (player, provider, _, rest, plays) = await Open();
            rest.PreviewStarts();
            choose(player);
            await player.SettleAsync();
            Assert.Equal((id, PlaybackState.Playing), (player.Current?.ProviderID, player.State));
            Assert.NotEmpty(plays);
            rest.PreviewEnded();
            rest.End();
            await player.SettleAsync();
            Assert.Equal((id, PlaybackState.Playing), (player.Current?.ProviderID, player.State));
            Assert.Equal(0, provider.Engine.Plays);
        }
    });

    /// <summary>Another device sent a song, paused; or the queue was emptied: closing the editor starts nothing.</summary>
    [Fact]
    public void WhatIsPutThereToRestStaysPaused() => OnMain(async () =>
    {
        var (player, _, _, rest, _) = await Open();
        player.Load([.. MakeTracks(2, "o").Select(t => new QueueEntry(t))], 0, 12, false, RepeatMode.Off, autoplay: false);
        await player.SettleAsync();
        rest.End();
        Assert.Equal(("o0", PlaybackState.Paused), (player.Current?.ProviderID, player.State));

        (player, var provider, _, rest, _) = await Open();
        player.ClearQueue();
        rest.End();
        await player.SettleAsync();
        Assert.Equal((null, 0), (player.Current, provider.Engine.Plays));
    });

    /// <summary>Not a choice of what plays: another place in the song, an edited queue.</summary>
    [Fact]
    public void ASeekOrTheQueueMeanwhileChangeNothing() => OnMain(async () =>
    {
        var (player, _, _, rest, _) = await Open();
        player.Previous();
        player.Seek(90);
        player.PlayNext(MakeTracks(1, "o"));
        player.Remove(player.Queue[^1].Uid);
        Assert.Equal(PlaybackState.Paused, player.State);
        rest.End();
        Assert.Equal((PlaybackState.Playing, 90), (player.State, player.CurrentTime));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASongStillLoadingWaitsForTheEnd(bool sayNothing) => OnMain(async () =>
    {
        var (player, provider, _) = Make();
        provider.Engine.QuietWhileLoading = sayNothing;
        provider.Engine.HoldLoads = true;
        player.Play(MakeTracks(2));
        await WaitUntil(() => provider.Engine.HeldCount == 1);
        var rest = new MusicRest(player, () => Assert.Fail("nothing plays"));
        rest.Begin();
        Assert.False(player.IsPlaying);
        // As the real engines: it is paused when it is ready.
        provider.Engine.Emit(new PlaybackEvent.StateChanged(PlaybackState.Paused));
        Assert.Equal(PlaybackState.Paused, player.State);
        rest.End();
        Assert.Equal(1, provider.Engine.Plays);
        Assert.True(player.IsPlaying);
    });

    /// <summary>Paused in the same turn as it was started: the engine is asked for it paused.</summary>
    [Fact]
    public void ASongStartedThisMomentLoadsPaused() => OnMain(async () =>
    {
        var (player, provider, _) = Make();
        player.Play(MakeTracks(2));
        var rest = new MusicRest(player, () => Assert.Fail("nothing plays"));
        rest.Begin();
        await player.SettleAsync();
        Assert.False(provider.Engine.LastLoad!.Autoplay);
        Assert.Equal(PlaybackState.Paused, player.State);
        rest.End();
        Assert.Equal(PlaybackState.Playing, player.State);

        // And played again in it: as ever.
        player.Next();
        player.Pause();
        player.Resume();
        await player.SettleAsync();
        Assert.True(provider.Engine.LastLoad!.Autoplay);
    });

    /// <summary>A station (or a list) chosen before, whose songs come while the editor is open.</summary>
    [Fact]
    public void SongsStillLoadingWaitForTheEnd() => OnMain(async () =>
    {
        var (player, provider, _) = Make();
        player.Play(MakeTracks(2));
        await player.SettleAsync();
        provider.HoldRadio = true;
        provider.RadioResult = MakeTracks(3, "r");
        var radio = player.PlayRadioAsync(MakeTracks(1, "seed")[0]);
        await WaitUntil(() => provider.RadioCalls.Count == 1);
        var rest = new MusicRest(player, () => Assert.Fail("nothing plays"));
        rest.Begin();
        provider.ReleaseRadio();
        await radio;
        await player.SettleAsync();
        Assert.Equal(("seed0", PlaybackState.Paused), (player.Current?.ProviderID, player.State));
        Assert.False(provider.Engine.LastLoad!.Autoplay);
        rest.End();
        Assert.Equal(PlaybackState.Playing, player.State);

        // One chosen during the rest plays when its songs are there.
        var played = 0;
        rest = new MusicRest(player, () => played++);
        rest.Begin();
        provider.HoldRadio = true;
        radio = player.PlayRadioAsync(MakeTracks(1, "other")[0]);
        await WaitUntil(() => provider.RadioCalls.Count == 2);
        Assert.Equal(0, played);
        provider.ReleaseRadio();
        await radio;
        await player.SettleAsync();
        Assert.Equal(("other0", PlaybackState.Playing), (player.Current?.ProviderID, player.State));
        Assert.True(played > 0);
    });

    /// <summary>The song's end, or a transition into the next one, reported in the moment of the pause.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void TheNextSongWaitsForTheEnd(bool handsOver, bool repeats) => OnMain(async () =>
    {
        var (player, provider, _) = Make();
        provider.Engine.PreparesItself = true;
        player.Play(MakeTracks(3));
        await player.SettleAsync();
        if (repeats) player.RepeatMode = RepeatMode.One;
        var rest = new MusicRest(player, () => Assert.Fail("nothing plays"));
        rest.Begin();
        if (handsOver) provider.Engine.HandOff(at: 3);
        else provider.Engine.Finish();
        await player.SettleAsync();
        Assert.Equal((repeats ? 0 : 1, PlaybackState.Paused), (player.CurrentIndex, player.State));
        Assert.Equal(0, provider.Engine.Plays);
        rest.End();
        await player.SettleAsync();
        Assert.Equal(PlaybackState.Playing, player.State);
    });

    /// <summary>The last song's end came in the moment of the pause, or it was taken out of the queue: it's over, and closing
    /// the editor doesn't start the queue from its first song.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AfterTheLastSongNothingStarts(bool removed) => OnMain(async () =>
    {
        var (player, provider, _) = Make();
        player.Play(MakeTracks(2), startAt: 1);
        await player.SettleAsync();
        var rest = new MusicRest(player, () => Assert.Fail("nothing plays"));
        rest.Begin();
        if (removed) player.Remove(player.CurrentEntry!.Uid);
        else provider.Engine.Finish();
        rest.End();
        await player.SettleAsync();
        Assert.Equal(PlaybackState.Ended, player.State);
        Assert.Single(provider.Engine.Loads);
    });

    /// <summary>Unless Autoplay goes on: its songs come while the editor is open.</summary>
    [Fact]
    public void AutoplaysSongsWaitForTheEnd() => OnMain(async () =>
    {
        var (player, provider, _) = Make(autoplay: true);
        provider.HoldRadio = true;
        provider.RadioResult = MakeTracks(3, "r");
        player.Play(MakeTracks(1));
        await WaitUntil(() => provider.RadioCalls.Count == 1 && player.State == PlaybackState.Playing);
        var rest = new MusicRest(player, () => Assert.Fail("nothing plays"));
        rest.Begin();
        provider.Engine.Finish();
        // Moved in the song that is over: it goes on, but not now.
        player.Seek(30);
        Assert.Equal((PlaybackState.Paused, 0), (player.State, provider.Engine.Plays));
        provider.ReleaseRadio();
        await player.SettleAsync();
        Assert.Equal(PlaybackState.Paused, player.State);
        rest.End();
        await player.SettleAsync();
        Assert.Equal(PlaybackState.Playing, player.State);
    });

    /// <summary>The sleep timer was to stop the music at this song's end, which came in the moment of the pause.</summary>
    [Fact]
    public void TheSleepTimerAtTheSongsEndCounts() => OnMain(async () =>
    {
        var (player, provider, _, rest, _) = await Open();
        player.SetSleepTimerEndOfTrack();
        provider.Engine.Finish();
        await player.SettleAsync();
        rest.End();
        await player.SettleAsync();
        Assert.Equal((1, PlaybackState.Paused), (player.CurrentIndex, player.State));
        Assert.Equal(0, provider.Engine.Plays);

        // Nor does anything start by itself in between.
        (player, provider, _, rest, _) = await Open();
        player.SetSleepTimerEndOfTrack();
        provider.Engine.Finish();
        await player.SettleAsync();
        player.GoOn();
        Assert.Equal((PlaybackState.Paused, 0), (player.State, provider.Engine.Plays));
        rest.End();
    });

    /// <summary>The listener plays on another device by now: this one stays paused.</summary>
    [Fact]
    public void MusicThatWentElsewhereStaysThere() => OnMain(async () =>
    {
        var (player, provider, _, rest, _) = await Open();
        rest.End(stays: true);
        Assert.Equal((PlaybackState.Paused, 0), (player.State, provider.Engine.Plays));
        // And the player is its own again.
        player.Next();
        await player.SettleAsync();
        Assert.Equal(PlaybackState.Playing, player.State);
    });

    [Fact]
    public void AConnectionThatIsBackStartsNothing() => OnMain(async () =>
    {
        var (player, provider, clock) = Make();
        var online = true;
        player.IsOnline = () => online;
        provider.Engine.FailWith = ProviderException.Network("No such host is known.");
        provider.Engine.FailingIds = [.. MakeTracks(10).Select(t => t.Id)];
        player.Play(MakeTracks(10));
        await player.SettleAsync();
        Assert.Equal(PlaybackState.Failed, player.State);
        var rest = new MusicRest(player, () => Assert.Fail("nothing plays"));
        rest.Begin();
        // Windows notices only now, and the connection comes back: the player would go on by itself.
        online = false;
        player.ConnectionChanged();
        provider.Engine.FailingIds = [];
        online = true;
        player.ConnectionChanged();
        clock.Advance(PlayerController.ReconnectDelay + 0.1);
        await player.SettleAsync();
        Assert.Equal(PlaybackState.Paused, player.State);
        rest.End();
        await player.SettleAsync();
        Assert.Equal(PlaybackState.Playing, player.State);
    });

    /// <summary>A snippet's end gives the music back: into the rest, that is, at its end.</summary>
    [Fact]
    public void WhatTheAppGivesBackWaitsToo() => OnMain(async () =>
    {
        var (player, _, _) = Make();
        player.Play(MakeTracks(2));
        await player.SettleAsync();
        player.Pause();
        var rest = new MusicRest(player, () => Assert.Fail("nothing plays"));
        rest.Begin();
        player.GoOn();
        Assert.Equal(PlaybackState.Paused, player.State);
        rest.End();
        Assert.Equal(PlaybackState.Playing, player.State);
        player.Pause();
        player.GoOn();
        Assert.Equal(PlaybackState.Playing, player.State);
    });

    /// <summary>The listener paused during the rest, then a snippet's end gives the music back: not in between either.</summary>
    [Fact]
    public void AfterTheirPauseStillNothingStartsByItself() => OnMain(async () =>
    {
        var (player, provider, _, rest, plays) = await Open();
        rest.PreviewStarts();
        player.Pause();
        Assert.False(rest.IsOwed);
        player.GoOn();
        Assert.Equal((PlaybackState.Paused, 0), (player.State, provider.Engine.Plays));
        Assert.Empty(plays);
        rest.End();
        Assert.Equal(PlaybackState.Playing, player.State);
    });

    /// <summary>Android listens for pulled-out headphones as long as the music comes back: known when the pause is told.</summary>
    [Fact]
    public void WhoHearsOfThePauseKnowsThatItComesBack() => OnMain(async () =>
    {
        foreach (var inSync in new[] { false, true })
        {
            var (player, _, _) = Make();
            player.Play(MakeTracks(2));
            await player.SettleAsync();
            if (inSync) player.StartSync(new Gate());
            var rest = new MusicRest(player, () => { });
            var told = new List<bool>();
            player.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(player.IsPlaying)) told.Add(rest.IsOwed); };
            rest.Begin();
            rest.PreviewStarts();
            Assert.NotEmpty(told);
            Assert.DoesNotContain(false, told);
            // Headphones pulled out: it stays silent.
            rest.Paused();
            rest.End();
            Assert.Equal(PlaybackState.Paused, player.State);
        }
    });

    /// <summary>A call has the sound when the editor closes: whoever knows of it brings the music back.</summary>
    [Fact]
    public void SomethingElseMayKeepItQuiet() => OnMain(async () =>
    {
        var (player, provider, _) = Make();
        player.Play(MakeTracks(2));
        await player.SettleAsync();
        var asked = 0;
        var rest = new MusicRest(player, () => Assert.Fail("nothing plays")) { StaysQuiet = () => ++asked > 0 };
        rest.Begin();
        Assert.Equal(0, asked);
        rest.End();
        Assert.Equal((1, PlaybackState.Paused, 0), (asked, player.State, provider.Engine.Plays));
        // Over: the player is its own again.
        player.GoOn();
        Assert.Equal(PlaybackState.Playing, player.State);
        player.Pause();
        // Nothing owed, nothing asked.
        rest.Begin();
        rest.End();
        Assert.Equal(1, asked);
    });

    /// <summary>Spotify's own app, on whatever device, started the music.</summary>
    [Fact]
    public void PlayedFromOutsideItPlays() => OnMain(async () =>
    {
        var (player, provider, _, rest, plays) = await Open();
        rest.PreviewStarts();
        provider.Engine.Emit(new PlaybackEvent.StateChanged(PlaybackState.Playing));
        Assert.NotEmpty(plays);
        player.Pause();
        rest.End();
        Assert.Equal(PlaybackState.Paused, player.State);
    });

    /// <summary>In sync with others the music only makes room for the preview, and what the others do ends no preview.</summary>
    [Fact]
    public void InSyncOnlyThePreviewPauses() => OnMain(async () =>
    {
        var (player, provider, _) = Make();
        player.Play(MakeTracks(2));
        await player.SettleAsync();
        var gate = new Gate();
        player.StartSync(gate);
        var rest = new MusicRest(player, () => Assert.Fail("the preview goes on"));
        rest.Begin();
        Assert.Equal((PlaybackState.Playing, 0), (player.State, gate.Pauses));
        rest.PreviewStarts();
        Assert.Equal((PlaybackState.Paused, 1), (player.State, gate.Pauses));
        // A change starts it over.
        rest.PreviewStarts();
        Assert.Equal((1, 0), (gate.Pauses, gate.Plays));
        rest.PreviewEnded();
        Assert.Equal((1, 1), (gate.Pauses, gate.Plays));
        rest.End();
        Assert.Equal((1, 1), (gate.Pauses, gate.Plays));
        _ = provider;
    });

    /// <summary>The group begins while the editor is open: from then on it decides.</summary>
    [Fact]
    public void AGroupThatBeginsMeanwhileDecides() => OnMain(async () =>
    {
        var (player, _, _, rest, _) = await Open();
        var gate = new Gate();
        player.StartSync(gate);
        rest.End();
        Assert.Equal((0, 0), (gate.Pauses, gate.Plays));
        Assert.Equal(PlaybackState.Paused, player.State);
    });

    /// <summary>And its music ends a preview, as the listener's Play does.</summary>
    [Fact]
    public void TheMusicOfAGroupThatBeganMeanwhileEndsThePreview() => OnMain(async () =>
    {
        var (player, provider, _, rest, plays) = await Open();
        rest.PreviewStarts();
        player.StartSync(new Gate());
        Assert.Empty(plays);
        provider.Engine.Play();
        Assert.NotEmpty(plays);
    });

    /// <summary>The listener plays the group's music during a preview, or picks another song: the preview ends, and Play is
    /// sent only once.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InSyncTheirPlayEndsThePreview(bool next) => OnMain(async () =>
    {
        var (player, _, _) = Make();
        player.Play(MakeTracks(3));
        await player.SettleAsync();
        var gate = new Gate();
        player.StartSync(gate);
        var ended = 0;
        var rest = new MusicRest(player, () => ended++);
        rest.Begin();
        rest.PreviewStarts();
        if (next) player.Next();
        else player.Resume();
        Assert.Equal(1, ended);
        rest.PreviewEnded();
        rest.End();
        Assert.Equal(next ? 0 : 1, gate.Plays);
    });

    /// <summary>What was heard last on another device isn't put over music that comes back.</summary>
    [Fact]
    public void ASessionFromElsewhereDoesNotTakeItsPlace() => OnMain(async () =>
    {
        var (player, _, _, rest, _) = await Open();
        List<QueueEntry> other = [.. MakeTracks(2, "o").Select(t => new QueueEntry(t))];
        Assert.False(player.Cue(other, 0, 12, RepeatMode.Off));
        rest.End();
        Assert.Equal(("t0", PlaybackState.Playing, 40), (player.Current?.ProviderID, player.State, player.CurrentTime));

        // Paused by the listener it is.
        (player, _, _, rest, _) = await Open();
        player.Pause();
        Assert.True(player.Cue(other, 0, 12, RepeatMode.Off));
        rest.End();
        Assert.Equal(("o0", PlaybackState.Paused), (player.Current?.ProviderID, player.State));
    });

    /// <summary>A party's guest wishes for a song when nothing is left to play.</summary>
    [Fact]
    public void AGuestsWishWaitsForTheEnd() => OnMain(async () =>
    {
        var (player, _, _) = Make();
        var rest = new MusicRest(player, () => Assert.Fail("nothing plays"));
        rest.Begin();
        new PartyWishes(player).Apply([new PartyWishItem("1", "Anna", MakeTracks(1, "w")[0], 1, true, false)]);
        await player.SettleAsync();
        Assert.Equal(("w0", PlaybackState.Paused), (player.Current?.ProviderID, player.State));
        rest.End();
        Assert.Equal(PlaybackState.Playing, player.State);
    });

    /// <summary>The listener's Pause during a preview is for everybody, and stays after it.</summary>
    [Fact]
    public void InSyncTheirPauseStaysAPause() => OnMain(async () =>
    {
        var (player, provider, _) = Make();
        player.Play(MakeTracks(2));
        await player.SettleAsync();
        var gate = new Gate();
        player.StartSync(gate);
        var rest = new MusicRest(player, () => Assert.Fail("nothing plays"));
        rest.Begin();
        rest.PreviewStarts();
        // Another preview before: this one's own pause isn't theirs.
        rest.PreviewEnded();
        Assert.Equal((1, 1), (gate.Pauses, gate.Plays));
        provider.Engine.Play();
        rest.PreviewStarts();
        Assert.True(rest.IsOwed);
        player.Pause();
        rest.PreviewEnded();
        rest.End();
        Assert.Equal(1, gate.Plays);
    });

    [Fact]
    public void AGroupThatEndsDuringAPreviewLeavesItToTheEnd() => OnMain(async () =>
    {
        var (player, provider, _) = Make();
        player.Play(MakeTracks(2));
        await player.SettleAsync();
        player.StartSync(new Gate());
        var rest = new MusicRest(player, () => Assert.Fail("nothing plays"));
        rest.Begin();
        rest.PreviewStarts();
        player.EndSync(pause: true);
        rest.PreviewEnded();
        player.GoOn();
        Assert.Equal((PlaybackState.Paused, 0), (player.State, provider.Engine.Plays));
        rest.End();
        Assert.Equal((PlaybackState.Playing, 1), (player.State, provider.Engine.Plays));
    });

    private sealed class Gate : ISyncGate
    {
        public int Pauses { get; private set; }
        public int Plays { get; private set; }
        public bool Extends => true;
        public bool IsPrivate => false;
        public void Starts(int index, double position, bool plays, bool atEnd) { }
        public void Loaded() { }
        public void Failed(Exception? error) { }
        public void Resumes() => Plays++;
        public void Paused() => Pauses++;
        public void Seeks(double position) { }
        public void QueueEnded(bool stops) { }
        public void Stopped() { }
    }
}
