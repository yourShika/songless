import Foundation
import Testing
@testable import SonglessLogic

/// A Year Ago Today: that day's songs, or the days around it (the Windows tests check the same).
struct YearAgoTests {
    private var calendar: Calendar {
        var c = Calendar(identifier: .gregorian)
        c.timeZone = TimeZone(identifier: "Europe/Berlin")!
        return c
    }

    private func song(_ id: String) -> Track {
        Track(providerID: id, provider: .youtubeMusic, title: "Song \(id)", artists: [ArtistRef(name: "Artist")], duration: 180, isPlayable: true)
    }

    private func play(_ id: String, _ y: Int, _ m: Int, _ d: Int, _ h: Int = 12) -> PlayRecord {
        PlayRecord(track: song(id), at: calendar.date(from: DateComponents(year: y, month: m, day: d, hour: h))!, seconds: 180)
    }

    @Test func thatDaysSongsMostPlayedFirst() {
        let now = calendar.date(from: DateComponents(year: 2026, month: 12, day: 16, hour: 9))!
        let log = [play("a", 2025, 12, 16, 8), play("b", 2025, 12, 16, 10), play("b", 2025, 12, 16, 11), play("c", 2025, 12, 16, 23),
                   play("x", 2025, 12, 15, 23), play("y", 2025, 12, 17, 0), play("z", 2026, 12, 16)]
        let day = YearAgo.songs(log, now: now, calendar: calendar)
        #expect(day?.songs.map(\.providerID) == ["b", "a", "c"])
        #expect(day?.around == false)
    }

    @Test func fewThatDayTakesTheDaysAround() {
        let now = calendar.date(from: DateComponents(year: 2026, month: 12, day: 16, hour: 9))!
        let log = [play("a", 2025, 12, 16), play("b", 2025, 12, 14), play("c", 2025, 12, 19), play("far", 2025, 12, 1)]
        let day = YearAgo.songs(log, now: now, calendar: calendar)
        #expect(Set(day?.songs.map(\.providerID) ?? []) == ["a", "b", "c"])
        #expect(day?.around == true)
        #expect(YearAgo.songs([play("far", 2025, 12, 1)], now: now, calendar: calendar) == nil)
    }
}
