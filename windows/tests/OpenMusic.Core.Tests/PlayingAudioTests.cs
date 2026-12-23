using System.Text.Json.Nodes;
using OpenMusic.Core.Library;

namespace OpenMusic.Core.Tests;

/// <summary>What is measured is kept by the audio that plays. Swift twin: Tests/SonglessLogicTests/PlayingAudioTests.swift; the
/// cases are Tests/SonglessLogicTests/Fixtures/download-audio.json.</summary>
public class PlayingAudioTests
{
    private static Track Song(string id, Dictionary<string, string>? extra = null) => new()
    {
        Provider = ProviderIdExtensions.Parse(id[..id.IndexOf(':')])!.Value, ProviderID = id[(id.IndexOf(':') + 1)..], Title = "Song " + id, Duration = 200, Extra = extra ?? [],
    };

    private static Track Song(JsonNode json) =>
        Song((string)json["id"]!, json["extra"]?.AsObject().ToDictionary(e => e.Key, e => (string)e.Value!));

    [Fact]
    public void TheAudioIsTheDownloads()
    {
        foreach (var one in JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "swift", "download-audio.json")))!.AsArray())
        {
            var download = one!["download"] is { } saved
                ? new DownloadedSong { Track = Song(saved["track"]!), Source = saved["source"] is { } source ? Song(source) : null, File = "a.m4a" } : null;
            Assert.True((string?)one["audio"] == DownloadedSong.AudioIdOf(Song(one["track"]!), download), (string)one["name"]!);
        }
    }

    /// <summary>A song of steady clicks at a tempo.</summary>
    private static float[] Clicks(double bpm)
    {
        var samples = new float[(int)(FlowAnalyzer.Rate * 70)];
        var (step, noise) = (60 / bpm * FlowAnalyzer.Rate, new Random(1));
        for (var beat = 0.0; beat < samples.Length; beat += step)
            for (var i = 0; i < 700 && (int)beat + i < samples.Length; i++) samples[(int)beat + i] += (float)(Math.Sin(i * 0.05) * Math.Exp(-i / 200.0) + (noise.NextDouble() - 0.5) * Math.Exp(-i / 60.0) * 0.4);
        return samples;
    }

    /// <summary>A song that streams at 120 BPM and, once downloaded, plays another service's copy at 100.</summary>
    private sealed class Player : IFlowDecoder
    {
        public bool IsDownloaded;
        /// <summary>The download is known before the decoder asks for the song (or after).</summary>
        public bool Late;
        public int Decoded;
        public TaskCompletionSource? Holds;
        private static readonly FlowAudio Own = new FlowAudio.Whole(Clicks(120)), Copy = new FlowAudio.Whole(Clicks(100)) { AudioId = "youtubeMusic:copy" };

        public string? AudioOf(Track track) => IsDownloaded ? "youtubeMusic:copy" : null;

        public async Task<FlowAudio?> DecodeAsync(Track track, CancellationToken ct)
        {
            Decoded++;
            if (Holds is { } holds) await holds.Task;
            return IsDownloaded || Late ? Copy : Own;
        }
    }

    private static readonly Track Listed = Song("soundcloud:song");
    private static double Bpm(FlowInfo? info) => Math.Round(info?.Intro?.Bpm ?? 0);

    [Fact]
    public async Task ADownloadOfAnotherCopyIsMeasuredForItself()
    {
        var player = new Player();
        var measured = new List<string>();
        var analyzer = new FlowAnalyzer(null, player) { AudioOf = player.AudioOf, OnMeasured = (id, _) => measured.Add(id) };
        Assert.Equal(120, Bpm(await analyzer.InfoAsync(Listed, detailed: true)));
        // It is downloaded from another service while it waits to play: a transition mustn't meet the old beat.
        player.IsDownloaded = true;
        Assert.Null(analyzer.Cached(Listed));
        Assert.False(analyzer.HasFailed(Listed, "youtubeMusic:copy"));
        Assert.Equal(100, Bpm(await analyzer.InfoAsync(Listed, detailed: true)));
        Assert.Equal(100, Bpm(analyzer.Cached(Listed)));
        Assert.Equal(100, Bpm(analyzer.Cached(Song("youtubeMusic:copy"))));
        Assert.Equal(["soundcloud:song", "youtubeMusic:copy"], measured);
        // A player that still has the stream open goes by what it plays, and nothing else is measured for it.
        Assert.Equal(120, Bpm(analyzer.Cached("soundcloud:song")));
        Assert.Equal(120, Bpm(await analyzer.InfoAsync(Listed, detailed: true, audioId: "soundcloud:song")));
        Assert.Equal(2, player.Decoded);
        Assert.NotNull(analyzer.Loudness(Listed));
    }

    /// <summary>The stream a player has open was never measured, and the song is a file now: Flow doesn't wait for a beat that
    /// won't come, and isn't given the file's.</summary>
    [Fact]
    public async Task AnOpenStreamIsntGivenTheFilesBeat()
    {
        var player = new Player { IsDownloaded = true };
        var analyzer = new FlowAnalyzer(null, player) { AudioOf = player.AudioOf };
        Assert.Null(await analyzer.InfoAsync(Listed, detailed: true, audioId: "soundcloud:song"));
        Assert.True(analyzer.HasFailed(Listed, "soundcloud:song"));
        Assert.Equal(0, player.Decoded);
    }

    /// <summary>The download came between asking and decoding: what was decoded counts.</summary>
    [Fact]
    public async Task WhatWasDecodedCounts()
    {
        var player = new Player { Holds = new() };
        var analyzer = new FlowAnalyzer(null, player) { AudioOf = player.AudioOf };
        var asked = analyzer.InfoAsync(Listed, detailed: true);
        Assert.True(analyzer.IsMeasuring("soundcloud:song"));
        player.IsDownloaded = true;
        player.Holds.SetResult();
        Assert.Equal(100, Bpm(await asked));
        Assert.Null(analyzer.Own("soundcloud:song"));
        Assert.Equal(100, Bpm(analyzer.Own("youtubeMusic:copy")));
    }

    /// <summary>The player opens another recording than was expected each time: that isn't measured over and over.</summary>
    [Fact]
    public async Task AnotherRecordingThanExpectedIsMeasuredOnce()
    {
        var player = new Player { Late = true };
        var analyzer = new FlowAnalyzer(null, player) { AudioOf = player.AudioOf };
        Assert.Null(await analyzer.InfoAsync(Listed));
        Assert.True(analyzer.HasFailed(Listed));
        Assert.Null(await analyzer.InfoAsync(Listed));
        Assert.Equal(1, player.Decoded);
    }

    [Fact]
    public async Task TheEditorsWaveformsAreTheAudiosToo()
    {
        var player = new Player();
        var analyzer = new FlowAnalyzer(null, player) { AudioOf = player.AudioOf };
        var own = await analyzer.WaveformsAsync(Listed);
        player.IsDownloaded = true;
        var copy = await analyzer.WaveformsAsync(Listed);
        Assert.NotSame(own, copy);
        Assert.Same(copy, await analyzer.WaveformsAsync(Listed));
        Assert.Equal(2, player.Decoded);
    }
}
