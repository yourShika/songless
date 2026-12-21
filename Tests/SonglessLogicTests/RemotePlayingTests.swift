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

    /// A device of today says whether it loads (`loading`): one that stands paused at the next song (the sleep timer's
    /// "after this song") doesn't, though it moved on from a song it played.
    @Test func aDeviceThatSaysItDoesNotLoadStandsPaused() {
        var remote = RemotePlaying()
        remote.see("pc", plays: true, song: "a", loading: false, now: at(0))
        remote.see("pc", plays: false, song: "b", loading: false, now: at(1))
        #expect(!remote.plays("pc", says: false, now: at(2)))
        #expect(remote.nextEnd(now: at(2)) == nil)
        // From an older app (or through an older hub) it is still guessed.
        remote.see("old", plays: true, song: "a", now: at(0))
        remote.see("old", plays: false, song: "b", now: at(1))
        #expect(remote.plays("old", says: false, now: at(2)))
    }

    @Test func aDeviceThatSaysItLoadsPlays() {
        var remote = RemotePlaying()
        remote.see("pc", plays: false, song: "a", loading: false, now: at(0))
        // Play pressed there on a paused song that loads first: the song stays the same.
        remote.see("pc", plays: false, song: "a", loading: true, now: at(1))
        #expect(remote.plays("pc", says: false, now: at(2)))
        // Said again: no new start; at most as long as a load may take.
        remote.see("pc", plays: false, song: "a", loading: true, now: at(10))
        #expect(remote.nextEnd(now: at(10)) == at(16))
        #expect(!remote.plays("pc", says: false, now: at(16)))
        remote.see("pc", plays: true, song: "a", loading: false, now: at(17))
        remote.see("pc", plays: false, song: "b", loading: true, now: at(20))
        #expect(remote.loads("pc", now: at(21)))
        // Told to pause: what it said before it heard that (seen again) is no load, until it says something else.
        remote.pause("pc")
        remote.see("pc", plays: false, song: "b", loading: true, now: at(22))
        #expect(!remote.plays("pc", says: false, now: at(22)))
        #expect(remote.nextEnd(now: at(22)) == nil)
        remote.see("pc", plays: false, song: "b", loading: false, now: at(23))
        remote.see("pc", plays: false, song: "b", loading: true, now: at(24))
        #expect(remote.plays("pc", says: false, now: at(25)))
        // Moved on to another song to play it after the pause: that one loads.
        remote.pause("pc")
        remote.see("pc", plays: false, song: "c", loading: true, now: at(26))
        #expect(remote.loads("pc", now: at(26)))
    }
}
