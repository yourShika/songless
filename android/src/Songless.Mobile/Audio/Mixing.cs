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
    /// <summary>The transition from one song into the next (null: none, the crossfade setting as ever).</summary>
    Func<string, string?, TransitionChoice?>? Transition { get; set; }
    /// <summary>What Flow Experimental is to do with a transition; null for Flow Classic
    /// (<see cref="FlowSettings.TasteFor"/>).</summary>
    Func<TransitionChoice, FlowTaste?>? Taste { get; set; }
    /// <summary>Any song may get a Flow transition now (songs are then measured).</summary>
    Func<bool>? FlowWanted { get; set; }
    /// <summary>The song has a transition of its own (which plays even within an album).</summary>
    Func<string, string?, bool>? HasOwnTransition { get; set; }
    /// <summary>Flow is on for the playlist that plays.</summary>
    Func<bool>? FlowOnForContext { get; set; }
    /// <summary>An album plays, from its first song to its last (not shuffled): its songs may belong together.</summary>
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
    float[] Decode(double from, double? to, CancellationToken ct);
}

/// <summary>Opens songs for measuring. A file is measured whole, a stream by its start and its end: only those parts of it
/// are fetched, through the same link it plays from.</summary>
public sealed class SongDecoder(IStreamResolver streams, Func<PlayableStream, CancellationToken, Task<ISongAudio?>> open) : IFlowDecoder
{
    /// <summary>One song at a time: a phone has a battery.</summary>
    private static readonly SemaphoreSlim Turn = new(1);

    public async Task<T?> WithAsync<T>(Track track, Func<ISongAudio, PlayableStream, T?> measure, CancellationToken ct) where T : class
    {
        var stream = await streams.ResolveStreamAsync(track, false, ct).ConfigureAwait(false);
        if (stream.MimeType?.Contains("mpegurl", StringComparison.OrdinalIgnoreCase) == true) return null;
        await Turn.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var audio = await open(stream, ct).ConfigureAwait(false);
            return audio is null ? null : await Task.Run(() => measure(audio, stream), ct).ConfigureAwait(false);
        }
        finally
        {
            Turn.Release();
        }
    }

    public Task<FlowAudio?> DecodeAsync(Track track, CancellationToken ct) => WithAsync<FlowAudio>(track, (audio, stream) =>
    {
        if (stream.Url.IsFile) return new FlowAudio.Whole(audio.Decode(0, null, ct));
        var length = stream.Duration ?? track.Duration;
        var intro = audio.Decode(0, FlowAnalyzer.IntroPiece, ct);
        if (length is not { } total || total <= FlowAnalyzer.IntroPiece + 1) return new FlowAudio.Pieces(intro, null, null, length);
        var from = Math.Max(0, total - FlowAnalyzer.TailPiece);
        return new FlowAudio.Pieces(intro, audio.Decode(from, OpenMusic.Core.Support.LoopedUploads.Shared.Pass(track.Id), ct), from, length);
    }, ct);
}

/// <summary>Where songs are silent, for Skip Silence (the iPhone's SilenceAnalyzer). Kept by song in a file, so a song is
/// measured once.</summary>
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
    public Func<Track, SilenceInfo?>? Others { get; set; }
    public Action<Track, SilenceInfo>? OnMeasured { get; set; }

    public SilenceInfo? Own(Track track) { lock (_lock) return _results.GetValueOrDefault(track.Id); }
    public SilenceInfo? Cached(Track track) => Own(track) ?? Others?.Invoke(track);

    public Task<SilenceInfo?> InfoAsync(Track track)
    {
        if (Own(track) is null && Others?.Invoke(track) is { } other) return Task.FromResult<SilenceInfo?>(other);
        lock (_lock)
        {
            if (_results.TryGetValue(track.Id, out var hit)) return Task.FromResult<SilenceInfo?>(hit);
            if (_running.TryGetValue(track.Id, out var running)) return running;
            if (_failed.TryGetValue(track.Id, out var failed) && (failed.Pause ? YouTubeBotCheck.IsPaused : DateTimeOffset.UtcNow - failed.At < TimeSpan.FromMinutes(30)))
                return Task.FromResult<SilenceInfo?>(null);
            return _running[track.Id] = Task.Run(() => MeasureAsync(track));
        }
    }

    private async Task<SilenceInfo?> MeasureAsync(Track track)
    {
        SilenceInfo? info = null;
        var paused = false;
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            // Background work never takes the one try YouTube gets during a pause: that is the played song's.
            using (YouTubeBotCheck.Background()) info = await _decoder.WithAsync(track, (audio, stream) => Measure(audio, stream, track, deadline.Token), deadline.Token);
        }
        catch (Exception e)
        {
            paused = YouTubeBotCheck.IsPauseFailure(e);
            Log.Info($"silence: not measured ({(paused ? "YouTube's bot check" : e.GetType().Name)})");
        }
        lock (_lock)
        {
            _running.Remove(track.Id);
            if (_results.Count > 4000) _results.Clear();
            if (_failed.Count > 500) _failed.Clear();
            if (info is not null) _results[track.Id] = info;
            else _failed[track.Id] = (DateTimeOffset.UtcNow, paused);
        }
        if (info is null) return null;
        Save();
        OnMeasured?.Invoke(track, info);
        return info;
    }

    private static SilenceInfo? Measure(ISongAudio audio, PlayableStream stream, Track track, CancellationToken ct)
    {
        const int rate = (int)FlowAnalyzer.Rate;
        if (stream.Url.IsFile)
        {
            var whole = Silence.Measure(audio.Decode(0, null, ct), rate);
            // Silent throughout: left alone.
            return whole is { First: { } first, Last: { } last } ? new SilenceInfo(first, Math.Max(0, whole.Total - last), last, whole.Total) : null;
        }
        var intro = Silence.Measure(audio.Decode(0, Silence.IntroPiece, ct), rate);
        double? trailing = null;
        if ((stream.Duration ?? track.Duration) is { } total && total > Silence.IntroPiece + 1)
        {
            var tail = Silence.Measure(audio.Decode(Math.Max(0, total - Silence.TailPiece), OpenMusic.Core.Support.LoopedUploads.Shared.Pass(track.Id), ct), rate);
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
