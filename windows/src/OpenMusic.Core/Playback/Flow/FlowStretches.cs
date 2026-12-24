using System.Text.Json;
using System.Text.Json.Serialization;
using OpenMusic.Core.Library;

namespace OpenMusic.Core;

// Port of Sources/OpenMusicCore/Playback/Flow/FlowStretches.swift: what is measured in the middle of a song, for a place
// someone chose there, and the waveform of the whole song.

/// <summary>What is known of a song around a place chosen in it (<see cref="FlowAnalyzer.At"/>).</summary>
/// <param name="Info">The song with the beat there (<see cref="FlowInfo.Place"/>), as far as it is known.</param>
/// <param name="Stretch">Where the piece measured for it begins (s). Null: none is needed.</param>
/// <param name="IsReady">The beat is known, or can't be had now: the transition goes by time then. False: measure
/// <paramref name="Stretch"/> (<see cref="FlowAnalyzer.StretchAsync"/>).</param>
/// <param name="IsOld">An older analyzer measured the piece (<see cref="BeatAnalyzer.Version"/>): it counts, and is worth measuring
/// again while the song's audio is open.</param>
public readonly record struct FlowPlace(FlowInfo Info, double? Stretch, bool IsReady, bool IsOld = false)
{
    /// <summary>Nothing better can be had now. Only then is a song put on the beat there: on an old one it could come half a beat
    /// beside the other song.</summary>
    public bool IsSettled => IsReady && !IsOld;
}

