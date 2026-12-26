using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenMusic.Core;

// Port of Sources/OpenMusicCore/Playback/Flow/FlowAudio.swift without the platform parts: the analyzer's cache and its
// measuring (decoding is the app's, IFlowDecoder), the effect settings one player's effect reads (FlowFXControl) and the
// effect itself (FlowProcessor, the iPhone's FlowTapState). The app runs FlowProcessor inside its MediaPlayer effect
// (Services/EqualizerEffect.cs), after the equalizer.

/// <summary>A song's sound for Flow, mono at <see cref="FlowAnalyzer.Rate"/>: all of it (a file), or the two pieces
/// fetched of a stream (its first 45 s, its last 60 s from <see cref="TailStart"/>).</summary>
public abstract record FlowAudio
{
    /// <summary>Whose recording it is, when it isn't the song's own (<see cref="PlayableStream.AudioId"/>).</summary>
    public string? AudioId { get; init; }

    public sealed record Whole(float[] Samples) : FlowAudio;

    public sealed record Pieces(float[] Intro, float[]? Tail, double? TailStart, double? Length) : FlowAudio
    {
        /// <summary><see cref="Length"/> is the audio's own, not what its service says (which is up to 2 s off).</summary>
        public bool IsRealLength { get; init; }
    }

    /// <summary>Which pieces of a stream are measured: up to where its start goes, from where its end (null: the start is all
    /// of it), and how long it really is. A stream that comes in segments (<paramref name="segments"/>: their seconds) is
    /// measured in whole ones, as the iPhone fetches them (StreamPieces): cut elsewhere, or counted back from the service's
    /// length, the same song's end began on another beat here, and one choice put the transition somewhere else on each
    /// device.</summary>
    public static (double IntroEnd, double? TailStart, double? Length) PiecesOf(IReadOnlyList<double>? segments, double? stated)
    {
        if (segments is not { Count: > 0 })
            return (FlowAnalyzer.IntroPiece, stated > FlowAnalyzer.IntroPiece + 1 ? Math.Max(0, stated.Value - FlowAnalyzer.TailPiece) : null, stated);
        var total = segments.Sum();
        double intro = 0, tail = 0;
        for (var i = 0; i < segments.Count && intro < FlowAnalyzer.IntroPiece; i++) intro += segments[i];
        if (total <= FlowAnalyzer.IntroPiece + 1) return (intro, null, total);
        for (var i = segments.Count - 1; i >= 0 && tail < FlowAnalyzer.TailPiece; i--) tail += segments[i];
        return (intro, Math.Max(0, total - tail), total);
    }
}

/// <summary>Decodes a song for Flow (the app's: Media Foundation). Null when it can't be measured.</summary>
public interface IFlowDecoder
{
    Task<FlowAudio?> DecodeAsync(Track track, CancellationToken ct);

    /// <summary>The samples from <paramref name="from"/> to <paramref name="to"/> (s; fewer where the song ends before), the
    /// first one exactly there: beats are placed by it. Only that part is read, of a file as of a stream. From the link
    /// that is given; never looks one up. Null: it can't be read that way (HLS on Windows and Android).</summary>
    Task<float[]?> DecodeAsync(PlayableStream stream, double from, double to, CancellationToken ct) => Task.FromResult<float[]?>(null);
}

/// <summary>
/// Measures the beat at a song's start and end for Flow. A downloaded song (a file) is decoded whole; a stream from two
/// pieces (its first 45 s and last 60 s). Kept by the audio that plays (<see cref="Key"/>) in flow-beats.json (the iPhone's
/// shape), so a song is measured once. Thread-safe; measuring runs on the thread pool.
/// </summary>
public sealed partial class FlowAnalyzer
{
    public const double IntroPiece = 45;
    public const double TailPiece = 60;
    /// <summary>Decoded at this rate, mono: enough for beats, a twentieth of the work of 44.1 kHz stereo.</summary>
    public const double Rate = 11025;

    private readonly Lock _lock = new();
    private Dictionary<string, FlowInfo> _results = [];
    private readonly Dictionary<string, Task<FlowInfo?>> _running = [];
    private readonly string? _file;
    private readonly IFlowDecoder? _decoder;
    private readonly Action<string>? _log;
    private bool _saveScheduled;

    /// <summary>How long a save waits for more results (tests shorten it).</summary>
    internal TimeSpan SaveDelay { get; set; } = TimeSpan.FromSeconds(3);

    public FlowAnalyzer(string? file, IFlowDecoder? decoder, Action<string>? log = null)
    {
        _file = file;
        _decoder = decoder;
        _log = log;
        if (file is null) return;
        try
        {
            if (File.Exists(file) && JsonSerializer.Deserialize(File.ReadAllText(file), FlowJsonContext.Default.DictionaryStringFlowInfo) is { } saved)
                _results = saved;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            log?.Invoke($"flow: couldn't read {Path.GetFileName(file)} ({e.GetType().Name})");
        }
    }

    /// <summary>The id of the audio that plays for a track when it isn't its own: a download may hold another service's
    /// copy (<see cref="Library.DownloadedSong.AudioIdOf"/>). Any thread.</summary>
    public Func<Track, string?>? AudioOf { get; set; }

    /// <summary>By the audio that plays (a copy from another service has its own timing).</summary>
    public string Key(Track track) => AudioOf?.Invoke(track) ?? track.Id;

    /// <summary>Raised (on the thread pool) when a song was measured.</summary>
    public event Action<string, FlowInfo>? Measured;

    /// <summary>Songs that couldn't be measured: rested for <see cref="FailedFor"/>, or (<c>Pause</c>: YouTube's bot
    /// check) until its pause is over.</summary>
    private readonly Dictionary<string, (DateTimeOffset At, bool Pause)> _failed = new(StringComparer.Ordinal);
    private static readonly TimeSpan FailedFor = TimeSpan.FromMinutes(30);

