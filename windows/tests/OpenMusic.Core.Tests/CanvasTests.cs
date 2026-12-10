using System.Buffers.Binary;
using System.Text;
using OpenMusic.Providers.YouTube;

namespace OpenMusic.Core.Tests;

/// <summary>Canvas clips: the DASH segment index, and fragments turned into a plain MP4.</summary>
public class CanvasTests
{
    private static byte[] Box(string type, params byte[][] body)
    {
        var content = body.SelectMany(b => b).ToArray();
        var box = new byte[8 + content.Length];
        BinaryPrimitives.WriteUInt32BigEndian(box, (uint)box.Length);
        Encoding.ASCII.GetBytes(type, box.AsSpan(4));
        content.CopyTo(box, 8);
        return box;
    }

    private static byte[] U32(params uint[] values)
    {
        var b = new byte[values.Length * 4];
        for (var i = 0; i < values.Length; i++) BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(i * 4), values[i]);
        return b;
    }

    [Fact]
    public void SegmentIndexIsRead()
    {
        // sidx v0: flags, reference_ID, timescale 1000, earliest 0, first_offset 0, reserved + 2 references.
        var sidx = Box("sidx", U32(0, 1, 1000, 0, 0, 2), U32(5000, 4000, 0x90000000), U32(6000, 5000, 0x90000000));
        var index = CanvasSegments.ParseIndex(sidx, 0);
        Assert.Equal([(5000L, 4.0), (6000L, 5.0)], index.References);
    }

    [Fact]
    public void FragmentsBecomeAPlainMp4()
    {
        var stbl = Box("stbl", Box("stsd", U32(0, 0)), Box("stts", U32(0, 0)), Box("stsz", U32(0, 0, 0)));
        var trak = Box("trak", Box("tkhd", new byte[84]), Box("mdia", Box("mdhd", U32(0, 0, 0, 1000, 0, 0)), Box("minf", stbl)));
        var moov = Box("moov", Box("mvhd", U32(0, 0, 0, 1000, 0)), trak, Box("mvex", Box("trex", U32(0, 1, 1, 0, 0, 0))));
        var init = Box("ftyp", Encoding.ASCII.GetBytes("dash"), U32(0)).Concat(moov).ToArray();
        // One fragment: two samples of 3 and 2 bytes, 500 ticks each, the second not a keyframe.
        byte[] Moof(int dataOffset) => Box("moof", Box("mfhd", U32(0, 1)),
            Box("traf", Box("tfhd", U32(0x020000, 1)), Box("tfdt", U32(0, 9000)), Box("trun", U32(0x000701, 2, (uint)dataOffset, 500, 3, 0, 500, 2, 0x10000))));
        var moofSize = Moof(0).Length;
        var fragments = Moof(moofSize + 8).Concat(Box("mdat", [1, 2, 3, 4, 5])).ToArray();

        var file = Mp4Remux.ToProgressive(init, fragments);
        var text = Encoding.ASCII.GetString(file);
        Assert.DoesNotContain("mvex", text);
        Assert.Contains("stss", text);
        Assert.Equal([1, 2, 3, 4, 5], file[^5..]);
        // The chunk offset points at the samples.
        var stco = text.IndexOf("stco", StringComparison.Ordinal);
        Assert.Equal((uint)(file.Length - 5), BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(stco + 12)));
        var stsz = text.IndexOf("stsz", StringComparison.Ordinal);
        Assert.Equal(U32(0, 0, 2, 3, 2), file[(stsz + 4)..(stsz + 24)]);
    }
}
