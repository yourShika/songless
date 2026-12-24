using AndroidX.Media3.DataSource;
using Songless.Mobile.Audio;
using JObject = Java.Lang.Object;

namespace Songless.Droid.Playback;

/// <summary>Lets ExoPlayer read a song through <see cref="HttpRangeStream"/>: one reader per opening, each from where
/// ExoPlayer asks. Runs on ExoPlayer's loading thread, which may wait.</summary>
public sealed class StreamSource(Func<HttpRangeStream> take, Android.Net.Uri uri, SongStart start) : BaseDataSource(true)
{
    private HttpRangeStream? _stream;
    private bool _open;
    private long _at;

    public override Android.Net.Uri? Uri => uri;

    public override long Open(DataSpec? spec)
    {
        TransferInitializing(spec);
        _stream = take();
        var from = spec!.Position;
        if (from > _stream.Length) throw new Java.IO.EOFException();
        _stream.Position = _at = from;
        _open = true;
        TransferStarted(spec);
        return spec.Length >= 0 ? Math.Min(spec.Length, _stream.Length - from) : _stream.Length - from;
    }

    public override int Read(byte[]? buffer, int offset, int length)
    {
        if (length == 0) return 0;
        try
        {
            var read = _stream!.Read(buffer!, offset, length);
            if (read <= 0) return -1; // C.RESULT_END_OF_INPUT
            start.Take(_at, buffer.AsSpan(offset, read));
            _at += read;
            BytesTransferred(read);
            return read;
        }
        catch (Exception e) when (e is not Java.Lang.Throwable)
        {
            throw new Java.IO.IOException(e.Message);
        }
    }

    public override void Close()
    {
        _stream?.Dispose();
        _stream = null;
        if (!_open) return;
        _open = false;
        TransferEnded();
    }

    public sealed class Factory(HttpRangeStream first, Android.Net.Uri uri, SongStart start) : JObject, IDataSourceFactory
    {
        private int _taken;

        /// <summary>The first opening reads on in the answer that is already there.</summary>
        private HttpRangeStream Take() => Interlocked.Exchange(ref _taken, 1) == 0 ? first : first.Clone();

        public IDataSource CreateDataSource() => new StreamSource(Take, uri, start);
    }
}

/// <summary>A song's first bytes as the player reads them past (<see cref="Mp3Header"/>): nothing is fetched for them.</summary>
public sealed class SongStart
{
    private readonly byte[] _bytes = new byte[16 * 1024];
    private int _have;

    /// <summary>Loading thread.</summary>
    public void Take(long at, ReadOnlySpan<byte> read)
    {
        lock (_bytes)
        {
            if (at != _have || _have == _bytes.Length) return;
            read = read[..Math.Min(read.Length, _bytes.Length - _have)];
            read.CopyTo(_bytes.AsSpan(_have));
            _have += read.Length;
        }
    }

    public Mp3Header? Mp3()
    {
        lock (_bytes) return Mp3Header.Of(_bytes.AsSpan(0, _have));
    }

    public static Mp3Header? Mp3(string file)
    {
        try
        {
            using var stream = File.OpenRead(file);
            // (a cover may come first)
            Span<byte> head = stackalloc byte[10];
            if (stream.Read(head) == 10 && head[..3].SequenceEqual("ID3"u8)) stream.Position = 10 + (head[6] << 21 | head[7] << 14 | head[8] << 7 | head[9]) + ((head[5] & 0x10) != 0 ? 10 : 0);
            else stream.Position = 0;
            var bytes = new byte[2048];
            return Mp3Header.Of(bytes.AsSpan(0, stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}
