using System.Text.Json.Serialization;

namespace OpenMusic.Core.Library;

// Port of Sources/SonglessHubKit/Measurements.swift: what one device measured in a song (Flow's beats, Skip Silence's
// silence), as the hub carries it for the others (hub/PROTOCOL.md 7a, collections "beats" and "silence"). Both run the cases
// in Tests/SonglessLogicTests/Fixtures/measurements.json.

/// <summary>Who measured, and how.</summary>
public static class Measured
{
    /// <summary>Raise these when a measurement can't be used beside one of the version before, on both apps together: one of
    /// another version isn't used, and an older one is replaced. A beat that only comes out better raises
    /// <see cref="BeatAnalyzer.Version"/> instead (<see cref="BeatsRecord.Analyzer"/>): old and new apps keep using each
    /// other's.</summary>
    public const int BeatsVersion = 2, SilenceVersion = 1; // Beats 2 (2026-12-14): the analyzer with bass, notes and surer bars.
    public const string IPhone = "ios", Windows = "windows", Android = "android";
}

/// <summary>A <see cref="BeatGrid"/>, small enough to share.</summary>
public sealed record GridRecord
{
    [JsonConverter(typeof(SharedNumber))] public double? Bpm { get; init; }
    [JsonConverter(typeof(SharedNumber))] public double? FirstBeat { get; init; }
    [JsonConverter(typeof(SharedNumber))] public double? BarPhase { get; init; }
    [JsonConverter(typeof(SharedNumber))] public double? Confidence { get; init; }
    /// <summary>One byte a beat, base64: the square root of its loudness (so quiet beats keep their detail), 255 for 1.</summary>
    public string? Energy { get; init; }
    /// <summary>Bass, middle and top, three bytes a beat, base64, and how much of each note is heard (12 bytes), as in
    /// <see cref="BeatGrid"/>.</summary>
    public string? Bands { get; init; }
    public string? Chroma { get; init; }
    [JsonConverter(typeof(SharedNumber))] public double? BarSure { get; init; }

    public static GridRecord? Of(BeatGrid? grid) => grid is null ? null : new()
    {
        Bpm = Math.Round(grid.Bpm, 4), FirstBeat = Math.Round(grid.FirstBeat, 4), BarPhase = grid.BarPhase, Confidence = Math.Round(grid.Confidence, 3),
        Energy = Convert.ToBase64String([.. grid.Energy.Select(e => (byte)Math.Round(Math.Sqrt(Math.Clamp(float.IsFinite(e) ? e : 0, 0, 1)) * 255, MidpointRounding.AwayFromZero))]),
        Bands = grid.Bands is { } bands ? Convert.ToBase64String(bands) : null, Chroma = grid.Chroma is { } chroma ? Convert.ToBase64String(chroma) : null,
        BarSure = grid.BarSure is { } sure ? Math.Round(sure, 3) : null,
    };

    /// <summary>These can do without: the rest is still a beat.</summary>
    private static byte[]? Bytes(string? text, int count)
    {
        if (text is null || text.Length > 12_000) return null;
        var bytes = new byte[text.Length];
        return Convert.TryFromBase64String(text, bytes, out var length) && length == count ? bytes[..count] : null;
    }

    /// <summary>Null when it isn't a beat anyone could have measured.</summary>
    [JsonIgnore]
    public BeatGrid? Grid
    {
        get
        {
            if (Bpm is not (>= 30 and <= 400) || FirstBeat is not (>= 0 and <= 86_400) || BarPhase is not (>= 0 and < 4) || Confidence is not (>= 0 and <= 1)
                || Energy is not { Length: <= 4000 }) return null;
            var bytes = new byte[Energy.Length];
            if (!Convert.TryFromBase64String(Energy, bytes, out var count)) return null;
            return new BeatGrid
            {
                Bpm = Bpm.Value, FirstBeat = FirstBeat.Value, BarPhase = (int)BarPhase.Value, Confidence = Confidence.Value,
                Energy = [.. bytes.Take(count).Select(b => b / 255f * (b / 255f))],
                Bands = Bytes(Bands, count * 3), Chroma = Bytes(Chroma, 12), BarSure = BarSure is >= 0 and <= 1 ? BarSure : null,
            };
        }
    }

