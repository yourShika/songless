using System.Text.Json.Nodes;
using OpenMusic.Core.Library;

namespace OpenMusic.Core.Tests;

/// <summary>Songs that can't be saved, with the cases both sides read (<c>download-rests.json</c>; DownloadRestsTests.swift).</summary>
public sealed class DownloadRestsTests : IDisposable
{
    private static readonly JsonObject All =
        JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "swift", "download-rests.json")))!.AsObject();

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "songless-rests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public void WhichFailuresLast()
    {
        Assert.Equal(All["steps"]!.AsArray().Select(n => n!.GetValue<double>()), DownloadRests.Steps);
        foreach (var item in All["reasons"]!.AsArray())
        {
            var (reason, lasting) = (item![0]!.GetValue<string>(), item[1]!.GetValue<bool>());
            Assert.True(DownloadRests.IsLasting(reason) == lasting, reason);
            Assert.True(DownloadRests.IsLasting(ProviderException.Unplayable(reason)) == lasting, reason);
        }
        Assert.True(DownloadRests.IsLasting(ProviderException.NotFound()));
        Assert.False(DownloadRests.IsLasting(ProviderException.Network("no answer")));
        Assert.False(DownloadRests.IsLasting(ProviderException.RateLimited()));
        Assert.False(DownloadRests.IsLasting(ProviderException.Server(503, "busy")));
        Assert.False(DownloadRests.IsLasting(new HttpRequestException("expired", null, System.Net.HttpStatusCode.Forbidden)));
        Assert.False(DownloadRests.IsLasting(new TimeoutException()));
    }

    [Fact]
    public void Histories()
    {
        const double start = 1_800_000_000;
        foreach (var item in All["histories"]!.AsArray())
        {
            var rests = new DownloadRests();
            foreach (var (index, step) in item!["steps"]!.AsArray().Index())
            {
                var (what, now) = (step![0]!.GetValue<string>(), start + step[1]!.GetValue<double>());
                var version = step.AsArray().Count > 2 ? step[2]?.GetValue<string>() : null;
                var name = $"{item["name"]}, step {index}";
                switch (what)
                {
                    case "fail": rests.Failed("spotify:a", version, "gone", now); break;
                    case "forget": Assert.True(rests.Forget("spotify:a"), name); break;
                    default: Assert.True(rests.Resting("spotify:a", version, now) is not null == step[3]!.GetValue<bool>(), name); break;
                }
            }
        }
    }

    private static Track Song(string id, ProviderId service = ProviderId.Spotify) => new() { ProviderID = id, Provider = service, Title = "Song " + id };

    [Fact]
    public void AsSaved()
    {
        var item = All["record"]!;
        var now = DateTimeOffset.FromUnixTimeSeconds(item["now"]!.GetValue<long>());
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, DownloadRestStore.FileName), item["file"]!.GetValue<string>());
        var chosen = new Dictionary<string, Track> { ["spotify:b"] = Song("x", ProviderId.YouTubeMusic) };
        Assert.Equal(item["chosen"]!["spotify:b"]!.GetValue<string>(), chosen["spotify:b"].Id);
        HashSet<string> Strings(string key) => [.. item[key]!.AsArray().Select(n => n!.GetValue<string>())];
        Assert.Equal(Strings("resting"), new DownloadRestStore(_folder, () => chosen, () => now).RestingIds());
        Assert.Equal(Strings("withoutChoices"), new DownloadRestStore(_folder, clock: () => now).RestingIds());
        var rests = DownloadRests.Decode(item["file"]!.GetValue<string>());
        Assert.Equal(DownloadRests.Encode(rests), DownloadRests.Encode(DownloadRests.Decode(DownloadRests.Encode(rests))));
    }

    /// <summary>The app starts again: what couldn't be saved isn't tried, and is still shown as failed with the same words.
    /// Another copy chosen for a song is tried at once, and so is what the listener asks for.</summary>
    [Fact]
    public void AcrossStarts()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var choices = new StandInChoices(Path.Combine(_folder, "stand-in-choices.json"));
        DownloadRestStore Start() => new(_folder, choices.All, () => now);
        List<Track> liked = [Song("a"), Song("b"), Song("c")];
        var first = Start();
        Assert.Empty(first.Look(liked).Resting);
        first.Failed("spotify:a", first.VersionOf(liked[0]), "No copy.");
        first.Failed("spotify:b", first.VersionOf(liked[1]), "Not available.");

        now += TimeSpan.FromHours(20);
        var second = Start();
        var (resting, over) = second.Look(liked);
        Assert.Equal([(liked[0], "No copy."), (liked[1], "Not available.")], resting);
        Assert.Empty(over);
        var queue = new DownloadQueue();
        foreach (var (song, why) in resting) Assert.True(queue.LeaveOut(song.Id, why));
        Assert.Equal("No copy.", queue.Failed["spotify:a"]);
        Assert.Equal(2, queue.Unplayable.Count());

        Assert.True(choices.Set(Song("other", ProviderId.YouTubeMusic), "spotify:a"));
        (resting, over) = second.Look(liked);
        Assert.Equal([liked[1]], resting.Select(r => r.Song));
        Assert.Equal([liked[0]], over);
        Assert.Empty(second.Look(liked).Over); // one more try, not one each time
        Assert.Equal(["spotify:b"], second.RestingIds());
        second.Forget(["spotify:b", "spotify:c"]);
        Assert.Empty(Start().Look(liked).Resting);
    }

    /// <summary>An app that stays open for days: a rest that ends meanwhile gives the song one more try, whether it began in this
    /// run or an earlier one. What the listener asked for since isn't told.</summary>
    [Fact]
    public void ARestEndsWhileTheAppRuns()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        List<Track> liked = [Song("a"), Song("b"), Song("c")];
        new DownloadRestStore(_folder, clock: () => now).Failed("spotify:a", null, "No copy.");
        var store = new DownloadRestStore(_folder, clock: () => now);
        Assert.Equal([liked[0]], store.Look(liked).Resting.Select(r => r.Song));
        store.Failed("spotify:b", null, "No copy.");
        store.Failed("spotify:c", null, "No copy.");
        store.Forget(["spotify:c"]);
        Assert.Empty(store.Look(liked).Over);
        now += TimeSpan.FromDays(1);
        var (resting, over) = store.Look(liked);
        Assert.Empty(resting);
        Assert.Equal([liked[0], liked[1]], over);
        Assert.Empty(store.Look(liked).Over);
        // It fails again: three days, then once more.
        store.Failed("spotify:a", null, "No copy.");
        now += TimeSpan.FromDays(2);
        Assert.Equal([liked[0]], store.Look(liked).Resting.Select(r => r.Song));
        now += TimeSpan.FromDays(1);
        Assert.Equal([liked[0]], store.Look(liked).Over);
    }

    /// <summary>A damaged file is set aside and the version before it counts; without one no song rests. Either way it goes on
    /// from there.</summary>
    [Fact]
    public void ADamagedFile()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var path = Path.Combine(_folder, DownloadRestStore.FileName);
        DownloadRestStore Start() => new(_folder, clock: () => now);
        var store = Start();
        store.Failed("spotify:a", null, "No copy.");
        store.Failed("spotify:b", null, "No copy.");
        File.WriteAllText(path, "{\"songs\":{\"spotify:a\":");
        store = Start();
        Assert.Equal(["spotify:a"], store.RestingIds());
        Assert.Single(Directory.GetFiles(_folder, "download-rests.broken-*.json"));
        store.Failed("spotify:c", null, "No copy.");
        Assert.Equal(["spotify:a", "spotify:c"], Start().RestingIds().Order());

        File.WriteAllText(path, "[]");
        File.Delete(path + ".bak");
        store = Start();
        Assert.Empty(store.RestingIds());
        store.Failed("spotify:b", null, "No copy.");
        Assert.Equal(["spotify:b"], Start().RestingIds());
    }

    [Fact]
    public void ASongInLineIsNotLeftOut()
    {
        var queue = new DownloadQueue();
        queue.Enqueue([Song("a")]);
        Assert.False(queue.LeaveOut("spotify:a", "No copy."));
        Assert.Empty(queue.Failed);
    }
}
