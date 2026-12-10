import Foundation
import Testing
@testable import OpenMusicCore

/// History: how listening time is counted from engine ticks, and how a service's own play history is merged in.
@MainActor
struct HistoryAccountingTests {
    // MARK: Listened time

    @Test func smallStepsCountAsTheyAre() {
        #expect(PlayerController.listenedDelta(position: 0.5, wall: 0.5, playing: true) == 0.5)
        #expect(PlayerController.listenedDelta(position: 2, wall: nil, playing: false) == 2)
    }

    @Test func aPollGapCountsWhenTheClockAgrees() {
        // Spotify between two polls: 8 s of song in 8.3 s of clock.
        #expect(PlayerController.listenedDelta(position: 8, wall: 8.3, playing: true) == 8)
        #expect(PlayerController.listenedDelta(position: 15, wall: 14, playing: true) == 15)
    }

    @Test func seeksAndBigJumpsDontCount() {
        // Jumped 60 s ahead in one second: a seek.
        #expect(PlayerController.listenedDelta(position: 60, wall: 1, playing: true) == 0)
        // 10 s of song in 1 s of clock.
        #expect(PlayerController.listenedDelta(position: 10, wall: 1, playing: true) == 0)
        // More than 15 s at once: not trusted even if the clock agrees.
        #expect(PlayerController.listenedDelta(position: 40, wall: 40, playing: true) == 0)
        // Not playing, or no clock to compare with.
        #expect(PlayerController.listenedDelta(position: 8, wall: 8, playing: false) == 0)
        #expect(PlayerController.listenedDelta(position: 8, wall: nil, playing: true) == 0)
        // Backwards.
        #expect(PlayerController.listenedDelta(position: -5, wall: 1, playing: true) == 0)
    }

    // MARK: Merging a service's plays

    private func play(_ id: String, _ minutesAgo: Double, now: Date) -> PlayedTrack {
        PlayedTrack(track: Track(providerID: id, provider: .spotify, title: id), playedAt: now.addingTimeInterval(-minutesAgo * 60))
    }

    @Test func newPlaysAreAddedNewestFirst() {
        let now = Date()
        let existing = [play("a", 1, now: now), play("b", 20, now: now)]
        let merged = PlayerController.merged(existing, with: [play("c", 5, now: now), play("d", 30, now: now)], limit: 100)
        #expect(merged.map(\.track.providerID) == ["a", "c", "b", "d"])
    }

    @Test func aPlayWithinThreeMinutesIsTheSamePlay() {
        let now = Date()
        let existing = [play("a", 10, now: now)]
        let merged = PlayerController.merged(existing, with: [play("a", 8, now: now), play("a", 12, now: now)], limit: 100)
        #expect(merged == existing)
    }

    @Test func aLaterPlayOfTheSameSongMovesItUp() {
        let now = Date()
        let existing = [play("x", 2, now: now), play("a", 60, now: now)]
        let merged = PlayerController.merged(existing, with: [play("a", 1, now: now)], limit: 100)
        #expect(merged.map(\.track.providerID) == ["a", "x"])
        #expect(merged.count == 2)
    }

    @Test func theCapKeepsTheNewest() {
        let now = Date()
        let existing = (0..<100).map { play("e\($0)", Double($0) + 10, now: now) }
        let merged = PlayerController.merged(existing, with: [play("new", 0, now: now), play("old", 10_000, now: now)], limit: 100)
        #expect(merged.count == 100)
        #expect(merged.first?.track.providerID == "new")
        #expect(!merged.contains { $0.track.providerID == "old" })
    }
}
