import Foundation
import Testing
@testable import SonglessLogic

/// Finding songs by a line. The Windows twin is windows/tests/OpenMusic.Core.Tests/LyricsSearchTests.cs; both read
/// Fixtures/lyrics-search.json (made-up lines).
@Suite struct LyricsSearchTests {
    private struct Cases: Decodable {
        struct Song: Decodable { var id: String; var lines: [String] }
        struct Fold: Decodable { var text: String; var want: String }
        struct Worth: Decodable { var text: String; var want: Bool }
        struct Place: Decodable, Equatable {
            var id: String
            var line: Int
            init(_ hit: LyricsSearch.Hit) { id = hit.id; line = hit.line }
            init(from decoder: any Decoder) throws {
                var values = try decoder.unkeyedContainer()
                id = try values.decode(String.self)
                line = try values.decode(Int.self)
            }
        }
        struct Query: Decodable { var name: String; var query: String; var want: [Place] }
        var songs: [Song]
        var folds: [Fold]
        var worth: [Worth]
        var queries: [Query]
    }

    private let cases: Cases
    init() throws { cases = try JSONDecoder().decode(Cases.self, from: fixture("lyrics-search")) }

    @Test func folding() {
        for c in cases.folds { #expect(LyricsSearch.fold(c.text) == c.want, "\(c.text)") }
        for c in cases.worth { #expect(LyricsSearch.isWorthIt(c.text) == c.want, "\(c.text)") }
    }

    @Test func finds() {
        let entries = cases.songs.compactMap { song in LyricsSearchEntry(id: song.id, lyrics: Lyrics(lines: song.lines.map { LyricLine(text: $0) })) }
        #expect(entries.count == cases.songs.count - 1)
        for c in cases.queries { #expect(LyricsSearch.hits(c.query, in: entries).map(Cases.Place.init) == c.want, "\(c.name)") }
    }

    // MARK: The kept lyrics

    private final class Clock: @unchecked Sendable { var now = Date(timeIntervalSince1970: 1_800_000_000) }

    private func library(_ clock: Clock = Clock(), max: Int = 1000) -> (LyricsLibrary, URL) {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("lyrics-" + UUID().uuidString)
        return (LyricsLibrary(directory: folder, maxSongs: max, now: { clock.now }), folder)
    }

    private func lyrics(_ lines: String..., synced: Bool = true) -> Lyrics {
        Lyrics(lines: lines.enumerated().map { LyricLine(time: synced ? Double($0.offset) * 4 : nil, text: $0.element) }, source: "Test")
    }

    @Test func keepsAndFinds() async {
        let (library, folder) = library()
        defer { try? FileManager.default.removeItem(at: folder) }
        let a = song("Harbour Light", "Mara Vale", id: "aB", extra: ["substituteFor": "x"]), b = song("Night Drive", "Glass Harbor", id: "Ab")
        await library.keep(a, lyrics: lyrics("first test line", "the blue train leaves at nine"))
        #expect(await library.search("blue train leaves").map(\.track.id) == [a.id])
        // Kept after the index was made, and under an id that differs only in case.
        await library.keep(b, lyrics: lyrics("nobody sees the blue train leaves turn", "second test line", synced: false))
        let found = await library.search("blue train leaves")
        #expect(found.map(\.track.id) == [b.id, a.id])
        #expect(found.map(\.time) == [nil, 4])
        #expect(found[1].text == "the blue train leaves at nine")
        #expect(found[1].track.extra.isEmpty)
        // The same from the files, without the index.
        await library.forgetIndex()
        #expect(Set(await library.search("blue train leaves").map(\.track.id)) == [a.id, b.id])
        // A download's lyrics, unless they are kept already.
        let c = song("Slow Water", "North Pier", id: "c")
        let others = [(track: a, lyrics: lyrics("x", "y")), (track: c, lyrics: lyrics("a blue train leaves", "the pier"))]
        #expect(await library.search("a blue train leaves", others: others).first?.track.id == c.id)
        #expect(await library.size().songs == 2)
        await library.clear()
        #expect(await library.search("blue train leaves").isEmpty)
        #expect(await library.size().songs == 0)
    }

    @Test func usableWithoutALookup() async {
        let clock = Clock()
        let (library, folder) = library(clock)
        defer { try? FileManager.default.removeItem(at: folder) }
        let synced = song("One", "A", id: "1"), plain = song("Two", "A", id: "2"), chosen = song("Three", "A", id: "3")
        await library.keep(synced, lyrics: lyrics("first test line", "second"))
        await library.keep(plain, lyrics: lyrics("first test line", "second", synced: false))
        await library.keep(chosen, lyrics: lyrics("first test line", "second", synced: false), choice: "lrclib:7")
        #expect(await library.usable(synced.id, choice: nil) != nil)
        #expect(await library.usable(plain.id, choice: nil) == nil)
        #expect(await library.usable(chosen.id, choice: nil) == nil)
        #expect(await library.usable(chosen.id, choice: "lrclib:8") == nil)
        clock.now += 31 * 24 * 3600
        #expect(await library.usable(synced.id, choice: nil) == nil)
        #expect(await library.usable(chosen.id, choice: "lrclib:7") != nil)
        // Nothing to read in it: the old ones go too.
        await library.keep(chosen, lyrics: Lyrics(lines: [LyricLine(text: "♪")]))
        #expect(await library.lyrics(chosen.id) == nil)
    }

    @Test func keepsOnlySoMany() async {
        let (library, folder) = library(max: 5)
        defer { try? FileManager.default.removeItem(at: folder) }
        for i in 0..<21 { await library.keep(song("S\(i)", "A", id: "s\(i)"), lyrics: lyrics("first test line", "second")) }
        #expect(await library.size().songs == 5)
    }
}
