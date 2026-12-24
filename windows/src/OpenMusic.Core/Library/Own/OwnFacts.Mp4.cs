using System.Text;

namespace OpenMusic.Core.Library;

/// <summary>M4A and MP4: boxes in boxes.</summary>
public sealed partial record OwnFacts
{
    private sealed partial class Reader
    {
        private const int MaxDepth = 16;

        private readonly record struct Box(string Name, long At, long End);

        /// <summary>The boxes in a piece of the file. One that is larger than the piece ends them; at the top it ends at the end of
        /// the file when it is the sound.</summary>
        private IEnumerable<Box> Boxes(long at, long end, int depth)
        {
            if (depth > MaxDepth) yield break;
            while (at + 8 <= end && Counts())
            {
                var (size, head) = (bytes.Big32(at), 8);
                var name = Encoding.Latin1.GetString(bytes.Piece(at + 4, 4)!);
                if (size == 1)
                {
                    if (at + 16 > end) yield break;
                    (size, head) = (bytes.Big64(at + 8), 16);
                }
                if (size == 0 || (size > end - at && depth == 1 && name == "mdat")) size = end - at;
                if (size < head || size > end - at) yield break;
                yield return new Box(name, at + head, at + size);
                at += size;
            }
        }

        private IEnumerable<Box> Boxes(Box parent, int depth) => Boxes(parent.At, parent.End, depth);

        /// <summary>A sound track.</summary>
        private sealed class Track
        {
            public long Id;
            public string Kind = "", Entry = "";
            public long Scale;
            public int Rate, Channels;
        }

        /// <summary>Samples in a fragment, and how long they are together; null: each as long as the track's usual one.</summary>
        private readonly record struct Run(long Track, long Samples, long? Length);

        private OwnFacts Mp4()
        {
            var sound = new List<OwnRange>();
            var tracks = new List<Track>();
            var usual = new Dictionary<long, long>();
            var runs = new List<Run>();
            Box? list = null;
            (long Scale, long Length)? movie = null;
            foreach (var top in Boxes(0, bytes.Length, 1))
            {
                switch (top.Name)
                {
                    case "mdat": sound.Add(new(top.At, top.End - top.At)); break;
                    case "moov":
                        foreach (var box in Boxes(top, 2))
                        {
                            switch (box.Name)
                            {
                                case "mvhd": movie = LengthOf(box); break;
                                case "trak": tracks.Add(TrackOf(box)); break;
                                case "mvex":
                                    foreach (var e in Boxes(box, 3).Where(b => b.Name == "trex" && b.End - b.At >= 16)) usual[bytes.Big32(e.At + 4)] = bytes.Big32(e.At + 12);
                                    break;
                                case "udta":
                                    // QuickTime's has no version in front.
                                    foreach (var meta in Boxes(box, 3).Where(b => b.Name == "meta" && b.End - b.At > 8))
                                        list ??= Boxes(meta.At + (bytes.Is(meta.At + 4, "hdlr"u8) ? 0 : 4), meta.End, 4).Where(b => b.Name == "ilst").Select(b => (Box?)b).FirstOrDefault();
                                    break;
                            }
                        }
                        break;
                    case "moof":
                        foreach (var fragment in Boxes(top, 2).Where(b => b.Name == "traf")) Runs(fragment, runs);
                        break;
                }
            }
            // A cover, or pictures for chapters, are no video.
            if (tracks.Any(t => t.Kind == "vide" && t.Entry is not ("jpeg" or "png " or "mjpa" or "mjpb"))) throw new OwnFactsException(OwnProblem.Unsupported);
            if (tracks.FirstOrDefault(t => t.Kind == "soun") is not { Entry.Length: > 0 } track || sound.Count == 0 || movie is not { } m) throw Damaged;
            if (list is { } tags && tags.End - tags.At <= OwnTags.MaxBlock) Try(t => ReadList(tags, t));
            double seconds;
            if (m is { Length: > 0, Scale: > 0 }) seconds = (double)m.Length / m.Scale;
            else if (track.Scale > 0) seconds = runs.Where(r => track.Id == 0 || r.Track == track.Id).Sum(r => (double)(r.Length ?? r.Samples * usual.GetValueOrDefault(r.Track))) / track.Scale;
            else throw Damaged;
            // The entry has no room for more than 65535 Hz.
            var rate = track.Rate > 0 ? track.Rate : (int)Math.Min(track.Scale, int.MaxValue);
            return new() { Format = track.Entry == "alac" ? "alac" : "m4a", Seconds = seconds, SampleRate = rate, Channels = track.Channels, Tags = _tags, Sound = sound };
        }

        /// <summary>From mvhd or mdhd: units a second, and the length in them, 0 when it isn't known.</summary>
        private (long Scale, long Length) LengthOf(Box box)
        {
            if (bytes.Byte(box.At) != 0) return (bytes.Big32(box.At + 20), bytes.Big64(box.At + 24) is < long.MaxValue and var n ? n : 0);
            return (bytes.Big32(box.At + 12), bytes.Big32(box.At + 16) is < uint.MaxValue and var length ? length : 0);
        }