    /// <summary>Another device's beats for a song that wasn't measured here, good enough to mix on / to show the tempo
    /// (<see cref="Library.MeasurementSharing"/>).</summary>
    public Func<string, FlowInfo?>? Others { get; set; }
    public Func<string, FlowInfo?>? OthersToShow { get; set; }
    /// <summary>A song was measured here (on the thread pool).</summary>
    public Action<string, FlowInfo>? OnMeasured { get; set; }

    /// <summary>What is known of the song: the better one of this device's and the others' (its own first).</summary>
    public FlowInfo? Cached(Track track) => Cached(Key(track));

    /// <summary>The same by the id of the audio: a player that opened a song goes by what it opened.</summary>
    public FlowInfo? Cached(string audioId)
    {
        if (Own(audioId) is not { } own) return Others?.Invoke(audioId);
        return own.IsCurrent ? own : own.Or(Others?.Invoke(audioId));
    }

    /// <summary>Whether a player should have the song measured for a transition now: nothing good enough is known, and it isn't
    /// being measured or given up on. One an older version measured (<see cref="FlowInfo.IsCurrent"/>) is measured again only
    /// while its audio is open (<paramref name="isOpen"/>): its service is asked for nothing it wasn't asked for already, and
    /// until then the old beat counts.</summary>
    public bool Wants(Track track, string audioId, bool isOpen) =>
        !(Cached(audioId) is { IsDetailed: true } known && (known.IsCurrent || !isOpen)) && !IsMeasuring(audioId) && !HasFailed(track, audioId);

    /// <summary>How loud the song is as measured on this device (<see cref="FlowInfo.Loudness"/>): null when it wasn't.</summary>
    public double? Loudness(Track track) => Loudness(Key(track));
    public double? Loudness(string audioId) => Own(audioId)?.Loudness;

    /// <summary>What is known of the song's tempo, for a list.</summary>
    public FlowInfo? Shown(Track track) => Key(track) is var key ? Cached(key) ?? OthersToShow?.Invoke(key) : null;

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, double> _lengths = new(StringComparer.Ordinal);

    /// <summary>How long the audio really is (its player opened it, or it was decoded). A measurement of a stream may hold the
    /// service's length instead, up to 2 s off: the editor planned with that, the player with the real one, and the same
    /// choice came a bar apart.</summary>
    public void Lasts(string audioId, double seconds)
    {
        if (!(seconds > 0) || !double.IsFinite(seconds)) return;
        if (_lengths.Count > 3000) _lengths.Clear();
        _lengths[audioId] = seconds;
        lock (_lock)
        {
            if (_results.GetValueOrDefault(audioId) is not { } own || own.Length is { } known && Math.Abs(known - seconds) < 0.05) return;
            _results[audioId] = own with { Length = seconds };
        }
        ScheduleSave();
    }

    /// <summary>How long the audio is, as far as it is known: really (<see cref="Lasts"/>), else as it was measured.</summary>
    public double? LengthOf(string audioId) => _lengths.TryGetValue(audioId, out var real) ? real : Cached(audioId)?.Length;

    /// <summary>What was measured on this PC itself, by <see cref="Key"/>.</summary>
    public FlowInfo? Own(string key)
    {
        lock (_lock) return _results.GetValueOrDefault(key);
    }

    /// <summary>What is known by the id of the audio, also from another device, for lists.</summary>
    public FlowInfo? Shown(string audioId) => Own(audioId) ?? OthersToShow?.Invoke(audioId);

    public bool IsMeasuring(Track track) => IsMeasuring(Key(track));

    public bool IsMeasuring(string audioId)
    {
        lock (_lock) return _running.ContainsKey(audioId);
    }

    /// <summary>The song couldn't be measured a little while ago (it isn't tried again for half an hour): Flow plans
    /// without its beat instead of waiting for one.</summary>
    public bool HasFailed(Track track) => HasFailed(Key(track));

    private bool HasFailed(string audioId)
    {
        lock (_lock) return HasFailedLocked(audioId);
    }

    private bool HasFailedLocked(string audioId) =>
        _failed.TryGetValue(audioId, out var failed) && (failed.Pause ? YouTubeBotCheck.IsPaused : DateTimeOffset.UtcNow - failed.At < FailedFor);

    /// <summary>Whether the audio a player has open for <paramref name="track"/> won't be measured (any more): it couldn't be, or
    /// the song has been downloaded since from another recording, which is what would be measured now.</summary>
    public bool HasFailed(Track track, string audioId) => HasFailed(audioId) || audioId != Key(track) && !IsMeasuring(audioId);

    /// <summary>The song's beats: cached, or measured now (one measurement per song at a time).
    /// <paramref name="detailed"/>: for a transition, a measurement by an older version (<see cref="FlowInfo.IsCurrent"/>) is
    /// made again (lists are content with it: their songs would all be fetched again). What is known is kept if that
    /// fails.</summary>
    /// <paramref name="loudness"/>: one measured here before its loudness was is made again (Sound Check for a song whose
    /// service doesn't say how loud it is).
    /// <paramref name="audioId"/>: the audio a player has open for it. Only what is known of it when that isn't what would be
    /// measured now (the song was downloaded since).
    public Task<FlowInfo?> InfoAsync(Track track, bool detailed = false, bool loudness = false, string? audioId = null)
    {
        var now = Key(track);
        var key = audioId ?? now;
        // Not under the lock: the shared measurements have their own, and ask this one's.
        var known = Cached(key);
        if (known is not null && (!detailed || known.IsCurrent) && (!loudness || Loudness(key) is not null)) return Task.FromResult<FlowInfo?>(known);
        if (key != now) return Task.FromResult(known);
        lock (_lock)
        {
            if (_running.TryGetValue(key, out var existing)) return existing;
            if (_decoder is null) return Task.FromResult(known);
            // A song that couldn't be measured isn't fetched again for a while (playlist pages ask every time they open).
            if (HasFailedLocked(key)) return Task.FromResult(known);
            var task = Task.Run(() => MeasureAsync(track, key));
            _running[key] = task;
            return task;
        }
    }

