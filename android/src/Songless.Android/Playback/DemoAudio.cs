using System.Buffers.Binary;
using OpenMusic.Core;
using OpenMusic.Core.Mock;
using Track = OpenMusic.Core.Track;

namespace Songless.Droid.Playback;

/// <summary>For the demo: every song is a soft, generated arpeggio over a beat of its own, as long as the song, so real sound goes through the
/// player without any network (the Windows app's MockAudioResolver).</summary>
public sealed class DemoAudio(string folder) : IStreamResolver
{
    private const int Rate = 11025;

    public async Task<PlayableStream> ResolveStreamAsync(Track track, bool forceRefresh, CancellationToken ct)
    {
        var seconds = Math.Clamp(track.Duration ?? 200, 5, 900);
        var path = Path.Combine(folder, $"{SeededRandom.Fnv1a(track.Id):x16}-{(int)seconds}-beat.wav");
        if (!File.Exists(path)) await Task.Run(() => Write(path, track.Id, seconds), ct);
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
        File.WriteAllBytes(path + ".tmp", data);
        File.Move(path + ".tmp", path, true);
    }
}
