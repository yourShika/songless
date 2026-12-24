using System.Buffers.Binary;
using System.Security.Cryptography;

namespace OpenMusic.Core.Library;

// Port of Sources/SonglessLogic/Own/OwnPrint.swift; both run Fixtures/own-prints.json: the same file is the same song on every
// device.

/// <summary>A piece of a file.</summary>
public readonly record struct OwnRange(long Start, long Length);

/// <summary>The id of a file's sound (docs/own-files.md, "The id"): it stays when the file is renamed, moved or gets other
/// tags.</summary>
public static class OwnPrint
{
    private const int Piece = 65536;
    private const int Whole = 5 * Piece;

    /// <summary>40 hex digits, lowercase; null when the file got shorter meanwhile.</summary>
    /// <param name="sound"><see cref="OwnFacts.Sound"/>.</param>
    public static string? Of(OwnBytes bytes, IReadOnlyList<OwnRange> sound)
    {
        var length = sound.Sum(r => r.Length);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData("songless-own-1\n"u8);
        Span<byte> size = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(size, length);
        hash.AppendData(size);
        var buffer = new byte[(int)Math.Min(length, Piece)];
        if (length <= Whole)
        {
            for (long at = 0; at < length; at += buffer.Length)
                if (!Append(at, (int)Math.Min(buffer.Length, length - at))) return null;
        }
        else
        {
            for (var k = 0; k < 5; k++)
                if (!Append((length - Piece) * k / 4, Piece)) return null;
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset())[..40];

        // From a place in the sound, over as many of its pieces as it takes.
        bool Append(long at, int count)
        {
            var filled = 0;
            foreach (var (start, there) in sound)
            {
                if (at >= there)
                {
                    at -= there;
                    continue;
                }
                var some = (int)Math.Min(count - filled, there - at);
                if (!bytes.Fill(start + at, buffer.AsSpan(filled, some))) return false;
                filled += some;
                at = 0;
                if (filled == count) break;
            }
            if (filled < count) return false;
            hash.AppendData(buffer, 0, count);
            return true;
        }
    }
}
