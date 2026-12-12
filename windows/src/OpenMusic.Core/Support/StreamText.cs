namespace OpenMusic.Core.Support;

/// <summary>What Stream Info makes of a stream's bare facts. The iPhone's twin: Sources/SonglessLogic/StreamText.swift,
/// with the same test cases.</summary>
public static class StreamText
{
    /// <summary>The codec's usual name from a MIME type with or without its codecs ("audio/webm; codecs=\"opus\""),
    /// or from the four letters the decoder reports ("mp4a"); null when neither says.</summary>
    public static string? Codec(string? mimeType, string? fourLetters = null)
    {
        var mime = (mimeType ?? "").ToLowerInvariant();
        var at = mime.IndexOf("codecs=", StringComparison.Ordinal);
        var named = at < 0 ? "" : mime[(at + 7)..].Trim('"', ' ', '\'');
        foreach (var name in new[] { named, (fourLetters ?? "").Trim().ToLowerInvariant() })
        {
            if (name.Length == 0) continue;
            if (name.StartsWith("mp4a.40.5", StringComparison.Ordinal) || name.StartsWith("mp4a.40.29", StringComparison.Ordinal) || name is "aach" or "aacp") return "HE-AAC";
            if (name.StartsWith("mp4a.6b", StringComparison.Ordinal) || name.StartsWith("mp4a.69", StringComparison.Ordinal) || name is ".mp3" or "mp3") return "MP3";
            if (name.StartsWith("mp4a", StringComparison.Ordinal) || name.StartsWith("aac", StringComparison.Ordinal)) return "AAC";
            if (name.StartsWith("opus", StringComparison.Ordinal)) return "Opus";
            if (name.StartsWith("vorbis", StringComparison.Ordinal)) return "Vorbis";
            if (name.StartsWith("flac", StringComparison.Ordinal)) return "FLAC";
            if (name.StartsWith("alac", StringComparison.Ordinal)) return "ALAC";
            if (name is "lpcm" or "pcm") return "PCM";
        }
        return mime.Split(';')[0].Trim() switch
        {
            "audio/mpeg" or "audio/mp3" => "MP3",
            "audio/mp4" or "audio/m4a" or "audio/x-m4a" or "audio/aac" => "AAC",
            "audio/webm" or "audio/opus" => "Opus",
            "audio/ogg" => "Vorbis",
            "audio/flac" or "audio/x-flac" => "FLAC",
            "audio/wav" or "audio/x-wav" or "audio/wave" => "PCM",
            _ => null,
        };
    }

    /// <summary>Kilobits per second: what the service said, else what the file's size and length come to.</summary>
    public static int? Kbps(int? bitrate, long? bytes = null, double? seconds = null)
    {
        if (bitrate is > 0) return (int)Math.Round(bitrate.Value / 1000.0, MidpointRounding.AwayFromZero);
        if (bytes is not > 0 || seconds is not >= 1) return null;
        return (int)Math.Round(bytes.Value * 8 / seconds.Value / 1000, MidpointRounding.AwayFromZero);
    }

    /// <summary>What Sound Check does to a song this many dB above the reference, in tenths of a dB: down to −12, up to
    /// +6, and up no further than <paramref name="roomDb"/> where the player can't go louder than full (null: it can).
    /// Null when the loudness isn't known.</summary>
    public static double? AdjustmentDb(double? loudnessDb, double? roomDb = null)
    {
        if (loudnessDb is not { } loudness || !double.IsFinite(loudness)) return null;
        var db = Math.Round(Math.Min(Math.Clamp(-loudness, -12, 6), roomDb ?? 6) * 10, MidpointRounding.AwayFromZero) / 10;
        return db == 0 ? 0 : db; // no "−0"
    }

    /// <summary>How far a song can still be raised at this volume (0…1) before the player is at full.</summary>
    public static double RoomDb(double volume) => volume > 0 ? Math.Max(0, -20 * Math.Log10(volume)) : double.PositiveInfinity;
}
