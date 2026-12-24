using Android.Media;
using Java.Nio;
using OpenMusic.Core;
using OpenMusic.Providers.YouTube.Playback;
using Songless.Mobile.Audio;

namespace Songless.Droid.Playback;

/// <summary>Decodes pieces of a song with Android's own decoder, mono and at a low rate: for Flow's beats, Skip Silence and
/// waveforms. Runs on the thread pool.</summary>
public sealed class SongAudio : ISongAudio
{
    private readonly PlayableStream _stream;
    private readonly HttpRangeStream? _http;

    private SongAudio(PlayableStream stream, HttpRangeStream? http) => (_stream, _http) = (stream, http);

    public IReadOnlyList<double>? Segments { get; private init; }

    public static async Task<ISongAudio?> OpenAsync(PlayableStream stream, CancellationToken ct)
    {
        if (stream.Url.IsFile) return new SongAudio(stream, null);
        var http = await HttpRangeStream.OpenAsync(stream.Url, stream.HttpHeaders, ct).ConfigureAwait(false);
        return new SongAudio(stream, http) { Segments = stream.MimeType?.StartsWith("audio/mp4", StringComparison.OrdinalIgnoreCase) == true ? await IndexAsync(http, ct).ConfigureAwait(false) : null };
    }

    /// <summary>The seconds of a fragmented MP4's segments, from the start of the answer that is open already.</summary>
    private static async Task<IReadOnlyList<double>?> IndexAsync(HttpRangeStream http, CancellationToken ct)
    {
        try
        {
            var head = new byte[Math.Min(64 * 1024, http.Length)];
            await http.ReadExactlyAsync(head, ct).ConfigureAwait(false);
            return FragmentedMp4.ParseHead(head, out _) is { Timescale: > 0 } index ? [.. index.Fragments.Select(f => f.Duration / (double)index.Timescale)] : null;
        }
        catch (Exception e) when (e is IOException or HttpRequestException or ArgumentException or IndexOutOfRangeException)
        {
            // Measured by the service's length then.
            return null;
        }
    }

    public unsafe float[] Decode(double from, double? to, CancellationToken ct, bool exact = false)
    {
        using var extractor = new MediaExtractor();
        // Not disposed here: the system closes it, from its own thread and now and then only after the extractor was let go. A
        // call to one that is disposed ends the app.
        var source = _http is null ? null : new StreamData(_http.Clone());
        if (source is null) extractor.SetDataSource(_stream.Url.LocalPath);
        else extractor.SetDataSource(source);
        MediaFormat? format = null;
        for (var i = 0; i < extractor.TrackCount && format is null; i++)
        {
            var one = extractor.GetTrackFormat(i);
            if (one.GetString(MediaFormat.KeyMime)?.StartsWith("audio/", StringComparison.Ordinal) != true) continue;
            extractor.SelectTrack(i);
            format = one;
        }
        if (format is null) throw new NotSupportedException("no sound in the file");
        // An MP3 has no index: a jump in it lands where the bit rate says, up to a frame (26 ms) or, with a varying one, much
        // more beside the time it then tells. Two beats would clash by that much: for them it is read from its start, and what
        // lies before the wanted place is dropped below. By the samples: the times count the silence the decoder cuts off.
        var counts = from > 0 && exact && format.GetString(MediaFormat.KeyMime) == "audio/mpeg";
        long given = 0;
        if (from > 0 && !counts) extractor.SeekTo((long)(from * 1e6), MediaExtractorSeekTo.PreviousSync);

        using var codec = MediaCodec.CreateDecoderByType(format.GetString(MediaFormat.KeyMime)!);
        codec.Configure(format, null, null, MediaCodecConfigFlags.None);
        codec.Start();
        var result = new MonoSamples(FlowAnalyzer.Rate, to is { } end ? end - from : null);
        var (rate, channels, isFloat) = (format.GetInteger(MediaFormat.KeySampleRate), format.GetInteger(MediaFormat.KeyChannelCount), false);
        using var info = new MediaCodec.BufferInfo();
        var ended = false;
        try
        {
            while (!result.IsFull)
            {
                ct.ThrowIfCancellationRequested();
                if (!ended && codec.DequeueInputBuffer(10_000) is >= 0 and var into)
                {
                    var read = extractor.ReadSampleData(codec.GetInputBuffer(into)!, 0);
                    if (read < 0)
                    {
                        codec.QueueInputBuffer(into, 0, 0, 0, MediaCodecBufferFlags.EndOfStream);
                        ended = true;
                    }
                    else
                    {
                        codec.QueueInputBuffer(into, 0, read, extractor.SampleTime, MediaCodecBufferFlags.None);
                        extractor.Advance();
                    }
                }
                var index = codec.DequeueOutputBuffer(info, 10_000);
                if (index == (int)MediaCodecInfoState.OutputFormatChanged)
                {
                    using var now = codec.OutputFormat;
                    (rate, channels) = (now.GetInteger(MediaFormat.KeySampleRate), now.GetInteger(MediaFormat.KeyChannelCount));
                    isFloat = now.ContainsKey(MediaFormat.KeyPcmEncoding) && now.GetInteger(MediaFormat.KeyPcmEncoding) == 4;
                }
                if (index < 0) continue;
                if (info.Size > 0)
                {
                    using var buffer = codec.GetOutputBuffer(index)!;
                    var data = (byte*)buffer.GetDirectBufferAddress() + info.Offset;
                    // What lies before the wanted place (a seek lands on a whole packet) is left out.
                    var skip = (int)Math.Max(0, (from - (counts ? given / (double)rate : info.PresentationTimeUs / 1e6)) * rate);
                    given += info.Size / (isFloat ? 4 : 2) / Math.Max(1, channels);
                    if (isFloat) result.Add(new ReadOnlySpan<float>(data, info.Size / 4), channels, rate, skip);
                    else result.Add(new ReadOnlySpan<short>(data, info.Size / 2), channels, rate, skip);
                }
                codec.ReleaseOutputBuffer(index, false);
                if (info.Flags.HasFlag(MediaCodecBufferFlags.EndOfStream)) break;
            }
        }
        finally
        {
            codec.Stop();
            codec.Release();
            extractor.Release();
        }
        return result.ToArray();
    }

    public void Dispose() => _http?.Dispose();

    /// <summary>Lets the extractor read through <see cref="HttpRangeStream"/>.</summary>
    private sealed class StreamData(HttpRangeStream stream) : MediaDataSource
    {
        public override long Size => stream.Length;

        public override int ReadAt(long position, byte[]? buffer, int offset, int size)
        {
            if (size == 0) return 0;
            if (position >= stream.Length) return -1;
            try
            {
                stream.Position = position;
                var read = stream.Read(buffer!, offset, size);
                return read <= 0 ? -1 : read;
            }
            catch (Exception e) when (e is not Java.Lang.Throwable)
            {
                throw new Java.IO.IOException(e.Message);
            }
        }

        public override void Close() => stream.Dispose();
    }
}
