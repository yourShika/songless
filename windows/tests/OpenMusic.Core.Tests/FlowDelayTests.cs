using OpenMusic.Core;

namespace OpenMusic.Core.Tests;

/// <summary>What puts the next song exactly on the beat (<see cref="FlowDelay"/>), and what Flow knows of a song from
/// elsewhere: its sung lines, and whether it has to be measured again.</summary>
public class FlowDelayTests
{
    private const int Rate = 48000;

    private static float Song(int frame, int channel) => (float)(Math.Sin(2 * Math.PI * 1000 * frame / Rate) * (channel == 0 ? 0.5 : 0.25));

    private static float[] Run(FlowDelay delay, FlowFXControl control, int from, int frames, Action<int>? before = null)
    {
        var result = new List<float>();
        for (var f = from; f < from + frames; f += 480)
        {
            before?.Invoke(f);
            var block = new float[960];
            for (var i = 0; i < 480; i++) (block[2 * i], block[2 * i + 1]) = (Song(f + i, 0), Song(f + i, 1));
            delay.Process(block, control);
            result.AddRange(block);
        }
        return [.. result];
    }

    [Fact]
    public void HeldBackTheSoundIsTheSameOnlyLater()
    {
        var (delay, control) = (new FlowDelay(Rate, 2), new FlowFXControl());
        Assert.False(delay.Process(new float[960], control));
        control.HoldBack(0.1);
        Assert.Equal(0.1, control.Delay);
        var sound = Run(delay, control, 0, Rate);
        for (var f = 0; f < Rate; f++)
            for (var c = 0; c < 2; c++)
                Assert.Equal(f < 4800 ? 0 : Song(f - 4800, c), sound[2 * f + c]);
        // More than the line holds isn't asked of it.
        control.HoldBack(9);
        Assert.Equal(FlowDelay.Longest, control.Delay);
        control.HoldBack(-1);
        Assert.Equal(0, control.Delay);
    }

    [Fact]
    public void TheSoundCatchesUpWithoutAStep()
    {
        var (delay, control) = (new FlowDelay(Rate, 2), new FlowFXControl());
        control.HoldBack(0.1);
        Run(delay, control, 0, Rate);
        control.LetDelayFall();
        // 100 ms at 4 ms a second: 25 s.
        var sound = Run(delay, control, Rate, 26 * Rate);
        Assert.Equal(0, control.Delay);
        // A 1 kHz tone moves by at most 0.0655 from sample to sample (a trace more while it is sharper): a click would be more.
        for (var f = 1; f < 26 * Rate; f++) Assert.InRange(Math.Abs(sound[2 * f] - sound[2 * f - 2]), 0, 0.067);
        for (var f = 25 * Rate + 4800; f < 26 * Rate; f++) Assert.Equal(Song(Rate + f, 0), sound[2 * f]);
        // Set anew while it falls (the song was moved): that counts.
        control.HoldBack(0.2);
        control.LetDelayFall();
        Run(delay, control, 0, 9600);
        Assert.InRange(control.Delay, 0.199, 0.1995);
        control.HoldBack(0);
        Assert.Equal(0, control.Delay);
        var after = Run(delay, control, 0, 960);
        Assert.Equal(Song(100, 0), after[200]);
    }

    [Fact]
    public void AFilterThatIsLateStartsFromNothing()
    {
        var plan = new FlowPlan(TransitionStyle.Filter, 100, 102, 0, 1, 0.5, 4, FlowRecipe.Lift.Mix()) { LeadBeats = 8 };
        Assert.Same(plan, plan.LeadingFrom(95));
        var late = plan.LeadingFrom(98.2);
        Assert.Equal(3, late.LeadBeats);
        Assert.Equal(98.5, late.LeadStart);
        Assert.True(late.Before(-1.49).HighPass < plan.Before(-1.49).HighPass);
        Assert.Equal(0, plan.LeadingFrom(99.8).LeadBeats);
    }

