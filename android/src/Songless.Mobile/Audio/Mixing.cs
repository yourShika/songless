using OpenMusic.Core;

namespace Songless.Mobile.Audio;

/// <summary>What the phone's player can do beyond playing: transitions between songs, a song's own tempo, start and end,
/// Skip Silence, and playing in time with other devices.</summary>
public interface IMixingEngine : IConfigurableAudioEngine, ISongAdjustingEngine, ITimedPlaybackEngine
{
    CrossfadeStyle Style { get; set; }
    /// <summary>Measures songs for Flow and for Skip Silence.</summary>
    FlowAnalyzer? Beats { get; set; }
    /// <summary>The song's sung lines when its lyrics were loaded already.</summary>
    Func<Track, IReadOnlyList<SungLine>?>? Sung { get; set; }
    SilenceMeter? Silence { get; set; }
    /// <summary>The id of the audio that plays for a song (<see cref="FlowAnalyzer.Key"/>), by the stream that is open.</summary>
    string AudioOf(Track track);
    /// <summary>The link a player (or the editor's preview) has open for the song with this id; null: none has.</summary>
    PlayableStream? StreamOf(string songId) => null;
    /// <summary>The transition from one song into the next (null: none, the crossfade setting as ever).</summary>
    Func<string, string?, TransitionChoice?>? Transition { get; set; }
    /// <summary>What Flow Experimental is to do with a transition; null for Flow Classic
    /// (<see cref="FlowSettings.TasteFor"/>).</summary>
    Func<TransitionChoice, FlowTaste?>? Taste { get; set; }
    /// <summary>Any song may get a Flow transition now (songs are then measured).</summary>
    Func<bool>? FlowWanted { get; set; }
    /// <summary>The song has a transition of its own (which plays even within an album).</summary>
    Func<string, string?, bool>? HasOwnTransition { get; set; }
    /// <summary>The transition was made for exactly these two songs: it is shown as the listener's own
    /// (<see cref="FlowMark.IsOwn"/>).</summary>
    Func<string, string?, bool>? IsPairTransition { get; set; }
    /// <summary>Whether transitions moved by beats may come from an iPhone (<see cref="TransitionPlaces.MovedLength"/>).</summary>
    Func<bool>? MovesAreShared { get; set; }
    /// <summary>Flow is on for the playlist that plays.</summary>
    Func<bool>? FlowOnForContext { get; set; }
    /// <summary>An album plays, not shuffled: its songs may belong together. <see cref="CrossfadeStyle.KeepsTogether"/> leaves out
    /// the step from its end to its front, which waits there when it was started further down.</summary>
    Func<bool>? AlbumInOrder { get; set; }
    /// <summary>A transition or Flow itself was changed.</summary>
    void FlowChanged();
    /// <summary>Plays two songs around the transition between them, beside the player (the editor's preview), as playback
    /// would play it: at their own tempos, with its listener. The two songs stay open for the next one of the same two
    /// (Play Again, another way): <see cref="ClosePreviews"/> lets them go.</summary>
    /// <param name="around">How long each is heard alone before and after it (s).</param>
    ITransitionPreview MakePreview(FlowPlan plan, double around);
    void ClosePreviews();
}

/// <summary>A transition being heard on its own. Disposing it stops it.</summary>
public interface ITransitionPreview : IDisposable
{
    /// <summary>Loads both songs and starts; throws when one can't be loaded.</summary>
    Task StartAsync(Track a, Track b, CancellationToken ct);
    /// <summary>Seconds from the transition's start, negative before it; null until it is heard.</summary>
    double? Position { get; }
    bool IsOver { get; }
}

/// <summary>The transition out of the song playing now, planned or running, for everything that shows it: the progress bar,
/// the player's line, the queue. The engine sets it with each plan.</summary>
public static class FlowMarker
{
    private static FlowMark? _mark;

    /// <summary>Null: none. Told (<see cref="Changed"/>) only when there is something else to see.</summary>
    public static FlowMark? Mark
    {
        get => _mark;
        set
        {
            var same = value is null ? _mark is null : value.LooksLike(_mark);
            // The newest places all the same: what is drawn next is drawn by them.
            _mark = value;
            if (!same) Changed?.Invoke();
        }
    }

    /// <summary>Whether it is shown at all was switched: drawn again, in a pause too.</summary>
    public static void Redraw() => Changed?.Invoke();

    public static event Action? Changed;
}

/// <summary>A song's file or stream, open for decoding pieces of it.</summary>
public interface ISongAudio : IDisposable
{
    /// <summary>From <paramref name="from"/> to <paramref name="to"/> (s; null: to the end), mono at
    /// <see cref="FlowAnalyzer.Rate"/>.</summary>
    /// <param name="exact">The first sample is exactly at <paramref name="from"/>, also where the format can only be entered
    /// about there.</param>
    float[] Decode(double from, double? to, CancellationToken ct, bool exact = false);

