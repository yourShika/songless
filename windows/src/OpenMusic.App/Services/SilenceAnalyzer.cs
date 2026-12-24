using System.Text.Json;
using OpenMusic.Core;

namespace OpenMusic.App.Services;

/// <summary>
/// Measures where songs are silent for Skip Silence (as the iPhone's SilenceAnalyzer): a downloaded file is decoded whole,
/// a stream from two short pieces, its first 12 s and its last 30 s (through <see cref="FlowDecoder"/>'s transcoder, which
/// seeks, so only those parts are fetched). HLS isn't measured. Results are kept in a file by the audio that plays
/// (<see cref="FlowAnalyzer.Key"/>), so a song is measured once.
/// </summary>
public sealed class SilenceAnalyzer
{
    private readonly string _file;
    private readonly IStreamResolver _resolver;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, SilenceInfo> _results;
    private readonly Dictionary<string, Task<SilenceInfo?>> _running = [];
    /// <summary>Songs not measured: rested for half an hour, or (<c>Pause</c>: YouTube's bot check) until its pause is
    /// over.</summary>
    private readonly Dictionary<string, (DateTimeOffset At, bool Pause)> _failed = [];
    private bool _saveScheduled;

    public SilenceAnalyzer(string file, IStreamResolver resolver)
    {
        _file = file;
        _resolver = resolver;
        try
        {
            _results = File.Exists(file) ? JsonSerializer.Deserialize<Dictionary<string, SilenceInfo>>(File.ReadAllText(file)) ?? [] : [];
        }
        catch (Exception)
        {
            _results = [];
        }
    }

    /// <summary>Another device's measurement of a song that wasn't measured here (<see cref="OpenMusic.Core.Library.MeasurementSharing"/>).</summary>
    public Func<string, SilenceInfo?>? Others { get; set; }
    /// <summary>A song was measured here (on the thread pool).</summary>
    public Action<string, SilenceInfo>? OnMeasured { get; set; }
    /// <summary>The id of the audio that plays for a track (<see cref="FlowAnalyzer.Key"/>).</summary>
    public Func<Track, string>? KeyOf { get; set; }

    private string Key(Track track) => KeyOf?.Invoke(track) ?? track.Id;

    public SilenceInfo? Cached(Track track) => Cached(Key(track));
    public SilenceInfo? Cached(string audioId) => Own(audioId) ?? Others?.Invoke(audioId);

    /// <summary>What was measured on this PC itself.</summary>
    public SilenceInfo? Own(string audioId)
    {
        lock (_lock) return _results.GetValueOrDefault(audioId);
    }

