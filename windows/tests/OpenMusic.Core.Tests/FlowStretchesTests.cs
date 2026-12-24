using System.Text.Json.Nodes;
using OpenMusic.Core.Library;

namespace OpenMusic.Core.Tests;

/// <summary>What is measured in the middle of a song for a place someone chose (<see cref="FlowAnalyzer.StretchAsync"/>), the
/// whole song's waveform, and what is remembered of a place while a song plays (<see cref="PlaceWatch"/>).</summary>
[Collection("YouTubeBotCheck")]
public class FlowStretchesTests : IDisposable
{
    private const double Rate = FlowAnalyzer.Rate;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"stretches-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    /// <summary>Clicks at 120 BPM over a hum, every fourth one lower, the first at 0.25 s.</summary>
    private static float[] Clicks(double from, double to, double length)
    {
        to = Math.Min(to, length);
        var samples = new float[Math.Max(0, (int)Math.Round((to - from) * Rate))];
        for (var i = 0; i < samples.Length; i++)
        {
            var t = from + i / Rate;
            var beat = (int)Math.Floor((t - 0.25) / 0.5);
            var since = t - 0.25 - beat * 0.5;
            var loud = beat % 4 == 0 ? 0.8 : 0.5;
            samples[i] = (float)(0.02 * Math.Sin(2 * Math.PI * 220 * t) + (beat >= 0 && since < 0.06 ? loud * Math.Exp(-since * 60) * Math.Sin(2 * Math.PI * (beat % 4 == 0 ? 70 : 110) * since) : 0));
        }
        return samples;
    }

    private sealed class Decoder(double length = 300) : IFlowDecoder
    {
        public readonly List<(double From, double To)> Read = [];
        public Func<double, CancellationToken, Task<float[]?>>? Instead;
        public bool InBackground;

        public Task<FlowAudio?> DecodeAsync(Track track, CancellationToken ct) => throw new InvalidOperationException("no lookup for a place");

        public async Task<float[]?> DecodeAsync(PlayableStream stream, double from, double to, CancellationToken ct)
        {
            lock (Read) Read.Add((from, to));
            InBackground = YouTubeBotCheck.InBackground;
            await Task.Delay(5, ct);
            return Instead is { } instead ? await instead(from, ct) : Clicks(from, to, length);
        }
    }

    /// <summary>A decoder from before: it knows whole songs only.</summary>
    private sealed class OldDecoder : IFlowDecoder
    {
        public Task<FlowAudio?> DecodeAsync(Track track, CancellationToken ct) => Task.FromResult<FlowAudio?>(null);
    }

    private static readonly PlayableStream Link = new(new Uri("https://example.invalid/audio")) { ExpiresAt = DateTimeOffset.UtcNow.AddHours(3) };
    private static readonly FlowInfo Measured = new() { Intro = TransitionPlacesTests.Song(120, 0.25, (80, 0.3, 0.2, 0.1)), Tail = TransitionPlacesTests.Song(120, 240.25, (110, 0.3, 0.2, 0.1)), Length = 300 };

    [Fact]
    public async Task ThePieceAroundAPlace()
    {
        var decoder = new Decoder();
        var analyzer = new FlowAnalyzer(null, decoder);
        var done = 0;
        analyzer.StretchDone += id => { if (id == "a") Interlocked.Increment(ref done); };
        // What is known at the start and the end needs nothing.
        Assert.Equal(new FlowPlace(Measured with { Place = Measured.Tail }, null, true), analyzer.At(Measured, "a", 260, leaving: true, 300));
        Assert.Equal(new FlowPlace(Measured with { Place = Measured.Intro }, null, true), analyzer.At(Measured, "a", 12, leaving: false, 300));
        Assert.Equal(new FlowPlace(Measured, null, true), analyzer.At(Measured, "a", null, leaving: false, 300));
        var before = analyzer.At(Measured, "a", 130, leaving: true, 300);
        Assert.Equal((120, false), (before.Stretch!.Value, before.IsReady));
        Assert.Empty(decoder.Read);
        var grid = await analyzer.StretchAsync("a", Link, before.Stretch.Value);
        Assert.Equal((120, 180), Assert.Single(decoder.Read));
        Assert.True(decoder.InBackground);
        Assert.InRange(grid!.Bpm, 119.9, 120.1);
        // The clicks where they are in the song.
        var off = (grid.FirstBeat - 0.25) % 0.5;
        Assert.InRange(Math.Min(off, 0.5 - off), 0, 0.02);
        var after = analyzer.At(Measured, "a", 131.5, leaving: false, 300);
        Assert.Same(grid, after.Info.Place);
        Assert.True(after.IsReady);
        // A place beside it, and another asking for it: nothing is read again.
        Assert.Same(grid, await analyzer.StretchAsync("a", Link, 120));
        Assert.Single(decoder.Read);
        Assert.Equal(1, done);
        // Its waveform is there for the overview.
        Assert.True(analyzer.WaveOf("a").Covers(120, 180));
        Assert.False(analyzer.WaveOf("a").Covers(119, 180));
    }

