using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using OpenMusic.Core.Library;
using static OpenMusic.Core.Tests.T;

namespace OpenMusic.Core.Tests;

/// <summary>The backup file (docs/backup.md): an iPhone's backup restored here and saved again is the same backup, the
/// key list is the iPhone's, and older files still open.</summary>
public class BackupTests
{
    /// <summary>An iPhone backup (version 2: every key, as the iPhone writes its settings with their defaults) →
    /// restored into Windows' stores → Windows' backup: the same playlists, history, plays and settings, plus only
    /// Windows' own volume.</summary>
    [Theory]
    [InlineData(0, 0)]
    [InlineData(8, 8)]
    [InlineData(5, 0)]
    public void AnAutomaticLengthStaysAutomatic(int beats, int read)
    {
        // It came back as 16 beats.
        var state = new BackupState();
        Assert.Empty(BackupSettings.Read(new Dictionary<string, object> { ["playback.flowDefault"] = $$"""{"style":"blend","beats":{{beats}}}""" }, state));
        Assert.Equal((TransitionStyle.Blend, read), (state.Flow.FlowDefault.Style, state.Flow.FlowDefault.Beats));
    }

    [Fact]
    public void AnIPhoneBackupComesBackTheSame() => OnMain(() =>
    {
        var text = Fixture("backup-iphone-v2");
        var backup = SonglessBackup.Decode(text);
        Assert.Equal(2, backup.Version);
        Assert.Equal(3, backup.Plays.Count);
        // What the iPhone writes: every key it knows (BackupService.settings(of:)); eq.preset only for a preset's gains,
        // and the merge keys only when there is something to merge.
        foreach (var key in BackupKeys.All.Where(k => k.Only != BackupPlatform.Windows))
            Assert.True(backup.Settings.ContainsKey(key.Name), $"the fixture lacks {key.Name}, which the iPhone always writes");

        // Restore, as the app does (SettingsPage.RestoreBackup).
        var mixes = new MixStore(null, () => backup.Created);
        var player = new PlayerController();
        var log = new PlayLog(null);
        // Skip Silence on, as a Windows install from before 2026-12-20 has it: the backup decides.
        var state = new BackupState { SkipSilence = true };
        var shared = new SharedRecordStore(null, now: () => backup.Created.ToUnixTimeMilliseconds());
        var folders = new PlaylistFolders(shared);
        mixes.Restore(backup.Playlists);
        Assert.Equal(3, shared.Restore(backup.Shared));
        player.MergeHistory(backup.History);
        Assert.Equal(3, log.Restore(backup.Plays));
        Assert.Empty(BackupSettings.Read(backup.Settings, state));
        mixes.MergeRemoved(state.RemovedMixes);

        // A restored playlist counts as changed now, so a hub doesn't bring its own version back.
        Assert.All(backup.Playlists, p => Assert.True(mixes.Get(p.Id)!.Updated > p.Updated));

        // What Windows took.
        Assert.Equal(backup.History.Select(p => p.Track.Id), player.RecentlyPlayed.Select(p => p.Track.Id));
        Assert.False(state.Autoplay);
        Assert.False(state.SkipSilence); // on here before: the iPhone's off comes over
        Assert.True(state.SoftNext);
        Assert.False(state.SoundCloudFallback);
        Assert.Equal("gentle", state.CrossfadeCurve);
        Assert.Equal(45, state.SleepTimerMinutes);
        Assert.Equal(10, state.KeepScreenOnMinutes);
        Assert.True(state.Flow.Flow);
        Assert.Equal(TransitionStyle.Blend, state.Flow.FlowDefault.Style);
        Assert.Equal(8, state.Flow.FlowDefault.Beats);
        Assert.Equal(FlowVersion.Experimental, state.Flow.Version);
        Assert.Equal(new FlowTaste { Character = FlowCharacter.Creative, Length = FlowLength.Long, Intensity = 65, BassHandover = false, ProtectVocals = false, Harmony = false, EvenLoudness = false, NaturalOutros = false }, state.Flow.Taste);
        Assert.Equal(-2, state.Flow.Transitions["youtubeMusic:yt1"].OutShift);
        Assert.Equal(MixEQ.SwapEnd, state.Flow.PairTransitions["youtubeMusic:yt1>soundcloud:sc1"].Mix!.EQ);
        Assert.Contains("youtubeMusic|PL123", state.Flow.FlowPlaylists);
        Assert.True(state.Equalizer.IsOn);
        Assert.Equal("rock", state.Equalizer.Preset);
        Assert.Equal(4.5, state.Equalizer.Gains[0]);
        Assert.Equal("glow", state.LyricsStyle);
        Assert.True(state.SoundPicture);
        Assert.True(state.LockScreenLyrics);
        Assert.Equal("large", state.LyricsSize);
        Assert.Equal("center", state.LyricsAlign);
        Assert.Equal(["soundcloud"], state.ShownOnly);
        Assert.Equal(2000, state.PlayedSongsLimit);
        Assert.Equal(false, state.Carried["playback.keepScreenOnWithLyrics"]);
        Assert.False(state.LyricsKeep);
        Assert.True(state.LyricsTranslate);
        Assert.Equal("ja", state.LyricsTranslateTo);
        Assert.False(state.SongColoredProgress);
        Assert.False(state.CleanTitles);
        Assert.True(state.DownloadLiked);
        Assert.False(state.HomeStats);
        Assert.True(state.SmartDownloads);
        Assert.Equal(5, state.SmartLimit);
        Assert.Equal(["played", "playlists"], state.SmartSources);
        Assert.Equal(["playlist:spotify:p9"], state.SmartPlaylists.Select(k => k.Id));
        Assert.False(state.SongsFromDevices);
        Assert.Equal(["album:spotify:alb1", "playlist:youtubeMusic:PL123", "mix:6A1F3C2E-0B7D-4E59-9C4A-1D2E3F405162"], state.Kept.Select(k => k.Id));
        Assert.Equal("vid12345678", (string?)state.CanvasChoices["youtubeMusic:yt1"]["video"]!["id"]);
        Assert.NotNull(state.CanvasChoices["spotify:sp1"]["off"]);
        var folder = Assert.Single(folders.All);
        Assert.Equal("Unterwegs", folder.Name);
        Assert.Equal(folder.Id, folders.FolderOf(PlaylistRef.Mix(Guid.Parse("6A1F3C2E-0B7D-4E59-9C4A-1D2E3F405162"))));
        Assert.Equal("Wieczór", folders.PlaceOf(Assert.Single(folders.Pinned))!.Title);
        Assert.Equal("de", state.Language);
        Assert.Equal(1795514400, state.HistoryForgetting.ClearedAt);
        Assert.Equal(2, state.HistoryForgetting.Forgotten.Count);
        Assert.Equal(true, state.Carried["downloads.cellular"]);
        Assert.True(mixes.Removed.ContainsKey(Guid.Parse("0B5E2C1A-1111-4222-8333-444455556666")));
        Assert.All(log.Plays, p => Assert.Null(p.Synced));

        // Windows' backup (SettingsPage.MakeBackup), from the stores.
        state.RemovedMixes = mixes.Removed.ToDictionary();
        var again = new SonglessBackup
        {
            Created = backup.Created,
            Playlists = [.. mixes.All.Select(m => m with { Updated = backup.Playlists.Single(p => p.Id == m.Id).Updated })],
            History = player.RecentlyPlayed,
            Plays = log.Plays,
            Settings = BackupSettings.Write(state),
            Shared = shared.Backup(),
        };
        var written = again.Encode();
        AssertSameBackup(text, written, windowsOnly: ["playback.volume"]);

        // Restoring that backup over what it came from changes nothing (the merges included).
        var third = SonglessBackup.Decode(written);
        player.MergeHistory(third.History);
        Assert.Equal(0, log.Restore(third.Plays));
        Assert.Equal(0, shared.Restore(third.Shared));
        Assert.Empty(BackupSettings.Read(third.Settings, state));
        Assert.Equal(written, (again with { History = player.RecentlyPlayed, Plays = log.Plays, Settings = BackupSettings.Write(state) }).Encode());
        return Task.CompletedTask;
    });