/// <summary>One measured piece in flow-places.json.</summary>
/// <param name="Grid">Null: measured, and no beat in it.</param>
/// <param name="Analyzer"><see cref="FlowInfo.Analyzer"/>.</param>
public sealed record FlowStretch([property: JsonPropertyName("audio")] string Audio, [property: JsonPropertyName("start")] double Start,
    [property: JsonPropertyName("grid")] BeatGrid? Grid,
    [property: JsonPropertyName("analyzer")] [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Analyzer = null);

/// <summary>flow-places.json: the pieces measured around chosen places, the one used longest ago first.</summary>
public sealed class FlowStretches
{
    /// <summary><see cref="Measured.BeatsVersion"/>: what another one measured isn't used.</summary>
    [JsonPropertyName("version")] public int Version { get; set; }
    [JsonPropertyName("places")] public List<FlowStretch> Places { get; set; } = [];
}

/// <summary>A song's waveform as far as it is known, in pieces that may lie apart or overlap, kept as measured: how loud it is
/// drawn depends on all of them.</summary>
public sealed class SongWaveform
{
    public static readonly SongWaveform Empty = new([]);

    private readonly FlowWaveform[] _pieces;

    private SongWaveform(FlowWaveform[] pieces)
    {
        _pieces = pieces;
        Loudest = pieces.Length == 0 ? 0 : pieces.Max(p => p.Full.Max());
    }

    /// <summary>By where they begin.</summary>
    public IReadOnlyList<FlowWaveform> Pieces => _pieces;

    /// <summary>The loudest there is: 1 when drawn.</summary>
    public float Loudest { get; }

    /// <summary>With one more piece (<see cref="FlowWaveform.Make"/>, not scaled). One that only repeats what is there as finely
    /// changes nothing.</summary>
    public SongWaveform With(FlowWaveform? piece)
    {
        if (piece is null || _pieces.Any(p => p.Bin <= piece.Bin && p.Start <= piece.Start + 0.05 && p.End >= piece.End - 0.05)) return this;
        return new SongWaveform([.. _pieces.Where(p => p.Bin < piece.Bin || p.Start < piece.Start - 0.05 || p.End > piece.End + 0.05).Append(piece).OrderBy(p => p.Start)]);
    }

    /// <summary>Everything between two times is known.</summary>
    public bool Covers(double from, double to)
    {
        foreach (var piece in _pieces)
            if (piece.Start <= from + 0.05) from = Math.Max(from, piece.End);
        return from >= to - 0.05;
    }

    /// <summary>The loudest value of one band between two times, 0…1. Null: nothing is known there.</summary>
    public float? Peak(Func<FlowWaveform, float[]> band, double from, double to)
    {
        // Where a finer piece has all of it, a coarse one over it would only fill up the gaps between the beats.
        var finest = double.PositiveInfinity;
        foreach (var piece in _pieces)
            if (piece.Start <= from && piece.End >= to) finest = Math.Min(finest, piece.Bin);
        float? peak = null;
        foreach (var piece in _pieces)
            if (piece.End > from && piece.Start < to && piece.Bin <= finest) peak = Math.Max(peak ?? 0, piece.Peak(band(piece), from, to));
        return peak is { } loud ? Loudest > 0 ? Math.Min(1, loud / Loudest) : 0 : null;
    }

    /// <summary>How long a piece of it is that is read at once (s).</summary>
    public const double Piece = 60;
    /// <summary>A song longer than this (s) is drawn from coarser bins, but for the pieces that were measured.</summary>
    private const double LongSong = 1200;

    public static double BinOf(double length) => length > LongSong ? 0.2 : 0.02;

    /// <summary>Where the next piece to read begins: the one nearest to a place of those not known yet. Null: all is known.</summary>
    public double? Next(double near, double length)
    {
        double? next = null;
        for (var start = 0.0; start < length - 0.5; start += Piece)
        {
            if (Covers(start, Math.Min(start + Piece, length - 0.5))) continue;
            if (next is not { } so || Away(start) < Away(so)) next = start;
        }
        return next;

        double Away(double start) => Math.Max(0, Math.Max(start - near, near - start - Piece));
    }
}

public sealed partial class FlowAnalyzer
{
    /// <summary>The most pieces kept (about 3 KB each; the file is written whole).</summary>
    public const int MostStretches = 400;

    private sealed class Kept
    {
        public BeatGrid? Grid;
        public int? Analyzer;
        public long Used;

        /// <summary>As <see cref="FlowInfo.IsCurrent"/>.</summary>
        public bool IsCurrent => Analyzer >= BeatAnalyzer.Version || Grid?.IsTrusted != true;
    }

    private sealed class Measuring
    {
        public readonly CancellationTokenSource Cancel = new();
        public Task<BeatGrid?> Task = null!;
        public int Waiting;
    }

    private Dictionary<(string Audio, double Start), Kept>? _stretches;
    private readonly Dictionary<(string Audio, double Start), Measuring> _measuring = [];
    private readonly Dictionary<(string Audio, double Start), (DateTimeOffset At, bool Pause, Uri Link)> _failedStretches = [];
    private readonly List<(string Audio, SongWaveform Wave)> _songWaves = [];
    private long _used;
    private bool _stretchSaveScheduled;

    private string? StretchFile => _file is null ? null : Path.Combine(Path.GetDirectoryName(Path.GetFullPath(_file))!, "flow-places.json");

    /// <summary>A piece in the middle of a song was measured, or couldn't be (on the thread pool): what is planned there can be
    /// planned anew.</summary>
    public event Action<string>? StretchDone;

    /// <summary>What is known around a place chosen in a song. Nothing is measured by asking.</summary>
    /// <param name="info">The song as measured, before <see cref="FlowTempo.StartingAt"/> and
    /// <see cref="FlowTempo.EndingAt"/> (which leave the beat at the place alone).</param>
    /// <param name="audioId">The audio that plays for it.</param>
    /// <param name="place">The place (s) if one holds.</param>
    /// <param name="leaving">The song is left there; else the transition comes into it.</param>
    /// <param name="stream">The link there is for it: another one than the one a piece couldn't be had from is tried again.</param>
    public FlowPlace At(FlowInfo info, string audioId, double? place, bool leaving, double? length, PlayableStream? stream = null)
    {
        if (place is not { } at) return new(info, null, true);
        if (TransitionPlaces.KnownAt(info, at, leaving) is { } grid) return new(info with { Place = grid }, null, true);
        var start = TransitionPlaces.StretchAt(at, length ?? info.Length);
        lock (_lock)
        {
            if (Stretches.TryGetValue((audioId, start), out var kept))
            {
                kept.Used = ++_used;
                return new(info with { Place = kept.Grid }, start, true, !kept.IsCurrent && !HasFailedLocked((audioId, start), stream));
            }
            return new(info, start, HasFailedLocked((audioId, start), stream));
        }
    }

    public bool IsMeasuringStretch(string audioId, double start)
    {
        lock (_lock) return _measuring.ContainsKey((audioId, start));
    }

    /// <summary>With the lock.</summary>
    private Dictionary<(string Audio, double Start), Kept> Stretches
    {
        get
        {
            if (_stretches is not null) return _stretches;
            _stretches = [];
            try
            {
                if (StretchFile is { } file && File.Exists(file) && JsonSerializer.Deserialize(File.ReadAllText(file), FlowJsonContext.Default.FlowStretches) is { Version: Library.Measured.BeatsVersion, Places: { } places })
                    foreach (var place in places)
                        if (place is { Audio: not null } && place.Grid is null or { Energy: not null, Bpm: > 0 }) _stretches[(place.Audio, place.Start)] = new Kept { Grid = place.Grid, Analyzer = place.Analyzer, Used = ++_used };
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
            {
                _log?.Invoke($"flow: couldn't read flow-places.json ({e.GetType().Name})");
            }
            return _stretches;
        }
    }

    private bool HasFailedLocked((string, double) key, PlayableStream? stream) =>
        _failedStretches.TryGetValue(key, out var failed)
        && (failed.Pause ? YouTubeBotCheck.IsPaused : DateTimeOffset.UtcNow - failed.At < FailedFor && (stream is null || stream.Url == failed.Link));

    private void FailLocked((string, double) key, bool pause, Uri link)
    {
        if (_failedStretches.Count > 500) _failedStretches.Clear();
        _failedStretches[key] = (DateTimeOffset.UtcNow, pause, link);
    }

    /// <summary>Measures the piece of a song that begins at <paramref name="start"/> (<see cref="FlowPlace.Stretch"/>), from the
    /// file or the link there is already: nothing is looked up for it. One measurement for all who ask; it stops when the last
    /// one doesn't wait any more. Null: no beat there, or it can't be had (<see cref="At"/> tells the two apart).</summary>
    public async Task<BeatGrid?> StretchAsync(string audioId, PlayableStream stream, double start, CancellationToken ct = default)
    {
        var key = (audioId, start);
        Measuring? running;
        lock (_lock)
        {
            // One an older analyzer measured is kept until the new one is there.
            if (Stretches.TryGetValue(key, out var kept) && kept.IsCurrent) return kept.Grid;
            if (_decoder is null || HasFailedLocked(key, stream)) return kept?.Grid;
            if (!_measuring.TryGetValue(key, out running))
            {
                // A link about to run out isn't begun with; the player or the preview has a new one soon enough.
                if (stream.ExpiresAt - DateTimeOffset.UtcNow < TimeSpan.FromMinutes(1))
                {
                    FailLocked(key, false, stream.Url);
                    return kept?.Grid;
                }
                running = new Measuring();
                var own = running;
                own.Task = Task.Run(() => MeasureStretchAsync(key, stream, own));
                _measuring[key] = own;
            }
            running.Waiting++;
        }
        try
        {
            return await running.Task.WaitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            lock (_lock)
                if (--running.Waiting == 0 && !running.Task.IsCompleted)
                {
                    if (_measuring.GetValueOrDefault(key) == running) _measuring.Remove(key);
                    running.Cancel.Cancel();
                }
        }
    }

    private async Task<BeatGrid?> MeasureStretchAsync((string Audio, double Start) key, PlayableStream stream, Measuring running)
    {
        BeatGrid? grid = null;
        FlowWaveform? wave = null;
        bool done = false, paused = false;
        try
        {
            float[]? samples;
            using (YouTubeBotCheck.Background())
                samples = await _decoder!.DecodeAsync(stream, key.Start, key.Start + TransitionPlaces.Stretch, running.Cancel.Token).ConfigureAwait(false);
            running.Cancel.Token.ThrowIfCancellationRequested();
            if (samples is not null)
            {
                var piece = samples.AsSpan(0, Math.Min(samples.Length, (int)(TransitionPlaces.Stretch * Rate)));
                grid = BeatAnalyzer.Analyze(piece, Rate, key.Start);
                wave = FlowWaveform.Make(piece, Rate, key.Start, scaled: false);
                done = true;
            }
            _log?.Invoke(FormattableString.Invariant($"flow: measured at {key.Start:F0} s: {(done ? Describe(grid) : "not to be had")}"));
        }
        catch (OperationCanceledException) when (running.Cancel.IsCancellationRequested)
        {
            // Nobody waits for it any more: no failure.
            return null;
        }
        catch (Exception e)
        {
            paused = YouTubeBotCheck.IsPauseFailure(e);
            _log?.Invoke($"flow: couldn't measure a place: {e.GetType().Name}: {(paused ? "YouTube's bot check, measured once it's over" : e.Message)}");
        }
        lock (_lock)
        {
            if (_measuring.GetValueOrDefault(key) == running) _measuring.Remove(key);
            if (done)
            {
                _failedStretches.Remove(key);
                Stretches[key] = new Kept { Grid = grid, Analyzer = BeatAnalyzer.Version, Used = ++_used };
                if (Stretches.Count > MostStretches) Stretches.Remove(Stretches.MinBy(s => s.Value.Used).Key);
                AddLocked(key.Audio, wave);
            }
            else
            {
                FailLocked(key, paused, stream.Url);
                grid = Stretches.GetValueOrDefault(key)?.Grid;
            }
        }
        if (done) SaveStretches();
        StretchDone?.Invoke(key.Audio);
        return grid;
    }

    private void SaveStretches()
    {
        if (StretchFile is not { } file) return;
        lock (_lock)
        {
            if (_stretchSaveScheduled) return;
            _stretchSaveScheduled = true;
        }
        _ = Task.Run(async () =>
        {
            await Task.Delay(SaveDelay).ConfigureAwait(false);
            string json;
            lock (_lock)
            {
                _stretchSaveScheduled = false;
                json = JsonSerializer.Serialize(new FlowStretches
                {
                    Version = Library.Measured.BeatsVersion, Places = [.. Stretches.OrderBy(s => s.Value.Used).Select(s => new FlowStretch(s.Key.Audio, s.Key.Start, s.Value.Grid, s.Value.Analyzer))],
                }, FlowJsonContext.Default.FlowStretches);
            }
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                await File.WriteAllTextAsync(file + ".tmp", json).ConfigureAwait(false);
                File.Move(file + ".tmp", file, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _log?.Invoke($"flow: couldn't save flow-places.json ({e.GetType().Name})");
            }
        });
    }

    // MARK: The whole song's waveform

    /// <summary>The song's waveform as far as it is known.</summary>
    public SongWaveform WaveOf(string audioId)
    {
        lock (_lock)
            foreach (var (audio, wave) in _songWaves)
                if (audio == audioId) return wave;
        return SongWaveform.Empty;
    }

    /// <summary>With the lock. The last 12 songs are kept, as for <see cref="WaveformsAsync"/>.</summary>
    private SongWaveform AddLocked(string audioId, params FlowWaveform?[] pieces)
    {
        var at = _songWaves.FindIndex(w => w.Audio == audioId);
        var wave = at < 0 ? SongWaveform.Empty : _songWaves[at].Wave;
        if (at >= 0) _songWaves.RemoveAt(at);
        foreach (var piece in pieces) wave = wave.With(piece);
        _songWaves.Add((audioId, wave));
        if (_songWaves.Count > 12) _songWaves.RemoveAt(0);
        return wave;
    }

    /// <summary>For the editor, once the places are measured: one more piece of the song's waveform, the one nearest to
    /// <paramref name="near"/>. Only from a file: a streamed song isn't fetched whole for a picture. Null: nothing is missing,
    /// or no more can be had.</summary>
    public async Task<SongWaveform?> NextWaveAsync(string audioId, PlayableStream stream, double length, double near, CancellationToken ct = default)
    {
        if (_decoder is null || !stream.Url.IsFile || WaveOf(audioId).Next(near, length) is not { } start) return null;
        try
        {
            var piece = await Task.Run(async () =>
                await _decoder.DecodeAsync(stream, start, Math.Min(start + SongWaveform.Piece, length), ct).ConfigureAwait(false) is { } samples
                    ? FlowWaveform.Make(samples, Rate, start, SongWaveform.BinOf(length), scaled: false) : null, ct).ConfigureAwait(false);
            if (piece is null) return null;
            lock (_lock)
            {
                var before = _songWaves.FirstOrDefault(w => w.Audio == audioId).Wave;
                var after = AddLocked(audioId, piece);
                // Shorter than it says it is: asked again, the same piece would be read for ever.
                return ReferenceEquals(before, after) || after.Next(near, length) == start ? null : after;
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log?.Invoke($"flow: waveform failed: {e.GetType().Name}: {e.Message}");
            return null;
        }
    }
}
