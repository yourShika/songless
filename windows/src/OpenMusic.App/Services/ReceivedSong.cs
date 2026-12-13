using OpenMusic.Core.Library;
using OpenMusic.Providers.YouTube.Playback;
using Windows.Media.Core;
using Windows.Storage;

namespace OpenMusic.App.Services;

/// <summary>A song file from another device, made ready for this PC's player before it counts as downloaded.</summary>
internal static class ReceivedSong
{
    /// <summary>How much of the end is decoded, and how much of that must be there, s.</summary>
    private const double Tail = 10, Heard = 3;

    private static string PathOf(string folder, string songId, string extension) => Path.Combine(folder, DownloadStore.FileName(songId, "device." + extension));

    /// <summary>Where the song's file comes in. Everything of it in the folder is called <c>song.device.…</c>, which no saved
    /// song is.</summary>
    public static string PartOf(string folder, string songId) => PathOf(folder, songId, "part");

    /// <summary>The file to keep: fragments written flat, as this PC's own downloads are, or the file as it came when only that
    /// plays. Null when neither does. <see cref="Keep"/> it, and <see cref="CleanUp"/> afterwards.</summary>
    /// <param name="seconds">How long the song should be, when known.</param>
    public static async Task<string?> PrepareAsync(string folder, string songId, string format, double? seconds, CancellationToken ct)
    {
        var part = PartOf(folder, songId);
        var flat = PathOf(folder, songId, "flat.m4a");
        if (format == "m4a" && await Task.Run(() => Flatten(part, flat), ct) && await PlaysAsync(flat, seconds, ct)) return flat;
        var file = PathOf(folder, songId, format);
        File.Move(part, file, overwrite: true);
        return await PlaysAsync(file, seconds, ct) ? file : null;
    }

    /// <summary>Gives the file its name as a download.</summary>
    public static void Keep(string file, string target)
    {
        try
        {
            File.Move(file, target, overwrite: true);
        }
        catch (IOException)
        {
            // Media Foundation lets go of a file it has checked some time later, and lets it only be read until then.
            File.Copy(file, target, overwrite: true);
        }
    }

    /// <summary>Deletes what is left of a song (all songs: null), now or when Media Foundation has let go of it.</summary>
    public static async Task CleanUp(string folder, string? songId = null)
    {
        for (var wait = 2; wait < 300; wait *= 3)
        {
            var isDone = true;
            try
            {
                if (!Directory.Exists(folder)) return;
                foreach (var file in Directory.GetFiles(folder, songId is null ? "*.device.*" : DownloadStore.FileName(songId, "device.*")))
                {
                    try { File.Delete(file); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { isDone = false; }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            if (isDone) return;
            await Task.Delay(TimeSpan.FromSeconds(wait)).ConfigureAwait(false);
        }
    }

    private static bool Flatten(string part, string file)
    {
        try
        {
            return FragmentedMp4File.Flatten(part, file);
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>Whether Media Foundation opens it, at its full length, and decodes its end.</summary>
    private static async Task<bool> PlaysAsync(string path, double? seconds, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            double length;
            using (var source = MediaSource.CreateFromStorageFile(file))
            {
                await source.OpenAsync().AsTask(deadline.Token);
                length = source.Duration?.TotalSeconds ?? 0;
            }
            if (length <= 1 || length < seconds * 0.9) return false;
            using var input = await file.OpenReadAsync();
            TimeSpan? from = length > Tail + 1 ? TimeSpan.FromSeconds(length - Tail) : null;
            var samples = await Task.Run(() => FlowDecoder.TranscodeAsync(input, from, null, deadline.Token), deadline.Token);
            return samples.Length / OpenMusic.Core.FlowAnalyzer.Rate >= Math.Min(Heard, length / 2);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return false;
        }
    }
}