    /// <summary>A song this version can't read (a newer app's service, a damaged entry) costs only itself, wherever it is,
    /// and is counted for the listener (audit 2026-12-20, BUG-27; BackupLeniencyTests.swift).</summary>
    [Fact]
    public void ASongThatCantBeReadCostsOnlyItself()
    {
        const string good = """{"artists":[{"name":"A"}],"isExplicit":false,"isPlayable":true,"provider":"youtubeMusic","providerID":"y1","title":"One"}""";
        const string foreign = """{"artists":[{"name":"A"}],"isExplicit":false,"isPlayable":true,"provider":"later","providerID":"z1","title":"Two"}""";
        var backup = SonglessBackup.Decode("""
            {"version":2,"created":"2026-11-01T10:00:00Z",
             "playlists":[{"created":"2026-11-01T10:00:00Z","id":"6A1F3C2E-0B7D-4E59-9C4A-1D2E3F405162","title":"Mine","updated":"2026-11-01T10:00:00Z","tracks":[GOOD,FOREIGN]},
                          {"id":"not a uuid","title":"Broken","tracks":[]}],
             "history":[{"playedAt":"2026-11-01T10:00:00Z","track":FOREIGN},{"playedAt":"2026-11-01T11:00:00Z","track":GOOD}],
             "plays":[{"at":"2026-11-01T10:00:00Z","seconds":100,"track":FOREIGN},{"at":"2026-11-01T11:00:00Z","seconds":100,"track":GOOD}],
             "settings":{"playback.autoplay":{"list":{"_0":[1]}},"playback.flow":{"bool":{"_0":true}}}}
            """.Replace("GOOD", good).Replace("FOREIGN", foreign));
        var mine = Assert.Single(backup.Playlists);
        Assert.Equal(["y1"], mine.Tracks.Select(t => t.ProviderID));
        Assert.Single(backup.History);
        Assert.Single(backup.Plays);
        Assert.Equal(3, backup.UnreadableSongs);
        Assert.Equal(1, backup.UnreadablePlaylists);
        Assert.Equal(true, backup.Settings["playback.flow"]);
        Assert.False(backup.Settings.ContainsKey("playback.autoplay"));
    }