    [JsonIgnore] internal bool IsTrusted => Bpm >= 30 && Confidence >= BeatAnalyzer.MinConfidence;

    /// <summary>Every time <paramref name="offset"/> seconds earlier. A beat that would come before the song goes.</summary>
    internal GridRecord Earlier(double offset)
    {
        if (Grid is not { } grid) return this;
        var (first, phase, energy, bands) = (grid.FirstBeat - offset, grid.BarPhase, grid.Energy, grid.Bands);
        if (first < 0)
        {
            (first, phase) = (first + grid.Period, (phase + 3) % 4);
            energy = energy.Length > 0 ? energy[1..] : energy;
            bands = bands is { Length: >= 3 } ? bands[3..] : bands;
        }
        return Of(grid with { FirstBeat = Math.Max(0, first), BarPhase = phase, Energy = energy, Bands = bands })!;
    }
}

/// <summary>A song's beats as a device measured them (id: the audio's, `provider:trackId`).</summary>
public sealed record BeatsRecord
{
    public required int V { get; init; }
    /// <summary><see cref="Measured.IPhone"/>, <see cref="Measured.Windows"/> or <see cref="Measured.Android"/>: their decoders may start a song some
    /// milliseconds apart (<see cref="BeatOffsets"/>).</summary>
    public required string By { get; init; }
    /// <summary>The beat as it was first found: what a transition moved by beats is counted on, also by the apps that know no
    /// other (before 2026-12-24).</summary>
    public GridRecord? Intro { get; init; }
    public GridRecord? Tail { get; init; }
    /// <summary>Where it is found now, when that is elsewhere (<see cref="FlowInfo.IntroBefore"/>).</summary>
    public GridRecord? IntroNow { get; init; }
    public GridRecord? TailNow { get; init; }
    [JsonConverter(typeof(SharedNumber))] public double? Lead { get; init; }
    [JsonConverter(typeof(SharedNumber))] public double? Length { get; init; }
    /// <summary><see cref="FlowInfo.Analyzer"/>: a newer one replaces an older one.</summary>
    [JsonConverter(typeof(SharedNumber))] public double? Analyzer { get; init; }

    public static BeatsRecord Of(FlowInfo info, string by) => new()
    {
        // Measured by the analyzer before: only for this device.
        V = info.IsDetailed ? Measured.BeatsVersion : Measured.BeatsVersion - 1, By = by,
        Intro = GridRecord.Of(info.IntroBefore ?? info.Intro), Tail = GridRecord.Of(info.TailBefore ?? info.Tail),
        IntroNow = info.IntroBefore is null ? null : GridRecord.Of(info.Intro), TailNow = info.TailBefore is null ? null : GridRecord.Of(info.Tail), Lead = Math.Round(info.Lead, 4),
        Length = info.Length is { } length ? Math.Round(length, 3) : null, Analyzer = info.Analyzer,
    };

    /// <summary>Null when it can't be used (another version of the analyzer, a beat that can't be one).</summary>
    [JsonIgnore]
    public FlowInfo? Info => V != Measured.BeatsVersion || new[] { Intro, Tail, IntroNow, TailNow }.Any(g => g is not null && g.Grid is null) ? null
        : new FlowInfo { Intro = (IntroNow ?? Intro)?.Grid, Tail = (TailNow ?? Tail)?.Grid, IntroBefore = IntroNow is null ? null : Intro?.Grid, TailBefore = TailNow is null ? null : Tail?.Grid, Lead = Math.Max(0, Lead ?? 0), Length = Length is > 0 ? Length : null, Analyzer = Analyzer is >= 0 and < 1000 ? (int)Analyzer : null };

