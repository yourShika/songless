using System.Buffers.Binary;

namespace OpenMusic.Core.Library;

/// <summary>A listener's music file, read only (docs/own-files.md): its length, and n bytes from any place, through one small
/// window so that going from frame to frame isn't a read each. Not for several threads at once.</summary>
/// <param name="stream">One that can seek. It is closed with this.</param>
public sealed class OwnBytes(Stream stream) : IDisposable
{
    private const int Window = 64 * 1024;
    private readonly byte[] _window = new byte[(int)Math.Clamp(stream.Length, 1, Window)];
    private long _at;
    private int _there;

    public long Length { get; } = stream.Length;

    /// <summary>Other programs may go on renaming, changing and deleting the file meanwhile.</summary>
    public static OwnBytes Open(string path) =>
        new(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 1, FileOptions.RandomAccess));

    /// <summary>An error of a file as one of the same kind that doesn't tell its name or folder: messages end up in logs.</summary>
    public static Exception Nameless(Exception error) => error switch
    {
        FileNotFoundException => new FileNotFoundException("The file isn't there."),
        DirectoryNotFoundException => new DirectoryNotFoundException("The file's folder isn't there."),
        UnauthorizedAccessException => new UnauthorizedAccessException("The file may not be read."),
        _ => new IOException($"The file can't be read (0x{error.HResult:X8}).", error.HResult),
    };

    public static OwnBytes Of(byte[] bytes) => new(new MemoryStream(bytes, writable: false));

    /// <summary>Fills all of <paramref name="into"/> from <paramref name="at"/> on; false when the file doesn't have that much.</summary>
    public bool Fill(long at, Span<byte> into)
    {
        if (at < 0 || at > Length - into.Length) return false;
        if (into.Length > _window.Length) return ReadAt(at, into) == into.Length;
        if (at < _at || at + into.Length > _at + _there)
        {
            (_at, _there) = (at, 0);
            _there = ReadAt(at, _window.AsSpan(0, (int)Math.Min(_window.Length, Length - at)));
            if (_there < into.Length) return false;
        }
        _window.AsSpan((int)(at - _at), into.Length).CopyTo(into);
        return true;
    }

    /// <summary>A piece on its own; null when the file doesn't have that much. The caller has checked its size.</summary>
    public byte[]? Piece(long at, long length)
    {
        if (length < 0 || at < 0 || at > Length - length || length > int.MaxValue) return null;
        var piece = new byte[length];
        return Fill(at, piece) ? piece : null;
    }

    /// <summary>The next place with this byte; <paramref name="end"/> when there is none before it.</summary>
    internal long Next(byte wanted, long at, long end)
    {
        Span<byte> one = stackalloc byte[1];
        while (at < end && Fill(at, one))
        {
            var here = _window.AsSpan((int)(at - _at), (int)(Math.Min(_at + _there, end) - at));
            if (here.IndexOf(wanted) is >= 0 and var found) return at + found;
            at += here.Length;
        }
        return end;
    }

    private int ReadAt(long at, Span<byte> into)
    {
        stream.Position = at;
        return stream.ReadAtLeast(into, into.Length, throwOnEndOfStream: false);
    }

    internal bool Is(long at, ReadOnlySpan<byte> bytes)
    {
        Span<byte> there = stackalloc byte[bytes.Length];
        return Fill(at, there) && there.SequenceEqual(bytes);
    }

    // Numbers in the headers; what isn't there ends the file as damaged.
    internal byte Byte(long at)
    {
        Span<byte> b = stackalloc byte[1];
        return Fill(at, b) ? b[0] : throw new OwnFactsException(OwnProblem.Damaged);
    }

    internal int Big16(long at)
    {
        Span<byte> b = stackalloc byte[2];
        return Fill(at, b) ? BinaryPrimitives.ReadUInt16BigEndian(b) : throw new OwnFactsException(OwnProblem.Damaged);
    }

    internal long Big32(long at)
    {
        Span<byte> b = stackalloc byte[4];
        return Fill(at, b) ? BinaryPrimitives.ReadUInt32BigEndian(b) : throw new OwnFactsException(OwnProblem.Damaged);
    }

    /// <summary>One that doesn't fit is larger than any file: the largest number.</summary>
    internal long Big64(long at)
    {
        Span<byte> b = stackalloc byte[8];
        return !Fill(at, b) ? throw new OwnFactsException(OwnProblem.Damaged) : BinaryPrimitives.ReadUInt64BigEndian(b) is <= long.MaxValue and var n ? (long)n : long.MaxValue;
    }

    internal int Little16(long at)
    {
        Span<byte> b = stackalloc byte[2];
        return Fill(at, b) ? BinaryPrimitives.ReadUInt16LittleEndian(b) : throw new OwnFactsException(OwnProblem.Damaged);
    }

    internal long Little32(long at)
    {
        Span<byte> b = stackalloc byte[4];
        return Fill(at, b) ? BinaryPrimitives.ReadUInt32LittleEndian(b) : throw new OwnFactsException(OwnProblem.Damaged);
    }

    internal long Little64(long at)
    {
        Span<byte> b = stackalloc byte[8];
        return !Fill(at, b) ? throw new OwnFactsException(OwnProblem.Damaged) : BinaryPrimitives.ReadUInt64LittleEndian(b) is <= long.MaxValue and var n ? (long)n : long.MaxValue;
    }

    public void Dispose() => stream.Dispose();
}
