using System.Text.Json.Nodes;
using OpenMusic.Core.Library;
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
            var back = PlayRemovals.From(JsonNode.Parse(removals.ToNode().ToJsonString()));
            Assert.Equal(removals.Removed, back.Removed);
            Assert.Equal((removals.Cleared, removals.UnsyncedClear), (back.Cleared, back.UnsyncedClear));
        }
    }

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
