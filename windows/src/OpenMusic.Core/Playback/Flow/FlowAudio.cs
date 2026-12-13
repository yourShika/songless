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
    public sealed record Whole(float[] Samples) : FlowAudio;

    public sealed record Pieces(float[] Intro, float[]? Tail, double? TailStart, double? Length) : FlowAudio;
}

/// <summary>Decodes a song for Flow (the app's: Media Foundation). Null when it can't be measured.</summary>
public interface IFlowDecoder
{
    Task<FlowAudio?> DecodeAsync(Track track, CancellationToken ct);
}

/// <summary>
/// Measures the beat at a song's start and end for Flow. A downloaded song (a file) is decoded whole; a stream from two
/// pieces (its first 45 s and last 60 s). Kept by song in flow-beats.json (the iPhone's shape), so a song is measured
/// once. Thread-safe; measuring runs on the thread pool.
/// </summary>
public sealed class FlowAnalyzer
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

    /// <summary>By the track that plays (a stand-in from another service has its own timing).</summary>
    public static string Key(Track track) => track.Id;

    /// <summary>Raised (on the thread pool) when a song was measured.</summary>
    public event Action<string, FlowInfo>? Measured;

    /// <summary>Songs that couldn't be measured: rested for <see cref="FailedFor"/>, or (<c>Pause</c>: YouTube's bot
    /// check) until its pause is over.</summary>
    private readonly Dictionary<string, (DateTimeOffset At, bool Pause)> _failed = new(StringComparer.Ordinal);
    private static readonly TimeSpan FailedFor = TimeSpan.FromMinutes(30);

    /// <summary>Another device's beats for a song that wasn't measured here, good enough to mix on / to show the tempo
    /// (<see cref="Library.MeasurementSharing"/>).</summary>
    public Func<Track, FlowInfo?>? Others { get; set; }
    public Func<Track, FlowInfo?>? OthersToShow { get; set; }
    public Func<string, FlowInfo?>? OthersByAudio { get; set; }
    /// <summary>A song was measured here (on the thread pool).</summary>
    public Action<Track, FlowInfo>? OnMeasured { get; set; }

    public FlowInfo? Cached(Track track) => Own(Key(track)) ?? Others?.Invoke(track);

    /// <summary>What is known of the song's tempo, for a list.</summary>
    public FlowInfo? Shown(Track track) => Cached(track) ?? OthersToShow?.Invoke(track);

    /// <summary>What was measured on this PC itself, by <see cref="Key"/>.</summary>
    public FlowInfo? Own(string key)
    {
        lock (_lock) return _results.GetValueOrDefault(key);
    }

    /// <summary>What is known by the id of the audio, also from another device, for lists.</summary>
    public FlowInfo? Shown(string audioId) => Own(audioId) ?? OthersByAudio?.Invoke(audioId);

    public bool IsMeasuring(Track track)
    {
        lock (_lock) return _running.ContainsKey(Key(track));
    }

    /// <summary>The song couldn't be measured a little while ago (it isn't tried again for half an hour): Flow plans
    /// without its beat instead of waiting for one.</summary>
    public bool HasFailed(Track track)
    {
        lock (_lock) return _failed.TryGetValue(Key(track), out var failed) && (failed.Pause ? YouTubeBotCheck.IsPaused : DateTimeOffset.UtcNow - failed.At < FailedFor);
    }

    /// <summary>The song's beats: cached, or measured now (one measurement per song at a time).</summary>
    public Task<FlowInfo?> InfoAsync(Track track)
    {
        var key = Key(track);
        // Not under the lock: the shared measurements have their own, and ask this one's.
        if (Own(key) is null && Others?.Invoke(track) is { } other) return Task.FromResult<FlowInfo?>(other);
        lock (_lock)
        {
            if (_results.TryGetValue(key, out var hit)) return Task.FromResult<FlowInfo?>(hit);
            if (_running.TryGetValue(key, out var existing)) return existing;
            if (_decoder is null) return Task.FromResult<FlowInfo?>(null);
            // A song that couldn't be measured isn't fetched again for a while (playlist pages ask every time they open).
            if (_failed.TryGetValue(key, out var failed) && (failed.Pause ? YouTubeBotCheck.IsPaused : DateTimeOffset.UtcNow - failed.At < FailedFor))
                return Task.FromResult<FlowInfo?>(null);
            var task = Task.Run(() => MeasureAsync(track));
            _running[key] = task;
            return task;
        }
    }

    private async Task<FlowInfo?> MeasureAsync(Track track)
    {
        var key = Key(track);
        FlowInfo? info = null;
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
            info = audio switch
            {
                FlowAudio.Whole w => MeasureWhole(w.Samples),
                FlowAudio.Pieces p => MeasurePieces(p.Intro, p.Tail, p.TailStart, p.Length ?? track.Duration),
                _ => null,
            };
            if (info is not null)
                _log?.Invoke(FormattableString.Invariant($"flow: {track.Title}: start {Describe(info.Intro)}, end {Describe(info.Tail)}, lead {info.Lead:F2} s, measured in {started.ElapsedMilliseconds} ms"));
        }
        catch (Exception e)
        {
            paused = YouTubeBotCheck.IsPauseFailure(e);
            _log?.Invoke($"flow: couldn't measure {track.Title}: {e.GetType().Name}: {(paused ? "YouTube's bot check, measured once it's over" : e.Message)}");
        }
        lock (_lock)
        {
            _running.Remove(key);
            if (info is not null) { _results[key] = info; _failed.Remove(key); }
            else
            {
                if (_failed.Count > 500) _failed.Clear();
                _failed[key] = (DateTimeOffset.UtcNow, paused);
            }
            if (_results.Count > 3000) _results.Clear();
        }
        if (info is not null)
        {
            ScheduleSave();
            OnMeasured?.Invoke(track, info);
            Measured?.Invoke(key, info);
        }
        return info;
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
            var waves = await Task.Run(() => FlowWaveforms.From(audio), ct).ConfigureAwait(false);
            if (waves is null) return null;
            lock (_lock)
            {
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
        var intro = BeatAnalyzer.Analyze(samples.AsSpan(0, introCount), Rate);
        var tailStart = length - tailCount / Rate;
        var tail = BeatAnalyzer.Analyze(samples.AsSpan(samples.Length - tailCount), Rate, tailStart);
        return new FlowInfo { Intro = intro, Tail = tail, Lead = Lead(samples), Length = length };
    }

    /// <summary>A stream's two pieces. Without a tail piece a short song's intro is all of it.</summary>
    public static FlowInfo MeasurePieces(float[] intro, float[]? tail, double? tailStart, double? length)
    {
        var introGrid = BeatAnalyzer.Analyze(intro, Rate);
        BeatGrid? tailGrid = null;
        if (tail is not null && tailStart is { } start) tailGrid = BeatAnalyzer.Analyze(tail, Rate, start);
        else if ((length ?? 0) <= IntroPiece + 1) tailGrid = introGrid;
        return new FlowInfo { Intro = introGrid, Tail = tailGrid, Lead = Lead(intro), Length = length };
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
/// song's sound.
/// </summary>
public sealed class FlowFXControl
{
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

    public FlowProcessor(double sampleRate, int channels)
    {
        _rate = sampleRate > 0 ? sampleRate : 44100;
        _channels = Math.Max(1, channels);
        _hp = new Biquad[_channels * 2];
        _lp = new Biquad[_channels * 2];
        Array.Fill(_hp, Biquad.Identity);
        Array.Fill(_lp, Biquad.Identity);
        _delay = new float[_channels][];
        for (var c = 0; c < _channels; c++) _delay[c] = new float[(int)(_rate * 2.2)];
    }

    /// <summary>Settings that leave the sound as it is.</summary>
    public static bool IsNeutral(FlowFX fx) =>
        fx.HighPass < 20 && (fx.LowPass < 20 || fx.LowPass > 19000) && !(fx.EchoSend > 0 || fx.EchoFeedback > 0.01f) && fx.Dry >= 0.999f;

    /// <summary>Runs the effects on <paramref name="samples"/> in place. Returns false when it left them untouched.</summary>
    public bool Process(Span<float> samples, FlowFX fx)
    {
        var echoOn = fx.EchoSend > 0 || fx.EchoFeedback > 0.01f;
        if (IsNeutral(fx))
        {
            // Untouched; the filters' memory is cleared so the next sweep starts clean.
            if (_tunedHp != 0 || _tunedLp != 0)
            {
                Array.Fill(_hp, Biquad.Identity);
                Array.Fill(_lp, Biquad.Identity);
                (_tunedHp, _tunedLp) = (0, 0);
            }
            return false;
        }
        if (Math.Abs(fx.HighPass - _tunedHp) > 0.5f)
        {
            for (var i = 0; i < _hp.Length; i++) _hp[i].Retune(PassKind.HighPass, Math.Max(20, fx.HighPass), _rate);
            _tunedHp = fx.HighPass;
        }
        if (Math.Abs(fx.LowPass - _tunedLp) > 0.5f)
        {
            for (var i = 0; i < _lp.Length; i++) _lp[i].Retune(PassKind.LowPass, fx.LowPass > 0 ? fx.LowPass : 20000, _rate);
            _tunedLp = fx.LowPass;
        }
        var useHP = fx.HighPass >= 20;
        var useLP = fx.LowPass >= 20 && fx.LowPass <= 19000;
        var lineLength = _delay[0].Length;
        var delayFrames = Math.Max(1, Math.Min(lineLength - 1, (int)(fx.EchoDelay * _rate)));
        float send = fx.EchoSend, feedback = Math.Min(0.85f, fx.EchoFeedback), dry = fx.Dry;
        var channels = _channels;
        var frames = samples.Length / channels;
        var w = _writeIndex;
        for (var f = 0; f < frames; f++)
        {
            for (var c = 0; c < channels; c++)
            {
                ref var sample = ref samples[f * channels + c];
                double y = sample;
                if (useHP) y = _hp[c * 2 + 1].Run(_hp[c * 2].Run(y));
                if (useLP) y = _lp[c * 2 + 1].Run(_lp[c * 2].Run(y));
                var wet = (float)y;
                var output = wet * dry;
                if (echoOn)
                {
                    var line = _delay[c];
                    var r = (w - delayFrames + lineLength) % lineLength;
                    var echo = line[r];
                    line[w] = wet * send + echo * feedback;
                    output += echo;
                }
                sample = output;
            }
            w = (w + 1) % lineLength;
        }
        _writeIndex = w;
        for (var i = 0; i < _hp.Length; i++)
        {
            _hp[i].Flush();
            _lp[i].Flush();
        }
        return true;
    }

    /// <summary>A seek: the filters' memory and the echo are forgotten.</summary>
    public void Reset()
    {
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
