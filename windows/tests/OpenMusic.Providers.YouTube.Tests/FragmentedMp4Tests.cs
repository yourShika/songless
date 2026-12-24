using System.Buffers.Binary;
using OpenMusic.Providers.YouTube.Playback;
using Xunit;

namespace OpenMusic.Providers.YouTube.Tests;

/// <summary>The flat-MP4 view of a fragmented MP4 (YouTube's itag 140 layout: ftyp moov sidx (moof mdat)…).
/// Fixtures/fmp4_sine.m4a is 6 s of AAC made by ffmpeg with a global sidx and moof-relative offsets.</summary>
public class FragmentedMp4Tests
{
    static byte[] Fixture() => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "fmp4_sine.m4a"));

    static (FragmentedMp4.Head Head, List<FragmentedMp4.Fragment> Fragments) Parse(byte[] file)
    {
        var head = FragmentedMp4.ParseHead(file, out _) ?? throw new Xunit.Sdk.XunitException("no head");
        var defaults = FragmentedMp4.Defaults(head);
        var fragments = head.Fragments.Select(r => FragmentedMp4.ParseMoof(file.AsSpan((int)r.Offset), r.Offset, defaults, out _)!).ToList();
        return (head, fragments);
    }

    /// <summary>Assembles the whole flat file the way the player's stream reads it.</summary>
    static byte[] Flatten(byte[] file, FragmentedMp4.Layout layout)
    {
        var output = new byte[layout.Length];
        layout.Header.CopyTo(output, 0);
        foreach (var s in layout.Segments) Array.Copy(file, s.SourceOffset, output, s.FlatOffset, s.Length);
        return output;
    }

    [Fact]
    public void ReadsTheIndexAndEveryFragment()
    {
        var file = Fixture();
        var (head, fragments) = Parse(file);
        Assert.True(head.Fragments.Count >= 5);
        // ffmpeg ends with an mfra box after the last fragment; YouTube's files end with the last mdat.
        Assert.InRange(head.Fragments[^1].Offset + head.Fragments[^1].Size, file.Length - 400, file.Length);
        // Every fragment's data ends where its mdat ends: sizes add up.
        foreach (var (r, f) in head.Fragments.Zip(fragments))
            Assert.Equal(r.Offset + r.Size, f.DataOffset + f.DataLength);
        var samples = fragments.Sum(f => f.Sizes.Length);
        Assert.InRange(samples, 6 * 44100 / 1024 - 2, 6 * 44100 / 1024 + 4);
    }

    [Fact]
    public void AFilesFlatViewLeavesTheFileAlone()
    {
        var file = Fixture();
        using var stream = new MemoryStream(file, writable: false);
        var layout = FragmentedMp4File.LayoutOf(stream);
        Assert.NotNull(layout);
        Assert.Equal(["ftyp", "moov", "mdat"], TopLevel(Flatten(file, layout)).Select(b => b.Type));
        Assert.InRange(layout.Seconds, 5.9, 6.1);
        // One that isn't in fragments has no other view, and neither has something that isn't an MP4.
        Assert.Null(FragmentedMp4File.LayoutOf(new MemoryStream(Flatten(file, layout))));
        Assert.Null(FragmentedMp4File.LayoutOf(new MemoryStream(new byte[100])));
        Assert.Null(FragmentedMp4File.LayoutOf(new MemoryStream(file[..700])));
    }

    [Fact]
    public void HeadNeedsMoreBytesUntilTheSidxIsIn()
    {
        var file = Fixture();
        Assert.Null(FragmentedMp4.ParseHead(file.AsSpan(0, 400), out var needed));
        Assert.True(needed > 400);
        Assert.NotNull(FragmentedMp4.ParseHead(file.AsSpan(0, (int)needed + 200), out _));
    }

    [Fact]
    public void FlatFileHasOneMdatWithEverySampleInOrder()
    {
        var file = Fixture();
        var (head, fragments) = Parse(file);
        var layout = FragmentedMp4.Build(head, fragments);
        var flat = Flatten(file, layout);
        // ftyp, moov, mdat, nothing else.
        var boxes = TopLevel(flat);
        Assert.Equal(["ftyp", "moov", "mdat"], boxes.Select(b => b.Type));
        Assert.Equal(flat.Length, boxes.Sum(b => b.Size));
        Assert.Equal(layout.Header.Length, boxes[0].Size + boxes[1].Size + 8);
        // The mdat payload is the fragments' sample data back to back.
        var expected = fragments.SelectMany(f => file.AsSpan((int)f.DataOffset, (int)f.DataLength).ToArray()).ToArray();
        Assert.Equal(expected, flat.AsSpan(layout.Header.Length).ToArray());
        Assert.InRange(layout.Seconds, 5.9, 6.1);
        // No mvex left, and a sample table that counts every sample.
        var moov = flat.AsSpan((int)boxes[1].Offset, (int)boxes[1].Size).ToArray();
        Assert.DoesNotContain("mvex", Types(moov));
        var stsz = Find(moov, "stsz");
        Assert.Equal((uint)fragments.Sum(f => f.Sizes.Length), BinaryPrimitives.ReadUInt32BigEndian(moov.AsSpan(stsz + 16)));
        var stco = Find(moov, "stco");
        Assert.Equal((uint)fragments.Count, BinaryPrimitives.ReadUInt32BigEndian(moov.AsSpan(stco + 12)));
        Assert.Equal((uint)layout.Header.Length, BinaryPrimitives.ReadUInt32BigEndian(moov.AsSpan(stco + 16)));
    }

    [Fact]
    public void KnowsHowLongEveryFragmentIs()
    {
        var (head, fragments) = Parse(Fixture());
        var layout = FragmentedMp4.Build(head, fragments);
        Assert.Equal(head.Fragments.Count, layout.Pieces.Count);
        Assert.Equal(layout.Seconds, layout.Pieces.Sum(), 9);
        foreach (var (piece, r) in layout.Pieces.Zip(head.Fragments)) Assert.Equal(r.Duration / (double)head.Timescale, piece, 2);
    }

    /// <summary>An edit without a length ("all the rest", which only a fragmented file may say): Windows' player took it, its
    /// decoder didn't, and the song's beats lay 36 ms off where they were measured. Flat, it says its length.</summary>
    [Fact]
    public void AnEditWithoutALengthGetsOne()
    {
        var (head, fragments) = Parse(Fixture());
        // The fixture has none: edts with one elst entry (length, from where, rate) goes in behind its track's header.
        byte[] edts = [0, 0, 0, 36, .. "edts"u8, 0, 0, 0, 28, .. "elst"u8, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0x06, 0x40, 0, 1, 0, 0];
        var tkhd = Find(head.Moov, "tkhd");
        var behind = tkhd + (int)BinaryPrimitives.ReadUInt32BigEndian(head.Moov.AsSpan(tkhd));
        byte[] moov = [.. head.Moov.AsSpan(0, behind), .. edts, .. head.Moov.AsSpan(behind)];
        foreach (var box in new[] { 0, Find(moov, "trak") })
            BinaryPrimitives.WriteUInt32BigEndian(moov.AsSpan(box), BinaryPrimitives.ReadUInt32BigEndian(moov.AsSpan(box)) + (uint)edts.Length);
        var elst = Find(moov, "elst");
        var layout = FragmentedMp4.Build(head with { Moov = moov }, fragments);
        var at = Find(layout.Header, "elst");
        var mvhd = Find(layout.Header, "mvhd");
        var timescale = BinaryPrimitives.ReadUInt32BigEndian(layout.Header.AsSpan(mvhd + 20));
        Assert.Equal(1600, BinaryPrimitives.ReadInt32BigEndian(layout.Header.AsSpan(at + 20)));
        Assert.Equal(layout.Seconds - 1600 / 44100.0, BinaryPrimitives.ReadUInt32BigEndian(layout.Header.AsSpan(at + 16)) / (double)timescale, 2);
        // One that has a length stays as it is.
        BinaryPrimitives.WriteUInt32BigEndian(moov.AsSpan(elst + 16), 1234);
        var kept = FragmentedMp4.Build(head with { Moov = moov }, fragments).Header;
        Assert.Equal(1234u, BinaryPrimitives.ReadUInt32BigEndian(kept.AsSpan(Find(kept, "elst") + 16)));
    }

    /// <summary>A file from the iPhone: YouTube's as it came, and SoundCloud's pieces, which have no index.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFileOnDiskIsWrittenFlat(bool withoutIndex)
    {
        var fixture = Fixture();
        var (head, fragments) = Parse(fixture);
        var expected = Flatten(fixture, FragmentedMp4.Build(head, fragments));
        var file = withoutIndex ? Without(fixture, "sidx") : fixture;
        var folder = Directory.CreateTempSubdirectory("songless-fmp4-");
        try
        {
            string source = Path.Combine(folder.FullName, "in"), target = Path.Combine(folder.FullName, "out");
            File.WriteAllBytes(source, file);
            Assert.True(FragmentedMp4File.Flatten(source, target));
            Assert.Equal(expected, File.ReadAllBytes(target));
            // Flat already.
            Assert.False(FragmentedMp4File.Flatten(target, source + "2"));
            Assert.False(File.Exists(source + "2"));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>A song file from another device before it is played: fragments are written flat in its place.</summary>
    [Fact]
    public void AFileIsSettledInItsPlace()
    {
        var fixture = Fixture();
        var (head, fragments) = Parse(fixture);
        var flat = Flatten(fixture, FragmentedMp4.Build(head, fragments));
        var folder = Directory.CreateTempSubdirectory("songless-fmp4-");
        try
        {
            var path = Path.Combine(folder.FullName, "song.m4a");
            void Settles(byte[] file, bool plays, byte[] kept, bool fragmented)
            {
                File.WriteAllBytes(path, file);
                Assert.Equal(fragmented, FragmentedMp4File.IsFragmented(path));
                Assert.Equal(plays, FragmentedMp4File.Settle(path));
                Assert.Equal(kept, File.ReadAllBytes(path));
                Assert.Single(Directory.GetFiles(folder.FullName));
            }
            Settles(fixture, true, flat, true);
            Settles(flat, true, flat, false);
            Settles("ID3 not an MP4 at all"u8.ToArray(), true, "ID3 not an MP4 at all"u8.ToArray(), false);
            Settles([], true, [], false);
            // Cut off in the middle of its fragments: nothing plays that to its end.
            var half = fixture[..(fixture.Length / 2)];
            Settles(half, false, half, true);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void AFileThatWouldLoseSamplesStaysAsItIs()
    {
        var folder = Directory.CreateTempSubdirectory("songless-fmp4-");
        try
        {
            string source = Path.Combine(folder.FullName, "in"), target = Path.Combine(folder.FullName, "out");
            void Refused(byte[] file)
            {
                File.WriteAllBytes(source, file);
                Assert.False(FragmentedMp4File.Flatten(source, target));
                Assert.False(File.Exists(target));
            }
            var fixture = Fixture();
            Refused(fixture[..(fixture.Length / 2)]); // cut off
            Refused(Without(fixture, "moov"));
            Refused("not an MP4 at all"u8.ToArray());
            Refused([]);
            // An mdat longer than its moof says: somebody else's samples are in it too.
            var longer = fixture.ToList();
            var last = TopLevel(fixture).Last(b => b.Type == "mdat");
            longer.InsertRange((int)(last.Offset + last.Size), new byte[4]);
            var bytes = longer.ToArray();
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan((int)last.Offset), (uint)last.Size + 4);
            Refused(bytes);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    static byte[] Without(byte[] file, string type) =>
        [.. TopLevel(file).Where(b => b.Type != type).SelectMany(b => file.AsSpan((int)b.Offset, (int)b.Size).ToArray())];

    [Fact]
    public void SegmentIndexFindsEveryByte()
    {
        var file = Fixture();
        var (head, fragments) = Parse(file);
        var layout = FragmentedMp4.Build(head, fragments);
        Assert.Equal(-1, layout.SegmentIndex(0));
        Assert.Equal(0, layout.SegmentIndex(layout.Header.Length));
        var last = layout.Segments[^1];
        Assert.Equal(layout.Segments.Count - 1, layout.SegmentIndex(last.FlatOffset + last.Length - 1));
        Assert.Equal(-1, layout.SegmentIndex(layout.Length));
    }

    /// <summary>A real file: OPENMUSIC_FMP4_FILE=in.m4a OPENMUSIC_FMP4_OUT=flat.m4a writes the flat view for ffprobe.</summary>
    [Fact]
    public void WritesTheFlatViewOfAFileWhenAsked()
    {
        if (OpenMusic.Core.LaunchEnvironment.Get("OPENMUSIC_FMP4_FILE") is not { } input || OpenMusic.Core.LaunchEnvironment.Get("OPENMUSIC_FMP4_OUT") is not { } output) return;
        var file = File.ReadAllBytes(input);
        var (head, fragments) = Parse(file);
        File.WriteAllBytes(output, Flatten(file, FragmentedMp4.Build(head, fragments)));
    }

    static List<(string Type, long Offset, long Size)> TopLevel(byte[] data)
    {
        var list = new List<(string, long, long)>();
        long p = 0;
        while (p + 8 <= data.Length)
        {
            var size = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan((int)p));
            list.Add((System.Text.Encoding.ASCII.GetString(data, (int)p + 4, 4), p, size));
            p += size;
        }
        return list;
    }

    static IEnumerable<string> Types(byte[] moov)
    {
        for (var i = 4; i + 4 <= moov.Length; i++)
            if (moov.AsSpan(i, 4).ToArray().All(b => b is >= (byte)'a' and <= (byte)'z')) yield return System.Text.Encoding.ASCII.GetString(moov, i, 4);
    }

    static int Find(byte[] moov, string type)
    {
        var needle = System.Text.Encoding.ASCII.GetBytes(type);
        return moov.AsSpan().IndexOf(needle) - 4;
    }
}
