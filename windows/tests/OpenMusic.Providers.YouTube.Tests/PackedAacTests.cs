using OpenMusic.Providers.YouTube.Playback;
using Xunit;

namespace OpenMusic.Providers.YouTube.Tests;

public class PackedAacTests
{
    static byte[] Tag(int size, params byte[] then) => [.. "ID3"u8, 3, 0, 0, 0, 0, (byte)(size >> 7), (byte)(size & 0x7F), .. new byte[size], .. then];

    /// <summary>YouTube's pieces: a tag of 63 bytes, then ADTS frames (FF F1).</summary>
    [Fact]
    public void ATagAndAdtsIsPackedAac()
    {
        Assert.True(PackedAac.Is(Tag(63, 0xFF, 0xF1, 0x50, 0x80)));
        Assert.True(PackedAac.Is(Tag(200, 0xFF, 0xF9, 0x50, 0x80)));
        Assert.True(PackedAac.Is([0xFF, 0xF1, 0x50, 0x80]));
        Assert.True(PackedAac.Is([.. Tag(5), .. Tag(9, 0xFF, 0xF1)]));
    }

    [Fact]
    public void OtherPiecesAreNot()
    {
        Assert.False(PackedAac.Is([]));
        Assert.False(PackedAac.Is([0xFF]));
        Assert.False(PackedAac.Is("ID3"u8));
        Assert.False(PackedAac.Is(Tag(63)));
        Assert.False(PackedAac.Is(Tag(63, 0xFF, 0xF1)[..40]));
        // A transport stream, MP3, a fragmented MP4.
        Assert.False(PackedAac.Is([0x47, 0x40, 0x00, 0x10]));
        Assert.False(PackedAac.Is(Tag(63, 0xFF, 0xFB, 0x90, 0x64)));
        Assert.False(PackedAac.Is([0, 0, 0, 0x18, .. "styp"u8]));
    }
}
