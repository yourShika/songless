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
    /// <summary>An iPhone backup (version 2, every key) → restored into Windows' stores → Windows' backup: the same
    /// playlists, history, plays and settings, plus only Windows' own volume.</summary>
    [Fact]
    public void AnIPhoneBackupComesBackTheSame()
    {
        var text = Fixture("backup-iphone-v2");
        var backup = SonglessBackup.Decode(text);
        Assert.Equal(2, backup.Version);
        Assert.Equal(3, backup.Plays.Count);

        // Restore, as the app does.
        var mixes = new MixStore(null, () => backup.Created);
        var log = new PlayLog(null);
        var state = new BackupState();
        mixes.Restore(backup.Playlists);
        Assert.Equal(3, log.Restore(backup.Plays));
        Assert.Empty(BackupSettings.Read(backup.Settings, state));
        mixes.MergeRemoved(state.RemovedMixes);

        // What Windows took.
        Assert.False(state.Autoplay);
        Assert.Equal("gentle", state.CrossfadeCurve);
        Assert.Equal(45, state.SleepTimerMinutes);
        Assert.Equal(10, state.KeepScreenOnMinutes);
        Assert.True(state.Flow.Flow);
        Assert.Equal(TransitionStyle.Blend, state.Flow.FlowDefault.Style);
        Assert.Equal(8, state.Flow.FlowDefault.Beats);
        Assert.Equal(-2, state.Flow.Transitions["youtubeMusic:yt1"].OutShift);
        Assert.Equal(MixEQ.SwapEnd, state.Flow.PairTransitions["youtubeMusic:yt1>soundcloud:sc1"].Mix!.EQ);
        Assert.Contains("youtubeMusic|PL123", state.Flow.FlowPlaylists);
        Assert.True(state.Equalizer.IsOn);
        Assert.Equal("rock", state.Equalizer.Preset);
        Assert.Equal(4.5, state.Equalizer.Gains[0]);
        Assert.Equal("glow", state.LyricsStyle);
        Assert.False(state.SongColoredProgress);
        Assert.True(state.DownloadLiked);
        Assert.Equal("de", state.Language);
        Assert.Equal(1795514400, state.HistoryForgetting.ClearedAt);
        Assert.Equal(2, state.HistoryForgetting.Forgotten.Count);
        Assert.Equal(true, state.Carried["downloads.cellular"]);
        Assert.True(mixes.Removed.ContainsKey(Guid.Parse("0B5E2C1A-1111-4222-8333-444455556666")));
        Assert.All(log.Plays, p => Assert.Null(p.Synced));

        // Windows' backup.
        state.RemovedMixes = mixes.Removed.ToDictionary();
        var again = new SonglessBackup
        {
            Created = backup.Created,
            Playlists = mixes.All,
            History = backup.History,
            Plays = log.Plays,
            Settings = BackupSettings.Write(state),
        };
        var written = again.Encode();
        AssertSameBackup(text, written, windowsOnly: ["playback.volume"]);

        // And the iPhone's reading of it would be the same again: decode, restore, write.
        var third = SonglessBackup.Decode(written);
        var state2 = new BackupState();
        Assert.Empty(BackupSettings.Read(third.Settings, state2));
        Assert.Equal(true, state2.Carried["downloads.cellular"]);
        Assert.Equal(written, (again with { Settings = BackupSettings.Write(state2) }).Encode());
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
