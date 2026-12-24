using System.Text.Json.Nodes;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using static OpenMusic.Core.Tests.MixMergeTests;

namespace OpenMusic.Core.Tests;

/// <summary>Plays taken out of the statistics, here and on other devices. The iPhone's twin is PlayRemovalsTests in
/// MixMergeTests.swift; both read Fixtures/play-removals.json.</summary>
public class PlayRemovalsTests
{
    /// <summary>"a@1000", or "a@1000/5001" when put back.</summary>
    private static PlayLog.Play Play(string text)
    {
        var parts = text.Split('/');
        var id = parts[0].Split('@');
        return new PlayLog.Play
        {
            Track = Song(id[0]), At = At(long.Parse(id[1])), Seconds = 100, Restored = parts.Length > 1 ? At(long.Parse(parts[1])) : null,
        };
    }

    private static string Text(PlayLog.Play play) =>
        $"{play.Track.ProviderID}@{play.Second}" + (play.Restored is { } at ? $"/{at.ToUnixTimeSeconds()}" : "");

    private static string Short(string id) => id.Replace("youtubeMusic:", "");

    private static List<string> Strings(JsonNode? node) => [.. node!.AsArray().Select(n => (string)n!)];

    /// <summary>A version from before own files leaves their plays out of play-log.json and puts the file as it was aside
    /// (Swift: OwnPlaysTests).</summary>
    [Fact]
    public void PlaysOfOwnFilesComeBackFromTheLogAnOlderVersionPutAside()
    {
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"own-plays-{Guid.NewGuid():N}")).FullName;
        try
        {
            var path = Path.Combine(folder, "play-log.json");
            var own = new Track { ProviderID = "a", Provider = ProviderId.Local, Title = "Testton", Artists = [new ArtistRef(null, "Testkünstler")], Duration = 100 };
            var log = new PlayLog(path);
            foreach (var at in new[] { 1000, 3000, 4000 }) log.Record(new PlayedTrack(own, At(at)));
            log.Record(new PlayedTrack(Song("1"), At(2000)));
            log.Flush();
            // The older version: without them, and one play more. The listener takes one of the own plays out later.
            File.Move(path, Path.Combine(folder, "play-log.broken-20261224-100000.json"));
            File.Delete(path + ".bak");
            var older = new PlayLog(null);
            foreach (var (id, at) in new[] { ("1", 2000), ("2", 3500) }) older.Record(new PlayedTrack(Song(id), At(at)));
            File.WriteAllBytes(path, OpenMusicJson.SerializeToUtf8([.. older.Plays], OpenMusicJsonContext.Default.ListPlay));

            var again = new PlayLog(path);
            Assert.Null(again.Problem);
            Assert.Equal(["a@1000", "1@2000", "a@3000", "2@3500", "a@4000"], again.Plays.Select(Text));
            again.Forget([new PlayedTrack(own, At(3000))]);
            again.Flush();
            // Once: what goes later stays gone. The file put aside stays where it is.
            Assert.Equal(["a@1000", "1@2000", "2@3500", "a@4000"], new PlayLog(path).Plays.Select(Text));
            Assert.Empty(JsonFileStore<List<PlayLog.Play>>.UnreadCopies(path));
            Assert.Single(Directory.GetFiles(folder, "play-log.broken-*"));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void RemovalsAsTheSharedCasesSay()
    {
        var cases = Fixture("play-removals")["cases"]!.AsArray();
        Assert.True(cases.Count >= 12);
        foreach (var c in cases)
        {
            var name = (string)c!["name"]!;
            var log = Strings(c["log"]).Select(Play).ToList();
            var removals = new PlayRemovals();
            foreach (var step in c["steps"]!.AsArray())
            {
                var now = At((long)step!["now"]!);
                List<PlayLog.Play> gone = [];
                if (step["remove"] is { } remove)
                {
                    var ids = Strings(remove);
                    gone = log.Where(p => ids.Contains($"{p.Track.ProviderID}@{p.Second}")).ToList();
                    removals.Remove(gone, now);
                }
                if ((bool?)step["clear"] == true)
                {
                    gone = log.ToList();
                    removals.Clear(log, now);
                }
                if (step["restore"] is { } restore)
                {
                    foreach (var id in Strings(restore)) log.Add(removals.Restoring(Play(id), now));
                    log = [.. log.OrderBy(p => p.At)];
                }
                if ((string?)step["remoteRemoval"] is { } removed) gone = removals.ApplyRemoval("youtubeMusic:" + removed, (long)step["at"]!, log, now);
                if ((long?)step["remoteClear"] is { } before) gone = removals.ApplyClear(before, log, now);
                log.RemoveAll(p => gone.Any(g => g.Id == p.Id));
            }
            void Same(IEnumerable<string> expected, IEnumerable<string> actual) =>
                Assert.True(expected.SequenceEqual(actual), $"{name}: {string.Join(" ", actual)}");
            Same(Strings(c["expectLog"]), log.Select(Text));
            Assert.True((long?)c["expectCleared"] == removals.Cleared, name);
            Same(Strings(c["expectRemoved"]), removals.Removed.Select(r => $"{Short(r.Id)}={r.Removed}"));
            Same(Strings(c["expectUnsynced"]), removals.Unsynced.Select(r => Short(r.Id)));
            foreach (var a in c["accepts"]?.AsArray() ?? [])
            {
                var p = Play((string)a!["play"]!);
                Assert.True(removals.Accepts(p.Track.Id, p.Second, (long?)a["version"] ?? p.Second) == (bool)a["counts"]!, $"{name}: {a["play"]}");
            }
            // A whole log at once, as at launch.
            var logged = Strings(c["log"]).Select(Play).ToList();
            Same(logged.Where(removals.Accepts).Select(Text), removals.Accepted(logged).Select(Text));
            var back = PlayRemovals.From(JsonNode.Parse(removals.ToNode().ToJsonString()));
            Assert.Equal(removals.Removed, back.Removed);
            Assert.Equal((removals.Cleared, removals.UnsyncedClear), (back.Cleared, back.UnsyncedClear));
        }
    }

    private static void InFolder(Action<string> test)
    {
        var folder = Path.Combine(Path.GetTempPath(), $"removals-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try { test(folder); }
        finally { Directory.Delete(folder, recursive: true); }
    }

    private static PlayedTrack Played(string song, long at) => new(Song(song), At(at));

    /// <summary>Songless was closed (or the PC switched off) after the removals were written and before the log was.</summary>
    [Fact]
    public void AClearSurvivesAStopBeforeTheLogIsWritten() => InFolder(folder =>
    {
        var path = Path.Combine(folder, "play-log.json");
        var log = new PlayLog(path, clock: () => At(5000));
        log.Merge([Played("a", 1000), Played("b", 2000), Played("c", 6000)]);
        var before = File.ReadAllBytes(path);
        log.ForgetAll();
        File.WriteAllBytes(path, before);
        File.WriteAllBytes(path + ".bak", before);

        // The play dated after the clear went on its own; all are gone, on the next start and in the .bak.
        Assert.Empty(new PlayLog(path).Plays);
        Assert.Empty(PlayLog.Decode(File.ReadAllBytes(path)).Plays);
        Assert.Empty(PlayLog.Decode(File.ReadAllBytes(path + ".bak")).Plays);
    });

    [Fact]
    public void ARemovalsFileThatCannotBeOpenedIsNotWrittenOver() => InFolder(folder =>
    {
        var path = Path.Combine(folder, "play-log.json");
        var log = new PlayLog(path, clock: () => At(5000));
        log.Merge([Played("a", 1000), Played("b", 2000)]);
        log.Forget([Played("a", 1000)]);
        var file = Path.Combine(folder, "play-log-removed.json");
        PlayLog second;
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None)) second = new PlayLog(path, clock: () => At(5000));
        second.Forget([Played("b", 2000)]);
        Assert.Equal(["a@1000"], new PlayLog(path).Removals.Removed.Select(r => Short(r.Id)));
    });

    [Fact]
    public void AKeptPlaylistsFileThatCannotBeOpenedIsNotWrittenOver() => InFolder(folder =>
    {
        var path = Path.Combine(folder, "mixes.json");
        var store = new MixStore(path);
        var first = store.Create("First", [Song("a")]).Id;
        store.Delete(first);
        MixStore second;
        using (File.Open(Path.Combine(folder, "mixes-kept.json"), FileMode.Open, FileAccess.Read, FileShare.None)) second = new MixStore(path);
        second.Delete(second.Create("Second", [Song("b")]).Id);
        Assert.Equal(["First"], new MixStore(path).RecentlyDeleted.Select(k => k.Mix.Title));
    });

    [Fact]
    public void WhatTheHubHasIsNotSentAgain()
    {
        var removals = new PlayRemovals();
        removals.Remove([Play("a@1000"), Play("b@2000")], At(5000));
        var first = removals.Unsynced;
        // Removed again (put back meanwhile) while the first removal was on its way: the later one still goes.
        removals.Remove([Play("a@1000/5001")], At(5000));
        foreach (var r in first) removals.MarkSynced(r.Id, r.Removed);
        Assert.Equal([5001L], removals.Unsynced.Select(r => r.Removed));
        removals.Clear([], At(6000));
        Assert.Empty(removals.Unsynced);
        Assert.Equal(6000, removals.UnsyncedClear);
        removals.MarkClearSynced(5999);
        Assert.Equal(6000, removals.UnsyncedClear);
        removals.MarkClearSynced(6000);
        Assert.Null(removals.UnsyncedClear);
    }
}