    /// <summary>The seconds of each of its segments, for a stream that comes in some and says so; null: not known.</summary>
    IReadOnlyList<double>? Segments => null;
}

/// <summary>Opens songs for measuring. A file is measured whole, a stream by its start and its end: only those parts of it
/// are fetched, through the same link it plays from (of an MP3, <see cref="ExactTail"/>, also what lies between).</summary>
public sealed class SongDecoder(IStreamResolver streams, Func<PlayableStream, CancellationToken, Task<ISongAudio?>> open) : IFlowDecoder
{
    /// <summary>A stream's end that begins before this (s) is met exactly. Jumped to, an MP3's was 0.14 s beside where it says it
    /// is, and the next song came in beside its beat by as much. That costs the song's middle, two megabytes or so, once; of a
    /// long mix it would be too much.</summary>
    private const double ExactTail = 300;

    /// <summary>A file as long as this (s) is measured by its start and end, as a stream is: a set of two hours would be decoded
    /// for minutes, and take a quarter of a gigabyte.</summary>
    private const double LongFile = 20 * 60;

    /// <summary>Whether all of a song is decoded for measuring.</summary>
    internal static bool IsWhole(PlayableStream stream, Track track) => stream.IsLocal && !((stream.Duration ?? track.Duration) >= LongFile);

    /// <summary>One song at a time: a phone has a battery.</summary>
    private static readonly SemaphoreSlim Turn = new(1);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, PlayableStream> _opened = new();

    /// <summary>The link the song with this id was measured from last: a piece around a chosen place isn't worth asking its
    /// service for another one.</summary>
    public PlayableStream? StreamOf(string songId) => _opened.GetValueOrDefault(songId);

    public async Task<T?> WithAsync<T>(Track track, Func<ISongAudio, PlayableStream, T?> measure, CancellationToken ct) where T : class
    {
        var stream = await streams.ResolveStreamAsync(track, false, ct).ConfigureAwait(false);
        if (_opened.Count > 100) _opened.Clear();
        _opened[track.Id] = stream;
        return await WithAsync(stream, audio => measure(audio, stream), ct).ConfigureAwait(false);
    }

    private async Task<T?> WithAsync<T>(PlayableStream stream, Func<ISongAudio, T?> measure, CancellationToken ct) where T : class
    {
        if (stream.MimeType?.Contains("mpegurl", StringComparison.OrdinalIgnoreCase) == true) return null;
        await Turn.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var audio = await open(stream, ct).ConfigureAwait(false);
            return audio is null ? null : await Task.Run(() => measure(audio), ct).ConfigureAwait(false);
        }
        finally
        {
            Turn.Release();
        }
    }

    /// <summary>A piece of a song from the link there is for it already: none is looked up. A song in short pieces (HLS) isn't
    /// measured, as ever.</summary>
    public Task<float[]?> DecodeAsync(PlayableStream stream, double from, double to, CancellationToken ct) =>
        WithAsync(stream, audio => audio.Decode(from, to, ct, exact: true), ct);

    public Task<FlowAudio?> DecodeAsync(Track track, CancellationToken ct) => WithAsync<FlowAudio>(track, (audio, stream) =>
    {
        if (IsWhole(stream, track)) return new FlowAudio.Whole(audio.Decode(0, null, ct)) { AudioId = stream.AudioId };
        var (introEnd, tailStart, length) = FlowAudio.PiecesOf(audio.Segments, stream.Duration ?? track.Duration);
        var intro = audio.Decode(0, introEnd, ct);
        var tail = tailStart is { } from ? audio.Decode(from, OpenMusic.Core.Support.LoopedUploads.Shared.Pass(stream.AudioId ?? track.Id), ct, exact: from < ExactTail) : null;
        return new FlowAudio.Pieces(intro, tail, tailStart, length) { AudioId = stream.AudioId, IsRealLength = audio.Segments is { Count: > 0 } };
    }, ct);
}

/// <summary>Where songs are silent, for Skip Silence (the iPhone's SilenceAnalyzer). Kept in a file by the audio that plays
/// (<see cref="FlowAnalyzer.Key"/>), so a song is measured once.</summary>
public sealed class SilenceMeter
{
    private readonly Lock _lock = new();
    private readonly string? _file;
    private readonly SongDecoder _decoder;
    private readonly Dictionary<string, SilenceInfo> _results = [];
    private readonly Dictionary<string, Task<SilenceInfo?>> _running = [];
    private readonly Dictionary<string, (DateTimeOffset At, bool Pause)> _failed = [];
    private bool _saves;