    [Fact]
    public void TheMixIsMadeByThePlaceInTheSong()
    {
        // B comes in at 10 s of its own, played 5 % slower, over 4 beats of 0.5 s.
        var plan = new FlowPlan(TransitionStyle.Fade, 100, 102, 10, 0.95, 0.5, 4);
        Assert.Equal(FlowFX.Neutral, plan.AtA(99));
        Assert.Equal(plan.Fx(1).A, plan.AtA(101));
        Assert.Equal(0, plan.AtA(102).Gain);
        Assert.Equal(0, plan.AtB(9.9).Gain);
        Assert.Equal(plan.Fx(1).B.Gain, plan.AtB(10.95).Gain, 5);
        Assert.Equal(FlowFX.Neutral, plan.AtB(11.91));
        // A at a tempo of its own (×1.25): the transition takes less time on the clock.
        Assert.Equal(plan.Fx(1).B.Gain, plan.AtB(10 + 0.95 / 1.25, 1.25).Gain, 5);

        // A block from 99.95 to 100.05 s of a song that is cut at 100: whole before, silent after, down within 5 ms.
        var cut = new FlowPlan(TransitionStyle.Cut, 100, 100, 0, 1, 0.5, 0);
        var processor = new FlowProcessor(1000, 2);
        var block = new float[200];
        Array.Fill(block, 1);
        processor.Process(block, 99.95, cut.AtA);
        Assert.All(block[..100], v => Assert.Equal(1, v));
        Assert.InRange(block[104], 0.01f, 0.99f);
        Assert.All(block[110..], v => Assert.Equal(0, v));
        // The next block goes on silent; without a mix it is full again.
        Array.Fill(block, 1);
        processor.Process(block, 100.05, cut.AtA);
        Assert.All(block, v => Assert.Equal(0, v));
        processor.FullVolume();
        Array.Fill(block, 1);
        processor.Process(block, 1, _ => FlowFX.Neutral);
        Assert.All(block, v => Assert.Equal(1, v));
    }

    [Fact]
    public void SungLinesComeFromTheLyrics()
    {
        var lyrics = new Lyrics([new(10, "Some words here"), new(12, "♪"), new(20, "More"), new(20.5, "words"), new(null, "untimed"), new(60, "The last one")]);
        var lines = SungLine.Of(lyrics, 500)!;
        Assert.Equal([10.5, 20.5, 21, 60.5], lines.Select(l => l.Start));
        Assert.Equal(12.27, lines[0].End, 9);
        Assert.Equal(21, lines[1].End);
        Assert.Null(SungLine.Of(new Lyrics([new(null, "words")])));
        Assert.Null(SungLine.Of(null));
    }

    private sealed class Decoder(Func<FlowAudio?> audio) : IFlowDecoder
    {
        public int Asked;

        public Task<FlowAudio?> DecodeAsync(Track track, CancellationToken ct)
        {
            Asked++;
            return Task.FromResult(audio());
        }
    }

