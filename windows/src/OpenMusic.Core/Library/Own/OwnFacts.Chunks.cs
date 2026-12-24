namespace OpenMusic.Core.Library;

/// <summary>WAV, AIFF, WMA and Matroska: one piece behind the other, each with its size.</summary>
public sealed partial record OwnFacts
{
    private sealed partial class Reader
    {
        // MARK: WAV and AIFF

        private readonly record struct Chunk(string Name, long At, long Size)
        {
            public long End => At + Size;
        }

        /// <summary>Names of four letters. A size larger than what is left ends at the end.</summary>
        private IEnumerable<Chunk> Chunks(long at, long end, bool isBig)
        {
            while (at + 8 <= end && Counts() && bytes.Piece(at, 4) is { } name)
            {
                var size = Math.Min(isBig ? bytes.Big32(at + 4) : bytes.Little32(at + 4), end - at - 8);
                yield return new Chunk(System.Text.Encoding.Latin1.GetString(name), at + 8, size);
                at += 8 + size + (size & 1);
            }
        }

        private string Latin(Chunk chunk)
        {
            ReadOnlySpan<byte> text = bytes.Piece(chunk.At, Math.Min(chunk.Size, OwnTags.MaxText));
            return OwnTags.Latin(text.IndexOf((byte)0) is >= 0 and var end ? text[..end] : text);
        }

        private OwnFacts Wav()
        {
            (int Kind, int Channels, long Rate, long BytesASecond, int Block)? form = null;
            Chunk? sound = null, id3 = null;
            foreach (var chunk in Chunks(12, bytes.Length, isBig: false))
            {
                switch (chunk.Name)
                {
                    case "fmt " when chunk.Size >= 14:
                        form = (bytes.Little16(chunk.At), bytes.Little16(chunk.At + 2), bytes.Little32(chunk.At + 4), bytes.Little32(chunk.At + 8), bytes.Little16(chunk.At + 12));
                        break;
                    case "data": sound ??= chunk; break;
                    case "id3 " or "ID3 ": id3 ??= chunk; break;
                    case "LIST" when chunk.Size >= 4 && bytes.Is(chunk.At, "INFO"u8):
                        Try(tags =>
                        {
                            foreach (var info in Chunks(chunk.At + 4, chunk.End, isBig: false))
                            {
                                switch (info.Name)
                                {
                                    case "INAM": tags.SetTitle(Latin(info)); break;
                                    case "IART": tags.SetArtists([Latin(info)]); break;
                                    case "IPRD": tags.SetAlbum(Latin(info)); break;
                                    case "ICRD": tags.SetYear(Latin(info)); break;
                                    case "ITRK": tags.SetTrack(Latin(info)); break;
                                }
                            }
                        });
                        break;
                }
            }
            if (id3 is { } inside && Id3At(inside.At) is { } block) ReadId3(block);
            if (form is not { } f || sound is not { } s) throw Damaged;
            // PCM, floating point and the kind that says which in its extension have blocks of one size; the others are packed.
            var blocks = f.Block * f.Rate;
            var perSecond = f.Kind is 1 or 3 or 0xFFFE && blocks > 0 || f.BytesASecond == 0 ? blocks : f.BytesASecond;
            if (perSecond <= 0) throw Damaged;
            return new() { Format = "wav", Seconds = (double)s.Size / perSecond, SampleRate = (int)Math.Min(f.Rate, int.MaxValue), Channels = f.Channels, Tags = _tags, Sound = [new(s.At, s.Size)] };
        }

        private OwnFacts Aiff()
        {
            (int Channels, long Frames, double Rate)? form = null;
            Chunk? sound = null, id3 = null;
            foreach (var chunk in Chunks(12, bytes.Length, isBig: true))
            {
                switch (chunk.Name)
                {
                    case "COMM" when chunk.Size >= 18:
                        // The rate is a number of 80 bits: exponent, then the digits with their one in front.
                        var exponent = (bytes.Big16(chunk.At + 8) & 0x7FFF) - 16383;
                        var digits = (ulong)bytes.Big32(chunk.At + 10) << 32 | (ulong)bytes.Big32(chunk.At + 14);
                        form = (bytes.Big16(chunk.At), bytes.Big32(chunk.At + 2), exponent is >= 0 and < 32 ? digits / Math.Pow(2, 63 - exponent) : 0);
                        break;
                    case "SSND": sound ??= chunk; break;
                    case "NAME": Try(tags => tags.SetTitle(Latin(chunk))); break;
                    case "AUTH": Try(tags => tags.SetArtists([Latin(chunk)])); break;
                    case "ID3 " or "id3 ": id3 ??= chunk; break;
                }
            }
            if (id3 is { } inside && Id3At(inside.At) is { } block) ReadId3(block);
            if (form is not { Rate: >= 1 } f || sound is not { } s) throw Damaged;
            return new() { Format = "aiff", Seconds = f.Frames / f.Rate, SampleRate = (int)Math.Min(int.MaxValue, Math.Floor(f.Rate + 0.5)), Channels = f.Channels, Tags = _tags, Sound = [new(s.At, s.Size)] };
        }