    public SilenceMeter(string? file, SongDecoder decoder)
    {
        (_file, _decoder) = (file, decoder);
        try
        {
            if (file is not null && File.Exists(file)) _results = System.Text.Json.JsonSerializer.Deserialize(File.ReadAllText(file), AudioJson.Default.DictionaryStringSilenceInfo) ?? [];
        }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            Log.Error("silence", e);
        }
    }

    /// <summary>Another device's measurement of a song not measured here, and what was measured here, for it.</summary>
    public Func<string, SilenceInfo?>? Others { get; set; }
    public Action<string, SilenceInfo>? OnMeasured { get; set; }
    /// <summary>The id of the audio that plays for a track (<see cref="FlowAnalyzer.Key"/>).</summary>
    public Func<Track, string>? KeyOf { get; set; }

    private string Key(Track track) => KeyOf?.Invoke(track) ?? track.Id;

    public SilenceInfo? Own(string audioId) { lock (_lock) return _results.GetValueOrDefault(audioId); }
    public SilenceInfo? Cached(Track track) => Cached(Key(track));
    public SilenceInfo? Cached(string audioId) => Own(audioId) ?? Others?.Invoke(audioId);

    /// <param name="audioId">The audio a player has open for it: only what is known of it when the song was downloaded from
    /// another recording since.</param>
    public Task<SilenceInfo?> InfoAsync(Track track, string? audioId = null)
    {
        var now = Key(track);
        var key = audioId ?? now;
        if (Cached(key) is { } known) return Task.FromResult<SilenceInfo?>(known);
        if (key != now) return Task.FromResult<SilenceInfo?>(null);
        lock (_lock)
        {
            if (_results.TryGetValue(key, out var hit)) return Task.FromResult<SilenceInfo?>(hit);
            if (_running.TryGetValue(key, out var running)) return running;
            if (_failed.TryGetValue(key, out var failed) && (failed.Pause ? YouTubeBotCheck.IsPaused : DateTimeOffset.UtcNow - failed.At < TimeSpan.FromMinutes(30)))
                return Task.FromResult<SilenceInfo?>(null);
            return _running[key] = Task.Run(() => MeasureAsync(track, key));
        }
    }

    private async Task<SilenceInfo?> MeasureAsync(Track track, string key)
    {
        SilenceInfo? info = null;
        // Whose recording was measured: a download may have come (or gone) since it was asked for.
        var heard = key;
        var paused = false;
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            // Background work never takes the one try YouTube gets during a pause: that is the played song's.
            using (YouTubeBotCheck.Background()) info = await _decoder.WithAsync(track, (audio, stream) =>
            {
                heard = stream.AudioId ?? track.Id;
                return Measure(audio, stream, track, deadline.Token);
            }, deadline.Token);
        }
        catch (Exception e)
        {
            paused = YouTubeBotCheck.IsPauseFailure(e);
            Log.Info($"silence: not measured ({(paused ? "YouTube's bot check" : e.GetType().Name)})");
        }
        lock (_lock)
        {
            _running.Remove(key);
            if (_results.Count > 4000) _results.Clear();
            if (_failed.Count > 500) _failed.Clear();
            if (info is not null) _results[heard] = info;
            if (info is null || heard != key) _failed[key] = (DateTimeOffset.UtcNow, paused);
        }
        if (info is null) return null;
        Save();
        OnMeasured?.Invoke(heard, info);
        return heard == key ? info : null;
    }

    private static SilenceInfo? Measure(ISongAudio audio, PlayableStream stream, Track track, CancellationToken ct)
    {
        const int rate = (int)FlowAnalyzer.Rate;
        if (SongDecoder.IsWhole(stream, track))
        {
            var whole = Silence.Measure(audio.Decode(0, null, ct), rate);
            // Silent throughout: left alone.
            return whole is { First: { } first, Last: { } last } ? new SilenceInfo(first, Math.Max(0, whole.Total - last), last, whole.Total) : null;
        }
        var intro = Silence.Measure(audio.Decode(0, Silence.IntroPiece, ct), rate);
        double? trailing = null;
        if ((stream.Duration ?? track.Duration) is { } total && total > Silence.IntroPiece + 1)
        {
            var tail = Silence.Measure(audio.Decode(Math.Max(0, total - Silence.TailPiece), OpenMusic.Core.Support.LoopedUploads.Shared.Pass(stream.AudioId ?? track.Id), ct), rate);
            trailing = tail.Last is { } end ? Math.Max(0, tail.Total - end) : tail.Total;
        }
        return new SilenceInfo(intro.First ?? intro.Total, trailing);
    }

    private async void Save()
    {
        if (_file is null) return;
        lock (_lock)
        {
            if (_saves) return;
            _saves = true;
        }
        await Task.Delay(2000).ConfigureAwait(false);
        try
        {
            string json;
            lock (_lock)
            {
                _saves = false;
                json = System.Text.Json.JsonSerializer.Serialize(_results, AudioJson.Default.DictionaryStringSilenceInfo);
            }
            await File.WriteAllTextAsync(_file + ".tmp", json).ConfigureAwait(false);
            File.Move(_file + ".tmp", _file, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error("silence", e);
        }
    }
}

[System.Text.Json.Serialization.JsonSerializable(typeof(Dictionary<string, SilenceInfo>))]
internal sealed partial class AudioJson : System.Text.Json.Serialization.JsonSerializerContext;