    [Fact]
    public async Task TwoWhoAskShareOneAndTheLastOneToLeaveStopsIt()
    {
        var gate = new TaskCompletionSource<float[]?>();
        var begun = new TaskCompletionSource();
        var stopped = new TaskCompletionSource();
        var decoder = new Decoder { Instead = (_, ct) => { begun.TrySetResult(); ct.Register(() => stopped.TrySetResult()); return gate.Task.WaitAsync(ct); } };
        var analyzer = new FlowAnalyzer(null, decoder);
        using var one = new CancellationTokenSource();
        using var two = new CancellationTokenSource();
        var first = analyzer.StretchAsync("a", Link, 60, one.Token);
        var second = analyzer.StretchAsync("a", Link, 60, two.Token);
        Assert.True(analyzer.IsMeasuringStretch("a", 60));
        await begun.Task.WaitAsync(TimeSpan.FromSeconds(10));
        one.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Assert.False(stopped.Task.IsCompleted);
        two.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(analyzer.IsMeasuringStretch("a", 60));
        // Nobody waited: that is no failure, and it can be asked for again at once.
        Assert.False(analyzer.At(Measured, "a", 75, leaving: true, 300).IsReady);
        decoder.Instead = null;
        Assert.NotNull(await analyzer.StretchAsync("a", Link, 60));
    }

    [Fact]
    public async Task WhatCantBeHadGoesByTime()
    {
        // HLS, or an app whose decoder can't yet.
        var hls = new Decoder { Instead = (_, _) => Task.FromResult<float[]?>(null) };
        var analyzer = new FlowAnalyzer(null, hls);
        Assert.Null(await analyzer.StretchAsync("a", Link, 60));
        var place = analyzer.At(Measured, "a", 75, leaving: true, 300, Link);
        Assert.Equal((true, null), (place.IsReady, place.Info.Place));
        Assert.Null(await analyzer.StretchAsync("a", Link, 60));
        Assert.Single(hls.Read);
        // Another link is another try.
        var other = Link with { Url = new Uri("https://example.invalid/again") };
        Assert.False(analyzer.At(Measured, "a", 75, leaving: true, 300, other).IsReady);
        hls.Instead = null;
        Assert.NotNull(await analyzer.StretchAsync("a", other, 60));

        var old = new FlowAnalyzer(null, new OldDecoder());
        Assert.Null(await old.StretchAsync("a", Link, 60));
        Assert.True(old.At(Measured, "a", 75, leaving: true, 300).IsReady);

        // A link that is about to run out isn't begun with, nor looked up again.
        var decoder = new Decoder();
        var late = new FlowAnalyzer(null, decoder);
        Assert.Null(await late.StretchAsync("a", Link with { ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(30) }, 60));
        Assert.Empty(decoder.Read);
        Assert.True(late.At(Measured, "a", 75, leaving: true, 300).IsReady);

        // Refused, and offline.
        var refused = new FlowAnalyzer(null, new Decoder { Instead = (_, _) => throw new HttpRequestException("403") });
        Assert.Null(await refused.StretchAsync("a", Link, 60));
        Assert.True(refused.At(Measured, "a", 75, leaving: true, 300).IsReady);

        // Too little sound for a beat is an answer too.
        var brief = new FlowAnalyzer(null, new Decoder(length: 65));
        Assert.Null(await brief.StretchAsync("a", Link, 60));
        Assert.Equal((true, null), (brief.At(Measured, "a", 75, leaving: true, null).IsReady, brief.At(Measured, "a", 75, leaving: true, null).Info.Place));
    }

