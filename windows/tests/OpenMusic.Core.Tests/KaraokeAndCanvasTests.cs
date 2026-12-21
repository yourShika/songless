using System.Text;
using OpenMusic.Providers.YouTube;

namespace OpenMusic.Core.Tests;

/// <summary>Karaoke's word timing, Reduce Vocals' filter, the Canvas's black-bar finder and chosen Canvases (ports of
/// LyricsStyles.swift, VocalFilter.swift, CanvasLetterbox.swift and CanvasChoice.swift).</summary>
public class KaraokeAndCanvasTests
{
    // MARK: Karaoke

    [Theory]
    [InlineData("love", 1)]
    [InlineData("morning", 2)]
    [InlineData("calling", 2)]
    [InlineData("little", 2)]
    [InlineData("a", 1)]
    [InlineData("rhythm", 1)]
    [InlineData("東京", 2)]
    [InlineData("사랑해", 3)]
    [InlineData("Straße", 1)]
    public void SyllablesAreCountedRoughly(string word, int expected) => Assert.Equal(expected, KaraokeTiming.Syllables(word));

    [Fact]
    public void EstimatedWordsFillInOrderAndEndBeforeTheNextLine()
    {
        var line = KaraokeTiming.Estimated("City lights are calling", 10, 13);
        Assert.False(line.Timed);
        Assert.Equal(["City", "lights", "are", "calling"], line.Words.Select(w => w.Text));
        // One after another, no gaps.
        for (var i = 1; i < line.Words.Count; i++) Assert.Equal(line.Words[i - 1].Pieces[0].End, line.Words[i].Pieces[0].Start, 9);
        Assert.Equal(10, line.Words[0].Pieces[0].Start, 9);
        // 3 s to the next line: done 0.45 s before it (15 %), or sooner when sung faster than that.
        var end = line.Words[^1].Pieces[0].End;
        Assert.True(end <= 13 - 0.45 + 1e-9, $"ends at {end}");
        Assert.Equal(0, line.Words[1].Progress(10), 9);
        Assert.Equal(1, line.Words[0].Progress(end), 9);
        var mid = (line.Words[2].Pieces[0].Start + line.Words[2].Pieces[0].End) / 2;
        Assert.Equal(0.5, line.Words[2].Progress(mid), 6);
    }

    [Fact]
    public void EstimatedLinesWithoutANextLineTakeTheirNaturalTime()
    {
        var line = KaraokeTiming.Estimated("Sing it back to me", 0, null);
        // Five words, five syllables: 5 × 0.42 + 0.3.
        Assert.Equal(2.4, line.Words[^1].Pieces[0].End, 6);
        // A very short gap still leaves a quarter second.
        var squeezed = KaraokeTiming.Estimated("Sing it back to me", 0, 0.1);
        Assert.Equal(0.25, squeezed.Words[^1].Pieces[0].End, 6);
    }

    [Fact]
    public void TimedPiecesJoinIntoWordsAtSpaces()
    {
        var line = KaraokeTiming.Timed([new(1.0, "Hel"), new(1.4, "lo "), new(2.0, "world")], end: 3.0, next: null);
        Assert.True(line.Timed);
        Assert.Equal(["Hello", "world"], line.Words.Select(w => w.Text));
        var hello = line.Words[0];
        Assert.Equal(2, hello.Pieces.Count);
        Assert.Equal(0.6, hello.Pieces[0].Share, 6);
        Assert.Equal(0.6, hello.Progress(1.4), 6);
        Assert.Equal(1, hello.Progress(2.0), 6);
        Assert.Equal(0.5, line.Words[1].Progress(2.5), 6);
    }

    [Fact]
    public void LinesFollowTheLyricsAndSkipUntimedOnes()
    {
        var lyrics = new Lyrics([new LyricLine(1, "One two"), new LyricLine(null, "untimed"), new LyricLine(4, "Three")]);
        var lines = KaraokeTiming.Lines(lyrics);
        Assert.NotNull(lines[0]);
        Assert.Null(lines[1]);
        Assert.True(lines[0]!.Words[^1].Pieces[0].End <= 4);
        Assert.Null(KaraokeTiming.LineAt(lyrics, 0.5));
        Assert.Equal(0, KaraokeTiming.LineAt(lyrics, 0.95));
        Assert.Equal(2, KaraokeTiming.LineAt(lyrics, 5));
    }

    // MARK: Reduce Vocals

