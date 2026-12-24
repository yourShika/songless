import Foundation
import Testing
@testable import SonglessLogic

/// Reading music files, and the id of their sound. The Windows twin is windows/tests/OpenMusic.Core.Tests/OwnFactsTests.cs;
/// both read own-tags.json, own-prints.json and the files in own-audio, made by scripts/own-audio-fixtures.py.
@Suite struct OwnFactsTests {
    private struct Expect: Decodable {
        struct Tags: Decodable {
            struct Picture: Decodable { var length: Int, sha256: String, offset: Int? }
            var title: String?, artists: [String]?, album: String?, albumArtist: String?, track: Int?, disc: Int?, year: Int?
            var isrc: String?, text: String?, timedText: String?, picture: Picture?
        }
        var problem: String?, format: String?, seconds: Double?, kbps: Int?, sampleRate: Int?, channels: Int?, tags: Tags?
    }
    private struct Cases: Decodable {
        struct Case: Decodable { var file: String, about: String, fileExtension: String?, expect: Expect }
        struct Large: Decodable {
            struct Insert: Decodable { var at: Int, hex: String, count: Int }
            var about: String, file: String, insert: Insert, expect: Expect, sound: [[Int]]?
        }
        var files: [Case], large: [Large]
    }

    static func file(_ name: String) throws -> URL {
        try #require(Bundle.module.url(forResource: "Fixtures/own-audio/\(name)", withExtension: nil))
    }

    private static func sha256(_ data: Data) -> String { SHA256Hex.of(data) }

