using Songless.Mobile.Audio;

namespace OpenMusic.Core.Tests;

/// <summary>By how much Android's player clock is beside an MP3, from its first frame.</summary>
public class Mp3HeaderTests
{
    private static byte[] File(string magic, int frames, int delay, int padding, byte version = 0xFB, int side = 32, int cover = 0)
    {
        var file = new byte[cover + 600];
        if (cover > 0)
        {
            "ID3"u8.CopyTo(file);
            (file[8], file[9]) = ((byte)(cover - 10 >> 7), (byte)(cover - 10 & 127));
        }
        var frame = file.AsSpan(cover);
        (frame[0], frame[1], frame[2]) = (0xFF, version, 0x90);
        var tag = frame[(4 + side)..];
        System.Text.Encoding.ASCII.GetBytes(magic).CopyTo(tag);
        tag[7] = 15; // frames, bytes, table, quality
        (tag[9], tag[10], tag[11]) = ((byte)(frames >> 16), (byte)(frames >> 8), (byte)frames);
        var lame = tag[120..];
        (lame[21], lame[22], lame[23]) = ((byte)(delay >> 4), (byte)((delay & 15) << 4 | padding >> 8), (byte)padding);
        return file;
    }

    [Fact]
    public void AJumpInAConstantRateFileLandsFurtherOnTheLaterItGoes()
    {
        // As ffmpeg writes 200 s; what the player really does with it was measured with a click track.
        foreach (var cover in new[] { 0, 400 })
        {
            var header = Mp3Header.Of(File("Info", 7658, 576, 1440, cover: cover))!.Value;
            Assert.Equal(0.0120, header.FromStart, 0.0002);
            Assert.Equal(-0.0131, header.AfterJump(null), 0.0002);
            Assert.Equal(-0.0131 + 0.0278, header.AfterJump(121.55), 0.0002);
            Assert.Equal(0.0120 + 0.0278, header.OpenedAt(121.55), 0.0002);
            Assert.False(header.IsVarying);
        }
    }

    [Fact]
    public void AVaryingRateHasNoDriftToBeKnown()
    {
        var header = Mp3Header.Of(File("Xing", 7658, 576, 1440))!.Value;
        Assert.True(header.IsVarying);
        Assert.Equal(-576 / 44100.0, header.AfterJump(121.55), 1e-9);
    }

    [Fact]
    public void TheLowerRatesHaveShorterFrames()
    {
        var header = Mp3Header.Of(File("Info", 1000, 576, 576, version: 0xF3, side: 17))!.Value;
        Assert.Equal(22050, header.Rate);
        Assert.Equal(1152 / 576_000.0, header.Drift, 1e-9);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(400)]
    [InlineData(16_300)]
    public void ACoverBeforeTheMusicIsReadPastHoweverTheFileComes(int cover)
    {
        // Longer than what is kept, as covers are; the player reads it in pieces, and may read some of it twice.
        var file = File("Info", 7658, 576, 1440, cover: cover);
        var expected = Mp3Header.Of(file);
        Assert.NotNull(expected);
        foreach (var piece in new[] { 7, 1000, 100_000 })
        {
            var start = new SongStart();
            for (var at = 0; at < file.Length; at += piece)
            {
                start.Take(at, file.AsSpan(at, Math.Min(piece, file.Length - at)));
                start.Take(0, file.AsSpan(0, Math.Min(piece, file.Length)));
            }
            Assert.Equal(expected, start.Mp3());
        }
        var path = Path.GetTempFileName();
        try
        {
            System.IO.File.WriteAllBytes(path, file);
            Assert.Equal(expected, SongStart.Mp3(path));
        }
        finally { System.IO.File.Delete(path); }
    }

    [Fact]
    public void WhatIsReadElsewhereIsNotItsStart()
    {
        var file = File("Info", 7658, 576, 1440);
        var start = new SongStart();
        start.Take(5000, file);
        Assert.Null(start.Mp3());
        start.Take(0, file);
        Assert.NotNull(start.Mp3());
        Assert.Null(SongStart.Mp3(Path.Combine(Path.GetTempPath(), "songless-no-such-file.mp3")));
    }

    [Fact]
    public void WithoutThatFrameTheClockIsRight()
    {
        Assert.Null(Mp3Header.Of([]));
        Assert.Null(Mp3Header.Of(new byte[600]));
        Assert.Null(Mp3Header.Of(File("none", 7658, 576, 1440)));
        Assert.Null(Mp3Header.Of(File("Info", 7658, 0, 0)));
        // A cover that is longer than what was read.
        Assert.Null(Mp3Header.Of(File("Info", 7658, 576, 1440, cover: 400).AsSpan(0, 300)));
        // Cut anywhere: never beside the bytes.
        var whole = File("Info", 7658, 576, 1440);
        for (var length = 0; length < whole.Length; length++) Mp3Header.Of(whole.AsSpan(0, length));
    }
}
