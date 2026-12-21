import Foundation
import Testing
@testable import SonglessLogic

/// The whole music video as Canvas: the same cases as Windows' `CanvasVideoTests`.
struct CanvasVideoTests {
    /// Lower than Flow's 11 025 Hz: the envelope only needs 20 ms steps, and the tests run unoptimized.
    private let rate = 4000.0

    @Test func neverWithSpotifysSound() {
        func song(_ provider: ProviderID) -> Track { Track(providerID: "s1", provider: provider, title: "Song", artists: [ArtistRef(name: "Artist")]) }
        #expect(!CanvasVideo.allowed(song(.spotify)))
        #expect(CanvasVideo.allowed(song(.youtubeMusic)))
        #expect(CanvasVideo.allowed(song(.soundcloud)))
        #expect(!CanvasVideo.allowed(nil))
    }

    @Test func fineTuningStaysWithinTenSeconds() {
        #expect(CanvasVideo.nudged(0, by: CanvasVideo.smallStep) == 0.1)
        #expect(CanvasVideo.nudged(-0.1, by: -CanvasVideo.largeStep) == -1.1)
        #expect(CanvasVideo.nudged(9.5, by: CanvasVideo.largeStep) == 10)
    }

    /// A small deterministic generator, so the cases are the same on every machine.
    private struct Noise {
        var state: UInt64
        mutating func next() -> Double {
            state = state &* 6364136223846793005 &+ 1442695040888963407
            return Double(state >> 11) / Double(1 << 53)
        }
    }

    /// Something like music: notes at uneven times, each a decaying tone of its own loudness.
    private func music(_ seconds: Double, seed: UInt64) -> [Float] {
        var noise = Noise(state: seed)
        var samples = [Float](repeating: 0, count: Int(seconds * rate))
        var t = noise.next() * 0.3
        while t < seconds {
            let amplitude = 0.1 + noise.next() * 0.5
            let pitch = 110 + noise.next() * 600
            let start = Int(t * rate)
            for i in 0..<Int(0.25 * rate) where start + i < samples.count {
                samples[start + i] += Float(amplitude * exp(-Double(i) / (0.06 * rate)) * sin(2 * .pi * pitch * Double(i) / rate))
            }
            t += 0.12 + noise.next() * 0.4
        }
        return samples
    }

    private func part(_ all: [Float], _ from: Double, _ to: Double? = nil) -> [Float] {
        Array(all[Int(from * rate)..<Int(min(Double(all.count) / rate, to ?? .greatestFiniteMagnitude) * rate)])
    }

    private func pieces(_ song: [Float]) -> CanvasVideoAlign.Song {
        let length = Double(song.count) / rate
        return .pieces(intro: part(song, 0, CanvasVideoAlign.songIntro), tail: part(song, length - CanvasVideoAlign.songTail),
                       tailStart: length - CanvasVideoAlign.songTail)
    }

    private func align(_ song: CanvasVideoAlign.Song, _ video: [Float]) -> CanvasVideoAlign.Result {
        let length = Double(video.count) / rate
        let tailStart = max(0, length - CanvasVideoAlign.videoPiece)
        return CanvasVideoAlign.align(song, videoIntro: part(video, 0, CanvasVideoAlign.videoPiece), videoTail: part(video, tailStart),
                                      videoTailStart: tailStart, rate: rate)
    }

    @Test func aVideoWithATwentySecondIntroIsOffsetByTwentySeconds() throws {
        let song = music(200, seed: 1)
        let video = music(20, seed: 2) + song + music(15, seed: 3)
        let offset = try #require(align(pieces(song), video).offset)
        #expect(abs(offset - 20) < 0.05)
        let whole = try #require(align(.whole(song), video).offset)
        #expect(abs(whole - 20) < 0.05)
    }

    @Test func aSongWithALongerIntroThanItsVideoGetsANegativeOffset() throws {
        let song = music(180, seed: 4)
        let offset = try #require(align(pieces(song), part(song, 6.5)).offset)
        #expect(abs(offset + 6.5) < 0.05)
    }

    @Test func aBreakInTheMiddleMakesItUnsure() {
        let song = music(200, seed: 5)
        let video = music(10, seed: 6) + part(song, 0, 100) + music(8, seed: 7) + part(song, 100)
        let result = align(pieces(song), video)
        #expect(result.offset == nil)
        #expect(result.why.contains("break"))
    }

    @Test func anotherSongsVideoIsntShown() {
        #expect(align(pieces(music(200, seed: 8)), music(210, seed: 9)).offset == nil)
    }

    @Test func closeEnoughIsLeftAloneAndADriftIsSeekedAway() {
        let sync = CanvasVideoSync(offset: 12, length: 240)
        #expect(sync.next(songTime: 30, videoTime: 42.1, playing: true, now: 0) == .keep)
        guard case .seek(let to) = sync.next(songTime: 31, videoTime: 42.5, playing: true, now: 1) else { Issue.record("no seek"); return }
        #expect(to >= 43.0 && to <= 43.5)
        #expect(sync.next(songTime: 31.3, videoTime: 40, playing: true, now: 1.3) == .keep)
    }

    @Test func aSeekThatFellShortAimsFurtherNextTime() {
        let sync = CanvasVideoSync(offset: 0, length: 240)
        let lead = sync.lead
        _ = sync.next(songTime: 10, videoTime: 5, playing: true, now: 0)
        _ = sync.next(songTime: 11, videoTime: 10.7, playing: true, now: 1)
        #expect(sync.lead > lead)
    }

    @Test func pausedTheVideoGoesExactlyToTheSong() {
        let sync = CanvasVideoSync(offset: 5, length: 240)
        #expect(sync.next(songTime: 60, videoTime: 10, playing: false, now: 0) == .seek(to: 65))
    }

    @Test func beforeTheVideoAndAfterItTheVideoHoldsStill() {
        let sync = CanvasVideoSync(offset: -6, length: 200)
        #expect(sync.next(songTime: 3, videoTime: 0, playing: true, now: 0) == .hold(at: 0))
        #expect(sync.next(songTime: 210, videoTime: 150, playing: true, now: 1) == .hold(at: 199.9))
    }

    @Test func aVideoThatCantKeepUpIsGivenUp() {
        let sync = CanvasVideoSync(offset: 0, length: 240)
        var last = CanvasVideoSync.Step.keep
        for i in 0..<6 { last = sync.next(songTime: 10 + Double(i) * 2, videoTime: 0, playing: true, now: Double(i) * 2) }
        #expect(last == .giveUp)
    }

    @Test func seeksBecauseTheSongJumpedDontCount() {
        let sync = CanvasVideoSync(offset: 0, length: 240)
        for i in 0..<8 {
            sync.songJumped()
            guard case .seek = sync.next(songTime: 20 + Double(i) * 10, videoTime: 0, playing: true, now: Double(i)) else {
                Issue.record("no seek at \(i)")
                return
            }
        }
    }
}