    /// <summary>The other app's measurement in this one's time, or null while a beat's offset isn't known: mixed on a beat that
    /// is off, two songs would gallop.</summary>
    public BeatsRecord? InTimeOf(BeatOffsets offsets)
    {
        if ((Intro is { IsTrusted: true } || IntroNow is { IsTrusted: true }) && offsets.Intro is null
            || (Tail is { IsTrusted: true } || TailNow is { IsTrusted: true }) && offsets.Tail is null) return null;
        return this with
        {
            Intro = Intro?.Earlier(offsets.Intro ?? 0), Tail = Tail?.Earlier(offsets.Tail ?? 0),
            IntroNow = IntroNow?.Earlier(offsets.Intro ?? 0), TailNow = TailNow?.Earlier(offsets.Tail ?? 0),
            Lead = Math.Round(Math.Max(0, (Lead ?? 0) - (offsets.Intro ?? 0.05)), 4),
        };
    }
}

/// <summary>
/// How much later the other app puts a beat than this one, in seconds, at a song's start and at its end. The analysis is the
/// same on both, but each decoder has its own idea of where the first sample is, and that is the same for every song of a
/// service: so it is found by comparing songs both have measured, and counts once three of them agree within 12 ms.
/// </summary>
public readonly record struct BeatOffsets(double? Intro, double? Tail)
{
    public const int Needed = 3;
    public const double Tolerance = 0.012;

    /// <param name="pairs">The same songs, measured by the other app and by this one.</param>
    public static BeatOffsets Between(IEnumerable<(BeatsRecord Other, BeatsRecord Own)> pairs)
    {
        var all = pairs.Where(p => p.Other.V == Measured.BeatsVersion && p.Own.V == Measured.BeatsVersion).ToList();
        return new BeatOffsets(Agreed(all.Select(p => Apart(p.Other.Intro, p.Own.Intro, p.Other.Analyzer == p.Own.Analyzer))),
            Agreed(all.Select(p => Apart(p.Other.Tail, p.Own.Tail, p.Other.Analyzer == p.Own.Analyzer))));
    }

    /// <summary>How far the beats are apart, at most half a beat. Null when they can't be compared: no clear beat, or another
    /// tempo was found. Measured by two versions (not <paramref name="alike"/>), one may be on the half beat: that isn't the
    /// decoder's doing, so it doesn't count.</summary>
    private static double? Apart(GridRecord? other, GridRecord? own, bool alike)
    {
        if (other is not { IsTrusted: true, Grid: { } a } || own is not { IsTrusted: true, Grid: { } b } || Math.Abs(a.Bpm - b.Bpm) > b.Bpm * 0.001) return null;
        var apart = a.FirstBeat - b.FirstBeat;
        var step = alike ? b.Period : b.Period / 2;
        return apart - Math.Round(apart / step, MidpointRounding.AwayFromZero) * step;
    }

    private static double? Agreed(IEnumerable<double?> apart)
    {
        var sorted = apart.OfType<double>().Order().ToList();
        if (sorted.Count < Needed) return null;
        var middle = sorted[sorted.Count / 2];
        var near = sorted.Count(a => Math.Abs(a - middle) <= Tolerance);
        return near >= Needed && near * 4 >= sorted.Count * 3 ? middle : null;
    }
}

/// <summary>Where a song is silent as a device measured it (id: the audio's, `provider:trackId`).</summary>
public sealed record SilenceRecord
{
    public required int V { get; init; }
    public required string By { get; init; }
    [JsonConverter(typeof(SharedNumber))] public double? Leading { get; init; }
    [JsonConverter(typeof(SharedNumber))] public double? Trailing { get; init; }
    /// <summary>Only when the whole song was measured (a downloaded file), as <see cref="Length"/>.</summary>
    [JsonConverter(typeof(SharedNumber))] public double? SoundEnd { get; init; }
    [JsonConverter(typeof(SharedNumber))] public double? Length { get; init; }