        // MARK: WMA

        // The objects' ids as they stand in the file.
        private static readonly Guid AsfFile = new("8CABDCA1-A947-11CF-8EE4-00C00C205365");
        private static readonly Guid AsfStream = new("B7DC0791-A9B7-11CF-8EE6-00C00C205365");
        private static readonly Guid AsfContent = new("75B22633-668E-11CF-A6D9-00AA0062CE6C");
        private static readonly Guid AsfMore = new("D2D0A440-E307-11D2-97F0-00A0C95EA850");
        private static readonly Guid AsfVideo = new("BC19EFC0-5B4D-11CF-A8FD-00805F5C442B");
        private static readonly Guid AsfSound = new("F8699E40-5B4D-11CF-A8FD-00805F5C442B");
        /// <summary>Content, extended and advanced encryption.</summary>
        private static readonly Guid[] AsfProtected = [new("2211B3FB-BD23-11D2-B4B7-00A0C955FC6E"), new("298AE614-2622-4C17-B935-DAE07EE9289C"), new("43058533-6981-49E6-9B74-AD12CB86D58C")];

        private OwnFacts Wma()
        {
            var end = bytes.Little64(16);
            if (end > bytes.Length) throw Damaged;
            double? seconds = null;
            (int Rate, int Channels)? sound = null;
            var hasVideo = false;
            for (var at = 30L; at + 24 <= end && Counts();)
            {
                var id = new Guid(bytes.Piece(at, 16)!);
                var size = bytes.Little64(at + 16);
                if (AsfProtected.Contains(id)) throw new OwnFactsException(OwnProblem.Protected);
                if (size < 24 || size > end - at) break;
                var (inside, length) = (at + 24, size - 24);
                if (id == AsfFile && length >= 64)
                {
                    seconds = bytes.Little64(inside + 40) / 1e7 - bytes.Little64(inside + 56) / 1e3;
                }
                else if (id == AsfStream && length >= 16)
                {
                    var kind = new Guid(bytes.Piece(inside, 16)!);
                    hasVideo |= kind == AsfVideo;
                    if (kind == AsfSound && length >= 62) sound ??= ((int)Math.Min(int.MaxValue, bytes.Little32(inside + 58)), bytes.Little16(inside + 56));
                }
                else if (id == AsfContent && length is >= 10 and <= OwnTags.MaxBlock)
                {
                    Try(tags =>
                    {
                        var (title, artist) = (bytes.Little16(inside), bytes.Little16(inside + 2));
                        if (10 + title + artist > length) return;
                        tags.SetTitle(Wide(inside + 10, title));
                        tags.SetArtists([Wide(inside + 10 + title, artist)]);
                    });
                }
                else if (id == AsfMore && length is >= 2 and <= OwnTags.MaxBlock)
                {
                    Try(tags => MoreOf(inside, inside + length, tags));
                }
                at += size;
            }
            if (hasVideo) throw new OwnFactsException(OwnProblem.Unsupported);
            if (seconds is not { } s || sound is not { } f) throw Damaged;
            return new() { Format = "wma", Seconds = s, SampleRate = f.Rate, Channels = f.Channels, Tags = _tags, Sound = [new(0, bytes.Length)] };
        }

        private void MoreOf(long at, long end, OwnTags tags)
        {
            var count = bytes.Little16(at);
            at += 2;
            for (var i = 0; i < count && at + 6 <= end && Counts(); i++)
            {
                var nameLength = bytes.Little16(at);
                var value = at + 2 + nameLength;
                if (value + 4 > end) return;
                var length = bytes.Little16(value + 2);
                if (value + 4 + length > end) return;
                if (bytes.Little16(value) == 0 && Wide(at + 2, nameLength) == "WM/AlbumTitle") tags.SetAlbum(Wide(value + 4, length));
                at = value + 4 + length;
            }
        }

