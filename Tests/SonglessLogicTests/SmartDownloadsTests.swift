import Foundation
import Testing
@testable import SonglessLogic

/// Automatic downloads, with the cases both apps read (`smart-downloads.json`; Windows: SmartDownloadsTests.cs).
@Suite struct SmartDownloadsTests {
    private func cases(_ key: String) throws -> [[String: Any]] {
        let all = try #require(JSONSerialization.jsonObject(with: fixture("smart-downloads")) as? [String: Any])
        return try #require(all[key] as? [[String: Any]])
    }

    private func songs(_ value: Any?) -> [SmartDownloads.Song] {
        (value as! [[Any]]).map { SmartDownloads.Song(id: $0[0] as! String, bytes: ($0[1] as! NSNumber).int64Value) }
    }

    @Test func settings() throws {
        for item in try cases("sources") {
            #expect(SmartDownloads.Source.read(item["saved"] as? [String]).map(\.rawValue) == item["read"] as? [String])
        }
        for item in try cases("limits") { #expect(SmartDownloads.limit(item["saved"] as? Int) == item["limit"] as? Int) }
    }

    @Test func order() throws {
        for item in try cases("heard") {
            let plays = (item["plays"] as! [[Any]]).map { (id: $0[0] as! String, at: ($0[1] as! NSNumber).doubleValue) }
            let heard = SmartDownloads.heard(plays, now: (item["now"] as! NSNumber).doubleValue, limit: item["limit"] as! Int)
            #expect(heard == item["heard"] as? [String], "\(item["name"]!)")
        }
        for item in try cases("playlists") {
            let order = SmartDownloads.playlist(item["songs"] as! [String], heard: item["heard"] as! [String], liked: Set(item["liked"] as! [String]),
                                                limit: item["limit"] as! Int)
            #expect(order == item["order"] as? [String], "\(item["name"]!)")
        }
        for item in try cases("turns") { #expect(SmartDownloads.turns(item["lists"] as! [[String]]) == item["order"] as? [String]) }
        for item in try cases("estimates") {
            #expect(SmartDownloads.estimate(seconds: (item["seconds"] as? NSNumber)?.doubleValue) == (item["bytes"] as! NSNumber).int64Value)
        }
    }

    @Test func plans() throws {
        for item in try cases("plans") {
            let plan = SmartDownloads.plan(order: songs(item["order"]), smart: songs(item["smart"]), manual: Set(item["manual"] as! [String]),
                                           held: Set(item["held"] as! [String]), limit: (item["limit"] as! NSNumber).int64Value,
                                           free: (item["free"] as! NSNumber).int64Value)
            #expect(plan == SmartDownloads.Plan(load: item["load"] as? String, remove: item["remove"] as! [String], isFull: item["full"] as! Bool,
                                                noSpace: item["noSpace"] as? Bool ?? false),
                    "\(item["name"]!)")
        }
    }

    /// What goes at once when the limit is lowered or the disk fills up, also while nothing may be loaded.
    @Test func surplus() throws {
        for item in try cases("surplus") {
            let smart = songs(item["smart"]), held = Set(item["held"] as! [String])
            let limit = (item["limit"] as! NSNumber).int64Value, free = (item["free"] as! NSNumber).int64Value
            let gone = SmartDownloads.surplus(order: songs(item["order"]), smart: smart, held: held, limit: limit, free: free)
            #expect(gone == item["remove"] as? [String], "\(item["name"]!)")
            #expect(SmartDownloads.isOver(smart: smart, held: held, limit: limit, free: free) == !gone.isEmpty, "\(item["name"]!)")
        }
    }

    @Test func battery() throws {
        for item in try cases("battery") {
            let allows = SmartDownloads.batteryAllows(level: (item["level"] as? NSNumber)?.doubleValue, charging: item["charging"] as! Bool,
                                                      saving: item["saving"] as! Bool)
            #expect(allows == item["allows"] as? Bool)
        }
    }

    @Test func whatIsRemembered() throws {
        let all = try #require(JSONSerialization.jsonObject(with: fixture("smart-downloads")) as? [String: Any])
        let item = try #require(all["record"] as? [String: Any]), now = (item["now"] as! NSNumber).doubleValue
        var record = try JSONDecoder().decode(SmartDownloads.Record.self, from: Data((item["file"] as! String).utf8))
        #expect(record.songs == item["songs"] as? [String])
        for id in item["leftOut"] as! [String] { #expect(record.leavesOut(id, now: now)) }
        #expect(!record.leavesOut("a", now: now))
        #expect(record.next(isFull: false) == (item["next"] as! NSNumber).doubleValue)
        #expect(record.next(isFull: true) == (item["nextFull"] as! NSNumber).doubleValue)
        #expect(try JSONDecoder().decode(SmartDownloads.Record.self, from: JSONEncoder().encode(record)) == record)

        // Wanted by the listener: theirs from now on, also one they had removed before.
        let claimed = record.claim(["a", "z"]), again = record.claim(["a", "z"])
        #expect(claimed && !again)
        #expect(record.songs == ["b"])
        #expect(!record.leavesOut("z", now: now))
        // Removed by the listener: not again by itself.
        record.decline("b")
        #expect(record.songs.isEmpty)
        #expect(record.leavesOut("b", now: now))
        // Removed to make room: it may come back.
        record.saved("c")
        record.dropped("c")
        #expect(record.songs.isEmpty && !record.leavesOut("c", now: now))
        // A song that can't be saved is left out for three days; nothing else waits for it.
        record.fail("g", lasting: true, now: now)
        #expect(record.leavesOut("g", now: now + 2 * 86_400) && !record.leavesOut("g", now: now + 3 * 86_400))
        record.rest(10, now: now)
        #expect(record.restUntil == now + 500)
    }

    /// A Wi-Fi without internet fails one song after the other: the songs aren't blamed, everything rests longer each time.
    @Test func aBadConnection() {
        let now = 1_800_000_000.0
        var record = SmartDownloads.Record()
        record.fail("a", lasting: false, now: now)
        #expect(record.restUntil == now + 300)
        #expect(record.leavesOut("a", now: now + 3600) && !record.leavesOut("a", now: now + 3 * 3600))
        record.fail("b", lasting: false, now: now)
        #expect(record.restUntil == now + 600)
        for _ in 0..<200 { record.fail("c", lasting: false, now: now) }
        #expect(record.restUntil == now + 7200)
        #expect(!record.leavesOut("c", now: now + 3 * 3600))
        // One that worked starts over.
        record.saved("d")
        record.restUntil = nil
        record.fail("e", lasting: false, now: now)
        #expect(record.restUntil == now + 300)
    }
}
