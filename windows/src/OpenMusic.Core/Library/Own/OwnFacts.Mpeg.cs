using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace OpenMusic.Core.Library;

/// <summary>MP3 and AAC in ADTS: their frames, and the tags around them (ID3v2, ID3v1).</summary>
public sealed partial record OwnFacts
{
    private sealed partial class Reader
    {
        // MARK: The frames

        /// <param name="Size">In bytes, with its header.</param>
        private readonly record struct Frame(bool IsMp3, int Size, int Samples, int Rate, int Channels, int Side);

        private static readonly int[] Mp3Kbps1 = [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320];
        private static readonly int[] Mp3Kbps2 = [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160];
        private static readonly int[] Mp3Rates = [44100, 48000, 32000];
        private static readonly int[] AacRates = [96000, 88200, 64000, 48000, 44100, 32000, 24000, 22050, 16000, 12000, 11025, 8000, 7350];

        /// <summary>A file without a frame in its first 32 MiB has none.</summary>
        private const int MaxSearch = 32 * 1024 * 1024;

        private Frame? FrameAt(long at, long end)
        {
            Span<byte> h = stackalloc byte[7];
            if (at + 7 > end || !bytes.Fill(at, h) || h[0] != 0xFF) return null;
            if ((h[1] & 0xF6) == 0xF0)
            {
                var size = (h[3] & 3) << 11 | h[4] << 3 | h[5] >> 5;
                var rate = h[2] >> 2 & 15;
                var channels = (h[2] & 1) << 2 | h[3] >> 6;
                return size > 7 && rate < AacRates.Length ? new Frame(false, size, 1024, AacRates[rate], channels == 7 ? 8 : channels, 0) : null;
            }
            if ((h[1] & 0xE0) != 0xE0 || (h[1] & 6) != 2) return null;
            var (version, kbps, rateIndex) = (h[1] >> 3 & 3, h[2] >> 4, h[2] >> 2 & 3);
            if (version == 1 || kbps is 0 or 15 || rateIndex == 3) return null;
            var isFirst = version == 3;
            var hz = Mp3Rates[rateIndex] >> (isFirst ? 0 : version == 2 ? 1 : 2);
            var mono = h[3] >> 6 == 3;
            return new Frame(true, (isFirst ? 144 : 72) * (isFirst ? Mp3Kbps1 : Mp3Kbps2)[kbps] * 1000 / hz + (h[2] >> 1 & 1), isFirst ? 1152 : 576, hz, mono ? 1 : 2,
                isFirst ? (mono ? 17 : 32) : mono ? 9 : 17);
        }

        private OwnFacts Mpeg()
        {
            var start = 0L;
            var hasId3 = false;
            while (Id3At(start) is { } block)
            {
                hasId3 |= ReadId3(block);
                start = block.End;
            }
            var end = bytes.Length;
            var hasOld = end - 128 >= start && bytes.Is(end - 128, "TAG"u8);
            if (hasOld) end -= 128;
            // Counted by themselves: how far the sound goes makes the song's id.
            for (var tags = 0; tags < 100 && BehindSound(start, end) is { } before; tags++) end = before;
            if (hasOld && !hasId3) Try(ReadId3V1);

            Frame? first = null;
            long count = 0, said = 0;
            // All frames of a song are of one kind; what else looks like one is chance, and a hole is only that.
            bool Fits(Frame frame) => first is not { } f || f.IsMp3 == frame.IsMp3 && f.Rate == frame.Rate && f.Samples == frame.Samples;
            for (var at = start; at < end;)
            {
                if (FrameAt(at, end) is not { } frame || !Fits(frame) || at + frame.Size > end || (at + frame.Size < end && FrameAt(at + frame.Size, end) is null))
                {
                    at = bytes.Next(0xFF, at + 1, first is null ? Math.Min(end, start + MaxSearch) : end);
                    if (first is null && at >= start + MaxSearch) break;
                    continue;
                }
                if (first is null)
                {
                    first = frame;
                    if (frame.IsMp3 && FramesSaid(at, frame) is { } number)
                    {
                        // An encoder's own frame: no sound in it, and what it says is believed.
                        said = number;
                        if (said > 0) break;
                        count--;
                    }
                }
                count++;
                at += frame.Size;
            }
            if (first is not { } f) throw Damaged;
            return new() { Format = f.IsMp3 ? "mp3" : "aac", Seconds = (double)(said > 0 ? said : count) * f.Samples / f.Rate, SampleRate = f.Rate, Channels = f.Channels, Tags = _tags, Sound = [new(start, end - start)] };
        }

