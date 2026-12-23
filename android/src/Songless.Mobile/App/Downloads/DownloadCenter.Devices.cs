using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using OpenMusic.Providers.YouTube.Playback;

namespace Songless.Mobile.App;

/// <summary>A song another of the listener's devices has downloaded comes from there instead of from its service
/// (<see cref="Devices.HubService.FetchSongAsync"/>), and they get this phone's. Not there: the usual way.</summary>
public sealed partial class DownloadCenter
{
    /// <summary>What the player plays from a file.</summary>
    internal static readonly string[] SongFormats = ["m4a", "mp3", "wav", "webm", "ogg", "flac", "aac"];
    /// <summary>How much of a received song's end is decoded, and how much of that must be there, s.</summary>
    private const double Tail = 10, Heard = 3;

    /// <summary>Songs no other device had during this bot-check pause.</summary>
    private readonly HashSet<string> _askedInPause = new(StringComparer.Ordinal);

    /// <summary>A downloaded song by its own id, or one whose file holds the audio asked for, and whose audio that is when it
    /// isn't the song's.</summary>
    public (DownloadedSong Song, string Path, Track? Audio)? Giving(string id)
    {
        var song = Get(id) ?? _songs.FirstOrDefault(s => s.Source?.Id == id);
        if (song is null || _damaged.ContainsKey(song.Id)) return null;
        var path = Store.PathOf(song);
        var audio = song.Source ?? song.Track;
        return File.Exists(path) ? (song, path, audio.Id == id ? null : audio) : null;
    }

    /// <summary>"From your PC" while a song comes from there.</summary>
    public string? ComesFrom(Track track) => FromDevice(_active.GetValueOrDefault(SongId(track))?.Device);

    /// <summary>For a song's line; null when it came from its service.</summary>
    public static string? FromDevice(string? kind) => kind switch
    {
        null or "" => null,
        "pc" or "mac" => L.T("From your PC"),
        "iphone" => L.T("From your iPhone"),
        _ => L.T("From your other device"),
    };

    /// <summary>The hub answered: songs waiting for YouTube's pause to end may be on another device.</summary>
    internal void DevicesChanged()
    {
        if (PausedUntil is not null) Pump();
    }

    /// <summary>The saved song when another device had it, null when it has to come from its service.</summary>
    private async Task<DownloadedSong?> FromDeviceAsync(Active active, CancellationToken ct)
    {
        var job = active.Job;
        // Its file here doesn't play: not the same one again, its service has another.
        if (!_model.Hub.HasGivers || _damaged.ContainsKey(job.Id)) return null;
        var folder = Store.Folder;
        var part = Path.Combine(folder, Guid.NewGuid().ToString("N") + SongFetch.PartEnding);
        var flat = Path.Combine(folder, Guid.NewGuid().ToString("N") + SongFetch.PartEnding);
        try
        {
            Directory.CreateDirectory(folder);
            var found = await _model.Hub.FetchSongAsync(job.Id, SongFormats, part, (device, p) =>
            {
                (active.Device, active.Progress) = (device, p);
                var now = Environment.TickCount64;
                if (now - _lastProgress < 250 && p < 1) return;
                _lastProgress = now;
                Progressed?.Invoke(job.Id);
            }, ct);
            if (found is not var (file, source, device)) return null;
            // Fragments are written flat: the player can only jump in them then.
            var ready = file.Format == "m4a" && await Task.Run(() => FragmentedMp4File.Flatten(part, flat), ct) ? flat : part;
            var length = file.DurationMs is { } ms ? ms / 1000.0 : (double?)null;
            // The hash only says that it is the other device's file, not that this phone plays it.
            if (!await PlaysAsync(job.Track, ready, file.Format, length ?? (source ?? job.Track).Duration, ct))
            {
                Log.Info($"downloads: the {file.Format} file from another device doesn't play here, the song comes from its service");
                return null;
            }
            ct.ThrowIfCancellationRequested();
            if (_active.GetValueOrDefault(job.Id) != active) throw new OperationCanceledException(ct);
            var name = DownloadStore.FileName(job.Id, file.Format);
            File.Move(ready, Path.Combine(folder, name), overwrite: true);
            return new DownloadedSong
            {
                Track = job.Track, Source = source, File = name, Bytes = new FileInfo(Path.Combine(folder, name)).Length, Date = DateTimeOffset.UtcNow,
                Duration = length ?? source?.Duration ?? job.Track.Duration, LoudnessDb = file.LoudnessDb, FromDevice = device,
            };
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            Log.Info($"downloads: a song from another device couldn't be saved: {e.GetType().Name}");
            return null;
        }
        finally
        {
            active.Device = null;
            foreach (var left in new[] { part, flat })
                try { File.Delete(left); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Whether Android decodes its end.</summary>
    private static async Task<bool> PlaysAsync(Track track, string path, string format, double? seconds, CancellationToken ct)
    {
        if (Platform.Current.MakeDecoder(new OneFile(new PlayableStream(new Uri(path)) { MimeType = SongFetch.MimeOf("." + format) })) is not { } decoder) return true;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            var from = seconds > Tail + 1 ? seconds.Value * 0.95 - Tail : 0;
            var samples = await decoder.WithAsync(track, (audio, _) => audio.Decode(Math.Max(0, from), from > 0 ? from + Tail : Tail, deadline.Token), deadline.Token);
            return samples is not null && samples.Length / FlowAnalyzer.Rate >= Math.Min(Heard, (seconds ?? Heard * 2) / 2);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return false;
        }
    }

    private sealed class OneFile(PlayableStream file) : IStreamResolver
    {
        public Task<PlayableStream> ResolveStreamAsync(Track track, bool again, CancellationToken ct) => Task.FromResult(file);
    }

    /// <summary>While YouTube's bot-check pause holds the downloads back, what another device has still comes: that asks YouTube
    /// nothing. Each waiting song is asked for once.</summary>
    private void PumpFromDevices()
    {
        if (!_model.Hub.HasGivers) return;
        while (_queue.TakeWaiting(j => !_askedInPause.Contains(j.Id) && (!IsMetered || !j.Smart)) is { } job)
        {
            _askedInPause.Add(job.Id);
            _ = AskAsync(_active[job.Id] = new Active(job));
        }

        async Task AskAsync(Active active)
        {
            DownloadedSong? song = null;
            try
            {
                await _removing;
                song = await FromDeviceAsync(active, active.Cts.Token);
            }
            catch (OperationCanceledException) { return; }
            // Cancelled meanwhile (and maybe asked for again): nothing of this one is left.
            if (_active.GetValueOrDefault(active.Job.Id) != active) return;
            _active.Remove(active.Job.Id);
            if (song is not null) Saved(active.Job, song);
            else
            {
                // The connection went in the middle of it: once more when it is back.
                if (!_model.Hub.HasGivers) _askedInPause.Remove(active.Job.Id);
                _queue.PutBack(active.Job);
            }
            SaveLine();
            Pump();
            RaiseSoon();
        }
    }
}
