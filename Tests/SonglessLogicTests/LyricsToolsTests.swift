import Foundation
import Testing
@testable import SonglessLogic

/// Moved, chosen and translated lyrics. The Windows twin is windows/tests/OpenMusic.Core.Tests/LyricsToolsTests.cs; both
/// read Fixtures/lyrics.json (made-up lines).
@Suite struct LyricsToolsTests {
    private struct Cases: Decodable {
        struct Choice: Decodable { var text: String; var off: Bool?; var lrclib: Int? }
        struct Move: Decodable { var ms: Int; var by: Int; var want: Int }
        struct Synced: Decodable { var line: Double; var now: Double; var want: Int }
        struct Text: Decodable { var ms: Int; var want: String }
        struct Moved: Decodable { var ms: Int; var lines: [LyricLine]; var want: [Double?] }
        struct Taps: Decodable {
            struct Tap: Decodable { var line: Int; var now: Double; var want: Int }
            var name: String; var lines: [Double]; var taps: [Tap]
        }
        struct Key: Decodable { var text: String; var key: String? }
        struct Below: Decodable { var lines: [LyricLine]; var translations: [String: String]; var want: [String?]; var covers: Bool }
        struct Included: Decodable { var name: String; var lines: [LyricLine]; var want: [String]?; var below: [String?]? }
        var choices: [Choice]
        var moves: [Move]
        var synced: [Synced]
        var texts: [Text]
        var moved: [Moved]
        var taps: [Taps]
        var keys: [Key]
        var below: [Below]
        var included: [Included]
    }

    private let cases: Cases
    init() throws { cases = try JSONDecoder().decode(Cases.self, from: fixture("lyrics")) }

    @Test func choices() {
        for c in cases.choices {
            let wanted: LyricsChoice? = c.off == true ? .off : c.lrclib.map { .lrclib($0) }
            #expect(LyricsChoice(c.text) == wanted, "\(c.text)")
            if let wanted { #expect(wanted.text == c.text) }
        }
        #expect(LyricsChoice(nil) == nil)
    }

    @Test func offsets() {
        for c in cases.moves { #expect(LyricsOffset.moved(c.ms, by: c.by) == c.want, "\(c)") }
        for c in cases.synced { #expect(LyricsOffset.synced(line: c.line, now: c.now) == c.want, "\(c)") }
        for c in cases.texts { #expect(LyricsOffset.text(c.ms) == c.want) }
        #expect(LyricsOffset.text(1500, decimalSeparator: ",") == "+1,5")
        #expect(LyricsOffset.synced(line: .nan, now: 1) == 0)
    }

    @Test func moved() {
        for c in cases.moved { #expect(Lyrics(lines: c.lines).moved(ms: c.ms).lines.map(\.time) == c.want, "\(c.ms)") }
    }

    /// Each tap is on the lyrics as the tap before left them.
    @Test func linesTappedOneAfterTheOther() {
        for c in cases.taps {
            let lyrics = Lyrics(lines: c.lines.map { LyricLine(time: $0, text: "first test line") })
            var offset = 0
            for tap in c.taps {
                let shown = lyrics.moved(ms: offset).lines[tap.line].time ?? 0
                offset = LyricsOffset.synced(shown: shown, offset: offset, now: tap.now)
                #expect(offset == tap.want, "\(c.name) \(tap)")
            }
        }
    }

    @Test func wordsMoveWithTheirLine() {
        let line = LyricLine(time: 1, text: "two words", words: [LyricWord(time: 1, text: "two "), LyricWord(time: 1.5, text: "words")], end: 2)
        let moved = Lyrics(lines: [line]).moved(ms: 500).lines[0]
        #expect(moved.words?.map(\.time) == [1.5, 2])
        #expect(moved.end == 2.5)
    }

    @Test func keys() {
        for c in cases.keys { #expect(LyricsTranslation.key(c.text) == c.key, "\(c.text)") }
    }

    @Test func below() {
        for c in cases.below {
            let lyrics = Lyrics(lines: c.lines)
            #expect(LyricsTranslation.below(lyrics, translations: c.translations) == c.want)
            #expect(LyricsTranslation.covers(lyrics, translations: c.translations) == c.covers)
        }
        let twice = Lyrics(lines: [LyricLine(text: "first test line"), LyricLine(text: ""), LyricLine(text: "first  test line "), LyricLine(text: "second")])
        #expect(LyricsTranslation.texts(of: twice).map(\.text) == ["first test line", "second"])
    }

    @Test func included() {
        for c in cases.included {
            let found = LyricsTranslation.included(in: Lyrics(lines: c.lines))
            #expect(found?.lyrics.lines.map(\.text) == c.want, "\(c.name)")
            #expect(found?.below == c.below, "\(c.name)")
        }
    }
}