        /// <summary>How many frames an Xing, Info or VBRI frame says there are, 0 when it doesn't; null: it isn't one.</summary>
        private long? FramesSaid(long at, Frame frame)
        {
            var xing = at + 4 + frame.Side;
            if (bytes.Is(xing, "Xing"u8) || bytes.Is(xing, "Info"u8)) return (bytes.Big32(xing + 4) & 1) != 0 ? bytes.Big32(xing + 8) : 0;
            return bytes.Is(at + 36, "VBRI"u8) ? bytes.Big32(at + 36 + 14) : null;
        }

        /// <summary>Where a Lyrics3 or APE tag that ends at <paramref name="end"/> begins; null: there is none.</summary>
        private long? BehindSound(long start, long end)
        {
            Span<byte> mark = stackalloc byte[15];
            if (end - start >= 26 && bytes.Fill(end - 15, mark) && mark[6..].SequenceEqual("LYRICS200"u8)
                && int.TryParse(mark[..6], NumberStyles.None, CultureInfo.InvariantCulture, out var size) && end - 15 - size >= start && bytes.Is(end - 15 - size, "LYRICSBEGIN"u8)) return end - 15 - size;
            if (end - start < 32 || !bytes.Is(end - 32, "APETAGEX"u8)) return null;
            var before = end - bytes.Little32(end - 20) - (bytes.Little32(end - 12) >> 31 != 0 ? 32 : 0);
            return before >= start && before <= end - 32 ? before : null;
        }

        private void ReadId3V1(OwnTags tags)
        {
            var tag = bytes.Piece(bytes.Length - 128, 128)!;
            tags.SetTitle(Field(3, 30));
            tags.SetArtists([Field(33, 30)]);
            tags.SetAlbum(Field(63, 30));
            tags.SetYear(Field(93, 4));
            if (tag[125] == 0) tags.SetTrack(tag[126]);

            string Field(int at, int length)
            {
                var field = tag.AsSpan(at, length);
                return OwnTags.Latin(field.IndexOf((byte)0) is >= 0 and var zero ? field[..zero] : field);
            }
        }

        // MARK: ID3v2

        /// <param name="Start">Behind its header of ten bytes.</param>
        /// <param name="End">Behind its footer, when it has one.</param>
        private readonly record struct Id3Block(int Version, int Flags, long Start, int Size, long End);

        /// <summary>A block that is there as a whole.</summary>
        private Id3Block? Id3At(long at)
        {
            Span<byte> h = stackalloc byte[10];
            if (!bytes.Fill(at, h) || !h[..3].SequenceEqual("ID3"u8) || h[3] is not (2 or 3 or 4)) return null;
            var size = Seven(h[6..]);
            var end = at + 10 + size + (h[3] == 4 && (h[5] & 0x10) != 0 ? 10 : 0);
            return end <= bytes.Length ? new Id3Block(h[3], h[5], at + 10, size, end) : null;
        }

        /// <summary>Seven bits a byte.</summary>
        private static int Seven(ReadOnlySpan<byte> b) => (b[0] & 127) << 21 | (b[1] & 127) << 14 | (b[2] & 127) << 7 | b[3] & 127;

        /// <summary>FF 00 stands for FF.</summary>
        private static byte[] Synchronised(ReadOnlySpan<byte> data)
        {
            var result = new byte[data.Length];
            var count = 0;
            for (var i = 0; i < data.Length; i++)
            {
                result[count++] = data[i];
                if (data[i] == 0xFF && i + 1 < data.Length && data[i + 1] == 0) i++;
            }
            return result[..count];
        }

        /// <summary>Whether it could be read.</summary>
        private bool ReadId3(Id3Block block)
        {
            if (block.Size > OwnTags.MaxBlock || (block.Version == 2 && (block.Flags & 0x40) != 0) || bytes.Piece(block.Start, block.Size) is not { } body) return false;
            Try(tags => ReadId3(block, body, tags));
            return true;
        }