    [Fact]
    public async Task TheBotChecksPauseIsNotThePlacesFailure()
    {
        YouTubeBotCheck.Reset();
        try
        {
            YouTubeBotCheck.Note("Sign in to confirm you're not a bot");
            var decoder = new Decoder { Instead = (_, _) => throw ProviderException.Unplayable(YouTubeBotCheck.QuietMessage) };
            var analyzer = new FlowAnalyzer(null, decoder);
            Assert.Null(await analyzer.StretchAsync("a", Link, 60));
            Assert.True(analyzer.At(Measured, "a", 75, leaving: true, 300, Link).IsReady);
            decoder.Instead = null;
            Assert.Null(await analyzer.StretchAsync("a", Link, 60));
            Assert.Single(decoder.Read);
            YouTubeBotCheck.NoteAnswered();
            Assert.False(analyzer.At(Measured, "a", 75, leaving: true, 300, Link).IsReady);
            Assert.NotNull(await analyzer.StretchAsync("a", Link, 60));
        }
        finally
        {
            YouTubeBotCheck.Reset();
        }
    }

    [Fact]
    public async Task TheyAreKeptInAFileOfTheirOwn()
    {
        var beats = Path.Combine(_folder, "flow-beats.json");
        var file = Path.Combine(_folder, "flow-places.json");
        var analyzer = new FlowAnalyzer(beats, new Decoder()) { SaveDelay = TimeSpan.FromMilliseconds(10) };
        var grid = await analyzer.StretchAsync("a", Link, 60);
        await analyzer.StretchAsync("a", Link, 75);
        async Task Saved(Func<JsonNode, bool> done)
        {
            for (var i = 0; i < 250; i++)
            {
                try
                {
                    if (File.Exists(file) && done(JsonNode.Parse(await File.ReadAllTextAsync(file))!)) return;
                }
                catch (IOException)
                {
                    // Being replaced.
                }
                await Task.Delay(20);
            }
            Assert.Fail("not saved");
        }
        await Saved(json => json["places"]!.AsArray().Count == 2);
        Assert.False(File.Exists(beats));
        var decoder = new Decoder();
        var again = new FlowAnalyzer(beats, decoder) { SaveDelay = TimeSpan.FromMilliseconds(10) };
        Assert.Equal(grid, again.At(Measured, "a", 75, leaving: true, 300).Info.Place);
        Assert.Empty(decoder.Read);

        // Another analyzer's, and a damaged file: measured again. A damaged piece costs only itself.
        var kept = JsonNode.Parse(await File.ReadAllTextAsync(file))!;
        kept["version"] = 1;
        await File.WriteAllTextAsync(file, kept.ToJsonString());
        Assert.False(new FlowAnalyzer(beats, null).At(Measured, "a", 75, leaving: true, 300).IsReady);
        kept["version"] = Library.Measured.BeatsVersion;
        kept["places"]![0]!["grid"]!["bpm"] = 0;
        await File.WriteAllTextAsync(file, kept.ToJsonString());
        var damaged = new FlowAnalyzer(beats, null);
        Assert.Equal((false, true), (damaged.At(Measured, "a", 75, leaving: true, 300).IsReady, damaged.At(Measured, "a", 86, leaving: true, 300).IsReady));
        await File.WriteAllTextAsync(file, "{\"version\":2,\"places\":[null,{\"audio\":null},{\"audio\":\"a\",\"start\":60,\"grid\":{\"bpm\":120,\"energy\":null}}]}");
        Assert.False(new FlowAnalyzer(beats, null).At(Measured, "a", 75, leaving: true, 300).IsReady);
        await File.WriteAllTextAsync(file, "{\"version\":2,");
        Assert.False(new FlowAnalyzer(beats, null).At(Measured, "a", 75, leaving: true, 300).IsReady);

        // The ones used longest ago go; asking for one is using it.
        var all = new JsonObject { ["version"] = Library.Measured.BeatsVersion, ["places"] = new JsonArray([.. Enumerable.Range(0, FlowAnalyzer.MostStretches).Select(i => (JsonNode)new JsonObject { ["audio"] = $"s{i}", ["start"] = 60, ["grid"] = null })]) };
        await File.WriteAllTextAsync(file, all.ToJsonString());
        var full = new FlowAnalyzer(beats, new Decoder()) { SaveDelay = TimeSpan.FromMilliseconds(10) };
        Assert.True(full.At(Measured, "s0", 75, leaving: true, 300).IsReady);
        await full.StretchAsync("new", Link, 60);
        Assert.Equal((true, false, true), (full.At(Measured, "s0", 75, leaving: true, 300).IsReady, full.At(Measured, "s1", 75, leaving: true, 300).IsReady, full.At(Measured, "s2", 75, leaving: true, 300).IsReady));
        await Saved(json => json["places"]!.AsArray() is { Count: FlowAnalyzer.MostStretches } places && places.Any(p => (string?)p!["audio"] == "new"));
    }

