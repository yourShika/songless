import Foundation
import Testing
@testable import SonglessLogic

/// Shuffle that keeps artists apart, puts what was just heard further back and lets tempos follow each other (the
/// Windows tests check the same).
struct SmartShuffleTests {
    struct Song: Hashable { var id: Int, artist: String, bpm: Double?, played: Date? }

    private struct Seeded: RandomNumberGenerator {
        var state: UInt64
        mutating func next() -> UInt64 {
            state &+= 0x9E37_79B9_7F4A_7C15
            var z = state
            z = (z ^ (z >> 30)) &* 0xBF58_476D_1CE4_E5B9
            z = (z ^ (z >> 27)) &* 0x94D0_49BB_1331_11EB
            return z ^ (z >> 31)
        }
    }

    private func order(_ songs: [Song], seed: UInt64, now: Date) -> [Song] {
        var random = Seeded(state: seed)
        return SmartShuffle.order(songs, artist: \.artist, lastPlayed: \.played, tempo: \.bpm, now: now, using: &random)
    }

    @Test func keepsEverySongAndTheSameArtistApart() {
        let now = Date()
        // Four artists, five songs each.
        let songs = (0..<20).map { Song(id: $0, artist: "Artist \($0 % 4)", bpm: nil, played: nil) }
        for seed in 1...30 as ClosedRange<UInt64> {
            let shuffled = order(songs, seed: seed, now: now)
            #expect(Set(shuffled) == Set(songs))
            // Never twice in a row while another one is left (only the very end may be one artist's).
            let tail = shuffled.reversed().prefix { $0.artist == shuffled.last!.artist }.count
            for (a, b) in zip(shuffled, shuffled.dropFirst()).dropLast(max(0, tail - 1)) { #expect(a.artist != b.artist) }
        }
    }

    @Test func justHeardComesLater() {
        let now = Date()
        let songs = (0..<40).map { Song(id: $0, artist: "A\($0)", bpm: nil, played: $0 < 10 ? now.addingTimeInterval(-3600) : nil) }
        var places = 0
        for seed in 1...40 as ClosedRange<UInt64> {
            let shuffled = order(songs, seed: seed, now: now)
            places += shuffled.indices.filter { shuffled[$0].id < 10 }.reduce(0, +)
        }
        // On average in the later part of the list (a plain shuffle: 19.5).
        #expect(Double(places) / 400 > 26)
    }

    @Test func tempoFollowsTheSongBefore() {
        let now = Date()
        let songs = (0..<40).map { Song(id: $0, artist: "A\($0)", bpm: $0 % 2 == 0 ? 90 : 140, played: nil) }
        var jumps = 0
        for seed in 1...20 as ClosedRange<UInt64> {
            let shuffled = order(songs, seed: seed, now: now)
            jumps += zip(shuffled, shuffled.dropFirst()).filter { $0.bpm != $1.bpm }.count
        }
        // A plain shuffle changes tempo about every second song (20 of 39); this one far less.
        #expect(jumps < 20 * 8)
        #expect(SmartShuffle.distance(120, 61) == 2)
    }
}
