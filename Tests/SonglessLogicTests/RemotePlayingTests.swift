import Foundation
import Testing
@testable import SonglessLogic

/// The same cases as the C# core's RemotePlayingTests.
struct RemotePlayingTests {
    private let start = Date(timeIntervalSince1970: 1_767_268_800)
    private func at(_ seconds: TimeInterval) -> Date { start.addingTimeInterval(seconds) }

    @Test func aDeviceThatMovedOnToAnotherSongLoadsIt() {
        var remote = RemotePlaying()
        remote.see("phone", plays: true, song: "a", now: at(0))
        #expect(!remote.loads("phone", now: at(0)))
        remote.see("phone", plays: false, song: "b", now: at(1))
        #expect(remote.loads("phone", now: at(2)))
        // Said again while it still loads: no new start.
        remote.see("phone", plays: false, song: "b", now: at(10))
        #expect(remote.loads("phone", now: at(15)))
        #expect(!remote.loads("phone", now: at(16)))
        // Skipped once more while loading.
        remote.see("phone", plays: true, song: "b", now: at(20))
        remote.see("phone", plays: false, song: "c", now: at(21))
        remote.see("phone", plays: false, song: "d", now: at(30))
        #expect(remote.loads("phone", now: at(44)))
        remote.see("phone", plays: true, song: "d", now: at(44))
        #expect(!remote.loads("phone", now: at(44)))
        #expect(!remote.loads("tablet", now: at(44)))
    }

    @Test func aPausedDeviceDoesNotLoad() {
        var remote = RemotePlaying()
        remote.see("phone", plays: true, song: "a", now: at(0))
        remote.see("phone", plays: false, song: "a", now: at(1))
        #expect(!remote.loads("phone", now: at(1)))
        // Skipped while paused: it stays paused.
        remote.see("phone", plays: false, song: "b", now: at(2))
        #expect(!remote.loads("phone", now: at(2)))
        // Never seen playing.
        remote.see("tablet", plays: false, song: "a", now: at(0))
        remote.see("tablet", plays: false, song: "b", now: at(1))
        #expect(!remote.loads("tablet", now: at(1)))
        // Told to pause while it loaded, and emptied.
        remote.see("phone", plays: true, song: "b", now: at(3))
        remote.see("phone", plays: false, song: "c", now: at(4))
        remote.pause("phone")
        remote.see("phone", plays: false, song: "c", now: at(5))
        #expect(!remote.loads("phone", now: at(5)))
        remote.see("phone", plays: true, song: "c", now: at(6))
        remote.see("phone", plays: false, song: nil, now: at(7))
        #expect(!remote.loads("phone", now: at(7)))
    }

    /// A device that loads its next song still plays: "Playing on", and Play/Pause pauses it (a PC says it doesn't play
    /// while it loads, as the phones do).
    @Test func aDeviceThatLoadsItsNextSongPlays() {
        var remote = RemotePlaying()
        remote.see("pc", plays: true, song: "a", now: at(0))
        #expect(remote.plays("pc", says: true, now: at(0)))
        remote.see("pc", plays: false, song: "b", now: at(1))
        #expect(remote.plays("pc", says: false, now: at(2)))
        #expect(remote.nextEnd(now: at(2)) == at(1 + RemotePlaying.longestLoad))
        #expect(!remote.plays("pc", says: false, now: at(17)))
        #expect(remote.nextEnd(now: at(17)) == nil)
        // Told to pause meanwhile: paused, and nothing more to wait for.
        remote.see("pc", plays: true, song: "b", now: at(20))
        remote.see("pc", plays: false, song: "c", now: at(21))
        remote.pause("pc")
        #expect(!remote.plays("pc", says: false, now: at(21)))
        #expect(remote.nextEnd(now: at(21)) == nil)
    }

    @Test func theFirstLoadToEndIsTheNextEnd() {
        var remote = RemotePlaying()
        #expect(remote.nextEnd(now: at(0)) == nil)
        remote.see("phone", plays: true, song: "a", now: at(0))
        remote.see("tablet", plays: true, song: "a", now: at(0))
        remote.see("tablet", plays: false, song: "b", now: at(5))
        remote.see("phone", plays: false, song: "b", now: at(3))
        #expect(remote.nextEnd(now: at(6)) == at(18))
        #expect(remote.nextEnd(now: at(19)) == at(20))
    }
}