    /// <summary>What a file says about collections this version doesn't know, or can't be read, is left out; a file from
    /// before there were any restores as before.</summary>
    [Fact]
    public void SharedRecordsThatCantBeReadAreLeftOut()
    {
        static SonglessBackup Read(string shared) => SonglessBackup.Decode($$"""{"version":2,"playlists":[]{{shared}}}""");
        var store = new SharedRecordStore(null);
        Assert.Equal(0, store.Restore(Read("").Shared));
        Assert.Equal(0, store.Restore(Read(""" ,"shared":[1] """).Shared));
        Assert.Equal(1, store.Restore(Read(""" ,"shared":{"later":{"a":{"b":1}},"folder":{"F":{"name":"A","created":1},"G":"x"},"place":7} """).Shared));
        Assert.Equal("A", store.Get(PlaylistFolders.Folders).Get("F")!.Name);
        Assert.DoesNotContain("shared", Read("").Encode());
    }

    /// <summary>A file without some keys (an older app's, or one written by hand) leaves this device's values alone,
    /// and this device's next backup carries them.</summary>
    [Fact]
    public void KeysLeftOutKeepTheDevicesValues()
    {
        var backup = SonglessBackup.Decode(Fixture("backup-iphone-v2"));
        string[] left = ["playback.skipSilence", "nowPlaying.lyricsStyle", "app.language", "eq.on", "eq.gains", "eq.preset", "playback.flowDefault"];
        var settings = backup.Settings.Where(p => !left.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value);
        var state = new BackupState { SkipSilence = true, LyricsStyle = "wave", Language = "pl" };
        state.Equalizer.Apply(EqualizerPreset.BassBoost);
        state.Flow.FlowDefault = new TransitionChoice { Style = TransitionStyle.Cut, Beats = 4 };
        Assert.Empty(BackupSettings.Read(settings, state));
        Assert.False(state.Autoplay); // in the file: taken
        var written = BackupSettings.Write(state);
        Assert.Equal(true, written["playback.skipSilence"]);
        Assert.Equal("wave", written["nowPlaying.lyricsStyle"]);
        Assert.Equal("pl", written["app.language"]);
        // A file from before the choice for SoundCloud's songs: the device's stays, and without one nothing is made up.
        var older = settings.Where(p => p.Key != "playback.soundCloudFallback").ToDictionary(p => p.Key, p => p.Value);
        var here = new BackupState { SoundCloudFallback = true };
        Assert.Empty(BackupSettings.Read(older, here));
        Assert.Equal(true, BackupSettings.Write(here)["playback.soundCloudFallback"]);
        Assert.False(BackupSettings.Write(new BackupState()).ContainsKey("playback.soundCloudFallback"));
        Assert.Equal("bassBoost", written["eq.preset"]);
        Assert.Equal("[6,5.5,4.5,2.5,1,0,0,0,0,0]", written["eq.gains"]);
        Assert.Contains("\"cut\"", (string)written["playback.flowDefault"]);
    }