    private async Task<FlowInfo?> MeasureAsync(Track track, string key)
    {
        FlowInfo? info = null;
        var heard = key;
        // Not the song's fault: YouTube's bot check. Rested until its pause is over (the player asks every 250 ms near a
        // transition), not for half an hour.
        var paused = false;
        try
        {
            var started = System.Diagnostics.Stopwatch.StartNew();
            FlowAudio? audio;
            // Background work: it never takes the pause's one try at YouTube, which is the played song's.
            using (YouTubeBotCheck.Background())
                audio = await _decoder!.DecodeAsync(track, CancellationToken.None).ConfigureAwait(false);
            // What was decoded, not what was expected: a download may have come (or gone) in between.
            if (audio is not null) heard = audio.AudioId ?? track.Id;
            info = audio switch
            {
                FlowAudio.Whole w => MeasureWhole(w.Samples),
                FlowAudio.Pieces p => MeasurePieces(p.Intro, p.Tail, p.TailStart, p.Length ?? track.Duration),
                _ => null,
            };
            if (audio is FlowAudio.Pieces { IsRealLength: true, Length: { } real }) _lengths[heard] = real;
            if (info is not null)
                _log?.Invoke(FormattableString.Invariant($"flow: {track.Title}: start {Describe(info.Intro)}, end {Describe(info.Tail)}, lead {info.Lead:F2} s, measured in {started.ElapsedMilliseconds} ms ({(audio is FlowAudio.Pieces p2 ? FormattableString.Invariant($"a stream, up to {p2.Intro.Length / Rate:F2} s and from {p2.TailStart:F2} s of {p2.Length:F2}") : FormattableString.Invariant($"a file of {info.Length:F2}"))} s)"));
        }
        catch (Exception e)
        {
            paused = YouTubeBotCheck.IsPauseFailure(e);
            _log?.Invoke($"flow: couldn't measure {track.Title}: {e.GetType().Name}: {(paused ? "YouTube's bot check, measured once it's over" : e.Message)}");
        }
        info = info?.Remembering(Cached(heard));
        lock (_lock)
        {
            _running.Remove(key);
            if (info is not null) { _results[heard] = info; _failed.Remove(heard); }
            if (info is null || heard != key)
            {
                if (_failed.Count > 500) _failed.Clear();
                _failed[key] = (DateTimeOffset.UtcNow, paused);
            }
            if (_results.Count > 3000) _results.Clear();
        }
        if (info is not null)
        {
            ScheduleSave();
            OnMeasured?.Invoke(heard, info);
            Measured?.Invoke(heard, info);
        }
        if (info is null) return Cached(key);
        return heard == key || heard == Key(track) ? info : null;
    }

    private readonly List<(string Key, FlowWaveforms Waves)> _waves = [];

    /// <summary>The song's start and end as waveforms for the transition editor, decoded again (the last 12 kept).</summary>
    public async Task<FlowWaveforms?> WaveformsAsync(Track track, CancellationToken ct = default)
    {
        var key = Key(track);
        lock (_lock)
            foreach (var hit in _waves)
                if (hit.Key == key) return hit.Waves;
        if (_decoder is null) return null;
        try
        {
            FlowAudio? audio;
            using (YouTubeBotCheck.Background())
                audio = await Task.Run(() => _decoder.DecodeAsync(track, ct), ct).ConfigureAwait(false);
            if (audio is null) return null;
            var (waves, raw) = await Task.Run(() => (FlowWaveforms.From(audio), FlowWaveforms.Raw(audio)), ct).ConfigureAwait(false);
            if (waves is null) return null;
            key = audio.AudioId ?? track.Id;
            if (audio is FlowAudio.Pieces { IsRealLength: true, Length: { } real }) Lasts(key, real);
            lock (_lock)
            {
                AddLocked(key, raw);
                _waves.RemoveAll(w => w.Key == key);
                _waves.Add((key, waves));
                if (_waves.Count > 12) _waves.RemoveAt(0);
            }
            return waves;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log?.Invoke($"flow: waveform of {track.Title} failed: {e.GetType().Name}: {e.Message}");
            return null;
        }
    }

    /// <summary>Whose measurement of a song is used here, for the log.</summary>
    public string Origin(string audioId) => Cached(audioId) is not { } info ? "not measured" : ReferenceEquals(info, Own(audioId)) ? "measured here" : "measured on another device";

    /// <summary>"120.0 BPM (93 %)" or "no beat".</summary>
    public static string Describe(BeatGrid? grid) =>
        grid is null ? "no beat" : FormattableString.Invariant($"{grid.Bpm:F1} BPM ({grid.Confidence * 100:F0} %)");

    private void ScheduleSave()
    {
        if (_file is not { } file) return;
        lock (_lock)
        {
            if (_saveScheduled) return;
            _saveScheduled = true;
        }
        _ = Task.Run(async () =>
        {
            await Task.Delay(SaveDelay).ConfigureAwait(false);
            string json;
            lock (_lock)
            {
                _saveScheduled = false;
                json = JsonSerializer.Serialize(_results, FlowJsonContext.Default.DictionaryStringFlowInfo);
            }
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                var temp = file + ".tmp";
                await File.WriteAllTextAsync(temp, json).ConfigureAwait(false);
                File.Move(temp, file, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _log?.Invoke($"flow: couldn't save ({e.GetType().Name})");
            }
        });
    }

    /// <summary>A whole song: its first 45 s and its last 60 s analyzed.</summary>
    public static FlowInfo MeasureWhole(float[] samples)
    {
        var length = samples.Length / Rate;
        var introCount = Math.Min(samples.Length, (int)(IntroPiece * Rate));
        var tailCount = Math.Min(samples.Length, (int)(TailPiece * Rate));
        var (intro, introBefore) = BeatAnalyzer.Measure(samples.AsSpan(0, introCount), Rate);
        var tailStart = length - tailCount / Rate;
        var (tail, tailBefore) = BeatAnalyzer.Measure(samples.AsSpan(samples.Length - tailCount), Rate, tailStart);
        return new FlowInfo
        {
            Intro = intro, Tail = tail, Lead = Lead(samples), Length = length, Loudness = LoudnessOf(samples), Analyzer = BeatAnalyzer.Version,
            IntroBefore = introBefore, TailBefore = tailBefore,
        };
    }

