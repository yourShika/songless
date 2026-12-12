using System.Text;
using System.Text.Json;

namespace OpenMusic.Core.Tests;

// The same cases as Tests/SonglessLogicTests/SongAdjustmentTests.swift.

public class SongAdjustmentTests
{
    [Fact]
    public void ATempoStaysInItsRangeAndOnItsSteps()
    {
        Assert.Equal(2, new SongTempo(3).Rate);
        Assert.Equal(0.5, new SongTempo(0.1).Rate);
        Assert.Equal(1, new SongTempo(double.NaN).Rate);
        Assert.True(new SongTempo(0.8 + 0.1 + 0.1).IsNormal);
        Assert.Equal(1.05, SongTempo.Normal.Moved(1).Rate);
        Assert.Equal(1.1, new SongTempo(1.03).Moved(1).Rate);
        Assert.Equal(2, new SongTempo(2).Moved(1).Rate);
        Assert.True(new SongTempo(1, keepPitch: false).IsNormal);
    }

    [Fact]
    public void ATrimKeepsFiveSecondsAndDropsWhatIsNone()
    {
        const double length = 200;
        Assert.Equal(new SongTrim(12_500), new SongTrim().WithStart(12.5, length));
        Assert.True(new SongTrim(12_500).WithStart(0, length).IsEmpty);
        Assert.Equal(new SongTrim(12_500), new SongTrim(12_500).WithEnd(200, length));
        Assert.Equal(new SongTrim(12_500, 17_500), new SongTrim(12_500).WithEnd(10, length));
        Assert.Equal(new SongTrim(95_000, 100_000), new SongTrim(null, 100_000).WithStart(150, length));
        Assert.Equal(new SongTrim(195_000), new SongTrim().WithStart(199, length));
        Assert.Equal(new SongTrim(199_000), new SongTrim().WithStart(199, null));
    }

    [Fact]
    public void HereWinsOverTheOtherSide()
    {
        var trim = new SongTrim(30_000, 90_000);
        Assert.Equal(new SongTrim(40_000, 90_000), trim.StartingHere(40, 200));
        Assert.Equal(new SongTrim(120_000), trim.StartingHere(120, 200));
        Assert.Equal(new SongTrim(30_000, 80_000), trim.EndingHere(80, 200));
        Assert.Equal(new SongTrim(null, 20_000), trim.EndingHere(20, 200));
        Assert.Equal(new SongTrim(null, 5000), new SongTrim().EndingHere(2, 200));
    }

    [Fact]
    public void ATrimThatDoesNotFitThisCutCountsAsNone()
    {
        var trim = new SongTrim(30_000, 180_000);
        Assert.Equal(trim, trim.FittedTo(null));
        Assert.Equal(trim, trim.FittedTo(200));
        Assert.Equal(new SongTrim(30_000), trim.FittedTo(150));
        Assert.True(trim.FittedTo(33).IsEmpty);
        Assert.Equal(new SongTrim(30_000), new SongTrim(30_000, 31_000).FittedTo(200));
    }

    [Fact]
    public void RecordsKeepTheirTimesAndRemovals()
    {
        var records = new SongRecords<SongTrim>();
        Assert.True(records.Set("spotify:a", new SongTrim(1000), 100));
        Assert.False(records.Set("spotify:a", new SongTrim(1000), 200));
        // A clock that went back still makes the change the later one.
        Assert.True(records.Set("spotify:a", new SongTrim(2000), 50));
        Assert.Equal(101, records.Records["spotify:a"].At);
        Assert.True(records.Set("spotify:a", null, 300));
        Assert.False(records.Set("spotify:a", null, 400));
        Assert.Null(records["spotify:a"]);
        Assert.Equal(300, records.Removed["spotify:a"]);
        Assert.True(records.Set("spotify:a", new SongTrim(null, 9000), 10));
        Assert.Equal(301, records.Records["spotify:a"].At);
        Assert.Empty(records.Removed);
    }

    [Fact]
    public void TheFileIsTheSameOnBothApps()
    {
        const string json = """{"version":1,"records":{"youtubeMusic:a":{"at":5,"data":{"rate":0.8,"keepPitch":false}},"spotify:b":{"at":6,"data":{"rate":1.25}},"spotify:bad":{"at":7,"data":{}}},"removed":{"spotify:c":8}}""";
        var records = SongRecordFiles.DecodeTempos(Encoding.UTF8.GetBytes(json));
        Assert.Equal(new SongTempo(0.8, keepPitch: false), records["youtubeMusic:a"]);
        Assert.Equal(new SongTempo(1.25), records["spotify:b"]);
        Assert.Equal(2, records.Records.Count);
        Assert.Equal(8, records.Removed["spotify:c"]);
        var again = SongRecordFiles.DecodeTempos(SongRecordFiles.Encode(records));
        Assert.Equal(records.Records, again.Records);
        Assert.Equal(records.Removed, again.Removed);
        var trims = new SongRecords<SongTrim>();
        trims.Set("spotify:a", new SongTrim(5), 1);
        Assert.Equal("""{"version":1,"records":{"spotify:a":{"at":1,"data":{"startMs":5}}},"removed":{}}""", Encoding.UTF8.GetString(SongRecordFiles.Encode(trims)));
        Assert.Equal(new SongTrim(5), SongRecordFiles.DecodeTrims(SongRecordFiles.Encode(trims))["spotify:a"]);
        Assert.ThrowsAny<JsonException>(() => SongRecordFiles.DecodeTrims("[]"u8.ToArray()));
    }