    /// <summary>Flow's transitions and playlists made on this device stay: the backup's join them and win for the same
    /// song or pair.</summary>
    [Fact]
    public void TransitionsJoinTheOnesHere()
    {
        var backup = SonglessBackup.Decode(Fixture("backup-iphone-v2"));
        var state = new BackupState();
        state.Flow.SetTransition(new TransitionChoice { Style = TransitionStyle.Fade, Beats = 32 }, "spotify:mine");
        state.Flow.SetTransition(new TransitionChoice { Style = TransitionStyle.Cut, Beats = 4 }, "youtubeMusic:yt1");
        state.Flow.SetTransition(new TransitionChoice { Style = TransitionStyle.Echo, Beats = 8 }, "spotify:a", "spotify:b");
        state.Flow.FlowPlaylists.Add("spotify|PL9");
        Assert.Empty(BackupSettings.Read(backup.Settings, state));
        Assert.Equal(TransitionStyle.Fade, state.Flow.Transitions["spotify:mine"].Style);
        Assert.Equal(TransitionStyle.Echo, state.Flow.Transitions["youtubeMusic:yt1"].Style); // the backup's wins
        Assert.Equal(TransitionStyle.Echo, state.Flow.PairTransitions["spotify:a>spotify:b"].Style);
        Assert.Equal(MixEQ.SwapEnd, state.Flow.PairTransitions["youtubeMusic:yt1>soundcloud:sc1"].Mix!.EQ);
        Assert.Equal(["spotify|PL9", "youtubeMusic|PL123", "|mix:6A1F3C2E-0B7D-4E59-9C4A-1D2E3F405162"], state.Flow.FlowPlaylists);
        // The old Windows key joins too.
        const string flow = """{"flow":true,"flowDefault":{"style":"cut","beats":4},"transitions":{"youtubeMusic:a":{"style":"fade","beats":32}},"pairTransitions":{},"flowPlaylists":["youtubeMusic|PL9"]}""";
        BackupSettings.Read(new Dictionary<string, object> { [BackupKeys.LegacyWindowsFlow] = flow }, state);
        Assert.True(state.Flow.Transitions.ContainsKey("spotify:mine"));
        Assert.True(state.Flow.Transitions.ContainsKey("youtubeMusic:a"));
        Assert.Contains("spotify|PL9", state.Flow.FlowPlaylists);
    }

