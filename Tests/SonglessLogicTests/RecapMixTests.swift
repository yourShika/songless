import Foundation
import Testing
@testable import SonglessLogic

/// A year's Recap mixed anew each time it opens, and the year offered on Home (the Windows tests check the same).
struct RecapMixTests {
    private let zone = TimeZone(identifier: "Europe/Berlin")!
    private var calendar: Calendar {
        var c = Calendar(identifier: .gregorian)
        c.timeZone = zone
        return c
    }

    private func play(_ id: String, _ artist: String, _ m: Int, _ d: Int, _ h: Int = 12, year: Int = 2025) -> PlayRecord {
        let track = Track(providerID: id, provider: .youtubeMusic, title: "Song \(id)", artists: [ArtistRef(name: artist)], duration: 180, isPlayable: true)
        return PlayRecord(track: track, at: calendar.date(from: DateComponents(year: year, month: m, day: d, hour: h))!, seconds: 180)
    }

    /// f first; a six times, b five times on other days; c four times on one day.
    private var log: [PlayRecord] {
        var log = [play("f", "Foxtrot", 1, 2)]
        log += (1...6).map { play("a", "Alpha", $0 + 1, 10) }
        log += (1...5).map { play("b", "Beta", $0 + 1, 20) }
        log += (0..<4).map { play("c", "Gamma", 3, 5, 10 + $0) }
        log += [play("d", "Delta", 8, 1), play("d", "Delta", 9, 1), play("e", "Echo", 10, 1), play("g", "Golf", 11, 1), play("h", "Hotel", 12, 1)]
        return log.sorted { $0.at < $1.at }
    }

    private var numbers: RecapNumbers { RecapNumbers(.year(2025), log, zone: zone) }

    @Test func theYearKnowsItsFirstSongAndTheSongOnRepeat() {
        let numbers = numbers
        #expect(numbers.firstSong?.providerID == "f")
        #expect(numbers.onRepeat?.track.providerID == "c")
        #expect(numbers.onRepeat?.plays == 4)
        #expect(numbers.onRepeat?.day == calendar.date(from: DateComponents(year: 2025, month: 3, day: 5)))
        #expect(RecapNumbers(.year(2025), log.filter { $0.track.providerID != "c" }, zone: zone).onRepeat == nil)
    }

    @Test func everyPageOnceInAnotherOrder() {
        let numbers = numbers
        var orders = Set<[RecapPage]>()
        for seed in UInt64(1)...20 {
            let mix = RecapMix(numbers, seed: seed)
            #expect(Array(mix.pages.prefix(2)) == [.intro, .minutes])
            #expect(mix.pages.last == .summary)
            #expect(mix.pages.sorted { $0.rawValue < $1.rawValue } == (numbers.pages + [.firstSong, .onRepeat]).sorted { $0.rawValue < $1.rawValue })
            for (top, list) in [(RecapPage.topArtist, RecapPage.artists), (.topSong, .songs)] {
                let a = mix.pages.firstIndex(of: top)!, b = mix.pages.firstIndex(of: list)!
                #expect(abs(a - b) == 1)
            }
            #expect(mix.palettes.sorted() == Array(0..<6))
            #expect(mix.variants.count == mix.pages.count)
            orders.insert(mix.pages)
            let again = RecapMix(numbers, seed: seed)
            #expect(again.pages == mix.pages && again.songs.map { $0?.id } == mix.songs.map { $0?.id } && again.palettes == mix.palettes)
        }
        #expect(orders.count >= 5)
    }

    @Test func eachPagePlaysItsSong() {
        let numbers = numbers
        for seed in UInt64(1)...20 {
            let mix = RecapMix(numbers, seed: seed)
            let song = { (page: RecapPage) in mix.songs[mix.pages.firstIndex(of: page)!]?.providerID }
            #expect(song(.topSong) == "a")
            #expect(song(.topArtist) == "a")
            #expect(song(.firstSong) == "f")
            #expect(song(.onRepeat) == "c")
            #expect(song(.summary) == "a")
            #expect(["b", "c", "d", "e"].contains(song(.songs) ?? ""))
            #expect(!mix.songs.contains { $0 == nil })
        }
        // A song a snippet can't play from isn't one.
        let mix = RecapMix(numbers, seed: 3) { $0.providerID != "c" }
        #expect(!mix.songs.contains { $0?.providerID == "c" })
        #expect(!mix.songs.contains { $0 == nil })
    }

    @Test func homeOffersTheYearInDecemberOnly() {
        let log = log
        let date = { (y: Int, m: Int, d: Int) in self.calendar.date(from: DateComponents(year: y, month: m, day: d, hour: 9))! }
        // December from its first second to its last.
        let december = calendar.date(from: DateComponents(year: 2025, month: 12, day: 1))!
        let january = calendar.date(from: DateComponents(year: 2026, month: 1, day: 1))!
        for now in [december, date(2025, 12, 16), january.addingTimeInterval(-1)] {
            #expect(RecapSpan.dueYear(log, closed: [], now: now, zone: zone) == .year(2025))
        }
        for now in [december.addingTimeInterval(-1), january, date(2026, 1, 20)] {
            #expect(RecapSpan.dueYear(log, closed: [], now: now, zone: zone) == nil)
        }
        #expect(RecapSpan.dueYear(log, closed: ["2025"], now: date(2025, 12, 16), zone: zone) == nil)
        #expect(RecapSpan.dueYear(Array(log.prefix(9)), closed: [], now: date(2025, 12, 16), zone: zone) == nil)
    }
}