    /// <summary>The song's measurement: kept, or measured now (one measurement per song at a time). Null when it can't be.</summary>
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
            // Not measured last time (YouTube refused, the network was gone): not fetched again for half an hour, or
            // until YouTube's bot-check pause is over.
            if (_failed.TryGetValue(key, out var failed)
                && (failed.Pause ? YouTubeBotCheck.IsPaused : DateTimeOffset.UtcNow - failed.At < TimeSpan.FromMinutes(30)))
                return Task.FromResult<SilenceInfo?>(null);
            var task = Task.Run(() => MeasureAsync(track, key));
            _running[key] = task;
            return task;
        }
    }

    private async Task<SilenceInfo?> MeasureAsync(Track track, string key)
    {
        SilenceInfo? info = null;
        var heard = key;
        // Not the song's fault: YouTube's bot check. Rested until its pause is over, not for half an hour.
        var paused = false;
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            // Background work: it never takes the pause's one try at YouTube, which is the played song's.
            using (YouTubeBotCheck.Background())
                (info, heard) = await Measure(track, deadline.Token).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            paused = YouTubeBotCheck.IsPauseFailure(e);
            Log.Info($"silence: couldn't measure {track.Title} ({(paused ? "YouTube's bot check" : e.GetType().Name)})");
        }
        lock (_lock)
        {
            _running.Remove(key);
            if (info is not null)
            {
                if (_results.Count > 4000) _results.Clear();
                _results[heard] = info;
                _failed.Remove(heard);
            }
            if (info is null || heard != key)
            {
                if (_failed.Count > 500) _failed.Clear();
                _failed[key] = (DateTimeOffset.UtcNow, paused);
            }
        }
        if (info is not null)
        {
            Log.Info(FormattableString.Invariant($"silence: {track.Title}: silent start {info.Leading:F2} s, quiet end {(info.Trailing is { } t ? t.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) + " s" : "?")}"));
            ScheduleSave();
            OnMeasured?.Invoke(heard, info);
        }
        return heard == key ? info : null;
    }

    /// <summary>And whose recording was measured: a download may have come (or gone) since it was asked for.</summary>
    private async Task<(SilenceInfo? Info, string AudioId)> Measure(Track track, CancellationToken ct)
    {
        var stream = await _resolver.ResolveStreamAsync(track, false, ct).ConfigureAwait(false);
        var audioId = stream.AudioId ?? track.Id;
        const int rate = (int)FlowAnalyzer.Rate;
        if (OwnAudio.IsOwn(stream) && stream.Duration is > FlowDecoder.LongFile and var length)
        {
            using var own = OwnAudio.Open(stream);
            var (start, end) = await FlowDecoder.PiecesAsync(own, Silence.IntroPiece, length - Silence.TailPiece, null, ct).ConfigureAwait(false);
            var (opening, close) = (Silence.Measure(start, rate), Silence.Measure(end, rate));
            return (new SilenceInfo(opening.First ?? opening.Total, close.Last is { } sound ? Math.Max(0, close.Total - sound) : close.Total), audioId);
        }
        if (stream.Url.IsFile)
        {
            using var input = await FlowDecoder.OpenAsync(stream).ConfigureAwait(false);
            var whole = Silence.Measure(await FlowDecoder.TranscodeAsync(input, null, null, ct).ConfigureAwait(false), rate);
            // Silent throughout: leave it alone.
            if (whole.First is not { } first || whole.Last is not { } last) return (null, audioId);
            return (new SilenceInfo(first, Math.Max(0, whole.Total - last), last, whole.Total), audioId);
        }
        if (stream.MimeType?.Contains("mpegurl", StringComparison.OrdinalIgnoreCase) == true) return (null, audioId);
        using var source = await MediaPlaybackEngine.OpenHttpStreamAsync(stream, ct).ConfigureAwait(false);
        var intro = Silence.Measure(await FlowDecoder.TranscodeAsync(source.CloneStream(), null, TimeSpan.FromSeconds(Silence.IntroPiece), ct).ConfigureAwait(false), rate);
        var leading = intro.First ?? intro.Total;
        double? trailing = null;
        if ((stream.Duration ?? track.Duration) is { } total && total > Silence.IntroPiece + 1)
        {
            var from = Math.Max(0, total - Silence.TailPiece);
            var tail = Silence.Measure(await FlowDecoder.TranscodeAsync(source.CloneStream(), TimeSpan.FromSeconds(from), FlowDecoder.PassEnd(audioId), ct).ConfigureAwait(false), rate);
            // No sound at all in the last 30 s: at least that much is quiet.
            trailing = tail.Last is { } end ? Math.Max(0, tail.Total - end) : tail.Total;
        }
        return (new SilenceInfo(leading, trailing), audioId);
    }

    private void ScheduleSave()
    {
        lock (_lock)
        {
            if (_saveScheduled) return;
            _saveScheduled = true;
        }
        _ = Task.Run(async () =>
        {
            await Task.Delay(2000).ConfigureAwait(false);
            string json;
            lock (_lock)
            {
                _saveScheduled = false;
                json = JsonSerializer.Serialize(_results);
            }
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
                var temp = _file + ".tmp";
                File.WriteAllText(temp, json);
                File.Move(temp, _file, true);
            }
            catch (Exception e)
            {
                Log.Info($"silence: couldn't save ({e.GetType().Name})");
            }
        });
    }
}