        private void ReadId3(Id3Block block, byte[] body, OwnTags tags)
        {
            var (version, all) = (block.Version, (block.Flags & 0x80) != 0);
            // Before 2.4 the whole block, from then on each frame by itself.
            var whole = all && version < 4;
            if (whole) body = Synchronised(body);
            var at = 0;
            if ((block.Flags & 0x40) != 0 && version > 2 && body.Length >= 4)
            {
                var size = version == 3 ? BinaryPrimitives.ReadUInt32BigEndian(body) + 4L : Seven(body);
                if (size > body.Length) return;
                at = (int)size;
            }
            var (nameLength, head) = version == 2 ? (3, 6) : (4, 10);
            OwnPicture? front = null, any = null;
            string? timed = null;
            for (var frames = 0; frames < MaxParts && IsFrame(at); frames++)
            {
                var name = Encoding.ASCII.GetString(body, at, nameLength);
                long size = version == 2 ? body[at + 3] << 16 | body[at + 4] << 8 | body[at + 5] : BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(at + 4));
                if (version == 4)
                {
                    // An old iTunes wrote plain numbers here.
                    var seven = Seven(body.AsSpan(at + 4));
                    if (EndsWell(at + head + (long)seven) || !EndsWell(at + head + size)) size = seven;
                }
                var flags = version == 2 ? 0 : body[at + 9];
                long start = at + head;
                if (start + size > body.Length) break;
                at = (int)(start + size);
                if (version == 3 && (flags & 0xC0) != 0 || version == 4 && (flags & 0x0C) != 0) continue; // compressed or encrypted
                var skip = version == 3 ? ((flags & 0x20) != 0 ? 1 : 0) : version == 4 ? ((flags & 0x40) != 0 ? 1 : 0) + ((flags & 1) != 0 ? 4 : 0) : 0;
                if (size <= skip) continue;
                // The largest text would still be too large.
                if (name is not ("APIC" or "PIC") && size - skip > 4 * OwnTags.MaxText) continue;
                var data = body.AsMemory((int)start + skip, (int)size - skip);
                var moved = whole;
                if (version == 4 && (all || (flags & 2) != 0))
                {
                    data = Synchronised(data.Span);
                    moved = true;
                }
                var c = data.Span;
                switch (name)
                {
                    case "TIT2" or "TT2": tags.SetTitle(First(c)); break;
                    case "TPE1" or "TP1": tags.SetArtists(version == 4 ? Texts(c) : [First(c)]); break;
                    case "TPE2" or "TP2": tags.SetAlbumArtist(First(c)); break;
                    case "TALB" or "TAL": tags.SetAlbum(First(c)); break;
                    case "TRCK" or "TRK": tags.SetTrack(First(c)); break;
                    case "TPOS" or "TPA": tags.SetDisc(First(c)); break;
                    case "TYER" or "TYE" or "TDRC": tags.SetYear(First(c)); break;
                    case "TSRC" or "TRC": tags.SetIsrc(First(c)); break;
                    case "USLT" or "ULT" when c.Length > 4: tags.SetLyrics(OwnTags.UpToZero(Decoded(c[0], BehindText(c[0], c[4..])))); break;
                    case "SYLT" or "SLT" when c.Length > 6 && c[4] == 2: timed ??= Lrc(c[0], BehindText(c[0], c[6..])); break;
                    case "APIC" or "PIC" when PictureOf(data, version, moved ? null : block.Start + start + skip) is var (kind, picture):
                        if (kind == 3) front ??= picture;
                        any ??= picture;
                        break;
                }
            }
            if (timed is not null) tags.SetTimedText(timed);
            tags.SetPicture(front ?? any);

            bool IsFrame(long i)
            {
                if (i + head > body.Length) return false;
                foreach (var b in body.AsSpan((int)i, nameLength))
                    if (b is not ((>= (byte)'A' and <= (byte)'Z') or (>= (byte)'0' and <= (byte)'9'))) return false;
                return true;
            }
            bool EndsWell(long i) => i == body.Length || i < body.Length && (body[i] == 0 || IsFrame(i));
        }

        private static (int Kind, OwnPicture Picture)? PictureOf(ReadOnlyMemory<byte> data, int version, long? at)
        {
            var c = data.Span;
            int kindAt;
            bool isAddress;
            if (version == 2)
            {
                if (c.Length < 6) return null;
                (kindAt, isAddress) = (4, c[1..4].SequenceEqual("-->"u8));
            }
            else
            {
                var mime = c[1..].IndexOf((byte)0);
                if (mime < 0 || mime + 3 > c.Length) return null;
                (kindAt, isAddress) = (mime + 2, c[1..(mime + 1)].SequenceEqual("-->"u8));
            }
            if (isAddress) return null;
            var picture = BehindText(c[0], c[(kindAt + 1)..]);
            if (picture.Length is 0 or > OwnTags.MaxPicture) return null;
            var offset = c.Length - picture.Length;
            return (c[kindAt], new OwnPicture(picture.Length, at + offset, at is null ? picture.ToArray() : null));
        }

