import Foundation
import Testing
@testable import SonglessLogic

/// The texts of the Discord status (the Windows tests check the same in DiscordTextTests.cs).
struct DiscordTextTests {
    @Test func whatFitsStaysAsItIs() {
        #expect(DiscordText.clip("♪ A made-up line") == "♪ A made-up line")
        let exact = String(repeating: "a", count: 128)
        #expect(DiscordText.clip(exact) == exact)
        #expect(DiscordText.clip(String(repeating: "ł", count: 64)) == String(repeating: "ł", count: 64))
        // Discord wants at least two.
        #expect(DiscordText.clip("X") == "X ")
        #expect(DiscordText.clip("É") == "É ")
        #expect(DiscordText.clip("雨") == "雨 ")
        #expect(DiscordText.clip("") == "  ")
    }

    @Test func countsBytes() {
        // 100 letters, but 200 bytes: 62 of them (124) and "…" (3).
        #expect(DiscordText.clip(String(repeating: "ł", count: 100)) == String(repeating: "ł", count: 62) + "…")
        // An emoji is kept whole or not at all.
        let family = "👨‍👩‍👧"
        let clipped = DiscordText.clip(String(repeating: "a", count: 110) + family + "b")
        #expect(clipped == String(repeating: "a", count: 110) + "…")
    }

    @Test func endsAtAWord() {
        let line = "♪ " + String(repeating: "słowo ", count: 30)
        let clipped = DiscordText.clip(line)
        #expect(clipped.utf8.count <= 128)
        #expect(clipped.hasSuffix("słowo…"))
        // No comma before the "…".
        let words = String(repeating: "a", count: 120) + ", bbbbbbbbbbbbbbbb"
        #expect(DiscordText.clip(words) == String(repeating: "a", count: 120) + "…")
        // One very long word is cut.
        #expect(DiscordText.clip("Oh " + String(repeating: "a", count: 200)) == "Oh " + String(repeating: "a", count: 122) + "…")
    }
}
