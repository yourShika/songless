using OpenMusic.Providers.YouTube.Playback;
using Windows.Media.Core;
using Windows.Storage;

namespace OpenMusic.App.Services;

/// <summary>A song file from another device, made ready for this PC's player before it counts as downloaded.</summary>
internal static class ReceivedSong
{
    /// <summary>How much of the end is decoded, and how much of that must be there, s.</summary>
    private const double Tail = 10, Heard = 3;

    /// <summary>The file to keep, beside <paramref name="part"/>: fragments written flat, as this PC's own downloads are, or the
    /// file as it came when only that plays. Null when neither does.</summary>
    /// <param name="seconds">How long the song should be, when known.</param>
    public static async Task<string?> PrepareAsync(string part, string format, double? seconds, CancellationToken ct)
    {
        var file = Path.ChangeExtension(part, format);
        var plays = false;
        try
        {
            if (format == "m4a" && await Task.Run(() => Flatten(part, file), ct)) plays = await PlaysAsync(file, seconds, ct);
            if (!plays)
            {
                File.Move(part, file, overwrite: true);
                plays = await PlaysAsync(file, seconds, ct);
            }
            return plays ? file : null;
        }
        finally
        {
            if (!plays) File.Delete(file);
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