    private static float[] Stereo(double frequency, double left, double right, int rate = 44100, double seconds = 1)
    {
        var frames = (int)(rate * seconds);
        var data = new float[frames * 2];
        for (var i = 0; i < frames; i++)
        {
            var v = Math.Sin(2 * Math.PI * frequency * i / rate) * 0.5;
            data[2 * i] = (float)(v * left);
            data[2 * i + 1] = (float)(v * right);
        }
        return data;
    }

    /// <summary>Level of the second half (after the filters settled), in dB against the input's.</summary>
    private static double Change(float[] input, float[] output)
    {
        double a = 0, b = 0;
        for (var i = input.Length / 2; i < input.Length; i++)
        {
            a += (double)input[i] * input[i];
            b += (double)output[i] * output[i];
        }
        return 10 * Math.Log10((b + 1e-30) / a);
    }

    private static float[] Run(float[] input, float amount)
    {
        var output = (float[])input.Clone();
        var processor = new VocalReductionProcessor(44100, 2);
        for (var at = 0; at < output.Length; at += 1024) processor.Process(output.AsSpan(at, Math.Min(1024, output.Length - at)), amount);
        return output;
    }

    [Fact]
    public void MidBandGainFollowsTheSquaredAmount()
    {
        Assert.Equal(1, VocalReductionProcessor.Gain(0), 9);
        Assert.Equal(0.25, VocalReductionProcessor.Gain(0.5), 9);
        Assert.Equal(0, VocalReductionProcessor.Gain(1), 9);
    }

    [Fact]
    public void CenteredVocalsDropAndTheRestStays()
    {
        // A centered 1 kHz tone (a voice) all but goes at full amount.
        var voice = Stereo(1000, 1, 1);
        Assert.True(Change(voice, Run(voice, 1)) < -40, "1 kHz in the middle drops");
        // Half way it's clearly quieter, not gone.
        var half = Change(voice, Run(voice, 0.5f));
        Assert.InRange(half, -14, -9);
        // Bass and highs in the middle stay (within a dB), as does anything panned to one side only in its side part.
        var bass = Stereo(60, 1, 1);
        Assert.InRange(Change(bass, Run(bass, 1)), -1, 1);
        var air = Stereo(14000, 1, 1);
        Assert.InRange(Change(air, Run(air, 1)), -1, 1);
        var side = Stereo(1000, 1, -1);
        Assert.InRange(Change(side, Run(side, 1)), -0.1, 0.1);
    }

    [Fact]
    public void OffLeavesTheAudioUntouchedAndMonoPassesThrough()
    {
        var music = Stereo(440, 1, 0.3);
        var copy = (float[])music.Clone();
        var processor = new VocalReductionProcessor(48000, 2);
        Assert.False(processor.WouldProcess(0));
        Assert.False(processor.Process(copy, 0));
        Assert.Equal(music, copy);
        var mono = new VocalReductionProcessor(48000, 1);
        Assert.False(mono.WouldProcess(1));
        // After being on, it glides back to 1 over one more block, then steps aside.
        Assert.True(processor.Process(copy.AsSpan(0, 2048), 1));
        Assert.True(processor.WouldProcess(0));
        Assert.True(processor.Process(copy.AsSpan(2048, 2048), 0));
        Assert.False(processor.WouldProcess(0));
    }

    [Fact]
    public void TheLimiterOnlyBendsPeaks()
    {
        Assert.Equal(0.5f, VocalReductionProcessor.Limit(0.5f));
        Assert.Equal(-0.9f, VocalReductionProcessor.Limit(-0.9f));
        Assert.InRange(VocalReductionProcessor.Limit(1.5f), 0.99f, 1f);
        Assert.InRange(VocalReductionProcessor.Limit(-3f), -1f, -0.99f);
    }

    [Fact]
    public void TheSharedAmountIsClamped()
    {
        var before = VocalReduction.Amount;
        try
        {
            VocalReduction.Amount = 2;
            Assert.Equal(1, VocalReduction.Amount);
            VocalReduction.Amount = float.NaN;
            Assert.Equal(0, VocalReduction.Amount);
        }
        finally
        {
            VocalReduction.Amount = before;
        }
    }

    // MARK: Black bars