        private Track TrackOf(Box box)
        {
            var track = new Track();
            foreach (var part in Boxes(box, 3))
            {
                if (part.Name == "tkhd") track.Id = bytes.Big32(part.At + (bytes.Byte(part.At) != 0 ? 20 : 12));
                if (part.Name != "mdia") continue;
                Box? entries = null;
                foreach (var media in Boxes(part, 4))
                {
                    if (media.Name == "hdlr" && media.End - media.At >= 12) track.Kind = Encoding.Latin1.GetString(bytes.Piece(media.At + 8, 4)!);
                    else if (media.Name == "mdhd") track.Scale = LengthOf(media).Scale;
                    else if (media.Name == "minf")
                    {
                        foreach (var table in Boxes(media, 5).Where(b => b.Name == "stbl"))
                            foreach (var b in Boxes(table, 6).Where(b => b.Name == "stsd")) entries ??= b;
                    }
                }
                if (entries is not { } list || list.End - list.At < 8) continue;
                foreach (var entry in Boxes(list.At + 8, list.End, 7))
                {
                    if (entry.Name is "drms" or "drmi" or "enca" or "encv") throw new OwnFactsException(OwnProblem.Protected);
                    var size = entry.End - entry.At;
                    // Behind the numbers of a sound (QuickTime's later versions have more of them), and behind those of a picture.
                    var more = size >= 28 ? bytes.Big16(entry.At + 8) switch { 1 => 16, 2 => 36, _ => 0 } : 0;
                    foreach (var numbers in new[] { 28 + more, 78 })
                        if (size > numbers && Boxes(entry.At + numbers, entry.End, 8).Any(b => b.Name == "sinf")) throw new OwnFactsException(OwnProblem.Protected);
                    if (track.Entry.Length > 0) continue;
                    track.Entry = entry.Name;
                    if (size >= 28) (track.Channels, track.Rate) = (bytes.Big16(entry.At + 16), bytes.Big16(entry.At + 24));
                }
            }
            return track;
        }

        private void Runs(Box fragment, List<Run> runs)
        {
            var track = 0L;
            long? each = null;
            foreach (var box in Boxes(fragment, 3))
            {
                if (box.Name is not ("tfhd" or "trun") || box.End - box.At < 8) continue;
                var flags = bytes.Big32(box.At) & 0xFFFFFF;
                if (box.Name == "tfhd")
                {
                    track = bytes.Big32(box.At + 4);
                    var at = box.At + 8 + ((flags & 1) != 0 ? 8 : 0) + ((flags & 2) != 0 ? 4 : 0);
                    each = (flags & 8) != 0 && at + 4 <= box.End ? bytes.Big32(at) : null;
                    continue;
                }
                var count = bytes.Big32(box.At + 4);
                if ((flags & 0x100) == 0)
                {
                    runs.Add(new(track, count, each is { } same ? count * same : null));
                    continue;
                }
                var first = box.At + 8 + ((flags & 1) != 0 ? 4 : 0) + ((flags & 4) != 0 ? 4 : 0);
                var width = 4 * System.Numerics.BitOperations.PopCount((uint)(flags & 0xF00));
                var total = 0L;
                for (var i = 0L; i < count && first + (i + 1) * width <= box.End; i++) total += bytes.Big32(first + i * width);
                runs.Add(new(track, count, total));
            }
        }

        private void ReadList(Box list, OwnTags tags)
        {
            foreach (var item in Boxes(list, 5))
            {
                // Eight bytes in front of each value: what kind it is, and a language.
                if (item.Name is not ("\u00A9nam" or "\u00A9ART" or "aART" or "\u00A9alb" or "\u00A9day" or "\u00A9lyr" or "trkn" or "disk" or "covr")) continue;
                List<Box> values = [.. Boxes(item, 6).Where(b => b.Name == "data" && b.End - b.At > 8).Take(100).Select(b => b with { At = b.At + 8 })];
                if (values.Count == 0) continue;
                switch (item.Name)
                {
                    case "\u00A9nam": tags.SetTitle(TextOf(values[0])); break;
                    case "\u00A9ART": tags.SetArtists(values.Select(TextOf)); break;
                    case "aART": tags.SetAlbumArtist(TextOf(values[0])); break;
                    case "\u00A9alb": tags.SetAlbum(TextOf(values[0])); break;
                    case "\u00A9day": tags.SetYear(TextOf(values[0])); break;
                    case "\u00A9lyr" when values[0].End - values[0].At <= OwnTags.MaxText: tags.SetLyrics(TextOf(values[0])); break;
                    case "trkn" when values[0].End - values[0].At >= 4: tags.SetTrack(bytes.Big16(values[0].At + 2)); break;
                    case "disk" when values[0].End - values[0].At >= 4: tags.SetDisc(bytes.Big16(values[0].At + 2)); break;
                    case "covr" when values[0].End - values[0].At <= OwnTags.MaxPicture: tags.SetPicture(new((int)(values[0].End - values[0].At), values[0].At, null)); break;
                }
            }
        }

        private string TextOf(Box value)
        {
            var text = bytes.Piece(value.At, Math.Min(value.End - value.At, OwnTags.MaxText)) ?? [];
            return bytes.Big32(value.At - 8) == 2 ? Encoding.BigEndianUnicode.GetString(text) : Encoding.UTF8.GetString(text);
        }
    }
}
