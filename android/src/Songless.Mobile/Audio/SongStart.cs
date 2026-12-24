namespace Songless.Mobile.Audio;

/// <summary>A song's first bytes as the player reads them past (<see cref="Mp3Header"/>): nothing is fetched for them. A title
/// and a cover before the music, often longer than all that is kept here, are left out.</summary>
public sealed class SongStart
{
    private readonly byte[] _bytes = new byte[2048];
    private int _have;
    private long _from;

    /// <summary>What was read at <paramref name="at"/> of the file. Loading thread.</summary>
    public void Take(long at, ReadOnlySpan<byte> read)
    {
        lock (_bytes)
        {
            while (_have < _bytes.Length && _from + _have - at is >= 0 and var skip && skip < read.Length)
            {
                var part = read[(int)skip..];
                part = part[..Math.Min(part.Length, _bytes.Length - _have)];
                part.CopyTo(_bytes.AsSpan(_have));
                _have += part.Length;
                if (Mp3Header.TagLength(_bytes.AsSpan(0, _have)) is not (> 0 and var tag)) return;
                (_from, _have) = (_from + tag, 0);
            }
        }
    }

    public Mp3Header? Mp3()
    {
        lock (_bytes) return Mp3Header.Of(_bytes.AsSpan(0, _have));
    }

    public static Mp3Header? Mp3(string file) => Mp3(() => File.OpenRead(file));

    /// <param name="open">The file, one that can seek.</param>
    public static Mp3Header? Mp3(Func<Stream> open)
    {
        try
        {
            using var stream = open();
            var start = new SongStart();
            var bytes = new byte[start._bytes.Length];
            // (over again while a title or a cover comes first)
            for (long at = -1; at != start._from && start._from < stream.Length;)
            {
                stream.Position = at = start._from;
                start.Take(at, bytes.AsSpan(0, stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false)));
            }
            return start.Mp3();
        }
        // Only its first beats would be a little off without: nothing here may stop the song.
        catch (Exception e) when (e is not OperationCanceledException) { return null; }
    }
}