    /// <summary>Chosen Canvases and Keep Downloaded join what is here: the backup's Canvas wins for the same song, nothing
    /// is kept twice, and what can't be read is left out.</summary>
    [Fact]
    public void CanvasesAndKeptDownloadsJoinTheOnesHere()
    {
        var state = new BackupState();
        state.CanvasChoices["spotify:mine"] = new JsonObject { ["off"] = new JsonObject() };
        state.CanvasChoices["youtubeMusic:a"] = new JsonObject { ["off"] = new JsonObject() };
        // Windows keeps its own playlists' ids in lowercase.
        state.Kept.Add(new KeptCollection { Kind = "mix", ProviderID = "6a1f3c2e-0b7d-4e59-9c4a-1d2e3f405162", Title = "Mine" });
        var settings = new Dictionary<string, object>
        {
            ["canvas.choices.v1"] = """{"youtubeMusic:a":{"video":{"id":"v1","start":1,"length":8,"pan":0}},"spotify:b":{"someday":{}},"spotify:c":{"video":{"start":1}},"spotify:d":7}""",
            ["downloads.kept"] = """[{"kind":"mix","providerID":"6A1F3C2E-0B7D-4E59-9C4A-1D2E3F405162","title":"Mixed"},{"kind":"playlist","provider":"spotify","providerID":"p1","title":"P"},{"kind":"playlist","provider":"tape","providerID":"p2","title":"T"},{"kind":"album","providerID":"a1","title":"No service"},{"kind":"mix","providerID":"nope","title":""},5]""",
        };
        Assert.Empty(BackupSettings.Read(settings, state));
        Assert.Equal(["spotify:mine", "youtubeMusic:a"], state.CanvasChoices.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("v1", (string?)state.CanvasChoices["youtubeMusic:a"]["video"]!["id"]);
        Assert.Equal(["mix:6A1F3C2E-0B7D-4E59-9C4A-1D2E3F405162", "playlist:spotify:p1"], state.Kept.Select(k => k.Id));
        var written = BackupSettings.Write(state);
        Assert.Equal("""[{"kind":"mix","providerID":"6A1F3C2E-0B7D-4E59-9C4A-1D2E3F405162","title":"Mine"},{"kind":"playlist","provider":"spotify","providerID":"p1","title":"P"}]""", written["downloads.kept"]);
        // Nothing chosen and nothing kept: the keys stay out, as on the iPhone.
        var empty = BackupSettings.Write(new BackupState());
        Assert.False(empty.ContainsKey("canvas.choices.v1"));
        Assert.False(empty.ContainsKey("downloads.kept"));
        // Not JSON at all: left alone and named.
        Assert.Equal(["canvas.choices.v1", "downloads.kept"], BackupSettings.Read(new Dictionary<string, object> { ["canvas.choices.v1"] = "[]", ["downloads.kept"] = "{" }, state));
        Assert.Equal(2, state.Kept.Count);
    }

    /// <summary>The equalizer's gains and preset go together, as on the iPhone (BackupService.applyEqualizer).</summary>
    [Fact]
    public void TheEqualizersGainsAndPresetGoTogether()
    {
        // Unreadable gains take their preset with them.
        var state = new BackupState();
        state.Equalizer.Apply(EqualizerPreset.Vocal);
        Assert.Equal(["eq.gains"], BackupSettings.Read(new Dictionary<string, object> { ["eq.gains"] = "[1,2]", ["eq.preset"] = "rock" }, state));
        Assert.Equal("vocal", state.Equalizer.Preset);
        Assert.Equal(EqualizerPreset.Vocal.Gains(), state.Equalizer.Gains);
        // A preset alone brings its gains.
        BackupSettings.Read(new Dictionary<string, object> { ["eq.preset"] = "rock" }, state);
        Assert.Equal(EqualizerPreset.Rock.Gains(), state.Equalizer.Gains);
        // Gains are kept within ±12 dB in half-dB steps; without a preset they were set by hand.
        BackupSettings.Read(new Dictionary<string, object> { ["eq.gains"] = "[20,-30,1.26,0,0,0,0,0,0,0]" }, state);
        Assert.Equal(new double[] { 12, -12, 1.5, 0, 0, 0, 0, 0, 0, 0 }, state.Equalizer.Gains);
        Assert.Null(state.Equalizer.Preset);
    }

    [Fact]
    public void PlaysAreNotRestoredTwice()
    {
        var backup = SonglessBackup.Decode(Fixture("backup-iphone-v2"));
        var log = new PlayLog(null);
        var sent = 0;
        log.LocalChanged += () => sent++;
        // Already here: the same song within 90 s of one in the backup.
        log.Record(new PlayedTrack(backup.Plays[2].Track, backup.Plays[2].At.AddSeconds(40)));
        Assert.Equal(1, sent);
        Assert.Equal(2, log.Restore(backup.Plays));
        Assert.Equal(0, log.Restore(backup.Plays));
        Assert.Equal(3, log.Plays.Count);
        Assert.Equal(2, sent); // the hub hears of the new ones, once
        Assert.Equal(log.Plays.OrderBy(p => p.At).Select(p => p.Id), log.Plays.Select(p => p.Id));
    }

    [Fact]
    public void ReadsAVersionOneBackup()
    {
        // What the iPhone wrote before version 2: playback.* and canvas.* only, no plays, and a 1 that was written as true.
        const string json = """
        {
          "created" : "2026-11-30T18:04:11Z",
          "history" : [],
          "playlists" : [],
          "settings" : {
            "playback.crossfadeSeconds" : { "number" : { "_0" : 6 } },
            "playback.keepScreenOn" : { "bool" : { "_0" : true } },
            "playback.volume" : { "number" : { "_0" : 1 } }
          },
          "version" : 1
        }
        """;
        var backup = SonglessBackup.Decode(json);
        Assert.Equal(1, backup.Version);
        Assert.Empty(backup.Plays);
        var state = new BackupState { Volume = 0.5, LyricsStyle = "wave" };
        Assert.Empty(BackupSettings.Read(backup.Settings, state));
        Assert.Equal(6, state.CrossfadeSeconds);
        Assert.Equal(1, state.KeepScreenOnMinutes);
        Assert.Equal(1, state.Volume);
        Assert.Equal("wave", state.LyricsStyle); // not in the file: kept
    }

    [Fact]
    public void ReadsTheOldWindowsFlowKey()
    {
        const string flow = """{"flow":true,"flowDefault":{"style":"cut","beats":4},"transitions":{"youtubeMusic:a":{"style":"fade","beats":32}},"pairTransitions":{},"flowPlaylists":["youtubeMusic|PL9"]}""";
        var settings = new Dictionary<string, object> { [BackupKeys.LegacyWindowsFlow] = flow };
        var state = new BackupState();
        Assert.Empty(BackupSettings.Read(settings, state));
        Assert.True(state.Flow.Flow);
        Assert.Equal(TransitionStyle.Cut, state.Flow.FlowDefault.Style);
        Assert.Equal(32, state.Flow.Transitions["youtubeMusic:a"].Beats);
        Assert.Equal(["youtubeMusic|PL9"], state.Flow.FlowPlaylists);
        // The new keys win over the old one.
        settings["playback.flow"] = false;
        var state2 = new BackupState();
        BackupSettings.Read(settings, state2);
        Assert.False(state2.Flow.Flow);
    }

    [Fact]
    public void BadValuesAreLeftAlone()
    {
        var settings = new Dictionary<string, object>
        {
            ["playback.flowDefault"] = "{not json",
            ["eq.gains"] = "[1,2,3]",
            ["playback.flowPlaylists"] = "[1,2]",
            ["playback.autoplay"] = "yes",
            ["mixes.removed"] = "{\"not a uuid\":5}",
        };
        var state = new BackupState();
        var skipped = BackupSettings.Read(settings, state);
        Assert.Equal(["eq.gains", "playback.autoplay", "playback.flowDefault", "playback.flowPlaylists"], skipped.Order(StringComparer.Ordinal));
        Assert.Equal(TransitionStyle.Auto, state.Flow.FlowDefault.Style);
        Assert.Equal(EqualizerPreset.Flat.Gains(), state.Equalizer.Gains);
        Assert.True(state.Autoplay);
        Assert.Empty(state.RemovedMixes);
    }

    [Fact]
    public void ForgottenHistoryAndRemovalsJoinWhatIsHere()
    {
        var state = new BackupState();
        state.HistoryForgetting.ForgetAll(DateTimeOffset.FromUnixTimeSeconds(2_000));
        state.HistoryForgetting.Forget([new PlayedTrack(MakeTracks(1)[0], DateTimeOffset.FromUnixTimeSeconds(5_000))]);
        var here = Guid.NewGuid();
        state.RemovedMixes[here] = DateTimeOffset.FromUnixTimeSeconds(9_000);
        var settings = new Dictionary<string, object>
        {
            ["history.clearedAt"] = 1_000.0,
            ["history.forgotten"] = "[\"spotify:x0@6000.5\"]",
            ["mixes.removed"] = $"{{\"{here.ToString().ToUpperInvariant()}\":8000}}",
        };
        BackupSettings.Read(settings, state);
        Assert.Equal(2_000, state.HistoryForgetting.ClearedAt); // the later clear stays
        Assert.Equal(["youtubeMusic:t0@5000", "spotify:x0@6000.5"], state.HistoryForgetting.Forgotten);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(9_000), state.RemovedMixes[here]);
        // The iPhone's fractions of a second are understood.
        var spotify = MakeTracks(1, "x", ProviderId.Spotify)[0];
        Assert.True(state.HistoryForgetting.IsForgotten(new PlayedTrack(spotify, DateTimeOffset.FromUnixTimeSeconds(6_100))));
    }

