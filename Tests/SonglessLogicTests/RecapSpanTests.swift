import Foundation
import Testing
@testable import SonglessLogic

/// Weeks and months for the Recap, with the cases both apps read (`recap-spans.json`).
@Suite struct RecapSpanTests {
    private let cases: [String: Any]

    init() throws {
        cases = try #require(JSONSerialization.jsonObject(with: fixture("recap-spans")) as? [String: Any])
    }

    private func list(_ key: String) throws -> [[String: Any]] { try #require(cases[key] as? [[String: Any]]) }

    private func text(_ item: [String: Any], _ key: String) -> String { item[key] as? String ?? "" }

    private func zone(_ item: [String: Any]) throws -> TimeZone { try #require(TimeZone(identifier: text(item, "zone"))) }

    /// [start, count, minutes apart, songs, seconds]; each song has its own artist.
    private func log(_ item: [String: Any]) throws -> [PlayRecord] {
        try #require(item["plays"] as? [[Any]]).flatMap { group -> [PlayRecord] in
            let names = group[3] as! [String]
            return (0..<(group[1] as! Int)).map { i in
                let parts = names[i % names.count].split(separator: ":")
                let track = song(String(parts.last!), "Artist \(parts.last!)", provider: parts.count > 1 ? .spotify : .youtubeMusic, id: String(parts.last!))
                return PlayRecord(track: track, at: utc(group[0] as! String).addingTimeInterval(Double(i * (group[2] as! Int)) * 60), seconds: Double(group[4] as! Int))
            }
        }
    }

    @Test func theLastOneIsOver() throws {
        for item in try list("last") {
            let now = utc(text(item, "now")), zone = try zone(item)
            for kind in RecapSpan.Kind.allCases {
                #expect(RecapSpan.last(kind, at: now, zone: zone).id == text(item, kind.rawValue), "\(item)")
            }
        }
    }

    @Test func startsAndEndsAtMidnight() throws {
        for item in try list("ranges") {
            let span = try #require(RecapSpan(id: text(item, "span"))), zone = try zone(item)
            #expect(span.id == text(item, "span"))
            #expect(span.start(zone: zone) == utc(text(item, "start")), "\(item)")
            #expect(span.end(zone: zone) == utc(text(item, "end")), "\(item)")
            #expect(span.moved(by: 3).moved(by: -3) == span)
            if span.kind != .year { #expect(RecapNumbers(span, [], zone: zone).days.count == item["days"] as? Int) }
        }
        for id in try #require(cases["badIds"] as? [String]) { #expect(RecapSpan(id: id) == nil, "\(id)") }
    }

    @Test func homeOffersOneAtTheStart() throws {
        for item in try list("due") {
            let closed = Set(try #require(item["closed"] as? [String]))
            #expect(RecapSpan.due(try log(item), closed: closed, now: utc(text(item, "now")), zone: try zone(item))?.id == item["due"] as? String, "\(text(item, "name"))")
        }
    }

    @Test func thePastOnesNeedEnoughPlays() throws {
        for item in try list("past") {
            let kind = try #require(RecapSpan.Kind(rawValue: text(item, "kind")))
            #expect(RecapSpan.past(kind, in: try log(item), now: utc(text(item, "now")), zone: try zone(item)).map(\.id) == item["spans"] as? [String])
        }
    }

    @Test func numbersAndPages() throws {
        for item in try list("numbers") {
            let numbers = RecapNumbers(try #require(RecapSpan(id: text(item, "span"))), try log(item), zone: try zone(item))
            let name = text(item, "name")
            #expect(numbers.stats.plays == item["played"] as? Int, "\(name)")
            #expect(numbers.stats.minutes == item["minutes"] as? Int, "\(name)")
            #expect(numbers.days == item["days"] as? [Int], "\(name)")
            #expect(numbers.bestDay == item["best"] as? Int, "\(name)")
            #expect(numbers.minutesBefore == item["before"] as? Int, "\(name)")
            #expect(numbers.stats.discoveries == item["discoveries"] as? Int, "\(name)")
            #expect(numbers.pages.map(\.rawValue) == item["pages"] as? [String], "\(name)")
        }
    }
}