        private string Wide(long at, int length) => OwnTags.UpToZero(System.Text.Encoding.Unicode.GetString(bytes.Piece(at, length & ~1) ?? []));

        // MARK: WebM and Matroska

        /// <summary>Ids and sizes tell their own length by the zeros in front. Null: there is none; -1: a size that wasn't known
        /// when it was written (all ones).</summary>
        private long? Variable(ref long at, long end, bool isId)
        {
            if (at >= end) return null;
            var first = bytes.Byte(at);
            var length = System.Numerics.BitOperations.LeadingZeroCount((uint)first) - 24 + 1;
            if (length > (isId ? 4 : 8) || at + length > end) return null;
            long value = isId ? first : first & (1 << (8 - length)) - 1;
            for (var i = 1; i < length; i++) value = value << 8 | bytes.Byte(at + i);
            at += length;
            return !isId && value == (1L << (7 * length)) - 1 ? -1 : value;
        }

        private readonly record struct Element(long Id, long At, long End);

        /// <summary>A broken one ends them; what was found before it counts.</summary>
        private IEnumerable<Element> Elements(long at, long end)
        {
            while (at < end && Counts())
            {
                if (Variable(ref at, end, isId: true) is not { } id || Variable(ref at, end, isId: false) is not { } size) yield break;
                var stop = size < 0 || size > end - at ? end : at + size;
                yield return new Element(id, at, stop);
                at = stop;
            }
        }

        private OwnFacts Matroska()
        {
            var isWebM = false;
            var length = 0.0;
            var scale = 1_000_000.0;
            (int Rate, int Channels)? sound = null;
            var hasTracks = false;
            foreach (var top in Elements(0, bytes.Length))
            {
                if (top.Id == 0x1A45DFA3)
                {
                    foreach (var e in Elements(top.At, top.End))
                        if (e.Id == 0x4282) isWebM = OwnTags.UpToZero(System.Text.Encoding.Latin1.GetString(bytes.Piece(e.At, Math.Min(20, e.End - e.At)) ?? [])) == "webm";
                }
                else if (top.Id == 0x18538067)
                {
                    foreach (var e in Elements(top.At, top.End))
                    {
                        if (e.Id == 0x1549A966)
                        {
                            foreach (var i in Elements(e.At, e.End))
                            {
                                if (i.Id == 0x2AD7B1) scale = Whole(i) ?? scale;
                                if (i.Id == 0x4489) length = Real(i) ?? length;
                            }
                        }
                        else if (e.Id == 0x1654AE6B)
                        {
                            hasTracks = true;
                            foreach (var track in Elements(e.At, e.End).Where(t => t.Id == 0xAE)) sound = TrackOf(track) is var found && sound is null ? found : sound;
                        }
                        // The sound follows: nothing of it is needed.
                        if (hasTracks && length > 0) break;
                    }
                    break;
                }
            }
            if (sound is not { } f) throw Damaged;
            return new() { Format = isWebM ? "webm" : "mka", Seconds = length * scale / 1e9, SampleRate = f.Rate, Channels = f.Channels, Tags = _tags, Sound = [new(0, bytes.Length)] };
        }

        private (int Rate, int Channels)? TrackOf(Element track)
        {
            var kind = 0UL;
            (int Rate, int Channels) sound = (8000, 1); // what holds when a file doesn't say
            foreach (var e in Elements(track.At, track.End))
            {
                if (e.Id == 0x83) kind = Whole(e) ?? 0;
                if (e.Id != 0xE1) continue;
                foreach (var a in Elements(e.At, e.End))
                {
                    if (a.Id == 0xB5 && Real(a) is >= 1 and <= 1e7 and var rate) sound.Rate = (int)Math.Floor(rate + 0.5);
                    if (a.Id == 0x9F && Whole(a) is < 256 and var channels) sound.Channels = (int)channels;
                }
            }
            if (kind == 1) throw new OwnFactsException(OwnProblem.Unsupported);
            return kind == 2 ? sound : null;
        }

        private ulong? Whole(Element e)
        {
            if (e.End - e.At is < 1 or > 8) return null;
            var value = 0UL;
            for (var at = e.At; at < e.End; at++) value = value << 8 | bytes.Byte(at);
            return value;
        }

        private double? Real(Element e) => (e.End - e.At) switch
        {
            4 => BitConverter.Int32BitsToSingle((int)bytes.Big32(e.At)),
            8 => BitConverter.Int64BitsToDouble(bytes.Big32(e.At) << 32 | bytes.Big32(e.At + 4)),
            _ => null,
        };
    }
}
