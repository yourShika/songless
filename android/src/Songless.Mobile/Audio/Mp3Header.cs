using System.Buffers.Binary;

namespace Songless.Mobile.Audio;

/// <summary>
/// What an MP3's first frame says about its silent start and end ("Info" or "Xing", with LAME's part), and by how much the
/// player's clock is beside the song for it. Android's decoder holds the end's silence back after every jump, and ExoPlayer
/// leaves both out of the length it reckons places in the file by, so a jump also lands beside by a share of its place: 0.03 s
/// in all, 0.14 s after ten minutes. Nobody hears that in one song; two beats clash by it. (Measured with a click track.)
/// </summary>
/// <param name="Delay">The silence before the song (s).</param>
/// <param name="Padding">The silence after it (s).</param>
/// <param name="Drift">How much further on than it says a jump out of what is loaded lands, for each second of its place.</param>
public readonly record struct Mp3Header(double Delay, double Padding, double Drift, int Rate)
{
    /// <summary>What the decoder drops of the song at its start besides (samples).</summary>
    private const int Decoder = 529;

    /// <summary>How far on the song is (s) against the clock of a player that began at its start.</summary>
    public double FromStart => (double)Decoder / Rate;
    /// <summary>After a jump to <paramref name="seconds"/> (null: inside what was loaded).</summary>
    public double AfterJump(double? seconds) => Padding + (seconds ?? 0) * Drift;
    /// <summary>In a player opened there: it drops the silence of the start as well.</summary>
    public double OpenedAt(double seconds) => AfterJump(seconds) + Delay + FromStart;

    /// <param name="file">The file's first bytes. Null: no such frame, or it says nothing of silence; the clock is right then.</param>
    public static Mp3Header? Of(ReadOnlySpan<byte> file)
    {
        // Before it: the title and the cover.
        while (file.Length > 10 && file[..3].SequenceEqual("ID3"u8))
        {
            var size = 10 + (file[6] << 21 | file[7] << 14 | file[8] << 7 | file[9]) + ((file[5] & 0x10) != 0 ? 10 : 0);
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
        return new Mp3Header((double)delay / rate, (double)padding / rate, drift, rate);
    }
}
