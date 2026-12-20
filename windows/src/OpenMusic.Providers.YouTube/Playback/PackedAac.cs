namespace OpenMusic.Providers.YouTube.Playback;

/// <summary>A piece of an HLS stream that is bare AAC ("packed audio": an ID3 tag with the time, then ADTS frames). YouTube
/// sends its pieces like this as application/octet-stream, under a name ending in .ts.</summary>
public static class PackedAac
{
    public const string MimeType = "audio/aac";

    public static bool Is(ReadOnlySpan<byte> piece)
    {
        while (piece.Length >= 10 && piece[..3].SequenceEqual("ID3"u8))
        {
            // Seven bits a byte; the tag's own ten bytes aren't counted.
            var size = 10 + ((piece[6] & 0x7F) << 21 | (piece[7] & 0x7F) << 14 | (piece[8] & 0x7F) << 7 | piece[9] & 0x7F);
            if (size >= piece.Length) return false;
            piece = piece[size..];
        }
        // ADTS: twelve set bits, then the layer, which is always 0 (MP3's never is).
        return piece.Length >= 2 && piece[0] == 0xFF && (piece[1] & 0xF6) == 0xF0;
    }
}
