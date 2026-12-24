using System.Buffers.Binary;
using OpenMusic.Core;
using OpenMusic.Core.Support;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;
using Windows.Storage.Streams;

namespace OpenMusic.App.Services;

/// <summary>
/// Decodes songs for Flow's beat analysis (<see cref="FlowAnalyzer"/>) with Media Foundation's transcoder: mono 16-bit
/// PCM at 11 025 Hz in memory. A file (a download, the demo's songs) is decoded whole; a stream from two pieces, its
/// first 45 s and its last 60 s, in whole segments as on the iPhone (<see cref="FlowAudio.PiecesOf"/>). The transcoder
/// seeks, so only those parts of the stream are fetched, through the same <see cref="HttpRangeStream"/> playback uses. HLS
/// isn't measured. Runs on the thread pool.
/// </summary>
public sealed class FlowDecoder(IStreamResolver resolver) : IFlowDecoder
{
#if DEBUG
    /// <summary>Self-test: no song can be measured.</summary>
    internal static bool TestFails { get; set; }
#endif

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, PlayableStream> _opened = new();

    /// <summary>The stream a song was measured from last, for the pieces around a chosen place: they aren't worth asking the
    /// service for.</summary>
    public PlayableStream? StreamOf(Track track) => _opened.GetValueOrDefault(track.Id);

    public async Task<FlowAudio?> DecodeAsync(Track track, CancellationToken ct)
    {
#if DEBUG
        if (TestFails) return null;
#endif
        var stream = await resolver.ResolveStreamAsync(track, false, ct).ConfigureAwait(false);
        if (_opened.Count > 100) _opened.Clear();
        _opened[track.Id] = stream;
        if (OwnAudio.IsOwn(stream) && stream.Duration > LongFile)
        {
            using var own = OwnAudio.Open(stream);
            var (start, end) = await PiecesAsync(own, FlowAnalyzer.IntroPiece, stream.Duration.Value - FlowAnalyzer.TailPiece, null, ct).ConfigureAwait(false);
            return new FlowAudio.Pieces(start, end, stream.Duration.Value - FlowAnalyzer.TailPiece, stream.Duration) { AudioId = stream.AudioId };
        }
        if (stream.Url.IsFile)
        {
            using var input = await OpenAsync(stream).ConfigureAwait(false);
            return new FlowAudio.Whole(await TranscodeAsync(input, null, null, ct).ConfigureAwait(false)) { AudioId = stream.AudioId };
        }
        if (stream.MimeType?.Contains("mpegurl", StringComparison.OrdinalIgnoreCase) == true) return null;
        using var source = await MediaPlaybackEngine.OpenHttpStreamAsync(stream, ct).ConfigureAwait(false);
        var (introEnd, tailStart, length) = FlowAudio.PiecesOf(source.Segments, stream.Duration ?? track.Duration);
        var intro = await TranscodeAsync(source.CloneStream(), null, TimeSpan.FromSeconds(introEnd), ct).ConfigureAwait(false);
        var tail = tailStart is { } from
            ? await TranscodeAsync(source.CloneStream(), TimeSpan.FromSeconds(from), PassEnd(stream.AudioId ?? track.Id), ct).ConfigureAwait(false)
            : null;
        return new FlowAudio.Pieces(intro, tail, tailStart, length) { AudioId = stream.AudioId, IsRealLength = source.Segments is not null };
    }

    /// <summary>Of a file of the listener's that is longer (seconds) only the two ends are decoded: whole, a mix of hours would
    /// take minutes and hundreds of MB.</summary>
    internal const double LongFile = 20 * 60;

    /// <summary>The two ends of a long file.</summary>
    internal static async Task<(float[] Start, float[] End)> PiecesAsync(IRandomAccessStream file, double until, double from, TimeSpan? stop, CancellationToken ct) =>
        (await TranscodeAsync(file.CloneStream(), null, TimeSpan.FromSeconds(until), ct).ConfigureAwait(false),
            await TranscodeAsync(file.CloneStream(), TimeSpan.FromSeconds(from), stop, ct).ConfigureAwait(false));