    /// <summary>The pieces' loudness together (<see cref="LoudnessMeter"/> at <see cref="Rate"/>, mono). What lies above
    /// half the rate isn't in them, so it reads a little low; near enough to even out services.</summary>
    public static double? LoudnessOf(params float[]?[] pieces)
    {
        var meter = new LoudnessMeter((int)Rate, 1);
        foreach (var piece in pieces) if (piece is not null) meter.Add(piece);
        return meter.Result();
    }

    /// <summary>A stream's two pieces. Without a tail piece a short song's intro is all of it.</summary>
    public static FlowInfo MeasurePieces(float[] intro, float[]? tail, double? tailStart, double? length)
    {
        var atStart = BeatAnalyzer.Measure(intro, Rate);
        var atEnd = tail is not null && tailStart is { } start ? BeatAnalyzer.Measure(tail, Rate, start) : (length ?? 0) <= IntroPiece + 1 ? atStart : default;
        return new FlowInfo
        {
            Intro = atStart.Grid, Tail = atEnd.Grid, Lead = Lead(intro), Length = length, Loudness = LoudnessOf(intro, tail), Analyzer = BeatAnalyzer.Version,
            IntroBefore = atStart.Before, TailBefore = atEnd.Before,
        };
    }

    /// <summary>Seconds before the first sample above −45 dBFS.</summary>
    public static double Lead(ReadOnlySpan<float> x)
    {
        const float limit = 0.0056f;
        for (var i = 0; i < x.Length; i++)
            if (Math.Abs(x[i]) > limit) return i / Rate;
        return 0;
    }
}

/// <summary>
/// The effect settings a transition writes from the UI thread and one player's audio thread reads (the iPhone's
/// FlowFXControl), plus a count of the blocks the effect has seen: it stops counting when MediaPlayer stops sending the
/// song's sound. It also holds how far the sound lies behind the player's position (<see cref="FlowDelay"/>): that puts the
/// next song exactly on the beat, which starting a player can't.
/// </summary>
public sealed class FlowFXControl
{
    private long _delay, _reached;
    private int _delayFalls;
    private Func<double, FlowFX>? _mix;

    /// <summary>What to do to the sound by its place in the song (seconds), volume and all. The effect works well over a
    /// second ahead of what is heard (<see cref="Ahead"/>): set by the clock (<see cref="Set"/>), a filter comes that much
    /// too late. Null: <see cref="Set"/>'s settings.</summary>
    public Func<double, FlowFX>? Mix
    {
        get => Volatile.Read(ref _mix);
        set => Volatile.Write(ref _mix, value);
    }

    private FlowHearing? _hearing;

    /// <summary>The transition's <see cref="FlowListener"/> for this song while it is mixed by place: the effect tells it
    /// the sound, and turns the next song up by what it says. Null: nobody listens.</summary>
    public FlowHearing? Hearing
    {
        get => Volatile.Read(ref _hearing);
        set => Volatile.Write(ref _hearing, value);
    }

    /// <summary>Back to nothing: no mix, no effects, no delay (another song, or the song was moved).</summary>
    public void Clear()
    {
        Mix = null;
        Hearing = null;
        Set(FlowFX.Neutral);
        HoldBack(0);
    }

    /// <summary>How long a song whose transition is cut short takes to be as it is again (s).</summary>
    public const double GlideTime = 0.08;

    /// <summary>A transition cut short (a pause, a seek): like <see cref="Clear"/>, but the song goes from how it sounded
    /// (<paramref name="from"/>) to as it is over <see cref="GlideTime"/>, wherever it plays on.</summary>
    public void Glide(FlowFX from)
    {
        Clear();
        if (from.Gain >= 0.999f && from.Gain <= 1.001f && FlowProcessor.IsNeutral(from)) return;
        double start = double.NaN, last = double.NaN;
        Func<double, FlowFX>? glide = null;
        glide = at =>
        {
            // Anew after a jump: the effect may have been at a block from before it.
            if (!(at >= last && at - last < 0.1)) start = at;
            last = at;
            var done = (at - start) / GlideTime;
            if (done < 1) return from.TowardNeutral(done);
            // It takes itself away; not at once, so that a block from before the jump can't use it up.
            if (at - start > 0.6) Interlocked.CompareExchange(ref _mix, null, glide);
            return FlowFX.Neutral;
        };
        Mix = glide;
    }

    /// <summary>The effect has worked up to here (seconds of the song).</summary>
    public void Reached(double seconds) => Interlocked.Exchange(ref _reached, BitConverter.DoubleToInt64Bits(seconds));

    /// <summary>Where that is.</summary>
    public double ReachedTo => BitConverter.Int64BitsToDouble(Interlocked.Read(ref _reached));

    /// <summary>How far ahead of <paramref name="position"/> the effect is (s): what is changed now is heard then.</summary>
    public double Ahead(double position) => Math.Clamp(ReachedTo - position, 0.3, 3);

    /// <summary>Seconds of the song its sound lies behind the player's position.</summary>
    public double Delay => BitConverter.Int64BitsToDouble(Interlocked.Read(ref _delay));

    /// <summary>The sound goes back to the position by itself, too slowly to be heard.</summary>
    public bool DelayFalls => Volatile.Read(ref _delayFalls) != 0;

    /// <summary>The sound lies behind by so much from the next block on (a jump: only while the song is silent).</summary>
    public void HoldBack(double seconds)
    {
        Volatile.Write(ref _jump, null);
        Volatile.Write(ref _delayFalls, 0);
        Interlocked.Exchange(ref _delay, BitConverter.DoubleToInt64Bits(Math.Clamp(seconds, 0, FlowDelay.Longest)));
    }

    /// <summary>The song plays on alone: its sound catches up. (A jump still to come is called off.)</summary>
    public void LetDelayFall()
    {
        CallOffJump();
        Volatile.Write(ref _delayFalls, 1);
    }

    /// <summary>It stays as far behind as it is by now: beside another song, one that catches up would run off its beat.</summary>
    public void StopDelayFall() => Volatile.Write(ref _delayFalls, 0);