    private func check(_ facts: OwnFacts?, _ expect: Expect, in bytes: OwnBytes, _ name: String, isLarge: Bool = false) throws {
        let facts = try #require(facts, "\(name)")
        #expect(facts.problem?.rawValue == expect.problem, "\(name)")
        guard expect.problem == nil else { return #expect(facts.tags == OwnTags() && facts.format.isEmpty, "\(name)") }
        #expect(facts.format == expect.format, "\(name)")
        #expect(abs(facts.seconds - (expect.seconds ?? 0)) < 0.001, "\(name): \(facts.seconds)")
        if !isLarge {
            #expect(facts.kbps == expect.kbps, "\(name)")
            #expect(facts.sampleRate == expect.sampleRate && facts.channels == expect.channels, "\(name)")
        }
        let tags = facts.tags, want = try #require(expect.tags)
        #expect(tags.title == want.title && tags.artists == want.artists && tags.album == want.album && tags.albumArtist == want.albumArtist, "\(name): \(tags)")
        #expect(tags.track == want.track && tags.disc == want.disc && tags.year == want.year && tags.isrc == want.isrc, "\(name): \(tags)")
        #expect(tags.text == want.text && tags.timedText == want.timedText, "\(name): \(tags)")
        #expect((tags.picture == nil) == (want.picture == nil), "\(name)")
        if let picture = tags.picture, let want = want.picture {
            let data = try #require(picture.data(from: bytes))
            #expect(picture.length == want.length && data.count == want.length && Self.sha256(data) == want.sha256, "\(name)")
            if let offset = want.offset { #expect(picture.offset == offset, "\(name)") }
        }
    }

    @Test func everyFile() throws {
        let cases = try JSONDecoder().decode(Cases.self, from: fixture("own-tags")).files
        #expect(cases.count >= 96)
        for c in cases {
            let url = try Self.file(c.file), bytes = try #require(OwnBytes(url)), ending = c.fileExtension ?? url.pathExtension
            try check(OwnFacts.read(bytes, fileExtension: ending), c.expect, in: bytes, "\(c.file) (\(c.about))")
            // The same from memory.
            let memory = OwnBytes(try Data(contentsOf: url))
            #expect(OwnFacts.read(memory, fileExtension: ending) == OwnFacts.read(bytes, fileExtension: ending))
        }
    }

    @Test func filesTooLargeToKeep() throws {
        for c in try JSONDecoder().decode(Cases.self, from: fixture("own-tags")).large {
            var data = [UInt8](try Data(contentsOf: Self.file(c.file)))
            let hex = Array(c.insert.hex), piece = stride(from: 0, to: hex.count, by: 2).map { UInt8(String(hex[$0...$0 + 1]), radix: 16)! }
            data.insert(contentsOf: Array(repeatElement(piece, count: c.insert.count).joined()), at: c.insert.at)
            let bytes = OwnBytes(data)
            let facts = OwnFacts.read(bytes, fileExtension: String(c.file.split(separator: ".").last!))
            try check(facts, c.expect, in: bytes, c.about, isLarge: true)
            if let sound = c.sound { #expect(facts?.sound.map { [$0.lowerBound, $0.count] } == sound, "\(c.about)") }
        }
    }

    // MARK: The id

    private struct Prints: Decodable {
        struct Case: Decodable { var file: String, sound: [[Int]], print: String }
        struct Made: Decodable { var length: Int, print: String }
        var files: [Case], same: [[String]], different: [String], made: [Made]
    }

    private func print(_ name: String) throws -> String {
        let url = try Self.file(name), bytes = try #require(OwnBytes(url)), facts = try #require(OwnFacts.read(bytes, fileExtension: url.pathExtension))
        return try #require(OwnPrint.of(bytes, facts))
    }

    @Test func theId() throws {
        let cases = try JSONDecoder().decode(Prints.self, from: fixture("own-prints"))
        #expect(cases.files.count >= 73)
        for c in cases.files {
            let url = try Self.file(c.file), bytes = try #require(OwnBytes(url)), facts = try #require(OwnFacts.read(bytes, fileExtension: url.pathExtension))
            #expect(facts.sound.map { [$0.lowerBound, $0.count] } == c.sound, "\(c.file)")
            #expect(OwnPrint.of(bytes, facts) == c.print, "\(c.file)")
        }
        for group in cases.same { #expect(Set(try group.map(print)).count == 1, "\(group[0])") }
        #expect(Set(try cases.different.map(print)).count == cases.different.count)
        for c in cases.made {
            let bytes = OwnBytes((0..<c.length).map { UInt8(($0 * 7 + ($0 >> 8) * 13 + ($0 >> 16) * 31) & 255) })
            #expect(OwnPrint.of(bytes, sound: [0..<c.length]) == c.print, "\(c.length)")
        }
    }

    // MARK: Files made to do harm

    /// Whatever is in a file, reading ends, and quickly. Every file is cut at each place and gets bytes changed.
    @Test func brokenFilesEnd() throws {
        let folder = try Self.file("plain.mp3").deletingLastPathComponent()
        var seed: UInt64 = 42
        func random(_ below: Int) -> Int {
            seed = seed &* 6_364_136_223_846_793_005 &+ 1_442_695_040_888_963_407
            return Int(seed >> 33) % below
        }
        for url in try FileManager.default.contentsOfDirectory(at: folder, includingPropertiesForKeys: nil).sorted(by: { $0.path < $1.path }) {
            let data = [UInt8](try Data(contentsOf: url))
            guard data.count > 16 else { continue }
            for step in 0..<60 {
                var broken = data
                if step % 3 == 0 { broken.removeLast(random(data.count)) }
                for _ in 0..<(step % 3 == 0 ? 0 : 1 + step % 7) where !broken.isEmpty {
                    // Mostly in front, where the sizes are.
                    broken[random(step % 2 == 0 ? broken.count : min(broken.count, 600))] = [0, 0xFF, 0x7F, 0x80, UInt8(random(256))][random(5)]
                }
                let bytes = OwnBytes(broken)
                let facts = try #require(OwnFacts.read(bytes, fileExtension: url.pathExtension))
                guard facts.problem == nil else { continue }
                #expect(facts.seconds > 0 && facts.sound.allSatisfy { $0.lowerBound >= 0 && $0.upperBound <= broken.count })
                #expect(OwnPrint.of(bytes, facts)?.count == 40)
                if let picture = facts.tags.picture { #expect(picture.data(from: bytes)?.count == picture.length) }
            }
        }
    }

    /// A drive that goes away while a file is read: no answer, instead of "damaged".
    @Test func aFileThatCannotBeRead() throws {
        #expect(OwnBytes(URL(fileURLWithPath: "/nowhere/at/all.mp3")) == nil)
        let url = FileManager.default.temporaryDirectory.appendingPathComponent("own-\(UUID()).wav")
        defer { try? FileManager.default.removeItem(at: url) }
        try Data(contentsOf: Self.file("plain.wav")).write(to: url)
        let bytes = try #require(OwnBytes(url)), handle = try FileHandle(forWritingTo: url)
        try handle.truncate(atOffset: 0)
        #expect(OwnFacts.read(bytes, fileExtension: "wav") == nil && bytes.failed)
        #expect(OwnPrint.of(bytes, sound: [0..<100]) == nil)
    }

    /// Only read: size, time and bytes stay.
    @Test func theFileStaysAsItIs() throws {
        let url = FileManager.default.temporaryDirectory.appendingPathComponent("own-\(UUID()).mp3")
        defer { try? FileManager.default.removeItem(at: url) }
        let data = try Data(contentsOf: Self.file("all-tags.mp3"))
        try data.write(to: url)
        try FileManager.default.setAttributes([.modificationDate: Date(timeIntervalSince1970: 1_700_000_000), .posixPermissions: 0o444], ofItemAtPath: url.path)
        let bytes = try #require(OwnBytes(url))
        #expect(OwnFacts.read(bytes, fileExtension: "mp3")?.problem == nil)
        #expect(try Data(contentsOf: url) == data)
        #expect(try FileManager.default.attributesOfItem(atPath: url.path)[.modificationDate] as? Date == Date(timeIntervalSince1970: 1_700_000_000))
    }
}

/// Names from files and tags that say nothing. The Windows twin is OwnNamesTests.cs; both read own-names.json.
@Suite struct OwnNamesTests {
    private struct Cases: Decodable {
        struct Guess: Decodable {
            struct Expect: Decodable { var title: String, artist: String?, track: Int?, disc: Int? }
            var name: String, file: String, others: [String], expect: Expect
        }
        struct Placeholder: Decodable { var field: String, text: String, kept: Bool }
        struct Album: Decodable { var name: String, folder: String, isRoot: Bool, albums: [String?], expect: String? }
        var guess: [Guess], placeholders: [Placeholder], albums: [Album]
    }

    @Test func namesFromFiles() throws {
        let cases = try JSONDecoder().decode(Cases.self, from: fixture("own-names"))
        #expect(cases.guess.count >= 35 && cases.placeholders.count >= 42)
        for c in cases.guess {
            let expect = OwnNames.Guess(title: c.expect.title, artist: c.expect.artist, track: c.expect.track, disc: c.expect.disc)
            #expect(OwnNames.guess(c.file, others: c.others) == expect, "\(c.name)")
            // Composed letters, not only equal ones: ids and searches compare bytes elsewhere.
            #expect(OwnNames.guess(c.file, others: c.others).title.utf8.elementsEqual(expect.title.utf8), "\(c.name)")
            #expect(OwnNames.Folder(c.others + [c.file]).guess(c.file) == expect, "\(c.name)")
        }
        let fields: [String: OwnNames.Field] = ["title": .title, "artist": .artist, "album": .album]
        for c in cases.placeholders { #expect(OwnNames.says(c.text, try #require(fields[c.field])) == c.kept, "\(c.field): \(c.text)") }
        for c in cases.albums { #expect(OwnNames.album(folder: c.folder, isRoot: c.isRoot, albums: c.albums) == c.expect, "\(c.name)") }
    }
}
