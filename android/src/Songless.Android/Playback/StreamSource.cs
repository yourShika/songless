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
