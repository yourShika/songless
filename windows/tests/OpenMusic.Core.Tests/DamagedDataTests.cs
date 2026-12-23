using System.Text.Json;
using System.Text.Json.Nodes;
using OpenMusic.Core.Library;

namespace OpenMusic.Core.Tests;

/// <summary>Files other people send, and backups somebody edited or that got damaged: a value that can't be right costs only
/// itself, and stops nothing. The cases are DamagedDataTests.swift's (Fixtures/damaged-data.json).</summary>
public sealed class DamagedDataTests : IDisposable
{
    private static readonly JsonNode Cases = JsonNode.Parse(T.Fixture("swift/damaged-data"))!;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "openmusic-damaged-" + Guid.NewGuid().ToString("N"));

    public DamagedDataTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, true);

    /// <summary>All of them in one object, as a backup and the settings keep them: none takes the others with it.</summary>
    private static Dictionary<string, TransitionChoice> Choices()
    {
        var all = "{" + string.Join(",", Cases["choices"]!.AsArray().Select(c => $"\"{c!["name"]}\":{c["json"]}")) + "}";
        var state = new BackupState();
        Assert.Empty(BackupSettings.Read(new Dictionary<string, object> { ["playback.pairTransitions"] = all }, state));
        return state.Flow.PairTransitions;
    }

    [Fact]
    public void ATransitionIsReadWithinItsRange()
    {
        var read = Choices();
        Assert.Equal(Cases["choices"]!.AsArray().Count, read.Count);
        foreach (var c in Cases["choices"]!.AsArray())
        {
            var choice = read[(string)c!["name"]!];
            Assert.Equal(((string)c["name"]!, (string)c["style"]!, (int)c["beats"]!, (int)c["outShift"]!, (int)c["inShift"]!),
                         ((string)c["name"]!, choice.Style.RawValue(), choice.Beats, choice.OutShift, choice.InShift));
        }
    }

    [Fact]
    public void EveryTransitionThatIsReadCanBePlanned()
    {
        var songs = JsonNode.Parse(T.Fixture("flow-composer"))!["cases"]!.AsArray().Take(12)
            .Select(c => (A: c!["a"]!.Deserialize(FlowJsonContext.Default.FlowInfo)!, B: c["b"]!.Deserialize(FlowJsonContext.Default.FlowInfo)!)).ToList();
        var planned = 0;
        foreach (var (name, read) in Choices())
            foreach (var style in TransitionStyles.All)
                foreach (var (a, b) in songs)
                    foreach (var taste in new[] { null, new FlowTaste() })
                    {
                        if (FlowPlanner.Plan(a, b, 180, read with { Style = style }, true, taste: taste) is not { } plan) continue;
                        planned++;
                        Assert.True(plan.OutStart is >= 0 and < 180 && plan.OutEnd <= 180.1 && plan.InStart >= 0 && double.IsFinite(plan.InStart), $"{name}, {style}");
                    }
        Assert.True(planned > 500);
    }

    /// <summary>A level drawn by hand is never above the song's own, and half a pair of them is none.</summary>
    [Fact]
    public void ADrawnCurveIsHeldToWhatCanBeDrawn()
    {
        foreach (var c in Cases["curves"]!.AsArray())
        {
            var mix = JsonSerializer.Deserialize((string)c!["json"]!, FlowJsonContext.Default.TransitionChoice)!.Mix!;
            for (var i = 0; i < 3; i++)
            {
                var l = mix.Layers(4 * i, 8, 0.5);
                Assert.True(Math.Abs(l.VolumeA - (double)c["a"]![i]!) < 1e-6 && Math.Abs(l.VolumeB - (double)c["b"]![i]!) < 1e-6, $"{c["name"]}, {i}: {l.VolumeA}, {l.VolumeB}");
            }
        }
    }

    [Fact]
    public void OneValueOfFlowsTasteDoesNotTakeTheOthers()
    {
        foreach (var c in Cases["tastes"]!.AsArray())
        {
            // As it stands in settings.json, with something beside it.
            var settings = JsonSerializer.Deserialize($$"""{"flowTaste":{{c!["json"]}},"flow":true}""", FlowJsonContext.Default.FlowSettings)!;
            Assert.True(settings.Flow);
            Assert.Equal(new FlowTaste { Intensity = (int)c["intensity"]!, BassHandover = (bool)c["bassHandover"]!, Harmony = (bool)c["harmony"]! }, settings.Taste);
        }
    }

    private static JsonObject Saved(string id, string file, string? canvas = null)
    {
        var node = (JsonObject)JsonNode.Parse(DownloadStore.Encode([new DownloadedSong
        {
            Track = new Track { ProviderID = id, Provider = ProviderId.YouTubeMusic, Title = id }, File = "a.m4a", Bytes = 5, Date = DateTimeOffset.UnixEpoch,
        }]))![0]!.DeepClone();
        node["file"] = file;
        if (canvas is not null) node["canvasFile"] = canvas;
        return node;
    }

    /// <summary>Removing a song deletes its files: only those in the Downloads folder.</summary>
    [Fact]
    public void ASavedSongNamesAFileInItsFolder()
    {
        foreach (var name in Cases["files"]!["plain"]!.AsArray().Select(n => (string)n!))
        {
            var song = Assert.Single(DownloadStore.DecodeLenient(new JsonArray(Saved("a", name, name)).ToJsonString(), out var skipped));
            Assert.Equal((name, name, 0), (song.File, song.CanvasFile, skipped));
        }
        foreach (var name in Cases["files"]!["leadingOut"]!.AsArray().Select(n => (string)n!))
        {
            Assert.Empty(DownloadStore.DecodeLenient(new JsonArray(Saved("a", name)).ToJsonString(), out var skipped));
            Assert.Equal(1, skipped);
            Assert.Null(Assert.Single(DownloadStore.DecodeLenient(new JsonArray(Saved("a", "a.m4a", name)).ToJsonString(), out _)).CanvasFile);
        }
    }

    /// <summary>The same through the lists on the disk: the app starts, and what isn't its own stays.</summary>
    [Fact]
    public void AnEditedListOfDownloadsLeadsNowhereElse()
    {
        var folder = Path.Combine(_folder, "Downloads");
        Directory.CreateDirectory(folder);
        var own = Path.Combine(_folder, "own.json");
        File.WriteAllText(own, "12345");
        File.WriteAllText(Path.Combine(folder, "a.m4a"), "12345");
        File.WriteAllText(Path.Combine(folder, DownloadStore.IndexFileName), new JsonArray(Saved("b", "../own.json"), Saved("a", "a.m4a", "../own.json")).ToJsonString());
        var line = new JsonObject { ["songs"] = new JsonArray(), ["saved"] = new JsonArray(Saved("c", "../own.json"), Saved("d", own), Saved("e", "e\0.m4a")) };
        File.WriteAllText(Path.Combine(folder, DownloadQueueFile.FileName), line.ToJsonString());
        var store = new DownloadStore(folder);
        new DownloadLine(store, new DownloadQueueFile(folder)).Read();
        Assert.Equal(["youtubeMusic:a"], store.All.Select(s => s.Id));
        store.RemoveAll();
        Assert.True(File.Exists(own));
        Assert.False(File.Exists(Path.Combine(folder, "a.m4a")));
    }
}