    /// <summary>One an older analyzer measured counts until the new one is there, and is asked for again like one that is missing:
    /// put on the beat of an old piece, a song could come half a beat beside the other one.</summary>
    [Fact]
    public async Task AnOlderAnalyzersPieceIsMeasuredAgain()
    {
        var beats = Path.Combine(_folder, "old", "flow-beats.json");
        Directory.CreateDirectory(Path.GetDirectoryName(beats)!);
        static JsonObject Grid(double confidence) => new() { ["bpm"] = 120, ["firstBeat"] = 60.5, ["barPhase"] = 0, ["confidence"] = confidence, ["energy"] = new JsonArray(0.1) };
        await File.WriteAllTextAsync(Path.Combine(Path.GetDirectoryName(beats)!, "flow-places.json"), new JsonObject
        {
            ["version"] = Library.Measured.BeatsVersion,
            ["places"] = new JsonArray(new JsonObject { ["audio"] = "a", ["start"] = 60, ["grid"] = Grid(0.9) }, new JsonObject { ["audio"] = "a", ["start"] = 120, ["grid"] = Grid(0.1) }, new JsonObject { ["audio"] = "a", ["start"] = 180 }),
        }.ToJsonString());
        var gone = new Decoder { Instead = (_, _) => throw new HttpRequestException("403") };
        var decoder = new Decoder();
        FlowAnalyzer refused = new(beats, gone), analyzer = new(beats, decoder);
        var old = analyzer.At(Measured, "a", 75, leaving: true, 300);
        Assert.Equal((true, true, false, 60, 60.5), (old.IsReady, old.IsOld, old.IsSettled, old.Stretch!.Value, old.Info.Place!.FirstBeat));
        // Nothing to gain where there was no clear beat.
        Assert.True(analyzer.At(Measured, "a", 135, leaving: true, 300).IsSettled && analyzer.At(Measured, "a", 195, leaving: true, 300).IsSettled);
        await analyzer.StretchAsync("a", Link, 120);
        Assert.Empty(decoder.Read);

        // It can't be had: the old one stays, and nobody asks on and on.
        Assert.Equal(60.5, (await refused.StretchAsync("a", Link, 60))!.FirstBeat);
        Assert.Equal((true, 60.5), (refused.At(Measured, "a", 75, leaving: true, 300, Link).IsSettled, refused.At(Measured, "a", 75, leaving: true, 300, Link).Info.Place!.FirstBeat));
        await refused.StretchAsync("a", Link, 60);
        Assert.Single(gone.Read);

        Assert.NotEqual(60.5, (await analyzer.StretchAsync("a", Link, 60))!.FirstBeat);
        Assert.True(analyzer.At(Measured, "a", 75, leaving: true, 300).IsSettled);
        await analyzer.StretchAsync("a", Link, 60);
        Assert.Single(decoder.Read);
    }

    [Fact]
    public async Task TheWholeSongsWaveformPieceByPiece()
    {
        var decoder = new Decoder(length: 200);
        var analyzer = new FlowAnalyzer(null, decoder);
        // A stream isn't fetched whole for a picture.
        Assert.Null(await analyzer.NextWaveAsync("a", Link, 200, 100));
        var file = new PlayableStream(new Uri("file:///C:/songs/a.m4a"));
        while (await analyzer.NextWaveAsync("a", file, 200, 100) is not null) { }
        // The one around the place first, then the ones beside it.
        Assert.Equal([(60, 120), (120, 180), (0, 60), (180, 200)], decoder.Read);
        var wave = analyzer.WaveOf("a");
        Assert.True(wave.Covers(0, 199.5));
        Assert.Equal(1f, new[] { 0.0, 50, 100, 150 }.Max(t => wave.Peak(w => w.Full, t, t + 50)!.Value));
        // A file shorter than it says: no endless reading.
        var wrong = new Decoder(length: 90);
        var other = new FlowAnalyzer(null, wrong);
        for (var i = 0; i < 20 && await other.NextWaveAsync("a", file, 200, 100) is not null; i++) { }
        Assert.InRange(wrong.Read.Count, 1, 4);
    }