    /// <summary>A gray frame: dark bars of <paramref name="bar"/> rows at the top and bottom (and columns at the sides),
    /// a picture of <paramref name="lit"/> between them (with a dark spot, which mustn't count).</summary>
    private static byte[] Frame(int w, int h, int barRows, int barColumns, byte lit = 120)
    {
        var px = new byte[w * h];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var inside = y >= barRows && y < h - barRows && x >= barColumns && x < w - barColumns;
                px[y * w + x] = inside ? (x % 7 == 3 ? (byte)10 : lit) : (byte)(x % 3 == 0 ? 12 : 4);
            }
        return px;
    }

    [Fact]
    public void BarsAreFoundOnSyntheticFrames()
    {
        // 160 × 90 with 12 dark rows above and below: a cinema-wide film in a 16:9 frame.
        var box = CanvasLetterbox.Frame(Frame(160, 90, 12, 0), 160, 90);
        Assert.NotNull(box);
        Assert.Equal(12 / 90.0, box!.Value.Top, 6);
        Assert.Equal(78 / 90.0, box.Value.Bottom, 6);
        Assert.Equal(0, box.Value.Left, 6);
        Assert.Equal(1, box.Value.Right, 6);
        // Pillarbox: a 4:3 picture in 16:9.
        var pillar = CanvasLetterbox.Frame(Frame(160, 90, 0, 20), 160, 90)!.Value;
        Assert.Equal(20 / 160.0, pillar.Left, 6);
        Assert.Equal(140 / 160.0, pillar.Right, 6);
        // An all-black frame says nothing.
        Assert.Null(CanvasLetterbox.Frame(new byte[160 * 90], 160, 90));
        // A bright line inside a bar (a logo) stops it there.
        var logo = Frame(160, 90, 12, 0);
        logo[5 * 160 + 80] = 200;
        Assert.Equal(5 / 90.0, CanvasLetterbox.Frame(logo, 160, 90)!.Value.Top, 6);
    }

    [Fact]
    public void FramesCombineToTheSmallestBarsAndThinOnesAreIgnored()
    {
        var a = CanvasLetterbox.Frame(Frame(160, 90, 12, 0), 160, 90);
        // A dark scene: more rows dark at the top, which the other frames don't share.
        var b = CanvasLetterbox.Frame(Frame(160, 90, 20, 0), 160, 90);
        var combined = CanvasLetterbox.Combine([a, b, null]);
        Assert.Equal(12 / 90.0, combined!.Value.Top, 6);
        // 2 rows of 90 (2 %) aren't worth a zoom.
        Assert.Null(CanvasLetterbox.Combine([CanvasLetterbox.Frame(Frame(160, 90, 2, 0), 160, 90)]));
        Assert.Null(CanvasLetterbox.Combine([null, null]));
    }

    [Fact]
    public void TheZoomHidesTheBarsAndNeverShowsAnEdge()
    {
        // 16:9 video with bars of 13.3 % at top and bottom, shown in a 16:9 view: zoom 1/0.733 = 1.36.
        var box = new CanvasLetterbox.Box(12 / 90.0, 78 / 90.0, 0, 1);
        var t = CanvasLetterbox.Transform(box, 1920, 1080, 1600, 900);
        Assert.Equal(90 / 66.0, t.Scale, 4);
        Assert.Equal(0, t.X, 6);
        Assert.Equal(0, t.Y, 6);
        // A portrait view already crops the sides past the bars' effect: the top and bottom still need hiding.
        var portrait = CanvasLetterbox.Transform(box, 1920, 1080, 450, 800);
        Assert.Equal(90 / 66.0, portrait.Scale, 4);
        // At most 2.4×.
        Assert.Equal(2.4, CanvasLetterbox.Transform(new CanvasLetterbox.Box(0.45, 0.55, 0, 1), 1920, 1080, 1600, 900).Scale, 6);
        // Off-center bars: the lit part's center moves to the middle, but only as far as the picture reaches.
        var off = CanvasLetterbox.Transform(new CanvasLetterbox.Box(0.2, 1, 0, 1), 1920, 1080, 1600, 900);
        var room = (1600 / 1920.0 * 1080 * off.Scale - 900) / 2;
        Assert.True(off.Y < 0 && Math.Abs(off.Y) <= room + 1e-9);
        // No bars: nothing moves; with no size known, nothing either.
        Assert.Equal(CanvasLetterbox.Placement.Identity, CanvasLetterbox.Transform(new CanvasLetterbox.Box(0, 1, 0, 1), 1920, 1080, 1600, 900));
        Assert.Equal(CanvasLetterbox.Placement.Identity, CanvasLetterbox.Place(box, 0, 0, 100, 100));
    }

    /// <summary>A BGRA picture: <paramref name="color"/> where <paramref name="lit"/> says no, light gray where it says yes.</summary>
    private static byte[] Colored(int w, int h, (byte R, byte G, byte B) color, Func<int, int, bool> lit)
    {
        var px = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var i = (y * w + x) * 4;
                var (r, g, b) = lit(x, y) ? ((byte)90, (byte)90, (byte)90) : color;
                (px[i], px[i + 1], px[i + 2], px[i + 3]) = (b, g, r, 255);
            }
        return px;
    }

    private static CanvasLetterbox.Box? Bars(byte[] bgra, int w, int h) =>
        CanvasLetterbox.Combine([.. Enumerable.Repeat(0, 3).Select(_ => CanvasLetterbox.Frame(CanvasLetterbox.Brightest(bgra), w, h))]);

    [Fact]
    public void ADarkPurpleClipHasNoBars()
    {
        // The audit's case: dark violet (20, 10, 40 = gray 16) around a lit part from 19 % to 70 % and 8 % to 94 %.
        const int w = 160, h = 90;
        var px = Colored(w, h, (20, 10, 40), (x, y) => x >= 0.08 * w && x < 0.94 * w && y >= 0.19 * h && y < 0.70 * h);
        Assert.Null(Bars(px, w, h));
        // Its brightest channel is what is read, not its gray.
        Assert.Equal(40, CanvasLetterbox.Brightest([40, 10, 20, 255])[0]);
    }

    [Fact]
    public void TrueBlackBarsOfTwelvePercentAreFound()
    {
        const int w = 160, h = 90;
        // 11 of 90 rows above and below (12 %), nearly black.
        var px = Colored(w, h, (3, 2, 4), (_, y) => y >= 11 && y < 79);
        var box = Bars(px, w, h);
        Assert.NotNull(box);
        Assert.Equal(11 / 90.0, box!.Value.Top, 6);
        Assert.Equal(79 / 90.0, box.Value.Bottom, 6);
        Assert.Equal(0, box.Value.Left, 6);
        Assert.Equal(1, box.Value.Right, 6);
    }

    [Fact]
    public void BarsOnlyCountInPairsOfAboutTheSameSize()
    {
        const int w = 160, h = 90;
        // Black above (19 %), black below (30 %): a dark picture lit off-center, not bars.
        Assert.Null(Bars(Colored(w, h, (0, 0, 0), (_, y) => y >= 17 && y < 63), w, h));
        // Black only above (a night sky).
        Assert.Null(Bars(Colored(w, h, (0, 0, 0), (_, y) => y >= 15), w, h));
        // Uneven sides are dropped, even bars above and below kept: only that axis zooms.
        var box = Bars(Colored(w, h, (0, 0, 0), (x, y) => y >= 10 && y < 80 && x >= 30 && x < 155), w, h);
        Assert.NotNull(box);
        Assert.Equal(10 / 90.0, box!.Value.Top, 6);
        Assert.Equal(0, box.Value.Left, 6);
        Assert.Equal(1, box.Value.Right, 6);
        // A little uneven (a logo, a soft edge) is still a pair.
        Assert.NotNull(Bars(Colored(w, h, (0, 0, 0), (_, y) => y >= 9 && y < 79), w, h));
    }

    [Fact]
    public void PanMovesTheSliceWithinThePicture()
    {
        // A 16:9 video in a 9:16 view: the picture reaches far past both sides.
        var left = CanvasLetterbox.Place(null, 1920, 1080, 450, 800, pan: -1);
        var right = CanvasLetterbox.Place(null, 1920, 1080, 450, 800, pan: 1);
        var reach = (1920 * (800 / 1080.0) - 450) / 2;
        Assert.Equal(reach, left.X, 6);
        Assert.Equal(-reach, right.X, 6);
        Assert.Equal(0, CanvasLetterbox.Place(null, 1920, 1080, 450, 800).X, 6);
        // A wide view leaves nothing to pan.
        Assert.Equal(0, CanvasLetterbox.Place(null, 1920, 1080, 1600, 900, pan: 1).X, 6);
    }

    // MARK: Chosen Canvases

    [Fact]
    public void ChoicesReadAndWriteSwiftsJson()
    {
        // What Swift's JSONEncoder writes for [String: CanvasChoice].
        var swift = """{"ytm:abc":{"off":{}},"spotify:xyz":{"video":{"id":"dQw4w9WgXcQ","start":42.5,"length":8,"pan":-0.25}}}""";
        var all = CanvasChoices.Decode(Encoding.UTF8.GetBytes(swift));
        Assert.IsType<CanvasChoice.Off>(all["ytm:abc"]);
        Assert.Equal(new CanvasChoice.Video("dQw4w9WgXcQ", 42.5, 8, -0.25), all["spotify:xyz"]);
        var again = CanvasChoices.Decode(CanvasChoices.Encode(all));
        Assert.Equal(all.Count, again.Count);
        Assert.Equal(all["spotify:xyz"], again["spotify:xyz"]);
        Assert.Contains("\"off\":{}", Encoding.UTF8.GetString(CanvasChoices.Encode(all)));
        Assert.Empty(CanvasChoices.Decode("not json"u8));
    }

    /// <summary>Another device or an edited backup may say anything: that choice is left out, the others stay.</summary>
    [Theory]
    [InlineData("""{"id":"x","start":"3","length":8}""")]
    [InlineData("""{"id":"x","start":3,"length":null}""")]
    [InlineData("""{"id":"x","start":1e300,"length":8,"pan":0}""")]
    [InlineData("""{"id":5,"start":3,"length":8}""")]
    [InlineData("[]")]
    public void AChoiceWithWrongTypesIsLeftOut(string video)
    {
        var all = CanvasChoices.Decode(Encoding.UTF8.GetBytes($$"""{"a":{"video":{{video}}},"b":{"video":{"id":"y","start":1,"length":8,"pan":"left"} } }"""));
        Assert.Equal(new CanvasChoice.Video("y", 1, 8, 0), Assert.Single(all).Value);
    }

    /// <summary>A virus scanner or a backup program holds the file: the choices in it aren't written over.</summary>
    [Fact]
    public void AFileThatCantBeReadKeepsItsChoices()
    {
        var folder = Directory.CreateTempSubdirectory("songless-canvas-");
        try
        {
            var store = new CanvasChoices(Path.Combine(folder.FullName, "canvas-choices.json"));
            Assert.True(store.Set(new CanvasChoice.Off(), "a"));
            using (File.Open(store.Path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.False(store.Set(new CanvasChoice.Off(), "b"));
                Assert.Equal(0, store.Merge(new Dictionary<string, CanvasChoice> { ["b"] = new CanvasChoice.Off() }));
            }
            Assert.Equal(["a"], store.All.Keys);
            Assert.True(store.Set(new CanvasChoice.Off(), "b"));
            Assert.Equal(["a", "b"], store.All.Keys.Order());
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void ChoicesAreKeptPerSongInTheirFile()
    {
        var path = Path.Combine(Path.GetTempPath(), "songless-tests", Guid.NewGuid().ToString("N"), "canvas-choices.json");
        try
        {
            var store = new CanvasChoices(path);
            Assert.Null(store.Choice("a"));
            store.Set(new CanvasChoice.Off(), "a");
            store.Set(new CanvasChoice.Video("v", 1, 5, 0), "b");
            var reopened = new CanvasChoices(path);
            Assert.IsType<CanvasChoice.Off>(reopened.Choice("a"));
            Assert.Equal(new CanvasChoice.Video("v", 1, 5, 0), reopened.Choice("b"));
            reopened.Set(null, "a");
            Assert.Null(new CanvasChoices(path).Choice("a"));
        }
        finally
        {
            try { Directory.Delete(Path.GetDirectoryName(Path.GetDirectoryName(path))!, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void ChosenFilesAreNamedByStretchAndSlice()
    {
        var file = YouTubeMusicProvider.ChosenFile("c", new CanvasChoice.Video("vid", 12.34, 8, -0.5));
        Assert.Equal(Path.Combine("c", "vid-123-80--50.mp4"), file);
        var track = new Track { ProviderID = "1", Provider = ProviderId.YouTubeMusic, Title = "x", Extra = new Dictionary<string, string> { ["substituteFor"] = "spotify:9" } };
        Assert.Equal("spotify:9", YouTubeMusicProvider.CanvasKey(track));
    }

    [Fact]
    public void StoryboardSpecPicksTheSharpestLevelWithFewSheets()
    {
        var spec = "https://i.ytimg.com/sb/ID/storyboard3_L$L/$N.jpg?sqp=x|48#27#100#10#10#0#default#rs$A|80#45#100#10#10#2000#M$M#rs$B|160#90#100#5#5#2000#M$M#rs$C";
        var board = CanvasStoryboard.Parse(spec, 200)!;
        Assert.Equal(160, board.Width);
        Assert.Equal(4, board.Sheets.Count);
        Assert.Equal(2, board.Interval);
        Assert.Equal("https://i.ytimg.com/sb/ID/storyboard3_L2/M1.jpg?sqp=x&sigh=rs$C", board.Sheets[1].OriginalString);
        // 61 s: thumbnail 30, on sheet 1 (25 a sheet), cell 5: row 1, column 0.
        Assert.Equal((1, 0, 90, 160, 90), board.Cell(61));
        // With at most 2 sheets, the 80-wide level (one sheet) wins.
        Assert.Equal(80, CanvasStoryboard.Parse(spec, 200, maxSheets: 2)!.Width);
        Assert.Null(CanvasStoryboard.Parse("nothing", 10));
    }
}
