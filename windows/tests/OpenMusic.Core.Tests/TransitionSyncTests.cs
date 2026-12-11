using System.Text.Json;
using System.Text.Json.Nodes;
using OpenMusic.Core.Library;
using static OpenMusic.Core.Tests.T;

namespace OpenMusic.Core.Tests;

/// <summary>Flow's transitions on the hub (collection "transition", hub/PROTOCOL.md 7a): the ledger's newest-wins rules,
/// no echo, removals, transitions from before the ledger, and the record data being the backup's TransitionChoice JSON.
/// The Swift twin is Tests/SonglessLogicTests/TransitionSyncTests.swift; both read Fixtures/swift/transition-sync.json.</summary>
public class TransitionSyncTests
{
    private const long T0 = 1_773_518_400_000;

    private static readonly TransitionChoice Echo = new() { Style = TransitionStyle.Echo, Beats = 4, OutShift = -2 };
    private static readonly TransitionChoice Blend = new() { Style = TransitionStyle.Blend, Beats = 16 };
    private static readonly TransitionChoice Cut = new() { Style = TransitionStyle.Cut, Beats = 8 };

    private sealed class Clock
    {
        public long Now { get; set; } = T0;
    }

    /// <summary>Settings with a ledger watching them, as the app wires it (every change is looked at, then saved).</summary>
    private static (FlowSettings Flow, TransitionLedger Ledger, Clock Clock) Watched(TransitionSyncState? state = null, Action<FlowSettings>? before = null)
    {
        var clock = new Clock();
        var flow = new FlowSettings();
        before?.Invoke(flow);
        var ledger = new TransitionLedger(state, () => clock.Now);
        ledger.Observe(flow);
        flow.Changed = () => ledger.Observe(flow);
        return (flow, ledger, clock);
    }

    private static SharedRecord Record(string id, long at, TransitionChoice? choice) =>
        choice is null ? SharedRecords.TransitionRemoval(id, at) : SharedRecords.ForTransition(id, at, choice);

    // MARK: The shared fixture

