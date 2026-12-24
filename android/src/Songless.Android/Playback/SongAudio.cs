using Android.Media;
using Java.Nio;
using OpenMusic.Core;
using OpenMusic.Providers.YouTube.Playback;
using Songless.Mobile.Audio;
using AndroidUri = Android.Net.Uri;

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
        if (stream.IsLocal) return new SongAudio(stream, null);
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
        if (source is null && _stream.Url.IsFile) extractor.SetDataSource(_stream.Url.LocalPath);
        else if (source is null) extractor.SetDataSource(Android.App.Application.Context, AndroidUri.Parse(_stream.Url.OriginalString)!, null);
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
        var (rate, channels, encoding) = (format.GetInteger(MediaFormat.KeySampleRate), format.GetInteger(MediaFormat.KeyChannelCount), Bits16);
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
                    encoding = now.ContainsKey(MediaFormat.KeyPcmEncoding) ? now.GetInteger(MediaFormat.KeyPcmEncoding) : Bits16;
                }
                if (index < 0) continue;
                if (info.Size > 0)
                {
                    using var buffer = codec.GetOutputBuffer(index)!;
                    var data = (byte*)buffer.GetDirectBufferAddress() + info.Offset;
                    // What lies before the wanted place (a seek lands on a whole packet) is left out.
                    var skip = (int)Math.Max(0, (from - (counts ? given / (double)rate : info.PresentationTimeUs / 1e6)) * rate);
                    given += info.Size / BytesOf(encoding) / Math.Max(1, channels);
                    if (encoding is Bits24 or Bits32) result.Add(Floats(new ReadOnlySpan<byte>(data, info.Size), BytesOf(encoding)), channels, rate, skip);
                    else if (encoding == Float) result.Add(new ReadOnlySpan<float>(data, info.Size / 4), channels, rate, skip);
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

    // android.media.AudioFormat.ENCODING_PCM_…: a file of the listener's may have more than 16 bits.
    private const int Bits16 = 2, Float = 4, Bits24 = 21, Bits32 = 22;

    private static int BytesOf(int encoding) => encoding switch
    {
        Bits16 => 2, Bits24 => 3, Float or Bits32 => 4,
        // Read as 16 bits it would be noise to everything that measures it.
        _ => throw new NotSupportedException("sound of a kind that isn't known"),
    };

    private static float[] Floats(ReadOnlySpan<byte> data, int bytes)
    {
        var all = new float[data.Length / bytes];
        for (var i = 0; i < all.Length; i++)
        {
            var one = data.Slice(i * bytes, bytes);
            all[i] = (bytes == 3 ? one[0] << 8 | one[1] << 16 | one[2] << 24 : System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(one)) / 2147483648f;
        }
        return all;
    }

    /// <summary>A file on this phone, for reading.</summary>
    public static System.IO.Stream Read(Uri address)
    {
        if (address.IsFile) return File.OpenRead(address.LocalPath);
        using var file = Android.App.Application.Context.ContentResolver!.OpenFileDescriptor(AndroidUri.Parse(address.OriginalString)!, "r") ?? throw new FileNotFoundException("no file");
        return new FileStream(new Microsoft.Win32.SafeHandles.SafeFileHandle(file.DetachFd(), ownsHandle: true), FileAccess.Read, 4096);
    }

    /// <summary>Whether this phone can play a file of the listener's: what ExoPlayer can't open is told by its format, the
    /// rest by decoding its first second.</summary>
    public static bool CanPlay(Uri address, string format, CancellationToken ct)
    {
        if (format is "aiff" or "wma") return false;
        // Plain samples need no decoder.
        if (format == "wav") return true;
        for (var isAgain = false; ; isAgain = true)
        {
            try
            {
                using var most = CancellationTokenSource.CreateLinkedTokenSource(ct);
                most.CancelAfter(TimeSpan.FromSeconds(10));
                using var audio = new SongAudio(new PlayableStream(address), null);
                return audio.Decode(0, 1, most.Token).Length > 0;
            }
            // Android stops an app in the background for minutes, and the time goes on meanwhile: that says nothing about the file.
            catch (OperationCanceledException) when (!ct.IsCancellationRequested && !isAgain) { }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                Songless.Mobile.App.Log.Info($"own files: {format} can't be decoded here ({e.GetType().Name})");
                return false;
            }
        }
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