    /// <summary>The transition is over: a jump the effect hasn't got to stays out.</summary>
    public void CallOffJump()
    {
        if (NextJump is { } jump) Interlocked.CompareExchange(ref _jump, null, jump);
    }

    /// <summary>One jump of the sound (<see cref="Jump"/>).</summary>
    internal sealed record Jumping(double At, double From, double To, bool Done);

    private Jumping? _jump;
    internal Jumping? NextJump => Volatile.Read(ref _jump) is { Done: false } jump ? jump : null;

    /// <summary>The sound lies behind by <paramref name="delay"/> from the player's position <paramref name="at"/> on, while
    /// it is heard: <see cref="FlowDelay"/> fades from one place to the other there. For one that isn't held back by
    /// itself (<see cref="DelayFalls"/>).</summary>
    public void Jump(double at, double delay) =>
        Volatile.Write(ref _jump, new Jumping(at, Delay, Math.Clamp(delay, 0, FlowDelay.Longest), false));

    /// <summary>A jump is still to come (the effect hasn't got there).</summary>
    public bool Jumps => NextJump is not null;

    /// <summary>The player's position at which the last jump is heard.</summary>
    public double? JumpedAt => Volatile.Read(ref _jump) is { Done: true } jump ? jump.At : null;

    /// <summary>How far the sound that is heard now lies behind <paramref name="position"/>: a jump the effect has made is
    /// heard only when the player gets there.</summary>
    public double DelayAt(double position) => Volatile.Read(ref _jump) is { Done: true } jump && position < jump.At ? jump.From : Delay;

    /// <summary>The effect made it, at <paramref name="at"/>. False: it was called off meanwhile.</summary>
    internal bool Jumped(Jumping jump, double at)
    {
        if (Interlocked.CompareExchange(ref _jump, jump with { At = at, Done = true }, jump) != jump) return false;
        Interlocked.CompareExchange(ref _delay, BitConverter.DoubleToInt64Bits(jump.To), BitConverter.DoubleToInt64Bits(jump.From));
        // Cleared in between (a song that wasn't held back: its delay is what it was): it stays cleared.
        if (Volatile.Read(ref _jump) is null) Interlocked.CompareExchange(ref _delay, BitConverter.DoubleToInt64Bits(jump.From), BitConverter.DoubleToInt64Bits(jump.To));
        return true;
    }

    /// <summary>The effect, after a block in which the delay fell. Not if it was set anew meanwhile.</summary>
    internal void DelayFell(double from, double to) =>
        Interlocked.CompareExchange(ref _delay, BitConverter.DoubleToInt64Bits(to), BitConverter.DoubleToInt64Bits(from));

    private int _highPass, _lowPass, _echoSend, _echoFeedback, _echoDelay;
    private int _dry = BitConverter.SingleToInt32Bits(1);
    private long _blocks;
    private int _active;

    /// <summary>Blocks of audio the effect has processed (or passed through).</summary>
    public long RenderedBlocks => Interlocked.Read(ref _blocks);

    public void CountBlock() => Interlocked.Increment(ref _blocks);

    /// <summary>Whether any effect is asked for (false: neutral, the effect leaves the audio alone).</summary>
    public bool IsActive => Volatile.Read(ref _active) != 0;

    public void Set(FlowFX fx)
    {
        Volatile.Write(ref _highPass, BitConverter.SingleToInt32Bits(fx.HighPass));
        Volatile.Write(ref _lowPass, BitConverter.SingleToInt32Bits(fx.LowPass));
        Volatile.Write(ref _echoSend, BitConverter.SingleToInt32Bits(fx.EchoSend));
        Volatile.Write(ref _echoFeedback, BitConverter.SingleToInt32Bits(fx.EchoFeedback));
        Volatile.Write(ref _echoDelay, BitConverter.SingleToInt32Bits(fx.EchoDelay));
        Volatile.Write(ref _dry, BitConverter.SingleToInt32Bits(fx.Dry));
        Volatile.Write(ref _active, FlowProcessor.IsNeutral(fx) ? 0 : 1);
    }

    public FlowFX Current => new()
    {
        HighPass = BitConverter.Int32BitsToSingle(Volatile.Read(ref _highPass)),
        LowPass = BitConverter.Int32BitsToSingle(Volatile.Read(ref _lowPass)),
        EchoSend = BitConverter.Int32BitsToSingle(Volatile.Read(ref _echoSend)),
        EchoFeedback = BitConverter.Int32BitsToSingle(Volatile.Read(ref _echoFeedback)),
        EchoDelay = BitConverter.Int32BitsToSingle(Volatile.Read(ref _echoDelay)),
        Dry = BitConverter.Int32BitsToSingle(Volatile.Read(ref _dry)),
    };
}

/// <summary>Who listens to a song of a transition (<see cref="FlowFXControl.Hearing"/>): the listener, and whether this is
/// the next song (turned up by it) or the last one (only heard).</summary>
/// <param name="Limits">Flow Experimental: the song is kept under full scale where its format would clip it
/// (<see cref="FlowLimiter"/>).</param>
public sealed record FlowHearing(FlowListener Listener, bool Incoming, bool Limits = false)
{
    /// <summary>Who still listens at <paramref name="seconds"/> of the song once its transition's mix is gone.</summary>
    public FlowListener? After(double seconds) => Incoming && Listener.Carries(seconds) ? Listener : null;
}

/// <summary>Keeps one song of a transition under full scale, for formats that would cut its peaks off (integer PCM): at
/// once down to what fits, back over a tenth of a second. Sound that fits isn't touched. (On the audio thread.)</summary>
public sealed class FlowLimiter(double sampleRate, int channels)
{
    private readonly int _channels = Math.Max(1, channels);
    private readonly float _release = (float)(1 - Math.Exp(-1 / (0.1 * (sampleRate > 0 ? sampleRate : 44100))));
    private float _gain = 1;