    public static SilenceRecord Of(SilenceInfo info, string by)
    {
        static double? Short(double? seconds) => seconds is { } s ? Math.Round(s, 3) : null;
        return new() { V = Measured.SilenceVersion, By = by, Leading = Short(info.Leading), Trailing = Short(info.Trailing), SoundEnd = Short(info.SoundEnd), Length = Short(info.Length) };
    }

    [JsonIgnore] public bool IsWhole => SoundEnd is not null;

    /// <summary>For a device of this kind. The other app's decoder may start the song up to a twentieth of a second apart, and
    /// Windows listens in mono at a quarter of the rate: its sound counts as starting that much earlier and ending that much
    /// later, so nothing heard is ever cut. Null when it can't be used.</summary>
    public SilenceInfo? For(string device)
    {
        if (V != Measured.SilenceVersion || Leading is not (>= 0 and <= 86_400) || Trailing is < 0 || SoundEnd is < 0 || Length is < 0) return null;
        var margin = By == device ? 0 : Silence.Window;
        return new SilenceInfo(Math.Max(0, Leading.Value - margin), Trailing is { } t ? Math.Max(0, t - margin) : null, SoundEnd + margin, Length);
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    RespectNullableAnnotations = true)]
[JsonSerializable(typeof(BeatsRecord))]
[JsonSerializable(typeof(SilenceRecord))]
internal sealed partial class MeasurementsJson : JsonSerializerContext;

/// <summary>
/// The measurements every device shares: a song one of them measured isn't fetched and measured again on the others. What this
/// PC measured stays in the analyzers' own files and counts first; the rest comes from the collections. Nothing is written
/// during a Private Session. Safe to ask from any thread.
/// </summary>
public sealed class MeasurementSharing
{
    public static SharedSpec<BeatsRecord> Beats { get; } = new("beats", MeasurementsJson.Default.BeatsRecord, Cap: 3000, IsAutomatic: true, IsInBackup: false) { IsBulk = true };
    public static SharedSpec<SilenceRecord> Silences { get; } = new("silence", MeasurementsJson.Default.SilenceRecord, Cap: 4000, IsAutomatic: true, IsInBackup: false) { IsBulk = true };

    private readonly SharedCollection<BeatsRecord> _beats;
    private readonly SharedCollection<SilenceRecord> _silences;
    private readonly string _device;
    private readonly Action<Action> _post;
    private readonly Func<string, FlowInfo?> _ownBeats;
    private readonly bool _givesBeats;
    private readonly Lock _lock = new();
    private IReadOnlyDictionary<string, BeatsRecord> _allBeats;
    private IReadOnlyDictionary<string, SilenceRecord> _allSilences;
    /// <summary>Songs this device and another app both measured, by service and app.</summary>
    private readonly Dictionary<string, Dictionary<string, (BeatsRecord Other, BeatsRecord Own)>> _pairs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BeatOffsets> _offsets = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FlowInfo?> _ready = new(StringComparer.Ordinal);

    /// <summary>On the UI thread, as the collections.</summary>
    /// <param name="device"><see cref="Measured.IPhone"/>, <see cref="Measured.Windows"/> or <see cref="Measured.Android"/>.</param>
    /// <param name="post">Runs something on the UI thread.</param>
    /// <param name="ownBeats">What this PC measured itself, by the audio's id.</param>
    /// <param name="givesBeats">Whether this device's beats go to the others. Not Android's: the iPhone learns one offset for
    /// all that isn't its own (the PC's), and another decoder's would be mixed in with it.</param>
    public MeasurementSharing(SharedRecordStore store, string device, Action<Action> post, Func<string, FlowInfo?> ownBeats,
        bool givesBeats = true)
    {
        _givesBeats = givesBeats;
        (_device, _post, _ownBeats) = (device, post, ownBeats);
        _beats = store.Get(Beats);
        _silences = store.Get(Silences);
        _allBeats = _beats.All;
        _allSilences = _silences.All;
        foreach (var (id, record) in _allBeats) Compare(id, record, ownBeats(id));
        _beats.Changed += change =>
        {
            lock (_lock)
            {
                _allBeats = _beats.All;
                foreach (var id in change.Ids)
                {
                    _ready.Remove(id);
                    if (_allBeats.GetValueOrDefault(id) is { } record) Compare(id, record, _ownBeats(id));
                }
            }
        };
        _silences.Changed += _ =>
        {
            lock (_lock) _allSilences = _silences.All;
        };
    }

