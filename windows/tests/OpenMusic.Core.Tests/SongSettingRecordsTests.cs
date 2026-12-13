using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using OpenMusic.Core.Library;

namespace OpenMusic.Core.Tests;

/// <summary>A song's start and end, tempo and Canvas, and the equalizer, on every device (collections <c>trim</c>,
/// <c>speed</c>, <c>canvas</c>, <c>setting</c>). Swift twin: Tests/SonglessHubKitTests/SongSettingRecordsTests.swift; the JSON
/// cases are Tests/SonglessLogicTests/Fixtures/setting-records.json for both.</summary>
public class SongSettingRecordsTests
{
    private const string Song = "youtubeMusic:a";

    private sealed class Device
    {
        public long Now { get; set; } = 1_773_518_400_000;
        public SharedRecordStore Store { get; }

        public Device()
        {
            Store = new SharedRecordStore(null, now: () => Now);
            Store.Adopt("hub", seen: 0);
        }

        /// <summary>Both get what the other has and they haven't.</summary>
        public void Meet(Device other)
        {
            var mine = Store.Pending(Now, limit: int.MaxValue);
            var theirs = other.Store.Pending(Now, limit: int.MaxValue);
            other.Store.Apply(mine);
            Store.Apply(theirs);
            Store.Sent(mine);
            other.Store.Sent(theirs);
        }
    }

