using System.Text.Json.Nodes;
using OpenMusic.Core.Library;

namespace OpenMusic.Core.Tests;

/// <summary>Automatic downloads, with the cases both apps read (<c>smart-downloads.json</c>; SmartDownloadsTests.swift).</summary>
public class SmartDownloadsTests
{
    private static readonly JsonObject All =
        JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "swift", "smart-downloads.json")))!.AsObject();

    private static IEnumerable<JsonObject> Cases(string key) => All[key]!.AsArray().Select(n => n!.AsObject());
    private static List<string> Strings(JsonNode? node) => [.. node!.AsArray().Select(n => n!.GetValue<string>())];
    private static HashSet<string> Set(JsonNode? node) => [.. Strings(node)];
    private static List<SmartDownloads.Song> Songs(JsonNode? node) =>
        [.. node!.AsArray().Select(s => new SmartDownloads.Song(s![0]!.GetValue<string>(), s[1]!.GetValue<long>()))];

    [Fact]
    public void Settings()
    {
        foreach (var item in Cases("sources")) Assert.Equal(Strings(item["read"]), SmartDownloads.ReadSources(item["saved"] is { } saved ? Strings(saved) : null));
        foreach (var item in Cases("limits")) Assert.Equal(item["limit"]!.GetValue<int>(), SmartDownloads.Limit(item["saved"]?.GetValue<int>()));
    }

    [Fact]
    public void Order()
    {
        foreach (var item in Cases("heard"))
        {
            var plays = item["plays"]!.AsArray().Select(p => (p![0]!.GetValue<string>(), p[1]!.GetValue<double>()));
            Assert.Equal(Strings(item["heard"]), SmartDownloads.Heard(plays, item["now"]!.GetValue<double>(), item["limit"]!.GetValue<int>()));
        }
        foreach (var item in Cases("playlists"))
            Assert.Equal(Strings(item["order"]), SmartDownloads.Playlist(Strings(item["songs"]), Strings(item["heard"]), Set(item["liked"]), item["limit"]!.GetValue<int>()));
        foreach (var item in Cases("turns")) Assert.Equal(Strings(item["order"]), SmartDownloads.Turns([.. item["lists"]!.AsArray().Select(Strings)]));
        foreach (var item in Cases("estimates")) Assert.Equal(item["bytes"]!.GetValue<long>(), SmartDownloads.Estimate(item["seconds"]?.GetValue<double>()));
    }

    [Fact]
    public void Plans()
    {
        foreach (var item in Cases("plans"))
        {
            var plan = SmartDownloads.Decide(Songs(item["order"]), Songs(item["smart"]), Set(item["manual"]), Set(item["held"]),
                item["limit"]!.GetValue<long>(), item["free"]!.GetValue<long>());
            var name = item["name"]!.GetValue<string>();
            Assert.True(plan.Load == item["load"]?.GetValue<string>(), $"{name}: loads {plan.Load}");
            Assert.True(plan.Remove.SequenceEqual(Strings(item["remove"])), $"{name}: removes {string.Join(", ", plan.Remove)}");
            Assert.True(plan.IsFull == item["full"]!.GetValue<bool>(), name);
        }
    }

    [Fact]
    public void Battery()
    {
        foreach (var item in Cases("battery"))
            Assert.Equal(item["allows"]!.GetValue<bool>(), SmartDownloads.BatteryAllows(item["level"]?.GetValue<double>(), item["charging"]!.GetValue<bool>(), item["saving"]!.GetValue<bool>()));
    }

    [Fact]
    public void WhatIsRemembered()
    {
        var item = All["record"]!.AsObject();
        var now = item["now"]!.GetValue<double>();
        var record = SmartDownloads.Decode(item["file"]!.GetValue<string>());
        Assert.Equal(Strings(item["songs"]), record.Songs);
        Assert.All(Strings(item["leftOut"]), id => Assert.True(record.LeavesOut(id, now)));
        Assert.False(record.LeavesOut("a", now));
        Assert.Equal(item["next"]!.GetValue<double>(), record.NextAt(isFull: false));
        Assert.Equal(item["nextFull"]!.GetValue<double>(), record.NextAt(isFull: true));
        Assert.Equal(SmartDownloads.Encode(record), SmartDownloads.Encode(SmartDownloads.Decode(SmartDownloads.Encode(record))));

        // Wanted by the listener: theirs from now on, also one they had removed before.
        Assert.True(record.Claim(["a", "z"]));
        Assert.False(record.Claim(["a", "z"]));
        Assert.Equal(["b"], record.Songs);
        Assert.False(record.LeavesOut("z", now));
        // Removed by the listener: not again by itself.
        record.Decline("b");
        Assert.Empty(record.Songs);
        Assert.True(record.LeavesOut("b", now));
        // Removed to make room: it may come back.
        record.Saved("c");
        record.Dropped("c");
        Assert.Empty(record.Songs);
        Assert.False(record.LeavesOut("c", now));
        // A song that failed rests for three days.
        record.Fail("g", now);
        Assert.True(record.LeavesOut("g", now + 2 * 86_400));
        Assert.False(record.LeavesOut("g", now + 3 * 86_400));
        record.Rest(10, now);
        Assert.Equal(now + 500, record.RestUntil);
    }

    private static Track Song(string id) => new() { ProviderID = id, Provider = ProviderId.YouTubeMusic, Title = id };

    [Fact]
    public void InTheQueueBehindWhatTheListenerAsksFor()
    {
        var queue = new DownloadQueue();
        Assert.True(queue.EnqueueSmart(Song("auto")));
        Assert.False(queue.EnqueueSmart(Song("auto")));
        // A song on its own still counts as one (it gets its Canvas), and goes first.
        Assert.Equal(1, queue.Enqueue([Song("a")]));
        Assert.Equal(["a", "auto"], queue.Waiting.Select(j => j.Track.Title));
        Assert.True(queue.Waiting[0].Single);
        // A bot check or an error: the automatic one is left out and not listed as failed.
        queue.TakeNext();
        var auto = queue.TakeNext()!;
        Assert.True(auto.Smart && queue.IsSmart(auto.Id));
        Assert.Equal(DownloadQueue.Outcome.Failed, queue.Fail(auto.Id, "gone"));
        Assert.Empty(queue.Failed);
        Assert.Null(queue.Smart);
    }

    [Fact]
    public void AskedForWhileItIsSavedByItself()
    {
        var queue = new DownloadQueue();
        queue.EnqueueSmart(Song("auto"));
        var id = queue.TakeNext()!.Id;
        Assert.Equal(1, queue.Enqueue([Song("auto")]));
        Assert.True(queue.IsQueued(id));
        Assert.False(queue.IsSmart(id));
        queue.Fail(id, "gone");
        Assert.Equal("gone", queue.Failed[id]);
    }

    [Fact]
    public void TheSongAStandInPlaysFor()
    {
        var copy = new Track
        {
            ProviderID = "v", Provider = ProviderId.YouTubeMusic, Title = "Song", Artists = [new ArtistRef("UC1", "Artist")], Album = new AlbumRef("MP1", "Album"),
            Extra = new Dictionary<string, string> { ["substituteFor"] = "spotify:s1" },
        };
        var song = SmartDownloads.Chosen(copy);
        Assert.Equal(("spotify:s1", "Artist", null), (song.Id, song.Artists[0].Name, song.Artists[0].Id));
        Assert.Null(song.Album!.Id);
        Assert.Empty(song.Extra);
        Assert.Same(song, SmartDownloads.Chosen(song));
    }
}
