using System.Buffers.Binary;
using System.Text;

namespace OpenMusic.Core.Library;

/// <summary>FLAC, Ogg Vorbis and Opus: the formats with Vorbis comments.</summary>
public sealed partial record OwnFacts
{
    private sealed partial class Reader
    {
        private OwnFacts Flac(long at)
        {
            at += 4;
            (int Rate, int Channels, long Samples)? info = null;
            OwnPicture? front = null, any = null;
            for (var isLast = false; !isLast;)
            {
                if (!Counts()) throw Damaged;
                var head = bytes.Big32(at);
                at += 4;
                isLast = head >> 31 != 0;
                var (kind, size) = ((int)(head >> 24 & 127), head & 0xFFFFFF);
                if (at + size > bytes.Length) throw Damaged;
                if (kind == 0 && size >= 18)
                {
                    var bits = (ulong)bytes.Big32(at + 10) << 32 | (ulong)bytes.Big32(at + 14);
                    info = ((int)(bits >> 44), (int)(bits >> 41 & 7) + 1, (long)(bits & 0xF_FFFF_FFFF));
                }
                else if (kind == 4 && bytes.Piece(at, size) is { } comments)
                {
                    Try(tags => ReadComments(comments, tags));
                }
                else if (kind == 6 && PictureBlock(at, size) is var (which, picture))
                {
                    if (which == 3) front ??= picture;
                    any ??= picture;
                }
                at += size;
            }
            _tags.SetPicture(front ?? any);
            if (info is not { Rate: > 0 } sound) throw Damaged;
            return new() { Format = "flac", Seconds = (double)sound.Samples / sound.Rate, SampleRate = sound.Rate, Channels = sound.Channels, Tags = _tags, Sound = [new(at, bytes.Length - at)] };
        }

        /// <summary>FLAC's picture block: kind, type and description with their lengths, four numbers, the picture's length, the picture.</summary>
        private (int Kind, OwnPicture Picture)? PictureBlock(long at, long size)
        {
            var end = at + size;
            if (size < 32) return null;
            var kind = (int)bytes.Big32(at);
            // An address instead of a picture isn't one.
            if (bytes.Big32(at + 4) == 3 && bytes.Is(at + 8, "-->"u8)) return null;
            var i = at + 8 + bytes.Big32(at + 4);
            if (i + 4 > end) return null;
            i += 4 + bytes.Big32(i) + 16;
            if (i + 4 > end) return null;
            var length = bytes.Big32(i);
            return length is > 0 and <= OwnTags.MaxPicture && i + 4 + length <= end ? (kind, new OwnPicture((int)length, i + 4, null)) : null;
        }

        /// <summary>The same block as text in a comment.</summary>
        private static (int Kind, OwnPicture Picture)? PictureBlock(string base64)
        {
            if (base64.Length > OwnTags.MaxPicture / 3 * 4 + 64 * 1024) return null;
            using var block = OwnBytes.Of(Convert.FromBase64String(base64));
            return new Reader(block).PictureBlock(0, block.Length) is var (kind, picture) ? (kind, picture with { Offset = null, Data = picture.Read(block) }) : null;
        }

        private static void ReadComments(ReadOnlySpan<byte> block, OwnTags tags)
        {
            var at = 0;
            Next(block, ref at); // the encoder's name
            if (at + 4 > block.Length) throw Damaged;
            var count = BinaryPrimitives.ReadUInt32LittleEndian(block[at..]);
            at += 4;
            var artists = new List<string>();
            (int Kind, OwnPicture Picture)? front = null, any = null;
            for (var i = 0; i < count && i < MaxParts; i++)
            {
                var comment = Next(block, ref at);
                if (comment.IndexOf((byte)'=') is not (>= 0 and < 64 and var equals)) continue;
                var value = comment[(equals + 1)..];
                switch (Encoding.ASCII.GetString(comment[..equals]).ToUpperInvariant())
                {
                    case "TITLE": tags.SetTitle(Encoding.UTF8.GetString(value)); break;
                    case "ARTIST": artists.Add(Encoding.UTF8.GetString(value)); break;
                    case "ALBUM": tags.SetAlbum(Encoding.UTF8.GetString(value)); break;
                    case "ALBUMARTIST": tags.SetAlbumArtist(Encoding.UTF8.GetString(value)); break;
                    case "TRACKNUMBER": tags.SetTrack(Encoding.UTF8.GetString(value)); break;
                    case "DISCNUMBER": tags.SetDisc(Encoding.UTF8.GetString(value)); break;
                    case "DATE": tags.SetYear(Encoding.UTF8.GetString(value)); break;
                    case "ISRC": tags.SetIsrc(Encoding.UTF8.GetString(value)); break;
                    case "LYRICS" or "UNSYNCEDLYRICS" or "SYNCEDLYRICS": tags.SetLyrics(Encoding.UTF8.GetString(value)); break;
                    case "METADATA_BLOCK_PICTURE":
                        try
                        {
                            if (PictureBlock(Encoding.ASCII.GetString(value)) is not { } picture) break;
                            if (picture.Kind == 3) front ??= picture;
                            any ??= picture;
                        }
                        catch (Exception e) when (e is FormatException or OwnFactsException) { } // no picture; the words count
                        break;
                }
            }
            tags.SetArtists(artists);
            tags.SetPicture((front ?? any)?.Picture);

            static ReadOnlySpan<byte> Next(ReadOnlySpan<byte> block, ref int at)
            {
                if (at + 4 > block.Length) throw Damaged;
                var length = BinaryPrimitives.ReadUInt32LittleEndian(block[at..]);
                at += 4;
                if (length > block.Length - at) throw Damaged;
                at += (int)length;
                return block.Slice(at - (int)length, (int)length);
            }
        }

