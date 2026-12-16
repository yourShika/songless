import Testing
@testable import SonglessLogic

/// The sung line for the lock screen (the Windows tests check the same).
struct LiveLineTests {
    @Test func theLineSungNow() {
        let lyrics = Lyrics(lines: [LyricLine(time: 5, text: "first"), LyricLine(time: 9, text: " "), LyricLine(time: 12, text: "third")])
        #expect(lyrics.liveLine(at: 2) == nil)
        #expect(lyrics.liveLine(at: 4.8) == "first")
        #expect(lyrics.liveLine(at: 10) == "♪")
        #expect(lyrics.liveLine(at: 60) == "third")
        #expect(Lyrics(lines: [LyricLine(text: "unsynced")]).liveLine(at: 10) == nil)
    }
}