    [Fact]
    public async Task AnOldMeasurementIsMadeAgainOnlyForATransition()
    {
        var file = Path.Combine(Path.GetTempPath(), $"songless-{Guid.NewGuid():N}.json");
        try
        {
            var old = new FlowInfo { Intro = new BeatGrid { Bpm = 120, FirstBeat = 0, Confidence = 1, Energy = [1, 1] }, Length = 200 };
            var track = new Track { Provider = ProviderId.YouTubeMusic, ProviderID = "t", Title = "T", Artists = [], Duration = 200 };
            await File.WriteAllTextAsync(file, System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, FlowInfo> { [track.Id] = old }, FlowJsonContext.Default.DictionaryStringFlowInfo));
            FlowAudio? audio = null;
            var decoder = new Decoder(() => audio);
            var analyzer = new FlowAnalyzer(file, decoder);
            Assert.False(analyzer.Cached(track)!.IsDetailed);
            Assert.Equal(120, (await analyzer.InfoAsync(track))!.Intro!.Bpm);
            Assert.Equal(0, decoder.Asked);
            // It can't be fetched now: what is known stays, and it isn't asked for again.
            await analyzer.InfoAsync(track, detailed: true);
            Assert.True(analyzer.HasFailed(track));
            Assert.Equal(120, (await analyzer.InfoAsync(track, detailed: true))!.Intro!.Bpm);
            Assert.Equal(1, decoder.Asked);
            // Another device has measured it again: that one.
            var fresh = old with { Intro = old.Intro with { Bpm = 121, Bands = [0, 0, 0, 0, 0, 0] } };
            analyzer.Others = _ => fresh;
            Assert.Equal(121, (await analyzer.InfoAsync(track, detailed: true))!.Intro!.Bpm);
            Assert.Equal(1, decoder.Asked);
            // Here, with sound.
            audio = new FlowAudio.Whole(new float[11025 * 10]);
            var again = new FlowAnalyzer(file, decoder);
            Assert.True((await again.InfoAsync(track, detailed: true))!.IsDetailed);
            Assert.Equal(2, decoder.Asked);
            Assert.True(again.Cached(track)!.IsDetailed);
        }
        finally
        {
            File.Delete(file);
        }
    }

    /// <summary>A song an older analyzer measured keeps its beat, and is measured again only while its audio is open.</summary>
    [Fact]
    public async Task AnOlderAnalyzersBeatIsUsedUntilTheSongIsOpen()
    {
        var file = Path.Combine(Path.GetTempPath(), $"songless-{Guid.NewGuid():N}.json");
        try
        {
            var old = new FlowInfo { Intro = new BeatGrid { Bpm = 120, FirstBeat = 0.5, Confidence = 1, Energy = [1, 1], Bands = new byte[6] }, Length = 200 };
            var track = new Track { Provider = ProviderId.YouTubeMusic, ProviderID = "t", Title = "T", Artists = [], Duration = 200 };
            var unclear = track with { ProviderID = "u" };
            await File.WriteAllTextAsync(file, System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, FlowInfo>
            {
                [track.Id] = old, [unclear.Id] = old with { Intro = old.Intro with { Confidence = 0.1 } },
            }, FlowJsonContext.Default.DictionaryStringFlowInfo));
            FlowAudio? audio = null;
            var decoder = new Decoder(() => audio);
            var analyzer = new FlowAnalyzer(file, decoder);
            Assert.False(analyzer.Cached(track)!.IsCurrent);
            Assert.False(analyzer.Wants(track, track.Id, isOpen: false));
            Assert.True(analyzer.Wants(track, track.Id, isOpen: true));
            Assert.False(analyzer.Wants(unclear, unclear.Id, isOpen: true));
            Assert.True(analyzer.Wants(track with { ProviderID = "new" }, "youtubeMusic:new", isOpen: false));
            // A list asks for nothing more.
            Assert.Same(analyzer.Cached(track), await analyzer.InfoAsync(track));
            Assert.Equal(0, decoder.Asked);
            // It couldn't be measured now: the old beat stays, and it isn't tried again and again.
            Assert.Equal(0.5, (await analyzer.InfoAsync(track, detailed: true))!.Intro!.FirstBeat);
            Assert.Equal(1, decoder.Asked);
            Assert.False(analyzer.Wants(track, track.Id, isOpen: true));
            // Another device's newer one counts before this one's own, an older one doesn't.
            var theirs = old with { Intro = old.Intro with { FirstBeat = 0.25 } };
            analyzer.Others = _ => theirs;
            Assert.Equal(0.5, analyzer.Cached(track)!.Intro!.FirstBeat);
            theirs = theirs with { Analyzer = BeatAnalyzer.Version };
            Assert.Equal(0.25, analyzer.Cached(track)!.Intro!.FirstBeat);
            // Moves by beats go on being counted from the beat they were made on here.
            Assert.Equal(0.5, analyzer.Cached(track)!.IntroBefore?.FirstBeat);
            // Measured now: as this version does it, and done.
            audio = new FlowAudio.Whole(FlowTests.Drums(124, 70));
            var again = new FlowAnalyzer(file, decoder) { SaveDelay = TimeSpan.FromMilliseconds(10) };
            Assert.Equal(124, (await again.InfoAsync(track, detailed: true))!.Intro!.Bpm, 0.3);
            Assert.Equal(BeatAnalyzer.Version, again.Cached(track)!.Analyzer);
            Assert.False(again.Wants(track, track.Id, isOpen: true));
            await again.InfoAsync(track, detailed: true);
            Assert.Equal(2, decoder.Asked);
            for (var i = 0; i < 100 && new FlowAnalyzer(file, null).Cached(track)?.IsCurrent != true; i++) await Task.Delay(20);
            Assert.True(new FlowAnalyzer(file, null).Cached(track)!.IsCurrent);
        }
        finally
        {
            File.Delete(file);
        }
    }
}
