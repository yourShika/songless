import Foundation
import Testing
@testable import SonglessLogic

/// Songs that can't be saved, with the cases both sides read (`download-rests.json`; C#: DownloadRestsTests.cs).
@Suite struct DownloadRestsTests {
    private func all() throws -> [String: Any] {
        try #require(JSONSerialization.jsonObject(with: fixture("download-rests")) as? [String: Any])
    }

    @Test func whichFailuresLast() throws {
        #expect(try all()["steps"] as? [Double] == DownloadRests.steps)
        for item in try #require(all()["reasons"] as? [[Any]]) {
            let reason = item[0] as! String
            #expect(DownloadRests.isLasting(reason) == item[1] as? Bool, "\(reason)")
        }
    }

    @Test func histories() throws {
        let start = 1_800_000_000.0
        for item in try #require(all()["histories"] as? [[String: Any]]) {
            var rests = DownloadRests()
            for (index, step) in (item["steps"] as! [[Any]]).enumerated() {
                let now = start + (step[1] as! NSNumber).doubleValue, version = step.count > 2 ? step[2] as? String : nil
                switch step[0] as! String {
                case "fail": rests.failed("spotify:a", version: version, why: "gone", now: now)
                case "forget":
                    let changed = rests.forget("spotify:a")
                    #expect(changed)
                case "rests": #expect((rests.resting("spotify:a", version: version, now: now) != nil) == step[3] as? Bool, "\(item["name"]!), step \(index)")
                default: #expect(rests.hasNewVersion("spotify:a", version: version) == step[3] as? Bool, "\(item["name"]!), step \(index)")
                }
            }
        }
    }

    @Test func asSaved() throws {
        let item = try #require(all()["record"] as? [String: Any]), now = (item["now"] as! NSNumber).doubleValue
        let rests = try JSONDecoder().decode(DownloadRests.self, from: Data((item["file"] as! String).utf8))
        let chosen = item["chosen"] as! [String: String]
        #expect(rests.restingIDs(version: { chosen[$0] }, now: now) == Set(item["resting"] as! [String]))
        #expect(rests.restingIDs(version: { _ in nil }, now: now) == Set(item["withoutChoices"] as! [String]))
        #expect(rests.resting("spotify:a", version: nil, now: now)?.why == "gone")
        #expect(try JSONDecoder().decode(DownloadRests.self, from: JSONEncoder().encode(rests)) == rests)
    }
}