    /// <summary>A song taken out of History (its last play) stays out with its earlier plays and the 10 minutes after;
    /// a later play brings it back. The iPhone's HistoryForgetting has the same rule, since a backup carries the list.</summary>
    [Fact]
    public void ForgettingASongForgetsItsEarlierPlays()
    {
        var forgetting = new HistoryForgetting { Forgotten = ["spotify:x0@6000.25"] };
        var spotify = MakeTracks(1, "x", ProviderId.Spotify)[0];
        bool Forgotten(long at) => forgetting.IsForgotten(new PlayedTrack(spotify, DateTimeOffset.FromUnixTimeSeconds(at)));
        Assert.True(Forgotten(1_000)); // played earlier that day
        Assert.True(Forgotten(6_000));
        Assert.True(Forgotten(6_500)); // Spotify's clock a few minutes off
        Assert.False(Forgotten(6_700)); // played again later
    }

    [Fact]
    public void RemovalsDontTouchPlaylistsThatAreHere()
    {
        var now = new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
        var store = new MixStore(null, () => now);
        var mine = store.Create("Mine");
        var gone = Guid.NewGuid();
        store.MergeRemoved(new Dictionary<Guid, DateTimeOffset> { [mine.Id] = now, [gone] = now.AddDays(-1) });
        Assert.NotNull(store.Get(mine.Id));
        Assert.False(store.Removed.ContainsKey(mine.Id));
        Assert.Equal(now.AddDays(-1), store.Removed[gone]);
        Assert.False(store.ApplyRemote(new Mix { Id = gone, Title = "Back?", Updated = now.AddDays(-2) }));
    }