    private static JsonObject SharedFixture() =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "swift", "transition-sync.json")))!.AsObject();

    [Fact]
    public void TheRulesMatchTheIPhones()
    {
        var rules = SharedFixture()["rules"]!.AsArray();
        Assert.True(rules.Count >= 10);
        foreach (var rule in rules)
        {
            var name = (string)rule!["name"]!;
            long? changed = rule["changed"] is { } c ? (long)c : null;
            long? removed = rule["removed"] is { } r ? (long)r : null;
            var takes = TransitionLedger.Takes((long)rule["updatedAt"]!, (bool)rule["deleted"]!, changed, removed);
            Assert.True(takes == (bool)rule["takes"]!, name);
        }
    }

    [Fact]
    public void TheiPhonesRecordsReadAndWriteTheSame()
    {
        var records = SharedFixture()["records"]!.AsArray();
        var (flow, ledger, _) = Watched();
        var shared = records.Select(r => new SharedRecord((string)r!["collection"]!, (string)r["id"]!, (long)r["updatedAt"]!,
            r["deleted"] is { } d && (bool)d, r["data"]?.DeepClone())).ToList();
        Assert.Equal(2, ledger.Apply(flow, [.. shared, Record("song:spotify:c", 1, Cut)]));
        Assert.Equal(Echo, flow.TransitionAfter("youtubeMusic:yt1"));
        var pair = flow.TransitionBetween("youtubeMusic:a", "spotify:b");
        Assert.Equal((TransitionStyle.Blend, 8, 4), (pair!.Style, pair.Beats, pair.InShift));
        Assert.Equal(MixVolume.Overlap, pair.Mix!.Volume);
        Assert.Equal(2, pair.Mix.CustomEQ!.A.Points.Count);
        Assert.Null(flow.TransitionAfter("spotify:c"));
        Assert.Equal(1_773_518_520_000, ledger.Removals["song:spotify:c"]);

        // Written back, each record's data is the iPhone's JSON.
        foreach (var record in shared.Where(r => !r.Deleted))
        {
            var (kind, key) = TransitionLedger.Parse(record.Id)!.Value;
            var choice = kind == TransitionKind.Song ? flow.Transitions[key] : flow.PairTransitions[key];
            Assert.True(JsonNode.DeepEquals(record.Data, SharedRecords.ForTransition(record.Id, record.UpdatedAt, choice).Data), record.Id);
        }
    }

    /// <summary>A record's data is the TransitionChoice JSON the backup keeps (docs/backup.md), byte for byte.</summary>
    [Fact]
    public void RecordDataIsTheBackupsTransitionJson()
    {
        var backup = SonglessBackup.Decode(Fixture("backup-iphone-v2"));
        var text = (string)backup.Settings["playback.transitions"];
        var transitions = JsonSerializer.Deserialize(text, FlowJsonContext.Default.DictionaryStringTransitionChoice)!;
        var inBackup = JsonNode.Parse(text)!.AsObject();
        foreach (var (song, choice) in transitions)
        {
            var record = SharedRecords.ForTransition(TransitionLedger.Id(TransitionKind.Song, song), T0, choice);
            Assert.Equal(TransitionLedger.Collection, record.Collection);
            Assert.Equal("song:" + song, record.Id);
            Assert.Equal(inBackup[song]!.ToJsonString(), record.Data!.ToJsonString());
            Assert.Equal(choice, SharedRecords.TransitionFrom(record.Data));
        }
        // The pair key keeps its ">" (not >), as the iPhone writes it.
        var mix = JsonSerializer.Deserialize(Fixture("swift/transition-choice"), FlowJsonContext.Default.TransitionChoice)!;
        Assert.Equal(Fixture("swift/transition-choice").Trim(), SharedRecords.ForTransition("pair:a>b", T0, mix).Data!.ToJsonString());
    }

    [Fact]
    public void NumbersTheIPhoneSendsAsDoublesStillRead()
    {
        var data = JsonNode.Parse("""{"style":"blend","beats":16.0,"outShift":-2.0,"mix":{"volume":"even","eq":"none","filter":"none","effect":"none","customVolume":{"a":{"points":[{"x":0.0,"y":1.0},{"x":0.5,"y":0.25}]},"b":{"points":[]}}}}""");
        var choice = SharedRecords.TransitionFrom(data);
        Assert.NotNull(choice);
        Assert.Equal((16, -2), (choice!.Beats, choice.OutShift));
        Assert.Equal(0.25, choice.Mix!.CustomVolume!.A.Points[1].Y);
        Assert.Null(SharedRecords.TransitionFrom(JsonNode.Parse("""{"style":"fromTheFuture","beats":16}""")));
        Assert.Null(SharedRecords.TransitionFrom(JsonNode.Parse("""[1,2]""")));
    }

    [Fact]
    public void RecordIdsNameTheKind()
    {
        Assert.Equal("song:youtubeMusic:x", TransitionLedger.Id(TransitionKind.Song, "youtubeMusic:x"));
        Assert.Equal("pair:youtubeMusic:x>spotify:y", TransitionLedger.Id(TransitionKind.Pair, FlowSettings.PairKey("youtubeMusic:x", "spotify:y")));
        Assert.Equal((TransitionKind.Pair, "a>b"), TransitionLedger.Parse("pair:a>b"));
        Assert.Equal((TransitionKind.Song, "youtubeMusic:x"), TransitionLedger.Parse("song:youtubeMusic:x"));
        Assert.Null(TransitionLedger.Parse("mood:x"));
        Assert.Null(TransitionLedger.Parse("song:"));
        Assert.Null(TransitionLedger.Parse("song"));
    }

    // MARK: Changes here

    [Fact]
    public void ChangesAndResetsHereGetTheirTimeAndGoOut()
    {
        var (flow, ledger, clock) = Watched();
        var local = 0;
        ledger.LocalChanged += () => local++;
        flow.SetTransition(Echo, "youtubeMusic:a");
        clock.Now += 1000;
        flow.SetTransition(Blend, "youtubeMusic:a", "youtubeMusic:b");
        Assert.Equal(2, local);
        Assert.Equal(T0, ledger.Changes["song:youtubeMusic:a"]);
        Assert.Equal(T0 + 1000, ledger.Changes["pair:youtubeMusic:a>youtubeMusic:b"]);

        var pending = ledger.Pending(new Dictionary<string, long>(), flow);
        Assert.Equal(["song:youtubeMusic:a", "pair:youtubeMusic:a>youtubeMusic:b"], pending.Select(r => r.Id));
        Assert.Equal("""{"style":"echo","beats":4,"outShift":-2}""", pending[0].Data!.ToJsonString());

        // A reset is a removal, later than the change it undoes, even when the clock went back.
        clock.Now = T0 - 5000;
        flow.SetTransition(null, "youtubeMusic:a");
        Assert.False(ledger.Changes.ContainsKey("song:youtubeMusic:a"));
        Assert.Equal(T0 + 1, ledger.Removals["song:youtubeMusic:a"]);
        var removal = Assert.Single(ledger.Pending(new Dictionary<string, long> { ["pair:youtubeMusic:a>youtubeMusic:b"] = T0 + 1000 }, flow));
        Assert.True(removal.Deleted);
        Assert.Null(removal.Data);

        // Set again: a change after the removal, and the removal is gone.
        clock.Now = T0 + 2000;
        flow.SetTransition(Cut, "youtubeMusic:a");
        Assert.Equal(T0 + 2000, ledger.Changes["song:youtubeMusic:a"]);
        Assert.False(ledger.Removals.ContainsKey("song:youtubeMusic:a"));

        // Settings changes that aren't transitions send nothing.
        local = 0;
        flow.Flow = true;
        flow.Changed!();
        Assert.Equal(0, local);
    }

    [Fact]
    public void TransitionsFromBeforeTheLedgerGoOutOnceWithTheOldestTime()
    {
        var state = new TransitionSyncState();
        var (flow, ledger, _) = Watched(state, f =>
        {
            f.Transitions["youtubeMusic:old"] = Echo;
            f.PairTransitions["youtubeMusic:a>youtubeMusic:b"] = Blend;
        });
        Assert.Equal(TransitionLedger.LegacyStamp, ledger.Changes["song:youtubeMusic:old"]);
        Assert.Equal(TransitionLedger.LegacyStamp, ledger.Changes["pair:youtubeMusic:a>youtubeMusic:b"]);
        var known = new Dictionary<string, long>();
        var pending = ledger.Pending(known, flow);
        Assert.All(pending, r => Assert.Equal(TransitionLedger.LegacyStamp, r.UpdatedAt));
        foreach (var r in pending) known[r.Id] = r.UpdatedAt;
        Assert.Empty(ledger.Pending(known, flow));

        // Another device's change of it, from any time since, wins (the catch-up comes before the send).
        Assert.Equal(1, ledger.Apply(flow, [Record("song:youtubeMusic:old", T0, Cut)]));
        Assert.Equal(Cut, flow.TransitionAfter("youtubeMusic:old"));

        // The next launch keeps the times it saved.
        var again = new TransitionLedger(state, () => T0 + 99);
        Assert.False(again.Observe(flow));
        Assert.Equal(T0, again.Changes["song:youtubeMusic:old"]);
    }

    [Fact]
    public void ALaunchForgetsTimesOfTransitionsThatAreGone()
    {
        var state = new TransitionSyncState();
        state.Changes["song:youtubeMusic:gone"] = T0;
        state.Removals["song:youtubeMusic:back"] = T0;
        var (flow, ledger, _) = Watched(state, f => f.Transitions["youtubeMusic:back"] = Echo);
        Assert.False(ledger.Changes.ContainsKey("song:youtubeMusic:gone"));
        Assert.False(ledger.Removals.ContainsKey("song:youtubeMusic:gone"));
        // Set again while nothing watched, after its reset: a change of now, later than the reset.
        Assert.Equal(T0 + 1, ledger.Changes["song:youtubeMusic:back"]);
        Assert.False(ledger.Removals.ContainsKey("song:youtubeMusic:back"));
        Assert.Equal(Echo, flow.TransitionAfter("youtubeMusic:back"));
    }

    // MARK: Another device's changes

    [Fact]
    public void NewerRecordsWinOlderOnesAreDropped()
    {
        var (flow, ledger, clock) = Watched();
        flow.SetTransition(Echo, "youtubeMusic:a");
        Assert.Equal(0, ledger.Apply(flow, [Record("song:youtubeMusic:a", T0 - 1, Cut)]));
        Assert.Equal(Echo, flow.TransitionAfter("youtubeMusic:a"));
        Assert.Equal(1, ledger.Apply(flow, [Record("song:youtubeMusic:a", T0 + 10, Cut)]));
        Assert.Equal(Cut, flow.TransitionAfter("youtubeMusic:a"));
        Assert.Equal(T0 + 10, ledger.Changes["song:youtubeMusic:a"]);

        // A newer edit here wins over what came in, even with this device's clock behind.
        clock.Now = T0;
        flow.SetTransition(Blend, "youtubeMusic:a");
        Assert.Equal(T0 + 11, ledger.Changes["song:youtubeMusic:a"]);
        Assert.Equal(0, ledger.Apply(flow, [Record("song:youtubeMusic:a", T0 + 10, Cut)]));
        Assert.Equal(Blend, flow.TransitionAfter("youtubeMusic:a"));
    }

    [Fact]
    public void OnATieTheHubsCopyAndRemovalsWin()
    {
        var (flow, ledger, _) = Watched();
        flow.SetTransition(Echo, "youtubeMusic:a");
        flow.SetTransition(Echo, "youtubeMusic:b");
        Assert.Equal(1, ledger.Apply(flow, [Record("song:youtubeMusic:a", T0, Cut)]));
        Assert.Equal(Cut, flow.TransitionAfter("youtubeMusic:a"));
        Assert.Equal(1, ledger.Apply(flow, [Record("song:youtubeMusic:b", T0, null)]));
        Assert.Null(flow.TransitionAfter("youtubeMusic:b"));
        // A reset here stays against a transition of the same moment.
        Assert.Equal(0, ledger.Apply(flow, [Record("song:youtubeMusic:b", T0, Blend)]));
        Assert.Null(flow.TransitionAfter("youtubeMusic:b"));
    }

    [Fact]
    public void ARemovalResetsTheTransitionHereAndIsKept()
    {
        var (flow, ledger, _) = Watched();
        flow.SetTransition(Echo, "youtubeMusic:a", "youtubeMusic:b");
        Assert.Equal(1, ledger.Apply(flow, [Record("pair:youtubeMusic:a>youtubeMusic:b", T0 + 5, null)]));
        Assert.Null(flow.TransitionBetween("youtubeMusic:a", "youtubeMusic:b"));
        Assert.Equal(T0 + 5, ledger.Removals["pair:youtubeMusic:a>youtubeMusic:b"]);
        // A device that was away sends its older one: it stays reset.
        Assert.Equal(0, ledger.Apply(flow, [Record("pair:youtubeMusic:a>youtubeMusic:b", T0 + 1, Echo)]));
        Assert.Null(flow.TransitionBetween("youtubeMusic:a", "youtubeMusic:b"));
        // A removal of one this device never had is remembered, so an older copy can't bring it.
        Assert.Equal(0, ledger.Apply(flow, [Record("song:spotify:never", T0, null)]));
        Assert.Equal(T0, ledger.Removals["song:spotify:never"]);
        Assert.Equal(0, ledger.Apply(flow, [Record("song:spotify:never", T0 - 1, Echo)]));
        Assert.Null(flow.TransitionAfter("spotify:never"));
    }

    [Fact]
    public void WhatCameFromTheHubIsntSentBack()
    {
        var (flow, ledger, _) = Watched();
        var local = 0;
        var saves = 0;
        ledger.LocalChanged += () => local++;
        flow.Changed = () =>
        {
            ledger.Observe(flow);
            saves++;
        };
        var sync = new LibrarySync(new MixStore(null), new PlayLog(null), null, transitions: ledger, flow: flow);
        sync.Apply([
            Record("song:youtubeMusic:a", T0, Echo),
            Record("pair:youtubeMusic:a>youtubeMusic:b", T0 + 1, Blend),
            Record("song:youtubeMusic:c", T0 + 2, null),
            new SharedRecord("transition", "mood:x", T0, Data: new JsonObject()), // a kind this version doesn't know
            new SharedRecord("transition", "song:youtubeMusic:bad", T0, Data: JsonNode.Parse("""{"style":"warp","beats":4}""")),
        ]);
        Assert.Equal(Echo, flow.TransitionAfter("youtubeMusic:a"));
        Assert.Equal(Blend, flow.TransitionBetween("youtubeMusic:a", "youtubeMusic:b"));
        Assert.Null(flow.TransitionAfter("youtubeMusic:bad"));
        Assert.Equal(0, local);
        Assert.Equal(1, saves); // one save for the whole page
        Assert.Empty(sync.PendingTransitions());

        // The same records again (a catch-up from an older revision) change nothing.
        sync.Apply([Record("song:youtubeMusic:a", T0, Echo)]);
        Assert.Equal(0, local);
        Assert.Empty(sync.PendingTransitions());

        // An edit here goes out, and only that one.
        flow.SetTransition(Cut, "youtubeMusic:a");
        Assert.Equal(1, local);
        var batch = Assert.Single(sync.PendingTransitions());
        Assert.Equal("song:youtubeMusic:a", Assert.Single(batch).Id);
        sync.Sent(batch);
        Assert.Empty(sync.PendingTransitions());
    }

    [Fact]
    public void TheCapsPushOutTheOldestWithoutResettingThemElsewhere()
    {
        var (flow, ledger, _) = Watched(before: f =>
        {
            for (var i = 0; i < TransitionLedger.MaxSongs; i++) f.Transitions[$"youtubeMusic:s{i}"] = Echo;
        });
        Assert.Equal(1, ledger.Apply(flow, [Record("song:youtubeMusic:new", T0, Cut)]));
        Assert.Equal(TransitionLedger.MaxSongs, flow.Transitions.Count);
        Assert.Equal(Cut, flow.TransitionAfter("youtubeMusic:new"));
        Assert.Empty(ledger.Removals);
        Assert.Equal(TransitionLedger.MaxSongs, ledger.Changes.Count(p => p.Key.StartsWith("song:", StringComparison.Ordinal)));

        // An edit here past the cap: the pushed-out one isn't sent as a reset.
        flow.SetTransition(Blend, "youtubeMusic:mine");
        Assert.Empty(ledger.Removals);
        Assert.DoesNotContain(ledger.Pending(new Dictionary<string, long>(), flow), r => r.Deleted);
    }

    [Fact]
    public void OverTheCapAResetIsStillAResetEverywhere()
    {
        var (flow, ledger, clock) = Watched(before: f =>
        {
            for (var i = 0; i < TransitionLedger.MaxSongs; i++) f.Transitions[$"youtubeMusic:s{i}"] = Echo;
        });
        // A restored backup joins its transitions without the cap.
        for (var i = 0; i < 500; i++) flow.Transitions[$"youtubeMusic:b{i}"] = Blend;
        flow.Changed?.Invoke();
        Assert.Equal(TransitionLedger.MaxSongs + 500, flow.Transitions.Count);

        // Set back to the default: a reset the other devices take too, though the list is still over the cap.
        clock.Now = T0 + 1;
        flow.SetTransition(null, "youtubeMusic:s3");
        Assert.Equal(T0 + 1, ledger.Removals["song:youtubeMusic:s3"]);
        Assert.Contains(ledger.Pending(new Dictionary<string, long>(), flow), r => r.Id == "song:youtubeMusic:s3" && r.Deleted);

        // One set here takes off the oldest to make room: not a reset.
        clock.Now = T0 + 2;
        flow.SetTransition(Cut, "youtubeMusic:mine");
        Assert.Single(ledger.Removals);
        Assert.Equal(TransitionLedger.MaxSongs + 499, flow.Transitions.Count);

        // Records from another device past the cap: what makes room for them isn't a reset either.
        Assert.Equal(1, ledger.Apply(flow, [Record("song:youtubeMusic:theirs", T0 + 3, Echo)]));
        Assert.Equal(TransitionLedger.MaxSongs + 499, flow.Transitions.Count);
        Assert.Equal(Echo, flow.TransitionAfter("youtubeMusic:theirs"));
        Assert.Single(ledger.Removals);
    }

    [Fact]
    public void RemovalsAreCapped()
    {
        var (flow, ledger, _) = Watched();
        var records = Enumerable.Range(0, TransitionLedger.MaxRemovals + 10).Select(i => Record($"song:youtubeMusic:r{i}", T0 + i, null)).ToList();
        ledger.Apply(flow, records);
        Assert.Equal(TransitionLedger.MaxRemovals, ledger.Removals.Count);
        Assert.False(ledger.Removals.ContainsKey("song:youtubeMusic:r0"));
        Assert.True(ledger.Removals.ContainsKey($"song:youtubeMusic:r{TransitionLedger.MaxRemovals + 9}"));
    }

    [Fact]
    public void IdsTheHubWouldRefuseStayHere()
    {
        var (flow, ledger, _) = Watched();
        flow.SetTransition(Echo, "youtubeMusic:" + new string('x', 300));
        flow.SetTransition(Echo, "youtubeMusic:short");
        Assert.Equal("song:youtubeMusic:short", Assert.Single(ledger.Pending(new Dictionary<string, long>(), flow)).Id);
    }

    [Fact]
    public void TheHubsTimesAreKeptPerHubAndPrunedWithTheLedger()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"library-{Guid.NewGuid():N}");
        var path = Path.Combine(directory, LibrarySync.StateFileName("hub-1"));
        try
        {
            var (flow, ledger, _) = Watched();
            var sync = new LibrarySync(new MixStore(null), new PlayLog(null), path, transitions: ledger, flow: flow);
            flow.SetTransition(Echo, "youtubeMusic:a");
            var batch = Assert.Single(sync.PendingTransitions());
            sync.Sent(batch);
            sync.Apply([Record("mood:x", T0, Echo)]);
            sync.SetRevision(7);
            var reopened = new LibrarySync(new MixStore(null), new PlayLog(null), path, transitions: ledger, flow: flow);
            Assert.Equal(T0, reopened.KnownTransitions["song:youtubeMusic:a"]);
            Assert.False(reopened.KnownTransitions.ContainsKey("mood:x"));
            Assert.Empty(reopened.PendingTransitions());
            // Another hub hasn't got it.
            var other = new LibrarySync(new MixStore(null), new PlayLog(null), null, transitions: ledger, flow: flow);
            Assert.Single(Assert.Single(other.PendingTransitions()));
            // Without the ledger (an older caller), transitions are left alone.
            var without = new LibrarySync(new MixStore(null), new PlayLog(null), null);
            without.Apply([Record("song:youtubeMusic:a", T0 + 50, Cut)]);
            Assert.Equal(Echo, flow.TransitionAfter("youtubeMusic:a"));
            Assert.Empty(without.PendingTransitions());
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }
}