        // MARK: Ogg

        /// <param name="Granule">Where the sound is after it; -1: no packet ends on it.</param>
        private readonly record struct Page(long Granule, long Serial, long Body, byte[] Laces, long End);

        private Page? PageAt(long at)
        {
            Span<byte> h = stackalloc byte[27];
            if (!bytes.Fill(at, h) || !h[..5].SequenceEqual("OggS\0"u8)) return null;
            var laces = new byte[h[26]];
            if (!bytes.Fill(at + 27, laces)) return null;
            var body = at + 27 + laces.Length;
            var end = body + laces.Sum(l => l);
            return end <= bytes.Length ? new Page(BinaryPrimitives.ReadInt64LittleEndian(h[6..]), BinaryPrimitives.ReadUInt32LittleEndian(h[14..]), body, laces, end) : null;
        }

        private OwnFacts Ogg()
        {
            // The first two packets: what it is, and the comments.
            var packets = new List<byte[]>();
            var packet = new MemoryStream();
            var isTooLong = false;
            long? serial = null;
            var at = 0L;
            while (packets.Count < 2 && Counts() && PageAt(at) is { } page)
            {
                at = page.End;
                serial ??= page.Serial;
                if (page.Serial != serial) continue;
                var body = page.Body;
                foreach (var lace in page.Laces)
                {
                    if (packet.Length + lace > OwnTags.MaxBlock) isTooLong = true;
                    else if (bytes.Piece(body, lace) is { } piece) packet.Write(piece);
                    body += lace;
                    if (lace == 255) continue;
                    if (packets.Count < 2) packets.Add(isTooLong ? [] : packet.ToArray());
                    packet = new MemoryStream();
                }
            }
            if (packets.Count == 0) throw Damaged;
            var head = packets[0].AsSpan();
            string format;
            int rate, channels, skipped, marks;
            if (head.StartsWith("\u0001vorbis"u8) && head.Length < 16 || head.StartsWith("OpusHead"u8) && head.Length < 12) throw Damaged;
            if (head.StartsWith("\u0001vorbis"u8)) (format, rate, channels, skipped, marks) = ("ogg", (int)Math.Min(int.MaxValue, BinaryPrimitives.ReadUInt32LittleEndian(head[12..])), head[11], 0, 7);
            else if (head.StartsWith("OpusHead"u8)) (format, rate, channels, skipped, marks) = ("opus", 48000, head[9], BinaryPrimitives.ReadUInt16LittleEndian(head[10..]), 8);
            else throw new OwnFactsException(OwnProblem.Unsupported);
            if (packets.Count < 2 || LastGranule(serial!.Value) is not { } last || rate == 0) throw Damaged;
            if (packets[1].Length >= marks) Try(tags => ReadComments(packets[1].AsSpan(marks), tags));
            return new() { Format = format, Seconds = (double)(last - skipped) / rate, SampleRate = rate, Channels = channels, Tags = _tags, Sound = [new(0, bytes.Length)] };
        }

        /// <summary>Pages looked at from the front: two days of sound.</summary>
        private const int MaxPages = 1_000_000;

        /// <summary>From the end, so that the pages before aren't read; from the front when nothing whole is there.</summary>
        private long? LastGranule(long serial)
        {
            const int Tail = 128 * 1024; // two of the largest pages
            for (var from = Math.Max(0, bytes.Length - 27); from >= Math.Max(0, bytes.Length - Tail); from--)
                if (bytes.Byte(from) == (byte)'O' && PageAt(from) is { Granule: >= 0 } page && page.Serial == serial) return page.Granule;
            long? last = null;
            var pages = 0;
            for (var at = 0L; pages++ < MaxPages && PageAt(at) is { } page; at = page.End)
                if (page.Granule >= 0 && page.Serial == serial) last = page.Granule;
            return last;
        }
    }
}