    /// <summary>A file on this PC, to decode it.</summary>
    internal static async Task<IRandomAccessStream> OpenAsync(PlayableStream stream) =>
        OwnAudio.IsOwn(stream) ? OwnAudio.Open(stream) : await (await StorageFile.GetFileFromPathAsync(stream.Url.LocalPath)).OpenReadAsync();

    /// <summary>A piece of the song for a place chosen in it, from the file or the link there is: nothing is looked up. What
    /// it gives lies where the whole song decoded has it (measured with drum tracks, files and links: AAC and MP3 on the
    /// sample, Opus 6 ms before). Null: HLS.</summary>
    public async Task<float[]?> DecodeAsync(PlayableStream stream, double from, double to, CancellationToken ct)
    {
#if DEBUG
        if (TestFails) return null;
#endif
        TimeSpan? start = from > 0 ? TimeSpan.FromSeconds(from) : null;
        var stop = TimeSpan.FromSeconds(stream.AudioId is { } id && PassEnd(id) is { } pass && pass.TotalSeconds > from ? Math.Min(to, pass.TotalSeconds) : to);
        if (stream.Url.IsFile)
        {
            using var input = await OpenAsync(stream).ConfigureAwait(false);
            return await TranscodeAsync(input, start, stop, ct).ConfigureAwait(false);
        }
        if (stream.MimeType?.Contains("mpegurl", StringComparison.OrdinalIgnoreCase) == true) return null;
        using var source = await MediaPlaybackEngine.OpenHttpStreamAsync(stream, ct).ConfigureAwait(false);
        return await TranscodeAsync(source.CloneStream(), start, stop, ct).ConfigureAwait(false);
    }

    /// <summary>Where the song ends in a file that holds it several times; null: where the file ends.</summary>
    internal static TimeSpan? PassEnd(string audioId) => LoopedUploads.Shared.Pass(audioId) is { } pass ? TimeSpan.FromSeconds(pass) : null;

    /// <summary>The stream (from <paramref name="start"/> to <paramref name="stop"/>) as mono float samples at
    /// <see cref="FlowAnalyzer.Rate"/>.</summary>
    internal static async Task<float[]> TranscodeAsync(IRandomAccessStream input, TimeSpan? start, TimeSpan? stop, CancellationToken ct)
    {
        var profile = MediaEncodingProfile.CreateWav(AudioEncodingQuality.Low);
        profile.Audio = AudioEncodingProperties.CreatePcm((uint)FlowAnalyzer.Rate, 1, 16);
        profile.Video = null;
        var transcoder = new MediaTranscoder { AlwaysReencode = true };
        if (start is { } from) transcoder.TrimStartTime = from;
        if (stop is { } to) transcoder.TrimStopTime = to;
        using var output = new InMemoryRandomAccessStream();
        var prepared = await transcoder.PrepareStreamTranscodeAsync(input, output, profile);
        if (!prepared.CanTranscode) throw new InvalidOperationException($"can't decode ({prepared.FailureReason})");
        await prepared.TranscodeAsync().AsTask(ct);
        output.Seek(0);
        var bytes = new byte[output.Size];
        using (var reader = new DataReader(output.GetInputStreamAt(0)))
        {
            await reader.LoadAsync((uint)bytes.Length);
            reader.ReadBytes(bytes);
        }
        return Samples(bytes);
    }

    /// <summary>The 16-bit samples of a WAV file's data chunk, as floats.</summary>
    internal static float[] Samples(ReadOnlySpan<byte> wav)
    {
        var offset = 12;
        while (offset + 8 <= wav.Length)
        {
            var id = wav.Slice(offset, 4);
            var size = BinaryPrimitives.ReadInt32LittleEndian(wav[(offset + 4)..]);
            offset += 8;
            if (id.SequenceEqual("data"u8))
            {
                // The sink may leave the size open (0 or -1) when it couldn't go back: the rest of the file.
                var count = size <= 0 || offset + size > wav.Length ? wav.Length - offset : size;
                var samples = new float[count / 2];
                for (var i = 0; i < samples.Length; i++) samples[i] = BinaryPrimitives.ReadInt16LittleEndian(wav[(offset + i * 2)..]) / 32768f;
                return samples;
            }
            offset += Math.Max(0, size) + (size & 1);
        }
        throw new InvalidOperationException("no audio in the decoded file");
    }
}