    /// <summary>Returns false when the sound was left alone.</summary>
    public bool Process(Span<float> samples)
    {
        var changed = false;
        for (var at = 0; at + _channels <= samples.Length; at += _channels)
        {
            var frame = samples.Slice(at, _channels);
            var peak = 0f;
            foreach (var x in frame) peak = Math.Max(peak, Math.Abs(x));
            _gain += (1 - _gain) * _release;
            // (closer, the steps get too small for a float to take)
            if (_gain > 0.9995f) _gain = 1;
            if (peak * _gain > 1) _gain = 1 / peak;
            if (_gain == 1) continue;
            for (var c = 0; c < _channels; c++) frame[c] *= _gain;
            changed = true;
        }
        return changed;
    }

    public void Reset() => _gain = 1;
}

/// <summary>
/// Lets a song's sound come later than its player's position, by <see cref="FlowFXControl.Delay"/>. MediaPlayer starts
/// within some hundredths of a second, not on the beat: the next song is started early, its lead is measured while it is
/// still silent, and this holds it back by exactly that. Afterwards the sound catches up at <see cref="Fall"/> (7 cents
/// sharper, which nobody hears), so that nothing is left of it when the song is moved or ends. (On the audio thread.)
/// </summary>
public sealed class FlowDelay(double sampleRate, int channels)
{
    public const double Longest = 5;
    /// <summary>Seconds caught up per second; more while there is much to catch up.</summary>
    public const double Fall = 0.004, FastFall = 0.01;
    /// <summary>How long a jump (<see cref="FlowFXControl.Jump"/>) takes from one place to the other (s).</summary>
    public const double JumpTime = 0.012;

    private readonly double _rate = sampleRate > 0 ? sampleRate : 44100;
    private readonly int _channels = Math.Max(1, channels);
    private float[] _line = [];
    private int _write;
    private bool _used;
    /// <summary>A jump that is being made: from how far back (frames), and how much of it is left.</summary>
    private int _jumpFrom, _jumpLeft;

    /// <summary>A jump is being made: what is held back is needed to its end.</summary>
    public bool IsJumping => _jumpLeft > 0;

    /// <summary>Returns false when the sound was left alone.</summary>
    /// <param name="at">Where the block begins (s of the song), for a jump; not known without it, there is none.</param>
    public bool Process(Span<float> samples, FlowFXControl control, double at = double.NaN)
    {
        var jump = double.IsNaN(at) ? null : control.NextJump;
        var delay = control.Delay;
        if (delay <= 0 && jump is null && _jumpLeft == 0)
        {
            if (_used) Reset();
            return false;
        }
        var length = (int)(_rate * (Longest + 0.1));
        if (_line.Length == 0) _line = new float[length * _channels];
        _used = true;
        var falls = control.DelayFalls;
        var fall = delay > 0.5 ? FastFall : Fall;
        var d = delay * _rate;
        // Held, it is whole samples: the sound itself stays as it was.
        if (!falls) d = Math.Round(d);
        var frames = samples.Length / _channels;
        var jumpTime = (int)(JumpTime * _rate);
        var jumpAt = jump is null ? -1 : (int)Math.Max(0, Math.Round((jump.At - at) * _rate));
        for (var f = 0; f < frames; f++)
        {
            for (var c = 0; c < _channels; c++) _line[_write * _channels + c] = samples[f * _channels + c];
            if (f == jumpAt && control.Jumped(jump!, at + f / _rate))
            {
                (_jumpFrom, _jumpLeft, falls) = ((int)Math.Round(d), jumpTime, false);
                d = Math.Round(jump!.To * _rate);
            }
            if (_jumpLeft > 0)
            {
                // Two places of a song have nothing to do with each other: as loud as before with equal power.
                var (sin, cos) = MathF.SinCos((1 - (float)_jumpLeft-- / jumpTime) * MathF.PI / 2);
                for (var c = 0; c < _channels; c++) samples[f * _channels + c] = At(_jumpFrom, c) * cos + At((int)d, c) * sin;
                _write = (_write + 1) % length;
                continue;
            }
            var back = (int)d;
            var part = (float)(d - back);
            for (var c = 0; c < _channels; c++)
            {
                if (part == 0) samples[f * _channels + c] = At(back, c);
                else if (back < 1) samples[f * _channels + c] = At(0, c) + (At(1, c) - At(0, c)) * part;
                else
                {
                    // Between two samples: a curve through four (Catmull-Rom), which keeps the treble.
                    float p0 = At(back - 1, c), p1 = At(back, c), p2 = At(back + 1, c), p3 = At(back + 2, c);
                    samples[f * _channels + c] = p1 + 0.5f * part * (p2 - p0 + part * (2 * p0 - 5 * p1 + 4 * p2 - p3 + part * (3 * (p1 - p2) + p3 - p0)));
                }
            }
            _write = (_write + 1) % length;
            if (falls) d = Math.Max(0, d - fall);
        }
        if (falls) control.DelayFell(delay, d / _rate);
        return true;

        float At(int back, int c) => _line[(_write - back + 2 * length) % length * _channels + c];
    }

    /// <summary>A seek: what was held back is forgotten.</summary>
    public void Reset()
    {
        Array.Clear(_line);
        _used = false;
        _jumpLeft = 0;
    }
}

/// <summary>
/// One stream's Flow effects (interleaved float samples, any number of channels): per channel two high-pass and two
/// low-pass stages (24 dB/octave) and an echo line, as the iPhone's FlowTapState. Neutral settings leave the block
/// untouched, bit for bit.
/// </summary>
public sealed class FlowProcessor
{
    private readonly double _rate;
    private readonly int _channels;
    private readonly Biquad[] _hp, _lp;
    private float _tunedHp, _tunedLp;
    private readonly float[][] _delay;
    private int _writeIndex;
    private readonly FlowShaper _shaper;

    public FlowProcessor(double sampleRate, int channels)
    {
        _rate = sampleRate > 0 ? sampleRate : 44100;
        _channels = Math.Max(1, channels);
        _shaper = new FlowShaper(_rate, _channels);
        _hp = new Biquad[_channels * 2];
        _lp = new Biquad[_channels * 2];
        Array.Fill(_hp, Biquad.Identity);
        Array.Fill(_lp, Biquad.Identity);
        _delay = new float[_channels][];
        for (var c = 0; c < _channels; c++) _delay[c] = new float[(int)(_rate * 2.2)];
    }

