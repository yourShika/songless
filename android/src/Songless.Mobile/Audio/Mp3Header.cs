using System.Buffers.Binary;

namespace Songless.Mobile.Audio;

/// <summary>
/// What an MP3's first frame says about its silent start and end ("Info" or "Xing", with LAME's part), and by how much the
/// player's clock is beside the song for it. ExoPlayer drops the silent start where it opened the song and nowhere else, and
/// leaves both out of the length it reckons places in the file by, so a jump also lands beside by a share of its place: up to
/// 0.05 s towards the end. Nobody hears that in one song; two beats clash by it. (Measured with click tracks in what
/// the phone puts out.)
/// </summary>
/// <param name="Delay">The silence before the song (s).</param>
/// <param name="Drift">How much further on than it says a jump out of what is loaded lands, for each second of its place.</param>
/// <param name="IsVarying">Its bit rate varies.</param>
public readonly record struct Mp3Header(double Delay, double Drift, int Rate, bool IsVarying)
{
    /// <summary>What the decoder drops of the song at its start besides (samples).</summary>
    private const int Decoder = 529;

    /// <summary>How far on the song is (s) against the clock of a player that began at its start.</summary>
    public double FromStart => (double)Decoder / Rate;
    /// <summary>After a jump to <paramref name="seconds"/> (null: inside what was loaded).</summary>
    public double AfterJump(double? seconds) => (seconds ?? 0) * Drift - Delay;
    /// <summary>In a player opened there: it drops the silence of the start there.</summary>
    public double OpenedAt(double seconds) => FromStart + seconds * Drift;

    /// <summary>How long the title and the cover before the music are, when the file begins with them, else 0.</summary>
    public static int TagLength(ReadOnlySpan<byte> file) => file.Length < 10 || !file[..3].SequenceEqual("ID3"u8) ? 0
        : 10 + ((file[6] & 127) << 21 | (file[7] & 127) << 14 | (file[8] & 127) << 7 | file[9] & 127) + ((file[5] & 0x10) != 0 ? 10 : 0);

    /// <param name="file">The file's first bytes. Null: no such frame, or it says nothing of silence; the clock is right then.</param>
    public static Mp3Header? Of(ReadOnlySpan<byte> file)
    {
        // Before it: the title and the cover.
        while (TagLength(file) is > 0 and var size)
        {
            if (size >= file.Length) return null;
            file = file[size..];
        }
        if (file.Length < 200 || file[0] != 0xFF || (file[1] & 0xE6) != 0xE2) return null; // layer III
        var version = file[1] >> 3 & 3;
        if (version == 1 || (file[2] >> 2 & 3) is not (< 3 and var speed)) return null;
        var rate = new[] { 44100, 48000, 32000 }[speed] >> version switch { 3 => 0, 2 => 1, _ => 2 };
        var isMono = file[3] >> 6 == 3;
        var tag = file[(4 + (version == 3 ? isMono ? 17 : 32 : isMono ? 9 : 17))..];
        var isConstant = tag[..4].SequenceEqual("Info"u8);
        if (!isConstant && !tag[..4].SequenceEqual("Xing"u8)) return null;
        var has = BinaryPrimitives.ReadInt32BigEndian(tag[4..]);
        var frames = (has & 1) != 0 ? BinaryPrimitives.ReadUInt32BigEndian(tag[8..]) : 0;
        var lame = 8 + ((has & 1) != 0 ? 4 : 0) + ((has & 2) != 0 ? 4 : 0) + ((has & 4) != 0 ? 100 : 0) + ((has & 8) != 0 ? 4 : 0);
        if (tag.Length < lame + 24) return null;
        var (delay, padding) = (tag[lame + 21] << 4 | tag[lame + 22] >> 4, (tag[lame + 22] & 15) << 8 | tag[lame + 23]);
        if (delay + padding == 0) return null;
        // One with a varying bit rate has a rough table instead: by how much that is beside can't be known.
        var drift = isConstant && frames > 0 ? (delay + padding) / (double)(frames * (version == 3 ? 1152 : 576)) : 0;
        return new Mp3Header((double)delay / rate, drift, rate, !isConstant);
    }
}