    private static BeatGrid Grid(double bpm, double first, int beats = 120) =>
        new() { Bpm = bpm, FirstBeat = first, Confidence = 1, Energy = [.. Enumerable.Repeat(0.5f, beats)] };

    [Fact]
    public void AtNormalTempoThePlanIsThePlainOne()
    {
        var a = new FlowInfo { Tail = Grid(120, 120), Length = 200 };
        var b = new FlowInfo { Intro = Grid(124, 0.5), Lead = 0.4, Length = 200 };
        foreach (var style in Enum.GetValues<TransitionStyle>())
        {
            var choice = new TransitionChoice { Style = style, Beats = 16 };
            var plain = FlowPlanner.Plan(a, b, 180, choice);
            var plan = FlowTempo.Plan(a, b, 180, choice, true, null, 1, 1);
            Assert.NotNull(plain);
            Assert.Equal(plain with { Mix = null }, plan! with { Mix = null });
        }
        Assert.Equal(FlowPlanner.FallbackFade(100, 0, 2), FlowTempo.FallbackFade(100, 0, 2, 1, 1));
    }

    [Fact]
    public void BeatsMatchAsTheyAreHeard()
    {
        // 100 BPM at 1.2x is heard at 120, and so is the next song.
        var a = new FlowInfo { Tail = Grid(100, 120), Length = 220 };
        var b = new FlowInfo { Intro = Grid(120, 0.5), Lead = 0.4, Length = 200 };
        var choice = new TransitionChoice { Style = TransitionStyle.Blend, Beats = 16 };
        Assert.Equal(TransitionStyle.Filter, FlowPlanner.Plan(a, b, 190, choice)?.Style);
        var plan = FlowTempo.Plan(a, b, 190, choice, true, null, 1.2, 1)!;
        Assert.Equal(TransitionStyle.Blend, plan.Style);
        Assert.Equal(1, plan.Rate, 9);
        // On A's own beats, 16 of them, in A's own seconds.
        Assert.Equal(0.6, plan.Beat, 9);
        Assert.Equal(16 * 0.6, plan.Length, 6);
        Assert.Equal(Math.Round((plan.OutStart - 120) / 0.6), (plan.OutStart - 120) / 0.6, 6);
        Assert.True(plan.OutEnd <= 190);
        // The other way round: a slowed B still comes in on its first bar, its player at its own tempo.
        var slow = FlowTempo.Plan(new FlowInfo { Tail = Grid(120, 120), Length = 220 }, new FlowInfo { Intro = Grid(150, 2), Lead = 1.9, Length = 200 },
            190, choice, true, null, 1, 0.8)!;
        Assert.Equal(TransitionStyle.Blend, slow.Style);
        Assert.Equal(2, slow.InStart, 9);
        Assert.Equal(0.8, slow.Rate, 9);
    }

    [Fact]
    public void AFadeLastsAsLongAsItIsHeard()
    {
        var plan = FlowTempo.FallbackFade(100, 0, 3, 2, 0.5)!;
        Assert.Equal(88, plan.OutStart);
        Assert.Equal(100, plan.OutEnd);
        Assert.Equal(3, plan.InStart);
        Assert.Equal(0.5, plan.Rate);
    }

    [Fact]
    public void AnOwnStartAndEndMoveTheTransition()
    {
        var b = new FlowInfo { Intro = Grid(120, 0.5), Lead = 0.4, Length = 200 };
        Assert.Same(b, b.StartingAt(null));
        var a = new FlowInfo { Tail = Grid(120, 120), Length = 200 };
        var plan = FlowPlanner.Plan(a, b.StartingAt(9.9), 180, new TransitionChoice { Style = TransitionStyle.Blend, Beats = 16 })!;
        // The first bar from there on.
        Assert.Equal(10.5, plan.InStart, 9);
        // Never later to wait for the drop, as Flow does on its own.
        var build = new FlowInfo { Intro = Grid(120, 0.5) with { Energy = [.. Enumerable.Repeat(0.1f, 56), .. Enumerable.Repeat(0.9f, 64)] }, Lead = 0.4, Length = 200 };
        var blend = new TransitionChoice { Style = TransitionStyle.Blend, Beats = 16 };
        Assert.Equal(20.5, FlowPlanner.Plan(a, build, 180, blend)!.InStart, 9);
        Assert.Equal(10.5, FlowPlanner.Plan(a, build.StartingAt(9.9), 180, blend)!.InStart, 9);
        // Past what was measured: no beat, and right there.
        Assert.Null(b.StartingAt(90).Intro);
        Assert.Equal(90, b.StartingAt(90).Lead);
        Assert.Same(a, a.EndingAt(null));
        Assert.NotNull(a.EndingAt(170).Tail);
        Assert.Null(a.EndingAt(60).Tail);
    }
}
