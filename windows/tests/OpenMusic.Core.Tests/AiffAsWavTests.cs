using System.Buffers.Binary;
using OpenMusic.Core.Library;

namespace OpenMusic.Core.Tests;

/// <summary>An AIFF read as a WAV: the header, and every sample with its bytes the other way round.</summary>
public sealed class AiffAsWavTests : IDisposable
{
    private readonly string _file = Path.GetTempFileName();

    public void Dispose() => File.Delete(_file);

    /// <summary>8000.0 as the 80-bit float an AIFF has for its rate.</summary>
    private static readonly byte[] Rate = [0x40, 0x0B, 0xFA, 0, 0, 0, 0, 0, 0, 0];

    private static byte[] Aiff(byte[] sound, int bits, string? kind = null, int channels = 1, byte[]? before = null)
    {
        var comm = new List<byte> { 0, (byte)channels, 0, 0, 0, 0, 0, (byte)bits };
        comm.AddRange(Rate);
        if (kind is not null) comm.AddRange([.. System.Text.Encoding.ASCII.GetBytes(kind), 0, 0]);
        byte[] body = [.. System.Text.Encoding.ASCII.GetBytes(kind is null ? "AIFF" : "AIFC"), .. before is null ? [] : Chunk("NAME", before), .. Chunk("COMM", [.. comm]), .. Chunk("SSND", [0, 0, 0, 0, 0, 0, 0, 0, .. sound])];
        return Chunk("FORM", body);
    }

    private static byte[] Chunk(string name, byte[] data)
    {
        var size = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(size, data.Length);
        return [.. System.Text.Encoding.ASCII.GetBytes(name), .. size, .. data, .. data.Length % 2 == 1 ? new byte[] { 0 } : []];
    }

    /// <summary>The whole WAV, read in pieces of <paramref name="piece"/> bytes.</summary>
    private async Task<byte[]> Wav(byte[] aiff, int piece)
    {
        await File.WriteAllBytesAsync(_file, aiff);
        using var file = File.OpenRead(_file);
        var wav = AiffAsWav.Of(file)!;
        var all = new List<byte>();
        var buffer = new byte[piece];
        while (await wav.ReadAsync(file.SafeFileHandle, buffer, all.Count) is > 0 and var got) all.AddRange(buffer[..got]);
        Assert.Equal(wav.Length, all.Count);
        return [.. all];
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(4096)]
    public async Task SamplesAreTurnedRoundWhereverAReadBegins(int piece)
    {
        var wav = await Wav(Aiff([1, 2, 3, 4, 5, 6], 24, before: [65, 66, 67]), piece);
        Assert.Equal("RIFF"u8, wav.AsSpan(0, 4));
        Assert.Equal(1, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(20)));
        Assert.Equal(8000, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(24)));
        Assert.Equal(24, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(34)));
        Assert.Equal(6, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(40)));
        Assert.Equal([3, 2, 1, 6, 5, 4], wav[44..]);
    }

    [Fact]
    public async Task TheOtherKindsKeepTheirSound()
    {
        Assert.Equal([1, 2, 3, 4], (await Wav(Aiff([1, 2, 3, 4], 16, "sowt"), 3))[44..]);
        Assert.Equal([0x80, 0x81, 0x7F], (await Wav(Aiff([0, 1, 0xFF, 9], 8), 2))[44..47]);
        var real = await Wav(Aiff([1, 2, 3, 4], 32, "fl32"), 64);
        Assert.Equal(3, BinaryPrimitives.ReadInt16LittleEndian(real.AsSpan(20)));
        Assert.Equal([4, 3, 2, 1], real[44..]);
        // A last piece of a frame isn't sound.
        Assert.Equal(44 + 4, (await Wav(Aiff([1, 2, 3, 4, 5, 6], 16, channels: 2), 64)).Length);
    }

    [Fact]
    public void WhatItCannotReadIsNoWav()
    {
        foreach (var bytes in new[] { Aiff([1, 2, 3, 4], 16, "ima4"), Aiff([], 16), Aiff([1, 2, 3, 4], 16)[..30], "RIFF1234WAVEfmt "u8.ToArray(), [] })
            Assert.Null(AiffAsWav.Of(new MemoryStream(bytes)));
    }
}