    [Fact]
    public void TheJsonIsTheIPhones()
    {
        var cases = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "swift", "setting-records.json")))!;
        void Check<T>(SharedSpec<T> spec) where T : class
        {
            foreach (var one in cases[spec.Name]!.AsArray())
            {
                string? written;
                try { written = JsonSerializer.SerializeToNode(one!["json"]!.Deserialize(spec.Type)!, spec.Type)!.ToJsonString(); }
                catch (JsonException) { written = null; }
                var expected = one!.AsObject().TryGetPropertyValue("written", out var other) ? other : one["json"];
                Assert.Equal(SharedLedger.Canonical(expected), written is null ? null : SharedLedger.Canonical(JsonNode.Parse(written)));
            }
        }
        Check(SongSettings.Trim);
        Check(SongSettings.Speed);
        Check(SongSettings.Canvas);
        Check(SongSettings.Setting);
    }

    /// <summary>The player's file as the app has it.</summary>
    private sealed class Tempos
    {
        public SongRecords<SongTempo> Records = new();
        public SongRecordSharing<SongTempo, SpeedRecord> Sharing = null!;
        public int Taken;

        public Tempos Start(Device device)
        {
            Sharing = new(device.Store.Get(SongSettings.Speed), () => Records, all => (Records, Taken) = (all, Taken + 1), SpeedRecord.Of, r => r.Tempo);
            return this;
        }

        public void Set(double? rate, Device device, string song = Song)
        {
            Records.Set(song, rate is { } r ? new SongTempo(r, keepPitch: false) : null, device.Now);
            Sharing.Push(Records.Copy());
        }
    }

    [Fact]
    public void ASongsTempoIsTheSameOnEveryDevice()
    {
        var (a, b) = (new Device(), new Device());
        var (one, two) = (new Tempos(), new Tempos());
        // Set before anything was shared, at different times: the later one counts, whichever device is first on the hub.
        one.Records.Set(Song, new SongTempo(1.25), a.Now - 5000);
        one.Records.Set("youtubeMusic:only", new SongTempo(0.8), a.Now - 5000);
        two.Records.Set(Song, new SongTempo(1.5), a.Now - 9000);
        one.Start(a);
        two.Start(b);
        a.Meet(b);
        Assert.Equal(1.25, two.Records[Song]!.Rate);
        Assert.Equal(1.25, one.Records[Song]!.Rate);
        Assert.Equal(0.8, two.Records["youtubeMusic:only"]!.Rate);
        Assert.Equal(0, one.Taken);

        a.Now = b.Now += 1000;
        two.Set(2, b);
        a.Meet(b);
        Assert.Equal(2, one.Records[Song]!.Rate);
        Assert.False(one.Records[Song]!.KeepPitch);

        a.Now = b.Now += 1000;
        one.Set(null, a);
        a.Meet(b);
        Assert.Null(two.Records[Song]);
        // The next change of another song doesn't bring it back.
        two.Set(1.1, b, "youtubeMusic:b");
        a.Meet(b);
        Assert.Null(one.Records[Song]);
        Assert.Equal(1.1, one.Records["youtubeMusic:b"]!.Rate);
    }

    /// <summary>A clock that was ahead: the hub's clock sets the time right, and what another device changed after that isn't
    /// lost.</summary>
    [Fact]
    public void AClockThatIsAheadDoesntKeepOtherChangesOut()
    {
        var (a, b) = (new Device(), new Device());
        var (one, two) = (new Tempos().Start(a), new Tempos().Start(b));
        var real = b.Now;
        a.Now = real + 3_600_000;
        one.Set(1.25, a);
        var sent = a.Store.Pending(real, limit: 100);
        b.Store.Apply(sent);
        a.Store.Sent(sent);
        Assert.Equal(1.25, two.Records[Song]!.Rate);
        b.Now = real + 600_000;
        two.Set(1.75, b);
        a.Store.Apply(b.Store.Pending(b.Now, limit: 100));
        Assert.Equal(1.75, one.Records[Song]!.Rate);
        one.Sharing.Push(one.Records.Copy());
        Assert.Equal(1.75, one.Records[Song]!.Rate);
    }

    [Fact]
    public void ARestoredBackupsTemposReachThePlayer()
    {
        var device = new Device();
        var here = new Tempos().Start(device);
        here.Set(1.25, device);
        var backup = device.Store.Backup();
        device.Now += 1000;
        here.Set(0.5, device);
        Assert.Equal(1, device.Store.Restore(backup));
        Assert.Equal(1.25, here.Records[Song]!.Rate);
        Assert.Null(new TrimRecord { StartMs = -4 }.Trim);
        Assert.Equal(new SongTrim(1000, 9000), new TrimRecord { StartMs = 1000, EndMs = 9000 }.Trim);
    }

    /// <summary>The chosen Canvases as the app has them.</summary>
    private sealed class Canvases
    {
        public Dictionary<string, JsonObject> Choices = [];
        public CanvasSharing Sharing = null!;

        public Canvases Start(Device device)
        {
            Sharing = new(device.Store.Get(SongSettings.Canvas), () => Choices, changes =>
            {
                foreach (var (song, choice) in changes)
                    if (choice is null) Choices.Remove(song);
                    else Choices[song] = choice;
                // As the iPhone's restoreCanvasChoices.
                Sharing.Restored();
            }, c => c.ContainsKey("off") || c.ContainsKey("video"));
            return this;
        }

        public void Set(string song, string? video)
        {
            if (video is null) Choices.Remove(song);
            else Choices[song] = Video(video);
            Sharing.Changed(song, Choices.GetValueOrDefault(song));
        }

        public string? Of(string song) => (string?)Choices.GetValueOrDefault(song)?["video"]?["id"];
        public static JsonObject Video(string id) => new() { ["video"] = new JsonObject { ["id"] = id, ["start"] = 1.0, ["length"] = 8, ["pan"] = 0 } };
    }

    [Fact]
    public void AChosenCanvasIsTheSameOnEveryDevice()
    {
        var (a, b) = (new Device(), new Device());
        Canvases one = new(), two = new();
        one.Choices[Song] = Canvases.Video("old");
        two.Start(b);
        two.Set(Song, "new");
        // Nobody knows when "old" was chosen: the choice with a time counts.
        one.Start(a);
        a.Meet(b);
        Assert.Equal("new", one.Of(Song));
        Assert.Equal("new", two.Of(Song));

        a.Now = b.Now += 1000;
        one.Set(Song, null);
        one.Set("youtubeMusic:b", "b");
        a.Meet(b);
        Assert.Null(two.Of(Song));
        Assert.Equal("b", two.Of("youtubeMusic:b"));

        // A kind of choice this version doesn't know stays as it is for the devices that do.
        a.Now = b.Now += 1000;
        b.Store.Get(SongSettings.Canvas).Set("youtubeMusic:c", new JsonObject { ["picture"] = 1 });
        a.Meet(b);
        Assert.False(one.Choices.ContainsKey("youtubeMusic:c"));
        one.Set("youtubeMusic:b", "other");
        a.Meet(b);
        Assert.NotNull(b.Store.Get(SongSettings.Canvas).Get("youtubeMusic:c"));
        Assert.Equal("other", two.Of("youtubeMusic:b"));
    }

    /// <summary>A choice that is gone from the file without the listener (lost, or it can't be read now) goes nowhere
    /// else.</summary>
    [Fact]
    public void ALostCanvasFileTakesNothingFromTheOtherDevices()
    {
        var (a, b) = (new Device(), new Device());
        Canvases one = new(), two = new();
        one.Start(a);
        two.Start(b);
        one.Set(Song, "a");
        one.Set("youtubeMusic:b", "b");
        a.Meet(b);

        a.Now = b.Now += 1000;
        one.Choices.Clear();
        one.Set("youtubeMusic:c", "c");
        a.Meet(b);
        Assert.Equal(("a", "b", "c"), (two.Of(Song), two.Of("youtubeMusic:b"), two.Of("youtubeMusic:c")));

        // Nor does a restored backup remove any; it adds its own.
        a.Now = b.Now += 1000;
        one.Choices = new() { ["youtubeMusic:d"] = Canvases.Video("d") };
        one.Sharing.Restored();
        a.Meet(b);
        Assert.Equal(("a", "c", "d"), (two.Of(Song), two.Of("youtubeMusic:c"), two.Of("youtubeMusic:d")));

        // The next start has them all again.
        one.Start(a);
        Assert.Equal(("a", "b", "c"), (one.Of(Song), one.Of("youtubeMusic:b"), one.Of("youtubeMusic:c")));
    }

    /// <summary>One feature that can't take a record doesn't keep the rest of the library from coming.</summary>
    [Fact]
    public void AListenerThatFailsDoesntStopTheSync()
    {
        var (a, b) = (new Device(), new Device());
        var failed = new List<string>();
        var told = 0;
        b.Store.ListenerFailed += (collection, _) => failed.Add(collection);
        b.Store.Get(SongSettings.Trim).Changed += _ => throw new InvalidOperationException("no");
        b.Store.Get(SongSettings.Trim).Changed += _ => told++;
        a.Store.Get(SongSettings.Trim).Set(Song, new TrimRecord { StartMs = 1000 });
        a.Store.Get(SongSettings.Speed).Set(Song, new SpeedRecord { Rate = 1.25 });
        a.Meet(b);
        Assert.Equal(["trim"], failed);
        Assert.Equal(1, told);
        Assert.Equal(1000, b.Store.Get(SongSettings.Trim).Get(Song)!.StartMs);
        Assert.Equal(1.25, b.Store.Get(SongSettings.Speed).Get(Song)!.Rate);
    }

    private sealed class Equalizers
    {
        public readonly EqualizerSettings Here = new();
        public bool IsOn;
        public EqualizerSharing Sharing = null!;

        public Equalizers Start(Device device)
        {
            Sharing = new(device.Store.Get(SongSettings.Setting), () => IsOn, () => EqualizerRecord.Of(Here), record =>
            {
                record.ApplyTo(Here);
                Sharing.Changed();
            });
            return this;
        }

        public void Pick(EqualizerPreset preset)
        {
            Here.Pick(preset);
            Sharing.Changed();
        }

        public void Switch(bool on)
        {
            IsOn = on;
            if (on) Sharing.TurnedOn();
        }
    }

    [Fact]
    public void TheEqualizerIsSharedOnlyWhereItIsWanted()
    {
        var (a, b) = (new Device(), new Device());
        var (one, two) = (new Equalizers().Start(a), new Equalizers().Start(b));
        one.Pick(EqualizerPreset.Rock);
        a.Meet(b);
        Assert.Null(b.Store.Get(SongSettings.Setting).Get("eq"));

        // The first device with the switch on gives its equalizer; the second takes it.
        one.Switch(true);
        a.Meet(b);
        Assert.Equal("flat", two.Here.Preset);
        two.Here.Pick(EqualizerPreset.Jazz);
        b.Now += 1000;
        two.Switch(true);
        Assert.Equal(("rock", true), (two.Here.Preset, two.Here.IsOn));
        a.Meet(b);
        Assert.Equal("rock", one.Here.Preset);

        a.Now = b.Now += 1000;
        two.Here.Set(0, 6);
        two.Sharing.Changed();
        a.Meet(b);
        Assert.Equal(6, one.Here.Gains[0]);
        Assert.Null(one.Here.Preset);

        // Off again: what changes here stays here.
        a.Now = b.Now += 1000;
        one.Switch(false);
        one.Pick(EqualizerPreset.Pop);
        two.Pick(EqualizerPreset.Classical);
        a.Meet(b);
        Assert.Equal(("pop", "classical"), (one.Here.Preset, two.Here.Preset));
        Assert.Empty((a.Store.Backup()?.Select(p => p.Key) ?? []).Intersect(["setting", "canvas"]));
    }

    /// <summary>A newer version's record, or an edited one: the gains come into range, an unknown preset is the one the gains
    /// match; without ten gains nothing changes.</summary>
    [Fact]
    public void AnEqualizerThatCantBeUsedIsLeftAlone()
    {
        var here = new EqualizerSettings();
        here.Apply(EqualizerPreset.Rock);
        Assert.False(new EqualizerRecord { On = true, Gains = [1, 2] }.ApplyTo(here));
        Assert.Equal("rock", here.Preset);
        Assert.True(new EqualizerRecord { On = true, Preset = "later", Gains = [40, 1.3, 0, 0, 0, 0, 0, 0, 0, -99] }.ApplyTo(here));
        Assert.Equal([12, 1.5, 0, 0, 0, 0, 0, 0, 0, -12], here.Gains);
        Assert.Null(here.Preset);
    }
}