    /// <summary>The iPhone's list (iOS/OpenMusic/Settings/BackupService.swift) and this one are the same, and
    /// docs/backup.md names every key.</summary>
    [Fact]
    public void TheKeyListIsTheIPhones()
    {
        var root = RepoRoot();
        var swift = File.ReadAllText(Path.Combine(root, "iOS", "OpenMusic", "Settings", "BackupService.swift"));
        var begin = swift.IndexOf("// backup-keys:begin", StringComparison.Ordinal);
        var end = swift.IndexOf("// backup-keys:end", StringComparison.Ordinal);
        Assert.True(begin >= 0 && end > begin, "BackupService.swift lost its backup-keys markers");
        var iPhone = Regex.Matches(swift[begin..end], @"\.init\(""([^""]+)"",\s*\.(\w+)(?:,\s*only:\s*\.(\w+))?\)")
            .Select(m => $"{m.Groups[1].Value} {m.Groups[2].Value.ToLowerInvariant()} {(m.Groups[3].Success ? m.Groups[3].Value.ToLowerInvariant() : "both")}")
            .ToList();
        var windows = BackupKeys.All.Select(k => $"{k.Name} {k.Kind.ToString().ToLowerInvariant()} {k.Only.ToString().ToLowerInvariant()}").ToList();
        Assert.Equal(windows, iPhone);

        var doc = File.ReadAllText(Path.Combine(root, "docs", "backup.md"));
        Assert.All(BackupKeys.All, k => Assert.Contains($"`{k.Name}`", doc));
    }

