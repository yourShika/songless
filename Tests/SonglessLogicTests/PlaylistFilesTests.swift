import Foundation
import Testing
@testable import SonglessLogic

/// M3U8 and CSV, the same files on both apps. The Windows twin is PlaylistFileFixtureTests in
/// windows/tests/OpenMusic.Core.Tests/PlaylistFileFixtureTests.cs; both read Fixtures/playlist-files.json.
@Suite struct PlaylistFilesTests {
    private struct Entry: Decodable {
        var title: String
        var artist: String
        var album: String
        var duration: Double?
        var service: String
        var link: String
        var value: PlaylistFileEntry { PlaylistFileEntry(title: title, artist: artist, album: album, duration: duration, service: service, link: link) }
    }
    private struct Cases: Decodable {
        struct Write: Decodable { var name: String; var entries: [Entry]; var m3u8: String; var csv: String }
        struct Read: Decodable { var name: String; var text: String; var fileName: String?; var listName: String?; var expect: [Entry] }
        struct Duration: Decodable {
            var text: String
            var seconds: Double?
            init(from decoder: any Decoder) throws {
                var c = try decoder.unkeyedContainer()
                text = try c.decode(String.self)
                seconds = try c.decodeIfPresent(Double.self)
            }
        }
        var write: Write
        var read: [Read]
        var fileNames: [String: String]
        var durations: [Duration]
        var links: [[String?]]
    }

    private let cases: Cases
    init() throws { cases = try JSONDecoder().decode(Cases.self, from: fixture("playlist-files")) }

    @Test func writes() {
        let entries = cases.write.entries.map(\.value)
        #expect(PlaylistFiles.writeM3U8(name: cases.write.name, entries: entries) == cases.write.m3u8)
        #expect(PlaylistFiles.writeCSV(entries) == cases.write.csv)
        #expect(PlaylistFiles.text(of: PlaylistFiles.csvData(entries)) == cases.write.csv)
        #expect(PlaylistFiles.read(cases.write.csv, fileName: "list.csv").prefix(3) == entries.prefix(3))
    }

    @Test func reads() {
        for c in cases.read {
            #expect(PlaylistFiles.read(c.text, fileName: c.fileName) == c.expect.map(\.value), "\(c.name)")
            #expect(PlaylistFiles.name(in: c.text, fileName: c.fileName) == c.listName, "\(c.name)")
        }
    }

    @Test func fileNamesDurationsAndLinks() {
        for (title, name) in cases.fileNames { #expect(PlaylistFiles.safeFileName(title) == name) }
        for c in cases.durations { #expect(PlaylistFiles.parseDuration(c.text) == c.seconds, "\(c.text)") }
        for c in cases.links {
            let entry = PlaylistFileEntry(service: c[1] ?? "", link: c[0] ?? "")
            #expect(entry.linkedService?.rawValue == c[2])
            #expect(entry.linkedID == c[3])
        }
    }

    @Test func otherEncodings() {
        #expect(PlaylistFiles.text(of: Data([0xFF, 0xFE, 0x41, 0x00, 0xE4, 0x00])) == "Aä")
        #expect(PlaylistFiles.text(of: Data([0x41, 0xE4])) == "Aä")
    }
}
