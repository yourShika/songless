import Foundation

/// What Stream Info makes of a stream's bare facts. The Windows twin: OpenMusic.Core/Support/StreamText.cs, with the
/// same test cases.
public enum StreamText {
    /// The codec's usual name from a MIME type with or without its codecs (`audio/webm; codecs="opus"`), or from the
    /// four letters the decoder reports ("mp4a"); nil when neither says.
    public static func codec(mimeType: String?, fourLetters: String? = nil) -> String? {
        let mime = (mimeType ?? "").lowercased()
        let named = mime.range(of: "codecs=").map { mime[$0.upperBound...].trimmingCharacters(in: CharacterSet(charactersIn: "\"' ")) } ?? ""
        for name in [named, (fourLetters ?? "").trimmingCharacters(in: .whitespaces).lowercased()] where !name.isEmpty {
            if name.hasPrefix("mp4a.40.5") || name.hasPrefix("mp4a.40.29") || name == "aach" || name == "aacp" { return "HE-AAC" }
            if name.hasPrefix("mp4a.6b") || name.hasPrefix("mp4a.69") || name == ".mp3" || name == "mp3" { return "MP3" }
            if name.hasPrefix("mp4a") || name.hasPrefix("aac") { return "AAC" }
            if name.hasPrefix("opus") { return "Opus" }
            if name.hasPrefix("vorbis") { return "Vorbis" }
            if name.hasPrefix("flac") { return "FLAC" }
            if name.hasPrefix("alac") { return "ALAC" }
            if name == "lpcm" || name == "pcm" { return "PCM" }
        }
        switch mime.split(separator: ";").first.map({ $0.trimmingCharacters(in: .whitespaces) }) ?? "" {
        case "audio/mpeg", "audio/mp3": return "MP3"
        case "audio/mp4", "audio/m4a", "audio/x-m4a", "audio/aac": return "AAC"
        case "audio/webm", "audio/opus": return "Opus"
        case "audio/ogg": return "Vorbis"
        case "audio/flac", "audio/x-flac": return "FLAC"
        case "audio/wav", "audio/x-wav", "audio/wave": return "PCM"
        default: return nil
        }
    }

    /// Kilobits per second: what the service said, else what the file's size and length come to.
    public static func kbps(bitrate: Int?, bytes: Int64? = nil, seconds: Double? = nil) -> Int? {
        if let bitrate, bitrate > 0 { return Int((Double(bitrate) / 1000).rounded()) }
        guard let bytes, bytes > 0, let seconds, seconds >= 1 else { return nil }
        return Int((Double(bytes) * 8 / seconds / 1000).rounded())
    }

    /// What Sound Check does to a song this many dB above the reference, in tenths of a dB: down to -12, up to +6, and up
    /// no further than `roomDB` where the player can't go louder than full (nil: it can). Nil when the loudness isn't
    /// known.
    public static func adjustmentDB(loudnessDB: Double?, roomDB: Double? = nil) -> Double? {
        guard let loudnessDB, loudnessDB.isFinite else { return nil }
        let db = (min(roomDB ?? 6, min(6, max(-12, -loudnessDB))) * 10).rounded() / 10
        return db == 0 ? 0 : db // no "-0"
    }

    /// How far a song can still be raised at this volume (0...1) before the player is at full.
    public static func roomDB(volume: Double) -> Double {
        volume > 0 ? max(0, -20 * log10(volume)) : .infinity
    }
}
