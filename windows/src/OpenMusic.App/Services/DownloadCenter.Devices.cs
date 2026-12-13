using OpenMusic.Core;
using OpenMusic.Core.Library;

namespace OpenMusic.App.Services;

/// <summary>A song another of the listener's devices has downloaded comes from there instead of from its service
/// (<see cref="HubService.FetchSongAsync"/>), and they get this PC's. Not there: the usual way.</summary>
public sealed partial class DownloadCenter
{
    /// <summary>Songs no other device had during this bot-check pause.</summary>
    private readonly HashSet<string> _askedInPause = new(StringComparer.Ordinal);

    /// <summary>A downloaded song by its own id, or one whose file holds the audio asked for, and whose audio that is when it
    /// isn't the song's. Any thread.</summary>
    public (DownloadedSong Song, string Path, Track? Audio)? Giving(string id)
    {
        var song = Store.Get(id) ?? Store.All.FirstOrDefault(s => s.Source?.Id == id);
        if (song is null || _damaged.ContainsKey(song.Id)) return null;
        var path = Store.PathOf(song);
        var audio = song.Source ?? song.Track;
        return File.Exists(path) ? (song, path, audio.Id == id ? null : audio) : null;
    }

    /// <summary>The hub answered: songs waiting for YouTube's pause to end may be on another device.</summary>
    public void DevicesChanged()
    {
        if (_queue.PausedUntil is not null || YouTubeBotCheck.PausedUntil is not null) Pump();
    }

    private async Task StartAsync(DownloadQueue.Job job, CancellationToken ct)
    {
        if (!await TakeFromDeviceAsync(job, ct)) await RunAsync(job, ct);
    }

    /// <summary>True when the song came from another device (it is saved then) or was cancelled on its way.</summary>
    private async Task<bool> TakeFromDeviceAsync(DownloadQueue.Job job, CancellationToken ct)
    {
        // Its file here doesn't play: not the same one again, its service has another.
        if (!_services.Hub.HasGivers || _damaged.ContainsKey(job.Id)) return false;
        var active = _active.GetValueOrDefault(job.Id);
        var part = Path.Combine(Store.Folder, DownloadStore.FileName(job.Id, "device.part"));
        string? ready = null;
        try
        {
            Directory.CreateDirectory(Store.Folder);
            var found = await _services.Hub.FetchSongAsync(job.Track, part, (device, p) =>
            {
                if (active is null) return;
                (active.Device, active.Progress) = (device, p);
                var now = Environment.TickCount64;
                if (now - _lastProgressTick < 250 && p < 1) return;
                _lastProgressTick = now;
                Raise();
            }, ct);
            if (found is not var (file, source, device)) return false;
            ct.ThrowIfCancellationRequested();
            // The hash only says that it is the other device's file, not that this PC plays it.
            ready = await ReceivedSong.PrepareAsync(part, file.Format, file.DurationMs / 1000.0 ?? (source ?? job.Track).Duration, ct);
            if (ready is null)
            {
                Log.Info($"downloads: the {file.Format} file from another device doesn't play here, the song comes from its service");
                return false;
            }
            ct.ThrowIfCancellationRequested();
            var name = DownloadStore.FileName(job.Id, file.Format);
            var bytes = new FileInfo(ready).Length;
            File.Move(ready, Path.Combine(Store.Folder, name), overwrite: true);
            Store.Save(new DownloadedSong
            {
                Track = job.Track, Source = source, File = name, Bytes = bytes, Date = DateTimeOffset.UtcNow,
                Duration = file.DurationMs is { } ms ? ms / 1000.0 : source?.Duration ?? job.Track.Duration, LoudnessDb = file.LoudnessDb, FromDevice = device,
            });
            _damaged.TryRemove(job.Id, out _);
            Log.Info($"downloads: saved a {job.Track.Provider.RawValue()} song, {bytes / 1024} KB from another device ({device})");
            if (job.Single) _ = SaveCanvasAsync(job.Track, job.Id, CancellationToken.None);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Cancelled, and maybe asked for again meanwhile: that one is another download's.
        }
        catch (Exception e)
        {
            Log.Info($"downloads: a song from another device couldn't be saved: {e.Message}");
            return false;
        }
        finally
        {
            if (active is not null) active.Device = null;
            foreach (var left in new[] { part, ready })
            {
                try { if (left is not null) File.Delete(left); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
        if (_active.GetValueOrDefault(job.Id) == active)
        {
            _active.Remove(job.Id);
            _queue.Complete(job.Id);
        }
        SaveQueue();
        Pump();
        Raise();
        return true;
    }

    /// <summary>While YouTube's bot-check pause holds the downloads back, what another device has still comes: that asks YouTube
    /// nothing. Each waiting song is asked for once.</summary>
    private void PumpFromDevices()
    {
        if (!_services.Hub.HasGivers) return;
        while (_queue.TakeWaiting(j => !_askedInPause.Contains(j.Id)) is { } job)
        {
            _askedInPause.Add(job.Id);
            var cts = new CancellationTokenSource();
            var active = _active[job.Id] = new Active(job.Track, cts);
            _ = AskAsync();

            async Task AskAsync()
            {
                if (await TakeFromDeviceAsync(job, cts.Token)) return;
                // Cancelled meanwhile (and maybe asked for again): nothing of this one is left.
                if (_active.GetValueOrDefault(job.Id) != active) return;
                _active.Remove(job.Id);
                // The connection went in the middle of it: once more when it is back.
                if (!_services.Hub.HasGivers) _askedInPause.Remove(job.Id);
                _queue.PutBack(job);
                Pump();
                Raise();
            }
        }
    }

    /// <summary>"From your PC", for a song's line; null when it came from its service.</summary>
    public static string? FromDevice(string? kind) => kind switch
    {
        null or "" => null,
        "pc" or "mac" => Strings.T("From your PC"),
        "iphone" => Strings.T("From your iPhone"),
        _ => Strings.T("From your other device"),
    };
}
