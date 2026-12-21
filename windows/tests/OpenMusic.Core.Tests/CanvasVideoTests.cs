using OpenMusic.Core.Support;
using Step = OpenMusic.Core.Support.CanvasVideoSync.Step;

namespace OpenMusic.Core.Tests;

/// <summary>The whole music video as Canvas (FEATURE-01): when it may play, lining its sound up with the song's, and
/// keeping it in time.</summary>
public class CanvasVideoTests
{
    private const double Rate = FlowAnalyzer.Rate;

    private static Track Song(ProviderId provider) => new() { ProviderID = "s1", Provider = provider, Title = "Song", Artists = [new ArtistRef { Name = "Artist" }] };

    [Fact]
    public void NeverWithSpotifysSound()
    {
        Assert.False(CanvasVideo.Allowed(Song(ProviderId.Spotify)));
        Assert.True(CanvasVideo.Allowed(Song(ProviderId.YouTubeMusic)));
        Assert.True(CanvasVideo.Allowed(Song(ProviderId.SoundCloud)));
        Assert.False(CanvasVideo.Allowed(null));
    }

    [Fact]
    public void FineTuningStaysWithinTenSeconds()
    {
        Assert.Equal(0.1, CanvasVideo.Nudged(0, CanvasVideo.SmallStep));
        Assert.Equal(-1.1, CanvasVideo.Nudged(-0.1, -CanvasVideo.LargeStep));
        Assert.Equal(10, CanvasVideo.Nudged(9.5, CanvasVideo.LargeStep));
    }

    // MARK: Lining up

    /// <summary>Something like music: notes at uneven times, each a decaying tone of its own loudness.</summary>
    private static float[] Music(double seconds, int seed)
    {
        var random = new Random(seed);
        var samples = new float[(int)(seconds * Rate)];
        for (var t = random.NextDouble() * 0.3; t < seconds; t += 0.12 + random.NextDouble() * 0.4)
        {
            var amplitude = 0.1 + random.NextDouble() * 0.5;
            var pitch = 110 + random.Next(600);
            var start = (int)(t * Rate);
            for (var i = 0; i < (int)(0.25 * Rate) && start + i < samples.Length; i++)
                samples[start + i] += (float)(amplitude * Math.Exp(-i / (0.06 * Rate)) * Math.Sin(2 * Math.PI * pitch * i / Rate));
        }
        return samples;
    }

    private static float[] Cat(params float[][] parts) => [.. parts.SelectMany(p => p)];

    private static float[] Part(float[] all, double from, double? to = null) =>
        all[(int)(from * Rate)..(int)(Math.Min(all.Length / Rate, to ?? double.MaxValue) * Rate)];

    /// <summary>The song as a stream is measured: its first 45 s and last 60 s.</summary>
    private static FlowAudio.Pieces Pieces(float[] song)
    {
        var length = song.Length / Rate;
        return new FlowAudio.Pieces(Part(song, 0, FlowAnalyzer.IntroPiece), Part(song, length - FlowAnalyzer.TailPiece), length - FlowAnalyzer.TailPiece, length);
    }

    private static CanvasVideoAlign.Result Align(FlowAudio song, float[] video)
    {
        var length = video.Length / Rate;
        var tailStart = Math.Max(0, length - CanvasVideoAlign.VideoPiece);
        return CanvasVideoAlign.Align(song, Part(video, 0, CanvasVideoAlign.VideoPiece), Part(video, tailStart), tailStart, Rate);
    }

    [Fact]
    public void AVideoWithATwentySecondIntroIsOffsetByTwentySeconds()
    {
        var song = Music(200, 1);
        var video = Cat(Music(20, 2), song, Music(15, 3));
        var result = Align(Pieces(song), video);
        Assert.NotNull(result.Offset);
        Assert.InRange(result.Offset!.Value, 19.95, 20.05);
        // The same from a downloaded song, decoded whole.
        Assert.InRange(Align(new FlowAudio.Whole(song), video).Offset!.Value, 19.95, 20.05);
    }

    [Fact]
    public void ASongWithALongerIntroThanItsVideoGetsANegativeOffset()
    {
        var song = Music(180, 4);
        var video = Part(song, 6.5);
        Assert.InRange(Align(Pieces(song), video).Offset!.Value, -6.55, -6.45);
    }

    [Fact]
    public void ABreakInTheMiddleMakesItUnsure()
    {
        var song = Music(200, 5);
        // A skit of 8 s in the middle of the video.
        var video = Cat(Music(10, 6), Part(song, 0, 100), Music(8, 7), Part(song, 100));
        var result = Align(Pieces(song), video);
        Assert.Null(result.Offset);
        Assert.Contains("break", result.Why);
    }

    [Fact]
    public void AnotherSongsVideoIsntShown()
    {
        var result = Align(Pieces(Music(200, 8)), Music(210, 9));
        Assert.Null(result.Offset);
    }

    // MARK: Keeping in time

    [Fact]
    public void CloseEnoughIsLeftAloneAndADriftIsSeekedAway()
    {
        var sync = new CanvasVideoSync(offset: 12, length: 240);
        Assert.IsType<Step.Keep>(sync.Next(songTime: 30, videoTime: 42.1, playing: true, now: 0));
        var seek = Assert.IsType<Step.Seek>(sync.Next(songTime: 31, videoTime: 42.5, playing: true, now: 1));
        // A little ahead: the seek takes a moment to land.
        Assert.InRange(seek.To, 43.0, 43.5);
        // While it lands, nothing is asked.
        Assert.IsType<Step.Keep>(sync.Next(31.3, 40, playing: true, now: 1.3));
    }

    [Fact]
    public void ASeekThatFellShortAimsFurtherNextTime()
    {
        var sync = new CanvasVideoSync(0, 240);
        var lead = sync.Lead;
        Assert.IsType<Step.Seek>(sync.Next(10, 5, true, now: 0));
        // Landed 0.3 s behind.
        Assert.IsType<Step.Seek>(sync.Next(11, 10.7, true, now: 1));
        Assert.True(sync.Lead > lead);
    }

    [Fact]
    public void PausedTheVideoGoesExactlyToTheSong()
    {
        var sync = new CanvasVideoSync(5, 240);
        var seek = Assert.IsType<Step.Seek>(sync.Next(60, 10, playing: false, now: 0));
        Assert.Equal(65, seek.To, 6);
    }

    [Fact]
    public void BeforeTheVideoAndAfterItTheVideoHoldsStill()
    {
        var sync = new CanvasVideoSync(-6, 200);
        Assert.Equal(0, Assert.IsType<Step.Hold>(sync.Next(3, 0, true, 0)).At);
        Assert.Equal(199.9, Assert.IsType<Step.Hold>(sync.Next(210, 150, true, 1)).At, 6);
    }

    [Fact]
    public void AVideoThatCantKeepUpIsGivenUp()
    {
        var sync = new CanvasVideoSync(0, 240);
        Step last = new Step.Keep();
        for (var i = 0; i < 6; i++) last = sync.Next(10 + i * 2, 0, true, now: i * 2);
        Assert.IsType<Step.GiveUp>(last);
    }

    [Fact]
    public void SeeksBecauseTheSongJumpedDontCount()
    {
        var sync = new CanvasVideoSync(0, 240);
        for (var i = 0; i < 8; i++)
        {
            sync.SongJumped();
            Assert.IsType<Step.Seek>(sync.Next(20 + i * 10, 0, true, now: i));
        }
    }
}
