using System.Buffers.Binary;
using System.Text;

namespace OpenMusic.Providers.YouTube.Playback;

/// <summary>A fragmented MP4 on disk written flat (<see cref="FragmentedMp4"/>). The iPhone keeps YouTube's and SoundCloud's
/// files as they come, in fragments and partly without an index, and Media Foundation may end such a file at once.</summary>
public static class FragmentedMp4File
{
    private const int MaxHeaderBox = 16 * 1024 * 1024;

    /// <summary>Writes <paramref name="source"/> flat to <paramref name="target"/>. False (and no file) when it isn't
    /// fragmented, or not in a way that is sure to keep every sample.</summary>
    public static bool Flatten(string source, string target)
    {
        using var input = File.OpenRead(source);
        if (LayoutOf(input) is not { } layout) return false;
        using var output = File.Create(target);
        output.Write(layout.Header);
        var buffer = new byte[1 << 18];
        foreach (var segment in layout.Segments)
        {
            input.Position = segment.SourceOffset;
            for (var left = segment.Length; left > 0;)
            {
                var count = (int)Math.Min(left, buffer.Length);
                input.ReadExactly(buffer, 0, count);
                output.Write(buffer, 0, count);
                left -= count;
            }
        }
        return true;
    }

    /// <summary>The file's flat view, for a reader that must leave the file as it is. Null when it isn't fragmented, or not
    /// in a way that is sure to keep every sample.</summary>
    public static FragmentedMp4.Layout? LayoutOf(Stream input)
    {
        try
        {
            return Read(input);
        }
        catch (Exception e) when (e is FormatException or ArgumentException or IndexOutOfRangeException or OverflowException or InvalidOperationException
            or EndOfStreamException)
        {
            return null;
        }
    }

    /// <summary>Makes the file at <paramref name="path"/> one every player here plays to its end: fragments are written flat, in its
    /// place. Any other file stays as it is. False when it is in fragments and can't be written flat: Media Foundation
    /// would jump to its end at once.</summary>
    public static bool Settle(string path)
    {
        if (!IsFragmented(path)) return true;
        var flat = path + ".flat";
        try
        {
            if (!Flatten(path, flat)) return false;
            File.Move(flat, path, overwrite: true);
            return true;
        }
        finally
        {
            File.Delete(flat);
        }
    }

    /// <summary>Whether a fragment (<c>moof</c>) comes among the file's boxes. Reads their headers only, up to the first one.</summary>
    public static bool IsFragmented(string path)
    {
        using var input = File.OpenRead(path);
        var header = new byte[16];
        for (long at = 0; at + 8 <= input.Length;)
        {
            input.Position = at;
            input.ReadExactly(header, 0, 8);
            long size = BinaryPrimitives.ReadUInt32BigEndian(header);
            // Not an MP4 at all (an MP3, say).
            if (at == 0 && Encoding.ASCII.GetString(header, 4, 4) != "ftyp") return false;
            if (Encoding.ASCII.GetString(header, 4, 4) == "moof") return true;
            if (size == 1)
            {
                if (at + 16 > input.Length) return false;
                input.ReadExactly(header, 8, 8);
                size = (long)BinaryPrimitives.ReadUInt64BigEndian(header.AsSpan(8));
            }
            if (size < 8 || size > input.Length - at) return false;
            at += size;
        }
        return false;
    }

    private static FragmentedMp4.Layout? Read(Stream input)
    {
        byte[]? ftyp = null, moov = null;
        FragmentedMp4.Head? head = null;
        var fragments = new List<FragmentedMp4.Fragment>();
        FragmentedMp4.Fragment? open = null;
        var header = new byte[16];
        for (long at = 0; at + 8 <= input.Length;)
        {
            input.Position = at;
            input.ReadExactly(header, 0, 8);
            long size = BinaryPrimitives.ReadUInt32BigEndian(header);
            var type = Encoding.ASCII.GetString(header, 4, 4);
            var data = at + 8;
            if (size == 1)
            {
                input.ReadExactly(header, 8, 8);
                size = (long)BinaryPrimitives.ReadUInt64BigEndian(header.AsSpan(8));
                data += 8;
            }
            else if (size == 0) size = input.Length - at;
            if (size < data - at || size > input.Length - at) return null;
            switch (type)
            {
                case "ftyp": ftyp = Box(at, size); break;
                case "moov": moov = Box(at, size); break;
                case "moof":
                    if (ftyp is null || moov is null || open is not null) return null;
                    // The time scale is the moov's own; the one of an index isn't needed.
                    head ??= new FragmentedMp4.Head(ftyp, moov, 44_100, []);
                    open = FragmentedMp4.ParseMoof(Box(at, size), at, FragmentedMp4.Defaults(head), out _);
                    break;
                case "mdat":
                    // Another track's samples, or a second run of them: not read by ParseMoof.
                    if (open is null || open.DataOffset != data || open.DataLength != at + size - data) return null;
                    fragments.Add(open);
                    open = null;
                    break;
            }
            at += size;
        }
        return head is null || fragments.Count == 0 || open is not null ? null : FragmentedMp4.Build(head, fragments);

        byte[] Box(long at, long size)
        {
            if (size > MaxHeaderBox) throw new FormatException("a header box is too large");
            var box = new byte[size];
            input.Position = at;
            input.ReadExactly(box);
            return box;
        }
    }
}