    [Fact]
    public void PiecesAreDrawnAgainstTheLoudestOfTheSong()
    {
        static FlowWaveform Piece(double start, float loud, double bin = 0.02) =>
            FlowWaveform.Make([.. Enumerable.Range(0, (int)(10 * Rate)).Select(i => loud * (float)Math.Sin(i * 0.1))], Rate, start, bin, scaled: false)!;
        var wave = SongWaveform.Empty.With(Piece(0, 0.2f)).With(Piece(40, 0.8f));
        Assert.Equal(0.8f, wave.Loudest, 2);
        Assert.Equal(0.25f, wave.Peak(w => w.Full, 2, 4)!.Value, 2);
        Assert.Equal(1f, wave.Peak(w => w.Full, 41, 42)!.Value, 2);
        Assert.Null(wave.Peak(w => w.Full, 20, 30));
        Assert.Equal((true, false), (wave.Covers(1, 9), wave.Covers(1, 41)));
        // The same again changes nothing; a coarse one goes when a fine one covers it.
        Assert.Same(wave, wave.With(Piece(0, 0.2f)));
        Assert.Same(wave, wave.With(Piece(0, 0.2f, bin: 0.2)));
        Assert.Single(SongWaveform.Empty.With(Piece(0, 0.2f, bin: 0.2)).With(Piece(0, 0.2f)).Pieces);
        Assert.Equal((0.02, 0.2), (SongWaveform.BinOf(600), SongWaveform.BinOf(3600)));
        // Where a fine piece lies in a coarse one, it alone is drawn.
        var both = SongWaveform.Empty.With(Piece(0, 0.8f, bin: 0.2)).With(Piece(2, 0.4f));
        Assert.Equal(0.5f, both.Peak(w => w.Full, 4, 4.1)!.Value, 3);
        Assert.Equal(1, both.Peak(w => w.Full, 1.5, 4)!.Value, 3);
        Assert.Equal(0, SongWaveform.Empty.Loudest);
    }

    // MARK: While a song plays

    private static readonly TransitionChoice Placed = new() { OutAt = 90000, InAt = 60000, Beats = 14 };
    private static readonly FlowEdges Edges = new(0, 180, 0, 200, false);

    [Fact]
    public void APlaceThatWasPassedStaysPassed()
    {
        var watch = new PlaceWatch();
        var said = 0;
        watch.Passed = () => said++;
        TransitionChoice At(double now, double need = 0.3) => watch.Held("a>b", Placed, Edges, now, need);
        Assert.Equal(Placed, At(80));
        Assert.True(watch.Changed);
        Assert.Equal(Placed, At(80.25));
        Assert.False(watch.Changed);
        // Too late by a run-up that trembles: from then on it doesn't come and go.
        Assert.Null(At(89.8, need: 0.5).OutAt);
        Assert.True(watch.Changed);
        Assert.Null(At(89.85, need: 0.1).OutAt);
        Assert.False(watch.Changed);
        Assert.Null(At(89.4, need: 0.1).OutAt);
        // The next song's place holds on.
        Assert.Equal(60000, At(120).InAt);
        Assert.Equal(1, said);
        // Back before it: it counts again by itself.
        Assert.Equal(Placed, At(85));
        Assert.True(watch.Changed);
        Assert.False(watch.IsPassed);
        // A seek over it, and a start after it.
        Assert.Null(At(140).OutAt);
        Assert.Null(new PlaceWatch().Held("a>b", Placed, Edges, 100, 0.3).OutAt);
        Assert.Equal(2, said);
    }

