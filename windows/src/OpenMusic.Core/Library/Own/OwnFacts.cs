namespace OpenMusic.Core.Library;

// Port of Sources/SonglessLogic/Own/OwnFacts.swift; both run Fixtures/own-tags.json over the files in own-audio.

/// <summary>Why a file is refused.</summary>
public enum OwnProblem
{
    /// <summary>Copy protected. Only recognized, never worked around.</summary>
    Protected,
    /// <summary>No sound can be found in it.</summary>
    Damaged,
    /// <summary>A format Songless doesn't know, or one with a video track.</summary>
    Unsupported,
}

/// <summary>Ends the reading of a file.</summary>
internal sealed class OwnFactsException(OwnProblem problem) : Exception
{
    public OwnProblem Problem { get; } = problem;
}

/// <summary>What a music file is and says (docs/own-files.md, "Reading files"). What is inside decides, not the ending. A size in
/// the file is checked against the file before anything is read, so a broken or hostile one costs nothing; broken tags are no
/// tags.</summary>
public sealed partial record OwnFacts
{
    /// <summary>With one nothing else here means anything.</summary>
    public OwnProblem? Problem { get; init; }
    /// <summary>mp3, aac, m4a, alac, flac, ogg, opus, wav, aiff, wma, webm, mka.</summary>
    public string Format { get; init; } = "";
    public double Seconds { get; init; }
    public int Kbps { get; init; }
    /// <summary>0: the file doesn't say, like <see cref="Channels"/>.</summary>
    public int SampleRate { get; init; }
    public int Channels { get; init; }
    public OwnTags Tags { get; init; } = new();
    /// <summary>The pieces of the file that are its sound, for <see cref="OwnPrint"/>.</summary>
    public IReadOnlyList<OwnRange> Sound { get; init; } = [];

    /// <summary>Endings that are always protected: such a file isn't looked into.</summary>
    private static readonly string[] ProtectedEndings = ["m4p", "aax", "aa"];

    /// <summary>Formats that are recognized and that Songless can't play.</summary>
    private static readonly byte[][] Others = [[.. "MThd"u8], [.. "wvpk"u8], [.. "MPCK"u8], [.. "MP+"u8], [.. "MAC "u8], [.. "DSD "u8], [.. "FRM8"u8], [.. "caff"u8], [.. "#!AMR"u8], [.. "TTA1"u8], [.. "RF64"u8],
        // Behind an ID3 tag.
        [.. "RIFF"u8], [.. "FORM"u8]];

    /// <summary>Boxes, blocks and frames of a tag looked at in one file.</summary>
    private const int MaxParts = 10_000;

    /// <param name="fileExtension">With or without its dot, in any case.</param>
    /// <exception cref="IOException">The file can't be read (any more): nothing is known about it.</exception>
    public static OwnFacts Read(OwnBytes bytes, string fileExtension)
    {
        try
        {
            if (ProtectedEndings.Contains(fileExtension.TrimStart('.'), StringComparer.OrdinalIgnoreCase)) return new() { Problem = OwnProblem.Protected };
            var facts = new Reader(bytes).Read();
            var length = facts.Sound.Sum(s => s.Length);
            if (!double.IsFinite(facts.Seconds) || facts.Seconds is <= 0 or >= 1e8 || length <= 0) return new() { Problem = OwnProblem.Damaged };
            return facts with { Kbps = (int)Math.Min(int.MaxValue, Math.Floor(length * 8 / facts.Seconds / 1000 + 0.5)) };
        }
        catch (OwnFactsException refusal)
        {
            return new() { Problem = refusal.Problem };
        }
    }

    /// <summary>One file being read.</summary>
    private sealed partial class Reader(OwnBytes bytes)
    {
        private readonly OwnTags _tags = new();
        private int _parts;

        /// <summary>False: enough parts for one file.</summary>
        private bool Counts() => ++_parts <= MaxParts;

        private static OwnFactsException Damaged => new(OwnProblem.Damaged);

        public OwnFacts Read()
        {
            // Any ID3v2 in front: only what follows is the format.
            var start = 0L;
            while (Id3At(start) is { } block)
            {
                if (!Counts()) throw Damaged;
                start = block.End;
            }
            if (bytes.Is(start, "fLaC"u8)) return Flac(start);
            if (bytes.Is(4, "ftyp"u8)) return Mp4();
            if (bytes.Is(0, "OggS"u8)) return Ogg();
            if (bytes.Is(0, "RIFF"u8)) return bytes.Is(8, "WAVE"u8) ? Wav() : throw new OwnFactsException(OwnProblem.Unsupported);
            if (bytes.Is(0, "FORM"u8)) return bytes.Is(8, "AIFF"u8) || bytes.Is(8, "AIFC"u8) ? Aiff() : throw new OwnFactsException(OwnProblem.Unsupported);
            if (bytes.Is(0, [0x30, 0x26, 0xB2, 0x75, 0x8E, 0x66, 0xCF, 0x11])) return Wma();
            if (bytes.Is(0, [0x1A, 0x45, 0xDF, 0xA3])) return Matroska();
            if (Others.Any(o => bytes.Is(start, o))) throw new OwnFactsException(OwnProblem.Unsupported);
            return Mpeg();
        }

        /// <summary>Broken tags are no tags: whatever goes wrong in them, the sound counts.</summary>
        private void Try(Action<OwnTags> read)
        {
            var tags = new OwnTags();
            try { read(tags); }
            catch (Exception e) when (e is OwnFactsException or ArgumentException or IndexOutOfRangeException or FormatException or OverflowException or InvalidOperationException) { return; }
            _tags.FillFrom(tags);
        }
    }
}