    // MARK: Helpers

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "docs", "backup.md")) && Directory.Exists(Path.Combine(dir.FullName, "iOS"))) return dir.FullName;
        throw new DirectoryNotFoundException("the repository root (docs/backup.md) above " + AppContext.BaseDirectory);
    }

    /// <summary>The same backup: the same JSON once the settings that hold JSON are read as JSON (key order and number
    /// spelling don't matter), except the keys only Windows writes, which must be there.</summary>
    private static void AssertSameBackup(string expected, string actual, string[] windowsOnly)
    {
        var a = Normalize(JsonNode.Parse(expected)!);
        var b = Normalize(JsonNode.Parse(actual)!);
        var settings = b["settings"]!.AsObject();
        foreach (var key in windowsOnly)
        {
            Assert.True(settings.ContainsKey(key), $"{key} missing");
            settings.Remove(key);
        }
        var differences = new List<string>();
        Compare(a, b, "$", differences);
        Assert.True(differences.Count == 0, string.Join("\n", differences) + "\n\n" + actual);
    }

    private static JsonNode Normalize(JsonNode root)
    {
        var settings = root["settings"]!.AsObject();
        foreach (var key in BackupKeys.All.Where(k => k.Kind is BackupValueKind.Data or BackupValueKind.Strings or BackupValueKind.Numbers or BackupValueKind.SecondsById))
        {
            if (settings[key.Name]?["text"]?["_0"] is not JsonValue text) continue;
            settings[key.Name] = new JsonObject { ["json"] = JsonNode.Parse(text.GetValue<string>()) };
        }
        return root;
    }

    private static void Compare(JsonNode? a, JsonNode? b, string path, List<string> differences)
    {
        switch (a, b)
        {
            case (null, null):
                return;
            case (JsonObject x, JsonObject y):
                foreach (var key in x.Select(p => p.Key).Union(y.Select(p => p.Key)))
                {
                    if (!x.ContainsKey(key)) differences.Add($"{path}.{key}: only in Windows' backup");
                    else if (!y.ContainsKey(key)) differences.Add($"{path}.{key}: missing from Windows' backup");
                    else Compare(x[key], y[key], $"{path}.{key}", differences);
                }
                return;
            case (JsonArray x, JsonArray y):
                if (x.Count != y.Count) differences.Add($"{path}: {x.Count} items, Windows {y.Count}");
                else for (var i = 0; i < x.Count; i++) Compare(x[i], y[i], $"{path}[{i}]", differences);
                return;
            case (JsonValue x, JsonValue y):
                if (x.GetValueKind() == JsonValueKind.Number && y.GetValueKind() == JsonValueKind.Number)
                {
                    if (x.GetValue<double>() != y.GetValue<double>()) differences.Add($"{path}: {x} vs {y}");
                }
                else if (x.ToJsonString() != y.ToJsonString()) differences.Add($"{path}: {x.ToJsonString()} vs {y.ToJsonString()}");
                return;
            default:
                differences.Add($"{path}: {a?.ToJsonString()} vs {b?.ToJsonString()}");
                return;
        }
    }
}
