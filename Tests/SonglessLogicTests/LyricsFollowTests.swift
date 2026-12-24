import Foundation
import Testing
@testable import SonglessLogic

@Suite struct LyricsFollowTests {
    @Test func playingOnIsNoJump() {
        // Half a second a tick, at normal and at double tempo, and a tick that came late.
        for step in [0.5, 1, 1.4] { #expect(!LyricsFollow.jumped(from: 60, to: 60 + step)) }
        // The place set right by a moment.
        #expect(!LyricsFollow.jumped(from: 60, to: 59.6))
    }

    @Test func aSeekIsAJumpEitherWay() {
        for place in [0, 55, 65, 200] as [TimeInterval] { #expect(LyricsFollow.jumped(from: 60, to: place)) }
    }

    @Test func playingOnAlwaysGlides() {
        #expect(LyricsFollow.glides(to: 13, from: 12, isLaidOut: true, jumped: false))
        // The line before fills the screen.
        #expect(LyricsFollow.glides(to: 13, from: 12, isLaidOut: false, jumped: false))
        // Several short lines within one tick.
        #expect(LyricsFollow.glides(to: 16, from: 12, isLaidOut: false, jumped: false))
    }

    @Test func aFarSeekFadesOver() {
        #expect(!LyricsFollow.glides(to: 60, from: 12, isLaidOut: false, jumped: true))
        #expect(!LyricsFollow.glides(to: 0, from: 40, isLaidOut: false, jumped: true))
    }

    @Test func aSeekToALineOnScreenGlides() {
        #expect(LyricsFollow.glides(to: 16, from: 12, isLaidOut: true, jumped: true))
        #expect(LyricsFollow.glides(to: 14, from: 12, isLaidOut: false, jumped: true))
        #expect(!LyricsFollow.glides(to: 15, from: 12, isLaidOut: false, jumped: true))
    }

    /// Where the list stands after scrolling by hand isn't known: only a line on screen is glided to.
    @Test func afterScrollingByHand() {
        #expect(LyricsFollow.glides(to: 13, from: nil, isLaidOut: true, jumped: false))
        #expect(!LyricsFollow.glides(to: 13, from: nil, isLaidOut: false, jumped: false))
    }
}
