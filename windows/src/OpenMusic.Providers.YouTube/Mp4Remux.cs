using System.Buffers.Binary;
using System.Text;

namespace OpenMusic.Providers.YouTube;

/// <summary>
/// Turns a fragmented MP4 (a DASH header plus moof/mdat fragments of one track) into a plain MP4 with a complete
/// sample table, without touching the samples. Media Foundation refuses YouTube's fragments cut out on their own
/// (MF_E decoding error), but plays the same samples as a plain file; AVPlayer on the iPhone takes either.
/// </summary>
public static class Mp4Remux
{
    private readonly record struct Sample(int Offset, int Size, uint Duration, bool Sync, int CompositionOffset);

    private static readonly HashSet<string> Containers = ["moov", "trak", "mdia", "minf", "stbl"];

    public static byte[] ToProgressive(ReadOnlySpan<byte> init, ReadOnlySpan<byte> fragments)
    {
        var defaults = Trex(init);
        var samples = Samples(fragments, defaults);
        if (samples.Count == 0) throw new InvalidDataException("no samples");
        var payload = samples.Sum(s => (long)s.Size);
        if (payload > int.MaxValue) throw new InvalidDataException("clip too large");

        byte[]? ftyp = null;
        var moovAt = -1;
        foreach (var (type, at, size) in Boxes(init, 0, init.Length))
        {
            if (type == "ftyp") ftyp = init.Slice(at, size).ToArray();
            if (type == "moov") moovAt = at;
        }
        if (ftyp is null || moovAt < 0) throw new InvalidDataException("no moov");
        var moovSize = (int)BinaryPrimitives.ReadUInt32BigEndian(init[moovAt..]);
        var moovBox = init.Slice(moovAt, moovSize);
        // Built twice: the first pass only measures the header, so the chunk offset can point past it.
        var probe = Rebuild(moovBox, samples, 0);
        var mdatStart = ftyp.Length + probe.Length + 8;
        var moov = Rebuild(moovBox, samples, (uint)mdatStart);

        var output = new byte[ftyp.Length + moov.Length + 8 + payload];
        ftyp.CopyTo(output, 0);
        moov.CopyTo(output, ftyp.Length);
        var pos = ftyp.Length + moov.Length;
        BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(pos), (uint)(8 + payload));
        Encoding.ASCII.GetBytes("mdat", output.AsSpan(pos + 4));
        pos += 8;
        foreach (var s in samples)
        {
            fragments.Slice(s.Offset, s.Size).CopyTo(output.AsSpan(pos));
            pos += s.Size;
        }
        return output;
    }

    private static IEnumerable<(string Type, int At, int Size)> Boxes(ReadOnlySpan<byte> data, int from, int to)
    {
        var list = new List<(string, int, int)>();
        for (var pos = from; pos + 8 <= to;)
        {
            var size = (int)BinaryPrimitives.ReadUInt32BigEndian(data[pos..]);
            if (size < 8 || pos + size > to) break;
            list.Add((Encoding.ASCII.GetString(data.Slice(pos + 4, 4)), pos, size));
            pos += size;
        }
        return list;
    }

    private readonly record struct Defaults(uint Duration, uint Size, uint Flags);

    /// <summary>The track's fragment defaults (moov/mvex/trex).</summary>
    private static Defaults Trex(ReadOnlySpan<byte> init)
    {
        Defaults found = default;
        void Find(ReadOnlySpan<byte> d, int from, int to)
        {
            foreach (var (type, at, size) in Boxes(d, from, to))
            {
                if (type is "moov" or "mvex") Find(d, at + 8, at + size);
                else if (type == "trex" && size >= 32)
                    found = new Defaults(BinaryPrimitives.ReadUInt32BigEndian(d[(at + 20)..]), BinaryPrimitives.ReadUInt32BigEndian(d[(at + 24)..]),
                        BinaryPrimitives.ReadUInt32BigEndian(d[(at + 28)..]));
            }
        }
        Find(init, 0, init.Length);
        return found;
    }

    private static List<Sample> Samples(ReadOnlySpan<byte> data, Defaults trex)
    {
        var samples = new List<Sample>();
        foreach (var (type, moof, moofSize) in Boxes(data, 0, data.Length))
        {
            if (type != "moof") continue;
            foreach (var (t2, traf, trafSize) in Boxes(data, moof + 8, moof + moofSize))
            {
                if (t2 != "traf") continue;
                long baseOffset = moof;
                var duration = trex.Duration;
                var size = trex.Size;
                var flags = trex.Flags;
                foreach (var (t3, box, boxSize) in Boxes(data, traf + 8, traf + trafSize))
                {
                    var f = BinaryPrimitives.ReadUInt32BigEndian(data[(box + 8)..]) & 0xFFFFFF;
                    if (t3 == "tfhd")
                    {
                        var p = box + 16;
                        // An absolute offset into the original file: means nothing here, the moof is the base.
                        if ((f & 0x01) != 0) p += 8;
                        if ((f & 0x02) != 0) p += 4;
                        if ((f & 0x08) != 0) { duration = BinaryPrimitives.ReadUInt32BigEndian(data[p..]); p += 4; }
                        if ((f & 0x10) != 0) { size = BinaryPrimitives.ReadUInt32BigEndian(data[p..]); p += 4; }
                        if ((f & 0x20) != 0) flags = BinaryPrimitives.ReadUInt32BigEndian(data[p..]);
                    }
                    else if (t3 == "trun")
                    {
                        var version = data[box + 8];
                        var count = (int)BinaryPrimitives.ReadUInt32BigEndian(data[(box + 12)..]);
                        var p = box + 16;
                        var dataOffset = 0;
                        if ((f & 0x01) != 0) { dataOffset = BinaryPrimitives.ReadInt32BigEndian(data[p..]); p += 4; }
                        uint? firstFlags = null;
                        if ((f & 0x04) != 0) { firstFlags = BinaryPrimitives.ReadUInt32BigEndian(data[p..]); p += 4; }
                        var at = baseOffset + dataOffset;
                        for (var i = 0; i < count; i++)
                        {
                            var d = duration;
                            var s = size;
                            var fl = i == 0 && firstFlags is { } ff ? ff : flags;
                            var cts = 0;
                            if ((f & 0x100) != 0) { d = BinaryPrimitives.ReadUInt32BigEndian(data[p..]); p += 4; }
                            if ((f & 0x200) != 0) { s = BinaryPrimitives.ReadUInt32BigEndian(data[p..]); p += 4; }
                            if ((f & 0x400) != 0) { fl = BinaryPrimitives.ReadUInt32BigEndian(data[p..]); p += 4; }
                            if ((f & 0x800) != 0)
                            {
                                cts = version == 0 ? (int)Math.Min(int.MaxValue, BinaryPrimitives.ReadUInt32BigEndian(data[p..])) : BinaryPrimitives.ReadInt32BigEndian(data[p..]);
                                p += 4;
                            }
                            if (at < 0 || at + s > data.Length) throw new InvalidDataException("sample outside the fragments");
                            // sample_is_non_sync_sample (bit 16) clear: a keyframe.
                            samples.Add(new Sample((int)at, (int)s, d, (fl & 0x10000) == 0, cts));
                            at += s;
                        }
                    }
                }
            }
        }
        return samples;
    }

    /// <summary>The moov again: without mvex, with the sample table filled in.</summary>
    private static byte[] Rebuild(ReadOnlySpan<byte> box, List<Sample> samples, uint chunkOffset)
    {
        var type = Encoding.ASCII.GetString(box.Slice(4, 4));
        if (!Containers.Contains(type)) return box.ToArray();
        var body = new List<byte[]>();
        foreach (var (child, at, size) in Boxes(box, 8, box.Length))
        {
            if (child == "mvex") continue;
            if (type == "stbl" && child != "stsd") continue;
            body.Add(Rebuild(box.Slice(at, size), samples, chunkOffset));
        }
        if (type == "stbl") body.AddRange(Tables(samples, chunkOffset));
        return Box(type, body.SelectMany(b => b).ToArray());
    }

    private static IEnumerable<byte[]> Tables(List<Sample> samples, uint chunkOffset)
    {
        var w = new Writer();
        // stts: runs of equal durations.
        var runs = new List<(uint Count, uint Duration)>();
        foreach (var s in samples)
        {
            if (runs.Count > 0 && runs[^1].Duration == s.Duration) runs[^1] = (runs[^1].Count + 1, s.Duration);
            else runs.Add((1, s.Duration));
        }
        w.U32(0).U32((uint)runs.Count);
        foreach (var (count, duration) in runs) w.U32(count).U32(duration);
        yield return Box("stts", w.Take());

        if (samples.Any(s => s.CompositionOffset != 0))
        {
            var cts = new List<(uint Count, int Offset)>();
            foreach (var s in samples)
            {
                if (cts.Count > 0 && cts[^1].Offset == s.CompositionOffset) cts[^1] = (cts[^1].Count + 1, s.CompositionOffset);
                else cts.Add((1, s.CompositionOffset));
            }
            var signed = cts.Any(c => c.Offset < 0);
            w.U32(signed ? 0x01000000u : 0).U32((uint)cts.Count);
            foreach (var (count, offset) in cts) w.U32(count).U32(unchecked((uint)offset));
            yield return Box("ctts", w.Take());
        }

        if (!samples.All(s => s.Sync))
        {
            var sync = samples.Select((s, i) => (s, i)).Where(p => p.s.Sync).Select(p => (uint)(p.i + 1)).ToList();
            w.U32(0).U32((uint)sync.Count);
            foreach (var n in sync) w.U32(n);
            yield return Box("stss", w.Take());
        }

        // Every sample in one chunk, right after the header.
        w.U32(0).U32(1).U32(1).U32((uint)samples.Count).U32(1);
        yield return Box("stsc", w.Take());
        w.U32(0).U32(0).U32((uint)samples.Count);
        foreach (var s in samples) w.U32((uint)s.Size);
        yield return Box("stsz", w.Take());
        w.U32(0).U32(1).U32(chunkOffset);
        yield return Box("stco", w.Take());
    }

    private static byte[] Box(string type, byte[] body)
    {
        var box = new byte[8 + body.Length];
        BinaryPrimitives.WriteUInt32BigEndian(box, (uint)box.Length);
        Encoding.ASCII.GetBytes(type, box.AsSpan(4));
        body.CopyTo(box, 8);
        return box;
    }

    private sealed class Writer
    {
        private readonly MemoryStream _stream = new();

        public Writer U32(uint value)
        {
            Span<byte> b = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(b, value);
            _stream.Write(b);
            return this;
        }

        public byte[] Take()
        {
            var bytes = _stream.ToArray();
            _stream.SetLength(0);
            return bytes;
        }
    }
}