    /// <summary>Settings that leave the sound as it is.</summary>
    public static bool IsNeutral(FlowFX fx) =>
        fx.HighPass < 20 && (fx.LowPass < 20 || fx.LowPass > 19000) && !(fx.EchoSend > 0 || fx.EchoFeedback > 0.01f) && fx.Dry >= 0.999f && FlowShaper.IsFlat(fx);

    /// <summary>The filters, the echo and the dry part (Flow Classic's) leave the sound as it is.</summary>
    private static bool IsPlain(FlowFX fx) =>
        fx.HighPass < 20 && (fx.LowPass < 20 || fx.LowPass > 19000) && !(fx.EchoSend > 0 || fx.EchoFeedback > 0.01f) && fx.Dry >= 0.999f;

    // Filters and echo come in and go out over 15 ms (the filtered sound against the song as it is), and the echo's send
    // and the dry part move over 8 ms: a filter switched on or off in one step clicks, even at 20 Hz.
    private const double SwitchTime = 0.015, SlewTime = 0.008;
    private float _on, _send, _dry = 1, _hpOn, _lpOn;
    private bool _echoed;
    private FlowFX _held = FlowFX.Neutral;

    /// <summary>Runs the effects on <paramref name="samples"/> in place. Returns false when it left them untouched.</summary>
    public bool Process(Span<float> samples, FlowFX fx)
    {
        // Flow Experimental's bands, width and room first; flat (Flow Classic), nothing happens here.
        var shaped = _shaper.Process(samples, fx);
        return Filter(samples, fx) || shaped;
    }

    private bool Filter(Span<float> samples, FlowFX fx)
    {
        var neutral = IsPlain(fx);
        if (neutral && _on <= 0)
        {
            // Untouched; the filters' memory is cleared so the next sweep starts clean.
            if (_tunedHp != 0 || _tunedLp != 0)
            {
                Array.Fill(_hp, Biquad.Identity);
                Array.Fill(_lp, Biquad.Identity);
                (_tunedHp, _tunedLp) = (0, 0);
            }
            if (_echoed)
            {
                foreach (var line in _delay) Array.Clear(line);
                _echoed = false;
            }
            (_send, _dry, _hpOn, _lpOn) = (0, 1, 0, 0);
            return false;
        }
        // Going out: the last settings ring on under the song until it is back as it is.
        var shaping = neutral ? _held : fx;
        if (!neutral) _held = fx;
        // Each filter comes in and goes out by itself too (one may go on while the other is on already); going out at
        // the corner it had.
        bool hpTo = shaping.HighPass >= 20, lpTo = shaping.LowPass >= 20 && shaping.LowPass <= 19000;
        if (hpTo && Math.Abs(shaping.HighPass - _tunedHp) > 0.5f)
        {
            for (var i = 0; i < _hp.Length; i++) _hp[i].Retune(PassKind.HighPass, shaping.HighPass, _rate);
            _tunedHp = shaping.HighPass;
        }
        if (lpTo && Math.Abs(shaping.LowPass - _tunedLp) > 0.5f)
        {
            for (var i = 0; i < _lp.Length; i++) _lp[i].Retune(PassKind.LowPass, shaping.LowPass, _rate);
            _tunedLp = shaping.LowPass;
        }
        var useHP = hpTo || _hpOn > 0;
        var useLP = lpTo || _lpOn > 0;
        // Once on, the echo line is heard until the song is back as it is: what is in it rings out.
        _echoed |= shaping.EchoSend > 0 || shaping.EchoFeedback > 0.01f || _send > 0;
        var echoOn = _echoed;
        var lineLength = _delay[0].Length;
        var delayFrames = Math.Max(1, Math.Min(lineLength - 1, (int)(shaping.EchoDelay * _rate)));
        var feedback = Math.Min(0.85f, shaping.EchoFeedback);
        float onTo = neutral ? 0 : 1, sendTo = neutral ? 0 : fx.EchoSend, dryTo = neutral ? 1 : fx.Dry;
        float onStep = (float)(1 / (SwitchTime * _rate)), slew = (float)(1 / (SlewTime * _rate));
        var channels = _channels;
        var frames = samples.Length / channels;
        var w = _writeIndex;
        for (var f = 0; f < frames; f++)
        {
            _on = Toward(_on, onTo, onStep);
            _send = Toward(_send, sendTo, slew);
            _dry = Toward(_dry, dryTo, slew);
            _hpOn = Toward(_hpOn, hpTo ? 1 : 0, onStep);
            _lpOn = Toward(_lpOn, lpTo ? 1 : 0, onStep);
            for (var c = 0; c < channels; c++)
            {
                ref var sample = ref samples[f * channels + c];
                double y = sample;
                if (useHP)
                {
                    var hp = _hp[c * 2 + 1].Run(_hp[c * 2].Run(y));
                    y = _hpOn >= 1 ? hp : y + (hp - y) * _hpOn;
                }
                if (useLP)
                {
                    var lp = _lp[c * 2 + 1].Run(_lp[c * 2].Run(y));
                    y = _lpOn >= 1 ? lp : y + (lp - y) * _lpOn;
                }
                var wet = (float)y;
                var output = wet * _dry;
                if (echoOn)
                {
                    var line = _delay[c];
                    var r = (w - delayFrames + lineLength) % lineLength;
                    var echo = line[r];
                    line[w] = wet * _send + echo * feedback;
                    output += echo;
                }
                sample = _on >= 1 ? output : output * _on + sample * (1 - _on);
            }
            w = (w + 1) % lineLength;
        }
        _writeIndex = w;
        for (var i = 0; i < _hp.Length; i++)
        {
            _hp[i].Flush();
            _lp[i].Flush();
        }
        // A filter gone out starts clean when it comes again.
        if (!hpTo && _hpOn <= 0 && _tunedHp != 0)
        {
            for (var i = 0; i < _hp.Length; i++) _hp[i] = Biquad.Identity;
            _tunedHp = 0;
        }
        if (!lpTo && _lpOn <= 0 && _tunedLp != 0)
        {
            for (var i = 0; i < _lp.Length; i++) _lp[i] = Biquad.Identity;
            _tunedLp = 0;
        }
        return true;
    }

