import Foundation

/// What is in a music file: its format, length and tags, and which of its bytes are the sound. What is inside decides, not the
/// file's ending. docs/own-files.md, "Reading files", says what counts where; the cases are Fixtures/own-tags.json. Port:
/// windows/src/OpenMusic.Core/Library/Own/OwnFacts.cs.
public struct OwnFacts: Sendable, Equatable {
    /// Why a file isn't taken.
    public enum Problem: String, Codable, Sendable {
        /// Copy protection: recognized and refused, never worked around.
        case protected
        /// No sound can be found in it.
        case damaged
        case unsupported
    }

    /// `mp3`, `aac`, `m4a`, `alac`, `flac`, `ogg`, `opus`, `wav`, `aiff`, `wma`, `webm` or `mka`; empty with a `problem`.
    public var format = ""
    public var seconds = 0.0
    /// The sound's bytes by its length.
    public var kbps: Int?
    public var sampleRate: Int?
    public var channels: Int?
    public var tags = OwnTags()
    /// With one, nothing else is known.
    public var problem: Problem?
    /// The pieces of the file that are its sound, for `OwnPrint`.
    public internal(set) var sound: [Range<Int>] = []

    /// Boxes, blocks or frames of a tag that are looked at.
    public static let maxPieces = 10_000

    public init() {}

    /// Nil when the file can't be read (any more): that says nothing about what is in it.
    public static func read(_ bytes: OwnBytes, fileExtension: String) -> OwnFacts? {
        do {
            // Protected shops' endings: without a look.
            if ["m4p", "aax", "aa"].contains(fileExtension.lowercased()) { throw Problem.protected }
            var facts = try facts(bytes)
            guard facts.seconds.isFinite, facts.seconds > 0, facts.seconds < 1e8, facts.sound.contains(where: { !$0.isEmpty }) else { throw Problem.damaged }
            facts.kbps = Int(min(Double(facts.sound.reduce(0) { $0 + $1.count }) * 8 / facts.seconds / 1000, 1e6).rounded(.toNearestOrAwayFromZero))
            facts.sampleRate = facts.sampleRate.flatMap { $0 > 0 ? min($0, Int(Int32.max)) : nil }
            facts.channels = facts.channels.flatMap { $0 > 0 ? $0 : nil }
            return bytes.failed ? nil : facts
        } catch {
            guard !bytes.failed else { return nil }
            var facts = OwnFacts()
            facts.problem = error as? Problem ?? .damaged
            return facts
        }
    }

    private static func facts(_ bytes: OwnBytes) throws -> OwnFacts {
        let start = try OwnID3.skip(bytes, from: 0), head = bytes.read(start, 12)
        func begins(_ text: String, at: Int = 0) -> Bool { head.part(at, text.utf8.count)?.elementsEqual(text.utf8) == true }
        if begins("fLaC") { return try flac(bytes, start) }
        // The others never stand behind an ID3 tag.
        if start == 0 {
            if begins("ftyp", at: 4) { return try mp4(bytes) }
            if begins("OggS") { return try ogg(bytes) }
            if begins("RIFF"), begins("WAVE", at: 8) { return try wav(bytes) }
            if begins("FORM"), begins("AIFF", at: 8) || begins("AIFC", at: 8) { return try aiff(bytes) }
            if head.starts(with: [0x30, 0x26, 0xB2, 0x75, 0x8E, 0x66, 0xCF, 0x11]) { return try wma(bytes) }
            if head.starts(with: [0x1A, 0x45, 0xDF, 0xA3]) { return try matroska(bytes) }
        }
        // Sound in formats Songless doesn't read: that is no damage.
        if ["RIFF", "RF64", "FORM", "MAC ", "wvpk", "TTA1", "MPCK", "MP+", "caff", "DSD ", "FRM8", "#!AMR", "MThd"].contains(where: { begins($0) }) { throw Problem.unsupported }
        return try mpeg(bytes, from: start)
    }
}

extension OwnFacts.Problem: Error {}
