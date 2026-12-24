using System.Buffers.Binary;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace OpenMusic.Core.Library;

/// <summary>An AIFF file read as the WAV with the same sound, for players that only know that one (Media Foundation): a
/// header of its own, and the samples with their bytes turned around. The file stays as it is.</summary>
public sealed class AiffAsWav
{
    private readonly byte[] _header;
    private readonly long _at, _size;
    private readonly int _width;
    private readonly bool _turns, _isSigned8;

    private AiffAsWav(long at, long size, int channels, int rate, int width, bool turns, bool isFloat)
    {
        (_at, _size, _width, _turns, _isSigned8) = (at, size, width, turns && width > 1, width == 1);
        _header = new byte[44];
        var h = _header.AsSpan();
        "RIFF"u8.CopyTo(h);
        BinaryPrimitives.WriteUInt32LittleEndian(h[4..], (uint)Math.Min(uint.MaxValue, size + 36));
        "WAVEfmt "u8.CopyTo(h[8..]);
        BinaryPrimitives.WriteInt32LittleEndian(h[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(h[20..], (short)(isFloat ? 3 : 1));
        BinaryPrimitives.WriteInt16LittleEndian(h[22..], (short)channels);
        BinaryPrimitives.WriteInt32LittleEndian(h[24..], rate);
        BinaryPrimitives.WriteInt32LittleEndian(h[28..], rate * channels * width);
        BinaryPrimitives.WriteInt16LittleEndian(h[32..], (short)(channels * width));
        BinaryPrimitives.WriteInt16LittleEndian(h[34..], (short)(width * 8));
        "data"u8.CopyTo(h[36..]);
        BinaryPrimitives.WriteUInt32LittleEndian(h[40..], (uint)Math.Min(uint.MaxValue, size));
    }

    /// <summary>The WAV's length.</summary>
    public long Length => _header.Length + _size;

    /// <summary>Null: not an AIFF, or one with compressed sound.</summary>
    public static AiffAsWav? Of(Stream file)
    {
        var head = new byte[12];
        file.Position = 0;
        if (file.ReadAtLeast(head, 12, throwOnEndOfStream: false) < 12 || !head.AsSpan(0, 4).SequenceEqual("FORM"u8)) return null;
        var isC = head.AsSpan(8, 4).SequenceEqual("AIFC"u8);
        if (!isC && !head.AsSpan(8, 4).SequenceEqual("AIFF"u8)) return null;
        (int Channels, int Rate, int Width, bool Turns, bool IsFloat)? sound = null;
        (long At, long Size)? data = null;
        var chunk = new byte[8];
        for (long at = 12; at + 8 <= file.Length;)
        {
            file.Position = at;
            file.ReadExactly(chunk);
            long size = BinaryPrimitives.ReadUInt32BigEndian(chunk.AsSpan(4));
            if (chunk.AsSpan(0, 4).SequenceEqual("COMM"u8))
            {
                var said = new byte[(int)Math.Min(size, 22)];
                if (size < (isC ? 22 : 18) || file.ReadAtLeast(said, said.Length, throwOnEndOfStream: false) < said.Length || (sound = Sound(said, isC)) is null) return null;
            }
            else if (chunk.AsSpan(0, 4).SequenceEqual("SSND"u8))
            {
                if (file.ReadAtLeast(chunk.AsSpan(0, 4), 4, throwOnEndOfStream: false) < 4) return null;
                long skip = BinaryPrimitives.ReadUInt32BigEndian(chunk);
                data = (at + 16 + skip, Math.Min(size - 8 - skip, file.Length - at - 16 - skip));
            }
            at += 8 + size + (size & 1);
        }
        if (sound is not { } s || data is not { } d || d.Size <= 0) return null;
        var frame = s.Channels * s.Width;
        return new AiffAsWav(d.At, d.Size - d.Size % frame, s.Channels, s.Rate, s.Width, s.Turns, s.IsFloat);
    }

    private static (int, int, int, bool, bool)? Sound(ReadOnlySpan<byte> comm, bool isC)
    {
        int channels = BinaryPrimitives.ReadInt16BigEndian(comm), bits = BinaryPrimitives.ReadInt16BigEndian(comm[6..]);
        // An 80-bit float: an exponent and 64 bits of a whole number.
        var exponent = (BinaryPrimitives.ReadUInt16BigEndian(comm[8..]) & 0x7FFF) - 16383 - 63;
        var rate = BinaryPrimitives.ReadUInt64BigEndian(comm[10..]) * Math.Pow(2, exponent);
        var kind = isC ? Encoding.ASCII.GetString(comm[18..22]) : "NONE";
        (bool Turns, bool IsFloat, int Bits)? how = kind switch
        {
            "NONE" or "twos" => (true, false, bits), "sowt" => (false, false, bits), "in24" => (true, false, 24), "in32" => (true, false, 32),
            "fl32" or "FL32" => (true, true, 32), "fl64" or "FL64" => (true, true, 64), _ => null,
        };
        if (how is not { Bits: > 0 and <= 64 } h || h is { IsFloat: false, Bits: > 32 } || channels is < 1 or > 8 || rate is not (>= 1 and <= 1_000_000)) return null;
        return (channels, (int)Math.Round(rate), (h.Bits + 7) / 8, h.Turns, h.IsFloat);
    }

    /// <summary>Bytes of the WAV from <paramref name="at"/> on; 0 at its end.</summary>
    public async ValueTask<int> ReadAsync(SafeFileHandle file, Memory<byte> into, long at, CancellationToken ct = default)
    {
        if (into.Length == 0 || at >= Length) return 0;
        if (at < _header.Length)
        {
            var count = (int)Math.Min(into.Length, _header.Length - at);
            _header.AsMemory((int)at, count).CopyTo(into);
            return count;
        }
        // Whole samples, also when only a part of one is asked for.
        var from = at - _header.Length;
        var skip = (int)(from % _width);
        var want = (int)Math.Min(Math.Min(into.Length, 1 << 20), _size - from);
        var bytes = new byte[(skip + want + _width - 1) / _width * _width];
        var there = 0;
        while (there < bytes.Length && await RandomAccess.ReadAsync(file, bytes.AsMemory(there), _at + from - skip + there, ct).ConfigureAwait(false) is > 0 and var read) there += read;
        there -= there % _width;
        if (_turns)
            for (var i = 0; i < there; i += _width) bytes.AsSpan(i, _width).Reverse();
        // One byte a sample: signed in AIFF, not in WAV.
        else if (_isSigned8)
            for (var i = 0; i < there; i++) bytes[i] ^= 0x80;
        var got = Math.Min(want, there - skip);
        if (got <= 0) return 0;
        bytes.AsMemory(skip, got).CopyTo(into);
        return got;
    }
}
