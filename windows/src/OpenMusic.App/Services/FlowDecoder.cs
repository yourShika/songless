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
/// first 45 s and its last 60 s (the transcoder seeks, so only those parts of the stream are fetched, through the same
/// <see cref="HttpRangeStream"/> playback uses). HLS isn't measured. Runs on the thread pool.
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
        if (stream.Url.IsFile)
        {
            var file = await StorageFile.GetFileFromPathAsync(stream.Url.LocalPath);
            using var input = await file.OpenReadAsync();
            return new FlowAudio.Whole(await TranscodeAsync(input, null, null, ct).ConfigureAwait(false)) { AudioId = stream.AudioId };
        }
        if (stream.MimeType?.Contains("mpegurl", StringComparison.OrdinalIgnoreCase) == true) return null;
        var length = stream.Duration ?? track.Duration;
        using var source = await MediaPlaybackEngine.OpenHttpStreamAsync(stream, ct).ConfigureAwait(false);
        var intro = await TranscodeAsync(source.CloneStream(), null, TimeSpan.FromSeconds(FlowAnalyzer.IntroPiece), ct).ConfigureAwait(false);
        float[]? tail = null;
        double? tailStart = null;
        if (length is { } total && total > FlowAnalyzer.IntroPiece + 1)
        {
            tailStart = Math.Max(0, total - FlowAnalyzer.TailPiece);
            tail = await TranscodeAsync(source.CloneStream(), TimeSpan.FromSeconds(tailStart.Value), PassEnd(stream.AudioId ?? track.Id), ct).ConfigureAwait(false);
        }
        return new FlowAudio.Pieces(intro, tail, tailStart, length) { AudioId = stream.AudioId };
    }

    /// <summary>A piece of the song for a place chosen in it, from the file or the link there is: nothing is looked up. The
    /// transcoder begins on the sample asked for (measured with a click track, files and streams, AAC, MP3 and Opus), where the
    /// whole song decoded has it too. Null: HLS.</summary>
    public async Task<float[]?> DecodeAsync(PlayableStream stream, double from, double to, CancellationToken ct)
    {
#if DEBUG
        if (TestFails) return null;
#endif
        TimeSpan? start = from > 0 ? TimeSpan.FromSeconds(from) : null;
        var stop = TimeSpan.FromSeconds(stream.AudioId is { } id && PassEnd(id) is { } pass && pass.TotalSeconds > from ? Math.Min(to, pass.TotalSeconds) : to);
        if (stream.Url.IsFile)
        {
            var file = await StorageFile.GetFileFromPathAsync(stream.Url.LocalPath);
            using var input = await file.OpenReadAsync();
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