        // MARK: Its texts: 0 Latin-1, 1 UTF-16 with a mark, 2 UTF-16 high byte first, 3 UTF-8

        private static string Decoded(byte code, ReadOnlySpan<byte> text)
        {
            if (code == 3) return Encoding.UTF8.GetString(text);
            if (code is not (1 or 2)) return OwnTags.Latin(text);
            var big = code == 2;
            // Each of several values has its own mark.
            var result = new StringBuilder();
            for (var rest = text; ;)
            {
                var end = ZeroOf(code, rest);
                var part = end < 0 ? rest : rest[..end];
                if (part.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]) || part.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]))
                {
                    big = part[0] == 0xFE;
                    part = part[2..];
                }
                result.Append((big ? Encoding.BigEndianUnicode : Encoding.Unicode).GetString(part[..(part.Length & ~1)]));
                if (end < 0) return result.ToString();
                result.Append('\0');
                rest = rest[(end + 2)..];
            }
        }

        /// <summary>Each value by itself: one that is Latin-1 against its frame doesn't spoil the others.</summary>
        private static List<string> Texts(ReadOnlySpan<byte> frame)
        {
            var code = frame[0];
            var rest = Shortened(frame[1..]);
            if (code is 1 or 2) return [.. Decoded(code, rest).Split('\0')];
            var texts = new List<string>();
            for (int end; (end = rest.IndexOf((byte)0)) >= 0; rest = rest[(end + 1)..]) texts.Add(Decoded(code, rest[..end]));
            texts.Add(Decoded(code, rest));
            return texts;
        }

        private static string First(ReadOnlySpan<byte> frame)
        {
            var text = Shortened(frame[1..]);
            return Decoded(frame[0], ZeroOf(frame[0], text) is >= 0 and var end ? text[..end] : text);
        }

        /// <summary>No name is longer; the rest isn't worth decoding.</summary>
        private static ReadOnlySpan<byte> Shortened(ReadOnlySpan<byte> text) => text.Length > 256 * 1024 ? text[..(256 * 1024)] : text;

        private static int ZeroOf(byte code, ReadOnlySpan<byte> text)
        {
            if (code is not (1 or 2)) return text.IndexOf((byte)0);
            for (var i = 0; i + 1 < text.Length; i += 2)
                if (text[i] == 0 && text[i + 1] == 0) return i;
            return -1;
        }

        /// <summary>What follows a text that ends with a zero.</summary>
        private static ReadOnlySpan<byte> BehindText(byte code, ReadOnlySpan<byte> data) =>
            ZeroOf(code, data) is >= 0 and var end ? data[(end + (code is 1 or 2 ? 2 : 1))..] : [];

        /// <summary>Pieces of text, each with its time, as LRC: a line begins at the first one and at each that starts with a line
        /// break.</summary>
        private static string? Lrc(byte code, ReadOnlySpan<byte> pieces)
        {
            if (pieces.Length > 4 * OwnTags.MaxText) return null;
            var lines = new StringBuilder();
            while (ZeroOf(code, pieces) is >= 0 and var end)
            {
                var behind = end + (code is 1 or 2 ? 2 : 1);
                if (behind + 4 > pieces.Length) break;
                var text = Decoded(code, pieces[..end]).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
                var ms = BinaryPrimitives.ReadUInt32BigEndian(pieces[behind..]);
                pieces = pieces[(behind + 4)..];
                if (lines.Length == 0 || text.StartsWith('\n'))
                {
                    if (lines.Length > 0) lines.Append('\n');
                    lines.Append(CultureInfo.InvariantCulture, $"[{ms / 60000:00}:{ms / 1000 % 60:00}.{ms % 1000 / 10:00}]");
                    text = text.TrimStart('\n');
                }
                // A break inside a piece would be a line without a time.
                lines.Append(text.Replace('\n', ' '));
            }
            return lines.Length == 0 ? null : lines.ToString();
        }
    }
}