    [Fact]
    public void AStartThatWasCalledOffCountsAsPassed()
    {
        var watch = new PlaceWatch();
        Assert.Equal(Placed, watch.Held("a>b", Placed, Edges, 88, 0.3));
        Assert.True(watch.Pass(88));
        Assert.Null(watch.Held("a>b", Placed, Edges, 88.25, 0.3).OutAt);
        Assert.True(watch.Changed);
        Assert.Null(watch.Held("a>b", Placed, Edges, 87.6, 0.3).OutAt);
        Assert.Equal(Placed, watch.Held("a>b", Placed, Edges, 87.4, 0.3));
        // Without a place there is nothing to pass.
        var none = new PlaceWatch();
        none.Held("a>b", new TransitionChoice(), Edges, 88, 0.3);
        Assert.False(none.Pass(88));
        Assert.False(none.IsPassed);
    }

    [Fact]
    public void SomethingElseIsANewPlace()
    {
        PlaceWatch Passed()
        {
            var watch = new PlaceWatch();
            watch.Held("a>b", Placed, Edges, 80, 0.3);
            watch.Pass(80);
            Assert.Null(watch.Held("a>b", Placed, Edges, 80.25, 0.3).OutAt);
            return watch;
        }
        Assert.NotNull(Passed().Held("a>c", Placed, Edges, 80.5, 0.3).OutAt);
        Assert.NotNull(Passed().Held("a>b", Placed with { Beats = 8 }, Edges, 80.5, 0.3).OutAt);
        Assert.NotNull(Passed().Held("a>b", Placed, Edges with { EndA = 170 }, 80.5, 0.3).OutAt);
        Assert.NotNull(Passed().Held("a>b", Placed, Edges with { StartB = 4 }, 80.5, 0.3).OutAt);
        // The end known a little better, or the next one's for the first time, isn't.
        Assert.Null(Passed().Held("a>b", Placed, Edges with { EndA = 180.4 }, 80.5, 0.3).OutAt);
        Assert.Null(Passed().Held("a>b", Placed, Edges with { EndB = null }, 80.5, 0.3).OutAt);
        // Trimmed away and back.
        var watch = new PlaceWatch();
        Assert.Null(watch.Held("a>b", Placed, Edges with { EndA = 85 }, 60, 0.3).OutAt);
        Assert.False(watch.IsPassed);
        Assert.Equal(Placed, watch.Held("a>b", Placed, Edges, 60, 0.3));
    }

    [Fact]
    public void APauseRemembersNothing()
    {
        var watch = new PlaceWatch();
        Assert.Null(watch.Held("a>b", Placed, Edges, 120, 0.3, pausing: true).OutAt);
        Assert.False(watch.IsPassed);
        watch.Held("a>b", Placed, Edges, 120, 0.3);
        Assert.True(watch.IsPassed);
        // Shown while pausing before it: it is there; playing on from after it, it stays passed.
        Assert.NotNull(watch.Held("a>b", Placed, Edges, 60, 0.3, pausing: true).OutAt);
        Assert.True(watch.IsPassed);
        Assert.Null(watch.Held("a>b", Placed, Edges, 120, 0.3).OutAt);
    }

    [Fact]
    public void RepeatOneKeepsItsPlanOnceThePlacesAreKnown()
    {
        var plans = new RepeatPlan();
        var made = 0;
        FlowPlan Make() => new(TransitionStyle.Fade, 90, 97, 60 + made++, 1, 0.5, 14, new());
        var basis = new RepeatPlan.Basis("a", Placed, null, true, 1, null, null, 75, 45);
        // Neither the start nor the end of the song matters for it.
        var info = new FlowInfo();
        Assert.Equal(60, plans.Plan(basis, info, 180, true, Make, isKnown: false)!.InStart);
        Assert.Equal(61, plans.Plan(basis, info, 180, true, Make, isKnown: true)!.InStart);
        Assert.Equal(61, plans.Plan(basis, info, 180, true, Make, isKnown: true)!.InStart);
        // Another piece, or the place passed in this round.
        Assert.Equal(62, plans.Plan(basis with { StretchA = 90 }, info, 180, true, Make, isKnown: true)!.InStart);
        Assert.Equal(63, plans.Plan(basis with { Choice = Placed with { OutAt = null }, StretchA = null }, info, 180, true, Make, isKnown: true)!.InStart);
    }
}
