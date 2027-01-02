import Foundation
import Testing
@testable import SonglessLogic

/// Your mix of the year, with the cases both apps read (`year-mix.json`; YearMixTests.cs checks the same).
@Suite struct YearMixTests {
    private let cases: [[String: Any]]

    init() throws {
        let file = try #require(JSONSerialization.jsonObject(with: fixture("year-mix")) as? [String: Any])
        cases = try #require(file["cases"] as? [[String: Any]])
    }

    private func song(_ id: String, _ title: String, _ artist: String) -> Track {
        let parts = id.split(separator: ":").map(String.init)
        return Track(providerID: parts[1], provider: ProviderID(rawValue: parts[0])!, title: title, artists: [ArtistRef(name: artist)], duration: 180, isPlayable: true)
    }

    private func date(_ text: String) -> Date { ISO8601DateFormatter().date(from: text)! }

    private func id(_ track: Track) -> String { track.provider.rawValue + ":" + track.providerID }

    /// [id, title, artist, plays, last play]; each play is an hour before the next one.
    private func log(_ item: [String: Any]) -> [PlayRecord] {
        (item["songs"] as! [[Any]]).flatMap { s -> [PlayRecord] in
            let song = song(s[0] as! String, s[1] as! String, s[2] as! String), last = date(s[4] as! String)
            return (0..<(s[3] as! Int)).map { PlayRecord(track: song, at: last.addingTimeInterval(Double(-$0) * 3600), seconds: 180) }
        }.sorted { $0.at < $1.at }
    }

    private func mix(_ item: [String: Any], _ plays: [PlayRecord]) -> [Track] {
        let blocked = item["blocked"] as! [String]
        let blocks = SuggestionBlocks(plays.map(\.track).filter { blocked.contains($0.title) }.map { (id: SuggestionBlocks.id(song: $0), track: Optional($0)) })
        return YearMix.songs(plays, year: item["year"] as! Int, services: Set((item["services"] as! [String]).map { ProviderID(rawValue: $0)! }), blocks: blocks,
                             zone: TimeZone(identifier: item["zone"] as! String)!)
    }

    @Test func theSameMixOnEveryDevice() {
        #expect(!cases.isEmpty)
        for item in cases {
            let plays = log(item), made = mix(item, plays).map(id)
            #expect(made == item["mix"] as? [String], "\(item["name"]!)")
            // However the log is sorted.
            #expect(mix(item, plays.reversed()).map(id) == made, "\(item["name"]!)")
        }
    }

    @Test func nothingWithoutSomethingToPlay() {
        func plays(_ change: (inout Track) -> Void = { _ in }) -> [PlayRecord] {
            (0..<12).map { i in
                var track = song("youtubeMusic:\(i)", "Song \(i)", "Artist \(i)")
                change(&track)
                return PlayRecord(track: track, at: date("2026-06-01T12:00:00Z").addingTimeInterval(Double(i) * 3600), seconds: 180)
            }
        }
        #expect(YearMix.songs(plays(), year: 2026, services: [.youtubeMusic]).count == 12)
        // An hour's set, a song that is gone, no service.
        #expect(YearMix.songs(plays { $0.duration = 3600 }, year: 2026, services: [.youtubeMusic]).isEmpty)
        #expect(YearMix.songs(plays { $0.isPlayable = false }, year: 2026, services: [.youtubeMusic]).isEmpty)
        #expect(YearMix.songs(plays(), year: 2026, services: []).isEmpty)
        #expect(YearMix.songs([], year: 2026, services: [.youtubeMusic]).isEmpty)
    }

    @Test func onlyInDecember() {
        let berlin = TimeZone(identifier: "Europe/Berlin")!
        #expect(YearMix.year(at: date("2026-11-30T22:59:59Z"), zone: berlin) == nil)
        #expect(YearMix.year(at: date("2026-11-30T23:00:00Z"), zone: berlin) == 2026)
        #expect(YearMix.year(at: date("2026-12-31T22:59:59Z"), zone: berlin) == 2026)
        #expect(YearMix.year(at: date("2026-12-31T23:00:00Z"), zone: berlin) == nil)
    }
}
