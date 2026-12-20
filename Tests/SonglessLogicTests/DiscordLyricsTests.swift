import Foundation
import Testing
@testable import SonglessLogic

/// The lyrics in the Discord status (the Windows tests check the same in DiscordLyricsTests.cs).
struct DiscordLyricsTests {
    private func lyrics(_ lines: (TimeInterval?, String)...) -> Lyrics {
        Lyrics(lines: lines.map { LyricLine(time: $0.0, text: $0.1) })
    }

    @Test func oneLine() {
        let song = lyrics((10, "First made-up line"), (20, "Second made-up line"))
        #expect(DiscordLyrics.at(song, seconds: 5, reach: 4) == .init(text: nil, next: 10))
        // A quarter second early, as on screen.
        #expect(DiscordLyrics.at(song, seconds: 9.8, reach: 4) == .init(text: "First made-up line", next: 20))
        #expect(DiscordLyrics.at(song, seconds: 12, reach: 4) == .init(text: "First made-up line", next: 20))
        #expect(DiscordLyrics.at(song, seconds: 21, reach: 4) == .init(text: "Second made-up line", next: nil))
    }

    @Test func linesWithinReachAreJoined() {
        let song = lyrics((10, " One "), (11.5, "Two"), (13, "Three"), (14.5, "Four"))
        #expect(DiscordLyrics.at(song, seconds: 10, reach: 4) == .init(text: "One · Two · Three", next: 14.5))
        // Twice the tempo: an update spans twice the song.
        #expect(DiscordLyrics.at(song, seconds: 10, reach: 8) == .init(text: "One · Two · Three · Four", next: nil))
        #expect(DiscordLyrics.at(song, seconds: 10, reach: 0) == .init(text: "One", next: 11.5))
    }

    @Test func onlyWhatDiscordTakesIsJoined() {
        let long = String(repeating: "a", count: 100)
        let song = lyrics((10, long), (11, "This one does not fit"), (12, "Short"))
        #expect(DiscordLyrics.at(song, seconds: 10, reach: 4) == .init(text: long, next: 11))
        // " · c" is five bytes: 124 beside "♪ " (four) are Discord's 128.
        let exact = String(repeating: "b", count: 120)
        #expect(DiscordLyrics.at(lyrics((10, exact), (11, "c")), seconds: 10, reach: 4) == .init(text: exact, next: 11))
        let fits = String(repeating: "b", count: 119)
        #expect(DiscordLyrics.at(lyrics((10, fits), (11, "c")), seconds: 10, reach: 4).text == fits + " · c")
        #expect(("♪ " + fits + " · c").utf8.count == 128)
        // Bytes, not letters: 60 times "ł" are 120 of them.
        let polish = String(repeating: "ł", count: 60)
        #expect(DiscordLyrics.at(lyrics((10, polish), (11, "c")), seconds: 10, reach: 4).text == polish)
        // A single line over the limit is cut when it is sent (`DiscordText.clip`).
        #expect(DiscordLyrics.at(lyrics((10, String(repeating: "d", count: 125))), seconds: 10, reach: 4).text?.count == 125)
    }

    @Test func aBreakShowsNoLineAndStopsJoining() {
        let song = lyrics((10, "Before the break"), (11, "  "), (12, "After the break"))
        #expect(DiscordLyrics.at(song, seconds: 10, reach: 4) == .init(text: "Before the break", next: 11))
        #expect(DiscordLyrics.at(song, seconds: 11, reach: 4) == .init(text: nil, next: 12))
        #expect(DiscordLyrics.at(song, seconds: 12, reach: 4) == .init(text: "After the break", next: nil))
        // A line without words ("♪") is a break too: Discord would say "♪ ♪".
        let notes = lyrics((10, "Before the break"), (11, "♪"), (12, "After the break"))
        #expect(DiscordLyrics.at(notes, seconds: 10, reach: 4) == .init(text: "Before the break", next: 11))
        #expect(DiscordLyrics.at(notes, seconds: 11, reach: 4) == .init(text: nil, next: 12))
    }

    @Test func aLineStandsAt12Seconds() {
        let song = lyrics((10, "Held made-up line"), (40, "Much later"))
        #expect(DiscordLyrics.at(song, seconds: 21.7, reach: 4).text == "Held made-up line")
        #expect(DiscordLyrics.at(song, seconds: 22, reach: 4) == .init(text: nil, next: 40))
        #expect(DiscordLyrics.at(song, seconds: 60, reach: 4) == .init(text: nil, next: nil))
    }

    @Test func unsyncedLyricsShowNothing() {
        let song = lyrics((nil, "Unsynced made-up line"), (nil, "Another one"))
        #expect(DiscordLyrics.at(song, seconds: 30, reach: 4) == .init(text: nil, next: nil))
        #expect(DiscordLyrics.nextChange(song, seconds: 30, reach: 4) == nil)
        #expect(DiscordLyrics.at(Lyrics(lines: []), seconds: 0, reach: 4) == .init(text: nil, next: nil))
    }

    @Test func nextIsTheFirstLineNotShown() {
        // Unsynced lines between synced ones are skipped.
        let song = lyrics((10, "One"), (nil, "between"), (12, "Two"), (20, "Three"))
        #expect(DiscordLyrics.at(song, seconds: 10, reach: 4) == .init(text: "One · Two", next: 20))
        #expect(DiscordLyrics.at(song, seconds: 12, reach: 4) == .init(text: "Two", next: 20))
    }

    @Test func wakesWhenTheTextCanChange() {
        let song = lyrics((10, "One"), (15, "Two"), (40, "Three"))
        // Before the first line: when it starts (a quarter second early).
        #expect(DiscordLyrics.nextChange(song, seconds: 0, reach: 4) == 9.75)
        // "Two" comes within reach at 11 (song) - 0.25.
        #expect(DiscordLyrics.nextChange(song, seconds: 10, reach: 4) == 10.75)
        // Joined already: when "Two" starts.
        #expect(DiscordLyrics.at(song, seconds: 11, reach: 4).text == "One · Two")
        #expect(DiscordLyrics.nextChange(song, seconds: 11, reach: 4) == 14.75)
        // "Two" stands its 12 s before "Three" is near.
        #expect(DiscordLyrics.nextChange(song, seconds: 15, reach: 4) == 26.75)
        #expect(DiscordLyrics.nextChange(song, seconds: 30, reach: 4) == 39.75)
        // The last line: its hold, then nothing.
        #expect(DiscordLyrics.nextChange(song, seconds: 41, reach: 4) == 51.75)
        #expect(DiscordLyrics.nextChange(song, seconds: 60, reach: 4) == nil)
    }
}
