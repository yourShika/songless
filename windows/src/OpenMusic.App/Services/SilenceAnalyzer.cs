using System.Text.Json;
using OpenMusic.Core;
using Windows.Storage;

namespace OpenMusic.App.Services;

/// <summary>
/// Measures where songs are silent for Skip Silence (as the iPhone's SilenceAnalyzer): a downloaded file is decoded whole,
/// a stream from two short pieces, its first 12 s and its last 30 s (through <see cref="FlowDecoder"/>'s transcoder, which
/// seeks, so only those parts are fetched). HLS isn't measured. Results are kept by song in a file, so a song is measured
/// once.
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
    public Func<Track, SilenceInfo?>? Others { get; set; }
    /// <summary>A song was measured here (on the thread pool).</summary>
    public Action<Track, SilenceInfo>? OnMeasured { get; set; }

    public SilenceInfo? Cached(Track track) => Own(track) ?? Others?.Invoke(track);

    /// <summary>What was measured on this PC itself.</summary>
    public SilenceInfo? Own(Track track)
    {
        lock (_lock) return _results.GetValueOrDefault(track.Id);
    }

    /// <summary>The song's measurement: kept, or measured now (one measurement per song at a time). Null when it can't be.</summary>
    public Task<SilenceInfo?> InfoAsync(Track track)
    {
        if (Own(track) is null && Others?.Invoke(track) is { } other) return Task.FromResult<SilenceInfo?>(other);
        lock (_lock)
        {
            if (_results.TryGetValue(track.Id, out var hit)) return Task.FromResult<SilenceInfo?>(hit);
            if (_running.TryGetValue(track.Id, out var running)) return running;
            // Not measured last time (YouTube refused, the network was gone): not fetched again for half an hour, or
            // until YouTube's bot-check pause is over.
            if (_failed.TryGetValue(track.Id, out var failed)
                && (failed.Pause ? YouTubeBotCheck.IsPaused : DateTimeOffset.UtcNow - failed.At < TimeSpan.FromMinutes(30)))
                return Task.FromResult<SilenceInfo?>(null);
            var task = Task.Run(() => MeasureAsync(track));
            _running[track.Id] = task;
            return task;
        }
    }

    private async Task<SilenceInfo?> MeasureAsync(Track track)
    {
        SilenceInfo? info = null;
        // Not the song's fault: YouTube's bot check. Rested until its pause is over, not for half an hour.
        var paused = false;
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            // Background work: it never takes the pause's one try at YouTube, which is the played song's.
            using (YouTubeBotCheck.Background())
                info = await Measure(track, deadline.Token).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            paused = YouTubeBotCheck.IsPauseFailure(e);
            Log.Info($"silence: couldn't measure {track.Title} ({(paused ? "YouTube's bot check" : e.GetType().Name)})");
        }
        lock (_lock)
        {
            _running.Remove(track.Id);
            if (info is not null)
            {
                if (_results.Count > 4000) _results.Clear();
                _results[track.Id] = info;
                _failed.Remove(track.Id);
            }
            else
            {
                if (_failed.Count > 500) _failed.Clear();
                _failed[track.Id] = (DateTimeOffset.UtcNow, paused);
            }
        }
        if (info is not null)
        {
            Log.Info(FormattableString.Invariant($"silence: {track.Title}: silent start {info.Leading:F2} s, quiet end {(info.Trailing is { } t ? t.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) + " s" : "?")}"));
            ScheduleSave();
            OnMeasured?.Invoke(track, info);
        }
        return info;
    }

    private async Task<SilenceInfo?> Measure(Track track, CancellationToken ct)
    {
        var stream = await _resolver.ResolveStreamAsync(track, false, ct).ConfigureAwait(false);
        const int rate = (int)FlowAnalyzer.Rate;
        if (stream.Url.IsFile)
        {
            var file = await StorageFile.GetFileFromPathAsync(stream.Url.LocalPath);
            using var input = await file.OpenReadAsync();
            var whole = Silence.Measure(await FlowDecoder.TranscodeAsync(input, null, null, ct).ConfigureAwait(false), rate);
            // Silent throughout: leave it alone.
            if (whole.First is not { } first || whole.Last is not { } last) return null;
            return new SilenceInfo(first, Math.Max(0, whole.Total - last), last, whole.Total);
        }
        if (stream.MimeType?.Contains("mpegurl", StringComparison.OrdinalIgnoreCase) == true) return null;
        using var source = await MediaPlaybackEngine.OpenHttpStreamAsync(stream, ct).ConfigureAwait(false);
        var intro = Silence.Measure(await FlowDecoder.TranscodeAsync(source.CloneStream(), null, TimeSpan.FromSeconds(Silence.IntroPiece), ct).ConfigureAwait(false), rate);
        var leading = intro.First ?? intro.Total;
        double? trailing = null;
        if ((stream.Duration ?? track.Duration) is { } total && total > Silence.IntroPiece + 1)
        {
            var from = Math.Max(0, total - Silence.TailPiece);
            var tail = Silence.Measure(await FlowDecoder.TranscodeAsync(source.CloneStream(), TimeSpan.FromSeconds(from), FlowDecoder.PassEnd(track), ct).ConfigureAwait(false), rate);
            // No sound at all in the last 30 s: at least that much is quiet.
            trailing = tail.Last is { } end ? Math.Max(0, tail.Total - end) : tail.Total;
        }
        return new SilenceInfo(leading, trailing);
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