    /// <summary>Another device's beats for the song, good enough to mix on; null: none, so it is measured here.</summary>
    /// <param name="id">The id of the audio that plays (<see cref="FlowAnalyzer.Key"/>), here and below.</param>
    public FlowInfo? BeatsOf(string id)
    {
        lock (_lock)
        {
            if (_ready.TryGetValue(id, out var known)) return known;
            if (_allBeats.GetValueOrDefault(id) is not { } record) return null;
            return _ready[id] = record.By == _device ? record.Info : record.InTimeOf(_offsets.GetValueOrDefault(Pair(id, record)))?.Info;
        }
    }

    /// <summary>Another device's beats to show (the tempo is right even where the beat may be off by some milliseconds).</summary>
    public FlowInfo? ShownBeatsOf(string id)
    {
        lock (_lock) return _allBeats.GetValueOrDefault(id)?.Info;
    }

    public SilenceInfo? SilenceOf(string id)
    {
        lock (_lock) return _allSilences.GetValueOrDefault(id)?.For(_device);
    }

    /// <summary>This PC measured the song, or plays it and measured it before (outside a Private Session then: what is written
    /// now is what the listener plays now). Only what no device has yet is shared, or has from an older analyzer.</summary>
    public void Share(string id, FlowInfo? beats, SilenceInfo? silence)
    {
        // Spotify's own audio never plays here.
        if (beats is null && silence is null || id.StartsWith(ProviderId.Spotify.RawValue() + ":", StringComparison.Ordinal)) return;
        _post(() =>
        {
            if (beats is not null)
            {
                if (_beats.Get(id) is { } record && record.V >= Measured.BeatsVersion
                    && !(_givesBeats && beats.IsDetailed && record.V == Measured.BeatsVersion && (beats.Analyzer ?? 0) > (record.Analyzer ?? 0)))
                {
                    lock (_lock)
                        if (Compare(id, record, beats)) _ready.Clear();
                }
                else if (_givesBeats && beats.IsDetailed) _beats.Set(id, BeatsRecord.Of(beats, _device));
            }
            if (silence is not null)
            {
                var mine = SilenceRecord.Of(silence, _device);
                // A whole file says more than a stream's two pieces.
                if (_silences.Get(id) is not { } other || other.V < mine.V || other.V == mine.V && mine.IsWhole && !other.IsWhole) _silences.Set(id, mine);
            }
        });
    }

    /// <summary>The service and who measured: each app's decoder starts a song at its own place.</summary>
    private static string Pair(string id, BeatsRecord record) => id[..Math.Max(0, id.IndexOf(':', StringComparison.Ordinal))] + "/" + record.By;

    /// <summary>Another pair to learn the offset from. True when it moved.</summary>
    private bool Compare(string id, BeatsRecord record, FlowInfo? own)
    {
        if (own is null || record.By == _device || record.V != Measured.BeatsVersion) return false;
        var service = Pair(id, record);
        if (!_pairs.TryGetValue(service, out var pairs)) _pairs[service] = pairs = new(StringComparer.Ordinal);
        // Enough to know: the rest would say the same.
        if (pairs.Count >= 60 && !pairs.ContainsKey(id)) return false;
        pairs[id] = (record, BeatsRecord.Of(own, _device));
        var before = _offsets.GetValueOrDefault(service);
        var now = _offsets[service] = BeatOffsets.Between(pairs.Values);
        if (now == before) return false;
        _ready.Clear();
        return true;
    }
}
