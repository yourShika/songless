using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.Win32.SafeHandles;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Providers.YouTube.Playback;
using Windows.Foundation;
using Windows.Storage.Streams;

namespace OpenMusic.App.Services;

/// <summary>
/// One of the listener's music files for Media Foundation. Windows' own file source keeps others from renaming or deleting
/// the file while it plays, and takes no path of more than 260 characters; this one opens it once, lets everybody else do
/// what they like with it, and reads every clone through the same handle, so a song goes on after its file was renamed.
/// Two kinds of file are shown to Media Foundation as another: a fragmented MP4 flat (<see cref="FragmentedMp4"/>), or it
/// would jump to its end, and an AIFF, which it can't read at all, as the WAV with the same sound.
/// </summary>
public sealed partial class OwnAudio : IRandomAccessStreamWithContentType
{
    private readonly Shared _file;
    private long _position;
    private bool _closed;

    private OwnAudio(Shared file)
    {
        _file = file;
        file.Take();
    }

    /// <summary>Whether a stream is a file of the listener's (not a download, which only Songless touches).</summary>
    public static bool IsOwn(PlayableStream stream) => stream.Url.IsFile && stream.AudioId?.StartsWith(OwnSong.IdPrefix, StringComparison.Ordinal) == true;

    public static OwnAudio Open(PlayableStream stream) => Open(stream.Url.LocalPath, stream.MimeType ?? "");

    /// <summary>Opens the file, to read it only. What goes wrong is told without its name: the engine's errors go into the log.</summary>
    public static OwnAudio Open(string path, string mimeType)
    {
        try { return OpenFile(path, mimeType); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw OwnBytes.Nameless(e); }
    }

    private static OwnAudio OpenFile(string path, string mimeType)
    {
        var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.Asynchronous | FileOptions.RandomAccess);
        try
        {
            FragmentedMp4.Layout? flat = null;
            AiffAsWav? wav = null;
            if (mimeType is "audio/mp4" or Aiff)
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (mimeType == Aiff) wav = AiffAsWav.Of(stream);
                else flat = FragmentedMp4File.LayoutOf(stream);
            }
            return new OwnAudio(new Shared(handle, RandomAccess.GetLength(handle), flat, wav, wav is null ? mimeType : "audio/wav"));
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private const string Aiff = "audio/aiff";

    /// <summary>The address of a file. <see cref="Uri"/> itself takes a "%20" in a file's name for a space.</summary>
    public static Uri UriOf(string path)
    {
        var parts = path.Split('\\');
        return path.StartsWith(@"\\", StringComparison.Ordinal)
            ? new Uri("file://" + string.Join('/', parts.Skip(2).Select(Uri.EscapeDataString)))
            : new Uri($"file:///{parts[0]}/{string.Join('/', parts.Skip(1).Select(Uri.EscapeDataString))}");
    }

    /// <summary>What Media Foundation is told a format is.</summary>
    /// <param name="format">As <see cref="OwnSong.Format"/>.</param>
    public static string MimeOf(string format) => format switch
    {
        "mp3" => "audio/mpeg", "aac" => "audio/vnd.dlna.adts", "alac" or "m4a" => "audio/mp4", "flac" => "audio/flac", "wav" => "audio/wav", "aiff" => Aiff,
        "ogg" or "opus" => "audio/ogg", "wma" => "audio/x-ms-wma", "webm" => "audio/webm", "mka" => "audio/x-matroska", _ => "",
    };

    /// <summary>The open file, closed with its last reader.</summary>
    private sealed class Shared(SafeFileHandle handle, long length, FragmentedMp4.Layout? flat, AiffAsWav? wav, string mimeType)
    {
        private int _readers;
        public string MimeType => mimeType;
        private volatile bool _isBroken;
        public long Length => flat?.Length ?? wav?.Length ?? length;

        public void Take() => Interlocked.Increment(ref _readers);
        public void Leave()
        {
            if (Interlocked.Decrement(ref _readers) == 0) handle.Dispose();
        }

        public void Break()
        {
            _isBroken = true;
            handle.Dispose();
        }

        public async ValueTask<int> ReadAsync(Memory<byte> into, long at, CancellationToken ct)
        {
            if (_isBroken) throw new IOException("The file was closed.");
            if (wav is not null) return await wav.ReadAsync(handle, into, at, ct).ConfigureAwait(false);
            if (flat is null) return await RandomAccess.ReadAsync(handle, into, at, ct).ConfigureAwait(false);
            if (at >= flat.Length) return 0;
            if (at < flat.Header.Length)
            {
                var count = (int)Math.Min(into.Length, flat.Header.Length - at);
                flat.Header.AsMemory((int)at, count).CopyTo(into);
                return count;
            }
            if (flat.SegmentIndex(at) is not (>= 0 and var index)) return 0;
            var segment = flat.Segments[index];
            var within = at - segment.FlatOffset;
            return await RandomAccess.ReadAsync(handle, into[..(int)Math.Min(into.Length, segment.Length - within)], segment.SourceOffset + within, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Closes the file under everyone who still reads it.</summary>
    internal void Break() => _file.Break();

    public string ContentType => _file.MimeType;
    public bool CanRead => true;
    public bool CanWrite => false;
    public ulong Position => (ulong)_position;

    public ulong Size
    {
        get => (ulong)_file.Length;
        set => throw new NotSupportedException();
    }

    public IRandomAccessStream CloneStream() => new OwnAudio(_file);

    public IInputStream GetInputStreamAt(ulong position)
    {
        var clone = new OwnAudio(_file);
        clone.Seek(position);
        return clone;
    }

    public IOutputStream GetOutputStreamAt(ulong position) => throw new NotSupportedException();

    public void Seek(ulong position) => _position = (long)Math.Min(position, Size);

    public IAsyncOperationWithProgress<IBuffer, uint> ReadAsync(IBuffer buffer, uint count, InputStreamOptions options) =>
        AsyncInfo.Run<IBuffer, uint>(async (token, progress) =>
        {
            var bytes = new byte[(int)Math.Min(count, buffer.Capacity)];
            var filled = 0;
            while (filled < bytes.Length)
            {
                var read = await _file.ReadAsync(bytes.AsMemory(filled), _position, token).ConfigureAwait(false);
                if (read == 0) break;
                filled += read;
                _position += read;
            }
            // A buffer of our own: the caller's may not give byte access to managed code.
            return bytes.AsBuffer(0, filled);
        });

    public IAsyncOperationWithProgress<uint, uint> WriteAsync(IBuffer buffer) => throw new NotSupportedException();

    public IAsyncOperation<bool> FlushAsync() => AsyncInfo.Run(_ => Task.FromResult(true));

    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        _file.Leave();
    }
}