    /// <summary>Its filters or echo are still on, or going out, or the song is still turned up by a listener (going back
    /// to its own level): a neutral block still has to run through it.</summary>
    public bool IsSwitching => _on > 0 || _lift != 1 || _shaper.IsRinging;

    /// <summary>Tells the transition's listener (<see cref="FlowListener"/>) this song's sound at <paramref name="at"/>
    /// (seconds of it, the block's start), after its effects; the next song (<paramref name="incoming"/>) is turned up by
    /// what it says, in steps of 5 ms. Without a listener a song still turned up goes back to its own level as the
    /// listener lets it go (3 dB a second). Returns false when the sound was left as it was.</summary>
    public bool Listen(Span<float> samples, double at, FlowListener? listener, bool incoming)
    {
        if (listener is null && _lift == 1) return false;
        var part = Math.Max(1, (int)(_rate * 0.005));
        var frames = samples.Length / _channels;
        var changed = false;
        for (var from = 0; from < frames; from += part)
        {
            var count = Math.Min(part, frames - from);
            var place = at + (from + count / 2) / _rate;
            var piece = samples.Slice(from * _channels, count * _channels);
            if (!incoming && listener is not null)
            {
                listener.HeardA(place, piece, _channels, _rate);
                continue;
            }
            listener?.HeardB(place, piece, _channels, _rate);
            var lift = listener?.LiftB(place) ?? Math.Max(1, _lift * LiftRelease);
            if (_lift == 1 && lift == 1) continue;
            var by = (lift - _lift) / count;
            for (var f = 0; f < count; f++)
            {
                var gain = _lift + by * (f + 1);
                for (var c = 0; c < _channels; c++) piece[f * _channels + c] *= gain;
            }
            _lift = lift;
            changed = true;
        }
        return changed;
    }

    /// <summary>The same once the transition's mix is gone: a song still turned up goes back as its listener says for as long
    /// as that <see cref="FlowListener.Carries"/>, else by itself. One at its own level is left alone: played there once more,
    /// alone, it would be turned up for the hole of back then.</summary>
    public bool ListenOn(Span<float> samples, double at, FlowHearing? hearing) => _lift != 1 && Listen(samples, at, hearing?.After(at), true);

    /// <summary>One sample's step from <paramref name="value"/> to <paramref name="target"/>.</summary>
    private static float Toward(float value, float target, float step) =>
        value < target ? Math.Min(target, value + step) : value > target ? Math.Max(target, value - step) : value;

    private float _gain = 1;

    /// <summary>The effects and the volume by the place in the song, set anew every 5 ms: a block that begins at
    /// <paramref name="at"/> (seconds) is <paramref name="mix"/>ed from there.</summary>
    /// <param name="listener">Listens to both songs of the transition (<see cref="FlowListener"/>): this one's sound is
    /// told to it, and the next song (<paramref name="incoming"/>) is turned up by what it says.</param>
    public void Process(Span<float> samples, double at, Func<double, FlowFX> mix, FlowListener? listener = null, bool incoming = false)
    {
        var part = Math.Max(1, (int)(_rate * 0.005));
        var frames = samples.Length / _channels;
        for (var from = 0; from < frames; from += part)
        {
            var count = Math.Min(part, frames - from);
            var place = at + (from + count / 2) / _rate;
            var fx = mix(place);
            var piece = samples.Slice(from * _channels, count * _channels);
            Process(piece, fx);
            if (_gain != 1 || fx.Gain != 1)
            {
                // From one volume to the next within the 5 ms: no step, no click.
                var step = (fx.Gain - _gain) / count;
                for (var f = 0; f < count; f++)
                {
                    var gain = _gain + step * (f + 1);
                    for (var c = 0; c < _channels; c++) piece[f * _channels + c] *= gain;
                }
                _gain = fx.Gain;
            }
            Listen(piece, at + (double)from / _rate, listener, incoming);
        }
    }

    private float _lift = 1;
    private static readonly float LiftRelease = (float)Math.Pow(10, -0.015 / 20);

    /// <summary>The volume goes back to full (no mix any more).</summary>
    public void FullVolume() => _gain = 1;

    /// <summary>After a seek there is no sound before to move from: the first block begins with these settings, not with
    /// 5 ms of the song as it is.</summary>
    public void StartAt(FlowFX fx)
    {
        _gain = fx.Gain;
        _shaper.StartAt(fx);
    }

    /// <summary>A seek: the filters' memory and the echo are forgotten.</summary>
    public void Reset()
    {
        (_on, _send, _dry, _hpOn, _lpOn) = (0, 0, 1, 0, 0);
        _lift = 1;
        _shaper.Reset();
        for (var i = 0; i < _hp.Length; i++)
        {
            (_hp[i].Z1, _hp[i].Z2) = (0, 0);
            (_lp[i].Z1, _lp[i].Z2) = (0, 0);
        }
        foreach (var line in _delay) Array.Clear(line);
    }
}

[JsonSourceGenerationOptions]
[JsonSerializable(typeof(Dictionary<string, FlowInfo>))]
[JsonSerializable(typeof(TransitionChoice))]
[JsonSerializable(typeof(Dictionary<string, TransitionChoice>))]
[JsonSerializable(typeof(FlowSettings))]
[JsonSerializable(typeof(FlowStretches))]
public sealed partial class FlowJsonContext : JsonSerializerContext
{
    private static FlowJsonContext? _relaxed;

    /// <summary>Writes text as Swift's JSONEncoder does (no escaping of "&gt;" and non-ASCII), for anything compared
    /// or synced with the iPhone.</summary>
    public static FlowJsonContext Relaxed => _relaxed ??= new FlowJsonContext(new System.Text.Json.JsonSerializerOptions(Default.Options)
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });
}
