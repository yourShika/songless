using System.Text.Json;
using System.Text.Json.Nodes;
using OpenMusic.Core.Library;

namespace OpenMusic.Core.Tests;

/// <summary>What one device measured in a song, for the others (collections <c>beats</c> and <c>silence</c>). Swift twin:
/// Tests/SonglessHubKitTests/MeasurementsTests.swift; the cases are Tests/SonglessLogicTests/Fixtures/measurements.json.</summary>
public class MeasurementsTests
{
    private static readonly JsonNode Cases = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "swift", "measurements.json")))!;

    private static T Read<T>(JsonNode json, SharedSpec<T> spec) where T : class => json.Deserialize(spec.Type)!;
    private static GridRecord Grid(JsonNode json) => Read(new JsonObject { ["v"] = Measured.BeatsVersion, ["by"] = "ios", ["intro"] = json.DeepClone() }, MeasurementSharing.Beats).Intro!;

    [Fact]
    public void ARecordIsReadAsOnTheIPhone()
    {
        foreach (var one in Cases["beats"]!.AsArray())
        {
            var record = Read(one!["json"]!, MeasurementSharing.Beats);
            Assert.True((bool)one["usable"]! == (record.Info is not null), (string)one["name"]!);
            if (one["energy"] is { } energy)
                foreach (var (expected, actual) in energy.AsArray().Zip(record.Info!.Intro!.Energy)) Assert.Equal((double)expected!, actual, 3);
            if (record.Info is { } info)
                Assert.Equal(SharedLedger.Canonical(one["json"]), SharedLedger.Canonical(JsonSerializer.SerializeToNode(BeatsRecord.Of(info, record.By) with { V = record.V }, MeasurementSharing.Beats.Type)));
        }
    }

    [Fact]
    public void TheAppsFindOutHowFarApartTheyAre()
    {
        static BeatsRecord Song(JsonNode pair, int at, string by) => BeatsRecord.Of(new FlowInfo
        {
            Intro = new BeatGrid { FirstBeat = (double)pair[at]!, Bpm = (double)pair[at + 2]!, Confidence = (double)pair[4]!, Bands = [] },
            Analyzer = pair.AsArray().Count > 5 && (int)pair[at + 5]! is > 0 and var analyzer ? analyzer : null,
        }, by);
        foreach (var one in Cases["offsets"]!.AsArray())
        {
            var offsets = BeatOffsets.Between(one!["pairs"]!.AsArray().Select(p => (Song(p!, 0, Measured.IPhone), Song(p!, 1, Measured.Windows))));
            Assert.Null(offsets.Tail);
            if (one["offset"] is { } expected) Assert.True(offsets.Intro is { } o && Math.Abs(o - (double)expected) < 0.0002, $"{one["name"]}: {offsets.Intro}");
            else Assert.Null(offsets.Intro);
        }
    }

    [Fact]
    public void TimesMoveTogether()
    {
        foreach (var one in Cases["earlier"]!.AsArray())
        {
            var grid = Grid(one!["grid"]!).Earlier((double)one["by"]!).Grid!;
            Assert.Equal((double)one["firstBeat"]!, grid.FirstBeat, 3);
            Assert.Equal((int)one["barPhase"]!, grid.BarPhase);
            Assert.Equal((int)one["beats"]!, grid.Energy.Length);
            if (one["bands"] is { } bands) Assert.Equal((string)bands!, Convert.ToBase64String(grid.Bands!));
        }
    }

    [Fact]
    public void SilenceOfTheOtherAppNeverCutsCloser()
    {
        foreach (var one in Cases["silence"]!.AsArray())
        {
            var info = Read(one!["json"]!, MeasurementSharing.Silences).For((string)one["device"]!);
            if (one["used"] is not { } used)
            {
                Assert.Null(info);
                continue;
            }
            double?[] expected = [.. used.AsArray().Select(v => (double?)v)];
            foreach (var (a, b) in expected.Zip([info!.Leading, info.Trailing, info.SoundEnd])) Assert.True(a is null == b is null && Math.Abs((a ?? 0) - (b ?? 0)) < 0.0001, (string)one["name"]!);
        }
    }

    private static FlowInfo Beat(double first, double bpm = 120) => new()
    {
        Intro = new BeatGrid { Bpm = bpm, FirstBeat = first, Confidence = 0.8, Energy = [0.1f, 0.2f], Bands = [1, 2, 3, 4, 5, 6] }, Lead = 0.3, Length = 200,
    };

    private static Track Song(string id, ProviderId provider = ProviderId.YouTubeMusic) => new() { Provider = provider, ProviderID = id, Title = $"Song {id}" };

    private sealed class Device
    {
        public readonly Dictionary<string, FlowInfo> Own = [];
        public readonly SharedRecordStore Store;
        public readonly MeasurementSharing Sharing;
        public bool IsPrivate { get; set; }

        public Device(string kind, bool givesBeats = true)
        {
            Store = new SharedRecordStore(null, now: () => 1_773_518_400_000) { IsPrivate = () => IsPrivate };
            Sharing = new(Store, kind, run => run(), id => Own.GetValueOrDefault(id), givesBeats);
            Store.Adopt("hub", seen: 0);
        }

        public void Measure(Track track, FlowInfo info)
        {
            Own[track.Id] = info;
            Sharing.Share(track.Id, info, null);
        }

        public void SendTo(Device other)
        {
            var records = Store.Pending(1_773_518_400_000, limit: int.MaxValue, bulk: true);
            other.Store.Apply(records);
            Store.Sent(records);
        }
    }

    [Fact]
    public void ASongIsMeasuredOnceForAllDevices()
    {
        var (phone, tablet, pc) = (new Device(Measured.IPhone), new Device(Measured.IPhone), new Device(Measured.Windows));
        for (var i = 0; i < 5; i++) phone.Measure(Song($"s{i}"), Beat(0.5 + i * 0.01));
        Assert.Equal(5, phone.Store.Get(MeasurementSharing.Beats).Count);
        // They don't go with the rest, which is sent at once and everywhere.
        Assert.Empty(phone.Store.Pending(1_773_518_400_000));
        Assert.True(phone.Store.HasBulk);
        phone.Store.Adopt("hub", 0);
        phone.SendTo(tablet);
        var resent = phone.Store.Get(MeasurementSharing.Beats).All.Select(p => new SharedRecord("beats", p.Key, 1_773_518_400_000, false,
            JsonSerializer.SerializeToNode(p.Value, MeasurementSharing.Beats.Type))).ToList();
        pc.Store.Apply(resent);

        // The same app: as it is.
        Assert.Equal(0.5, tablet.Sharing.BeatsOf(Song("s0").Id)!.Intro!.FirstBeat);
        // The other app: the tempo can be shown, the beat isn't mixed on until three songs say how far apart the apps are.
        Assert.Equal(120, pc.Sharing.ShownBeatsOf(Song("s0").Id)!.Intro!.Bpm);
        Assert.Null(pc.Sharing.BeatsOf(Song("s4").Id));
        for (var i = 0; i < 3; i++) pc.Measure(Song($"s{i}"), Beat(0.454 + i * 0.01));
        Assert.Equal(0.494, pc.Sharing.BeatsOf(Song("s4").Id)!.Intro!.FirstBeat, 3);
        Assert.Equal(0.254, pc.Sharing.BeatsOf(Song("s4").Id)!.Lead, 3);
        // What is there isn't replaced, and nothing goes back.
        Assert.Equal("ios", pc.Store.Get(MeasurementSharing.Beats).Get("youtubeMusic:s0")!.By);
        Assert.False(pc.Store.HasBulk);
        Assert.Null(pc.Sharing.BeatsOf(Song("s4", ProviderId.SoundCloud).Id));
        Assert.Null(pc.Sharing.BeatsOf(Song("s4", ProviderId.Spotify).Id));
    }

    /// <summary>A beat found by a newer analyzer takes the place of an older one's, never the other way round, and until then
    /// the older one is used.</summary>
    [Fact]
    public void ANewerAnalyzersBeatTakesTheOldOnesPlace()
    {
        var (old, pc, phone) = (new Device(Measured.Windows), new Device(Measured.Windows), new Device(Measured.Android, givesBeats: false));
        var id = Song("a").Id;
        old.Measure(Song("a"), Beat(0.5));
        old.SendTo(pc);
        Assert.Equal(0.5, pc.Sharing.BeatsOf(id)!.Intro!.FirstBeat);
        Assert.False(pc.Sharing.BeatsOf(id)!.IsCurrent);
        pc.Measure(Song("a"), Beat(0.75) with { Analyzer = BeatAnalyzer.Version });
        Assert.True(pc.Sharing.BeatsOf(id)!.IsCurrent);
        Assert.True(pc.Store.HasBulk);
        pc.SendTo(old);
        Assert.Equal(0.75, old.Sharing.BeatsOf(id)!.Intro!.FirstBeat);
        old.Measure(Song("a"), Beat(0.5));
        Assert.Equal(0.75, old.Store.Get(MeasurementSharing.Beats).Get(id)!.Info!.Intro!.FirstBeat);
        // Android gives none of its own, newer or not.
        phone.Store.Get(MeasurementSharing.Beats).Set(id, BeatsRecord.Of(Beat(0.5), Measured.Windows));
        phone.Measure(Song("a"), Beat(0.75) with { Analyzer = BeatAnalyzer.Version });
        Assert.Equal(0.5, phone.Store.Get(MeasurementSharing.Beats).Get(id)!.Info!.Intro!.FirstBeat);
    }

    /// <summary>Where a beat is found now goes along with where it was first found, which is what an app from before reads, and
    /// both come into this app's time.</summary>
    [Fact]
    public void ABeatFoundElsewhereSaysWhereItWas()
    {
        static FlowInfo Now(double by, bool isOff = true) => Beat(0.5 + by) with { Intro = Beat(isOff ? 0.5 + by : 0.75 + by).Intro, IntroBefore = isOff ? Beat(0.75 + by).Intro : null, Analyzer = BeatAnalyzer.Version };
        var record = BeatsRecord.Of(Now(0), Measured.IPhone);
        Assert.Equal((0.75, 0.5), (record.Intro!.FirstBeat, record.IntroNow!.FirstBeat));
        Assert.Null(BeatsRecord.Of(Beat(0.5), Measured.IPhone).IntroNow);
        var info = record.Info!;
        Assert.Equal((0.5, 0.75), (info.Intro!.FirstBeat, info.IntroBefore!.FirstBeat));
        var here = record.InTimeOf(new BeatOffsets(0.046, null))!.Info!;
        Assert.Equal(0.454, here.Intro!.FirstBeat, 3);
        Assert.Equal(0.704, here.IntroBefore!.FirstBeat, 3);
        Assert.Null(record.InTimeOf(default));
        // The apps are compared by the beat both looked for alike.
        var pairs = new[] { 0, 0.01, 0.02 }.Select(by => (BeatsRecord.Of(Now(by), Measured.IPhone), BeatsRecord.Of(Now(by - 0.046, isOff: false), Measured.Windows)));
        Assert.Equal(0.046, BeatOffsets.Between(pairs).Intro!.Value, 3);
    }

    [Fact]
    public void NothingIsSharedFromAPrivateSession()
    {
        var pc = new Device(Measured.Windows) { IsPrivate = true };
        pc.Measure(Song("a"), Beat(0.5));
        pc.Sharing.Share(Song("a").Id, null, new SilenceInfo(1, 2));
        Assert.Equal(0, pc.Store.Get(MeasurementSharing.Beats).Count + pc.Store.Get(MeasurementSharing.Silences).Count);
        // Played again later, openly: now it is.
        pc.IsPrivate = false;
        pc.Sharing.Share(Song("a").Id, pc.Own["youtubeMusic:a"], null);
        Assert.Equal(1, pc.Store.Get(MeasurementSharing.Beats).Count);
        // In no backup: they can be measured again.
        Assert.DoesNotContain(pc.Store.Backup()?.Select(p => p.Key) ?? [], name => name is "beats" or "silence");
    }

    [Fact]
    public void AWholeFilesSilenceReplacesAStreamsPieces()
    {
        var pc = new Device(Measured.Windows);
        var silences = pc.Store.Get(MeasurementSharing.Silences);
        pc.Sharing.Share(Song("a").Id, null, new SilenceInfo(1, 2));
        pc.Sharing.Share(Song("a").Id, null, new SilenceInfo(1.1, 2.1));
        Assert.Equal(1, silences.Get("youtubeMusic:a")!.Leading);
        pc.Sharing.Share(Song("a").Id, null, new SilenceInfo(1.1, 2.1, 180, 182.1));
        Assert.Equal(180, silences.Get("youtubeMusic:a")!.SoundEnd);
        pc.Sharing.Share(Song("a").Id, null, new SilenceInfo(1, 2));
        Assert.Equal(1.1, pc.Sharing.SilenceOf(Song("a").Id)!.Leading);
    }

    [Fact]
    public async Task MeasurementsGoAFewAtATime()
    {
        var pc = new Device(Measured.Windows);
        for (var i = 0; i < 150; i++) pc.Measure(Song($"{i}"), Beat(0.5));
        var sizes = new List<int>();
        Task<IReadOnlyList<SharedRecord>> Put(IReadOnlyList<SharedRecord> records)
        {
            sizes.Add(records.Count);
            return Task.FromResult(records);
        }
        Assert.Equal(0, await pc.Store.SendAsync(() => 1_773_518_400_000, Put));
        Assert.True(await pc.Store.SendBulkAsync(() => 1_773_518_400_000, Put));
        Assert.False(await pc.Store.SendBulkAsync(() => 1_773_518_400_000, Put));
        Assert.Equal([SharedRecordStore.BulkPerPut, 50], sizes);
    }

    /// <summary>The iPhone and the PC start a song at different places: a phone with a third decoder learns each apart, and
    /// gives neither its own.</summary>
    [Fact]
    public void AThirdAppLearnsEachOthersOffsetByItself()
    {
        var phone = new Device(Measured.Android, givesBeats: false);
        var beats = phone.Store.Get(MeasurementSharing.Beats);
        for (var i = 0; i < 3; i++)
        {
            beats.Set($"youtubeMusic:i{i}", BeatsRecord.Of(Beat(0.5), Measured.IPhone));
            beats.Set($"youtubeMusic:w{i}", BeatsRecord.Of(Beat(0.44), Measured.Windows));
        }
        beats.Set("youtubeMusic:i9", BeatsRecord.Of(Beat(0.5), Measured.IPhone));
        beats.Set("youtubeMusic:w9", BeatsRecord.Of(Beat(0.44), Measured.Windows));
        for (var i = 0; i < 3; i++) phone.Measure(Song($"i{i}"), Beat(0.45));
        Assert.Equal(0.45, phone.Sharing.BeatsOf(Song("i9").Id)!.Intro!.FirstBeat, 3);
        Assert.Null(phone.Sharing.BeatsOf(Song("w9").Id));
        for (var i = 0; i < 3; i++) phone.Measure(Song($"w{i}"), Beat(0.43));
        Assert.Equal(0.43, phone.Sharing.BeatsOf(Song("w9").Id)!.Intro!.FirstBeat, 3);
        Assert.Equal(0.45, phone.Sharing.BeatsOf(Song("i9").Id)!.Intro!.FirstBeat, 3);
        phone.Measure(Song("new"), Beat(0.5));
        Assert.Null(beats.Get("youtubeMusic:new"));
    }

    private sealed class Decoder : IFlowDecoder
    {
        public int Asked;

        public Task<FlowAudio?> DecodeAsync(Track track, CancellationToken ct)
        {
            Asked++;
            return Task.FromResult<FlowAudio?>(null);
        }
    }

    /// <summary>The analyzer doesn't fetch a song another device measured.</summary>
    [Fact]
    public async Task TheAnalyzerTakesWhatOthersMeasured()
    {
        var decoder = new Decoder();
        var analyzer = new FlowAnalyzer(null, decoder) { Others = id => id == "youtubeMusic:a" ? Beat(0.5) : null, OthersToShow = id => id == "youtubeMusic:b" ? Beat(0.6) : null };
        Assert.Equal(0.5, (await analyzer.InfoAsync(Song("a")))!.Intro!.FirstBeat);
        Assert.Equal(0.5, analyzer.Cached(Song("a"))!.Intro!.FirstBeat);
        Assert.Equal(0, decoder.Asked);
        Assert.Equal(0.6, analyzer.Shown(Song("b"))!.Intro!.FirstBeat);
        Assert.Null(analyzer.Cached(Song("b")));
        Assert.Null(await analyzer.InfoAsync(Song("b")));
        Assert.Equal(1, decoder.Asked);
    }
}
