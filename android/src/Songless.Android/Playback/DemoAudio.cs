using System.Buffers.Binary;
using OpenMusic.Core;
using OpenMusic.Core.Mock;
using Track = OpenMusic.Core.Track;

namespace Songless.Droid.Playback;

/// <summary>For the demo: every song is a soft, generated arpeggio over a beat of its own, as long as the song, so real sound goes through the
/// player without any network (the Windows app's MockAudioResolver).</summary>
/// <param name="measures">It feeds the measuring of beats and silence, not the player.</param>
public sealed class DemoAudio(string folder, bool measures = false) : IStreamResolver
{
    private const int Rate = 11025;

    // For the tests (DemoCommands): a stream that comes late (s), one that doesn't come, the connection gone, and songs whose
    // beat can't be measured.
    public static double Late { get; set; }
    public static bool Fails { get; set; }
    /// <summary>What fails is only the server for a moment, not the song.</summary>
    public static bool Passing { get; set; }
    public static bool Offline { get; set; }
    public static bool NoBeats { get; set; }
    /// <summary>A server on the PC that has the same songs (adb reverse): the player gets them from there, as from a service.</summary>
    public static string? Server { get; set; }
    /// <summary>Songs their service has no sound of, by their id.</summary>
    public static System.Collections.Concurrent.ConcurrentDictionary<string, bool> Broken { get; } = new(StringComparer.Ordinal);

    public async Task<PlayableStream> ResolveStreamAsync(Track track, bool forceRefresh, CancellationToken ct)
    {
        if (measures && NoBeats) throw ProviderException.Unplayable("demo: not to be measured");
        if (!measures)
        {
            if (Late > 0) await Task.Delay(TimeSpan.FromSeconds(Late), ct);
            if (Offline) throw ProviderException.Network("demo: offline");
            if (Broken.ContainsKey(track.Id)) throw new OpenMusic.Providers.SoundCloud.SoundCloudUnavailable(OpenMusic.Providers.SoundCloud.SoundCloudUnavailableReason.Missing);
            if (Fails && Passing) throw ProviderException.Server(503, "demo: the server has a moment");
            if (Fails) throw ProviderException.Unplayable("demo: this stream fails");
        }
        var seconds = Math.Clamp(track.Duration ?? 200, 5, 900);
        var path = Path.Combine(folder, $"{SeededRandom.Fnv1a(track.Id):x16}-{(int)seconds}-beat.wav");
        if (!File.Exists(path)) await Task.Run(() => Write(path, track.Id, seconds), ct);
        if (!measures && Server is { } server) return new PlayableStream(new Uri($"{server}/{Path.GetFileName(path)}")) { Duration = seconds, MimeType = "audio/mp4" };
        return new PlayableStream(new Uri("file://" + path)) { Duration = seconds, MimeType = "audio/wav" };
    }

    private void Write(string path, string seed, double seconds)
    {
        Directory.CreateDirectory(folder);
        var samples = (int)(seconds * Rate);
        var data = new byte[44 + samples * 2];
        var span = data.AsSpan();
        "RIFF"u8.CopyTo(span);
        BinaryPrimitives.WriteInt32LittleEndian(span[4..], 36 + samples * 2);
        "WAVEfmt "u8.CopyTo(span[8..]);
        BinaryPrimitives.WriteInt32LittleEndian(span[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(span[20..], 1);
        BinaryPrimitives.WriteInt16LittleEndian(span[22..], 1);
        BinaryPrimitives.WriteInt32LittleEndian(span[24..], Rate);
        BinaryPrimitives.WriteInt32LittleEndian(span[28..], Rate * 2);
        BinaryPrimitives.WriteInt16LittleEndian(span[32..], 2);
        BinaryPrimitives.WriteInt16LittleEndian(span[34..], 16);
        "data"u8.CopyTo(span[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(span[40..], samples * 2);
        var root = 196.0 * Math.Pow(2, new SeededRandom(SeededRandom.Fnv1a("tone-" + seed)).Int(0, 7) / 12.0);
        var eighth = 30.0 / (116 + 2 * new SeededRandom(SeededRandom.Fnv1a("beat-" + seed)).Int(0, 6));
        int[][] chords = [[0, 4, 7, 12], [7, 11, 14, 19], [9, 12, 16, 21], [5, 9, 12, 17]];
        for (var i = 0; i < samples; i++)
        {
            var t = (double)i / Rate;
            var step = (int)(t / eighth);
            var f = root * Math.Pow(2, chords[step / 8 % 4][step % 4] / 12.0);
            var fade = Math.Min(1, Math.Min(t / 0.8, (seconds - t) / 1.5));
            var since = t - step * eighth;
            var v = 0.16 * Math.Exp(-since * 7) * Math.Sin(2 * Math.PI * f * t);
            // A drum on the beats, a little harder on each bar's first.
            if (step % 2 == 0) v += (step % 8 == 0 ? 0.4 : 0.28) * Math.Exp(-since * 18) * Math.Sin(2 * Math.PI * (50 + 60 * Math.Exp(-since * 40)) * since);
            v *= fade;
            BinaryPrimitives.WriteInt16LittleEndian(span[(44 + i * 2)..], (short)(v * short.MaxValue));
        }
        // The player and the measuring may both make it at once.
        var making = $"{path}.{(measures ? "m" : "p")}.tmp";
        File.WriteAllBytes(making, data);
        File.Move(making, path, true);
    }
}
