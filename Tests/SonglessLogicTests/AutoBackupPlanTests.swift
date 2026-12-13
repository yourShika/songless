import Foundation
import Testing
@testable import SonglessLogic

/// The weekly backup's rules. The Windows twin is windows/tests/OpenMusic.Core.Tests/AutoBackupPlanTests.cs; both read
/// Fixtures/auto-backup.json.
@Suite struct AutoBackupPlanTests {
    private struct Cases: Decodable {
        struct Due: Decodable { var name: String; var last: Double?; var now: Double; var expect: Bool }
        struct Name: Decodable { var source: String; var at: Double; var expect: String }
        struct Surplus: Decodable { var name: String; var source: String; var keep: Int; var files: [String]; var written: [String]?; var expect: [String] }
        var due: [Due]
        var names: [Name]
        var surplus: [Surplus]
    }

    private let cases: Cases

    init() throws { cases = try JSONDecoder().decode(Cases.self, from: fixture("auto-backup")) }

    @Test func dueAfterAWeek() {
        for c in cases.due {
            #expect(AutoBackupPlan.isDue(last: c.last.map { Date(timeIntervalSince1970: $0) }, now: Date(timeIntervalSince1970: c.now)) == c.expect, "\(c.name)")
        }
    }

    @Test func fileNames() throws {
        for c in cases.names {
            let source = try #require(AutoBackupPlan.Source(rawValue: c.source))
            let name = AutoBackupPlan.fileName(source, at: Date(timeIntervalSince1970: c.at), calendar: utcCalendar)
            #expect(name == c.expect)
            #expect(AutoBackupPlan.isOwn(name, source: source))
        }
    }

    @Test func remembersWhatItWrote() {
        let names = AutoBackupPlan.remembered(["a", "b", "c"], adding: "d", without: ["a"])
        #expect(names == ["b", "c", "d"])
        #expect(AutoBackupPlan.remembered(names, adding: "c", without: []) == ["b", "d", "c"])
    }

    @Test func oldOnesGo() throws {
        for c in cases.surplus {
            let source = try #require(AutoBackupPlan.Source(rawValue: c.source))
            #expect(AutoBackupPlan.surplus(c.files, source: source, written: c.written ?? c.files, keep: c.keep) == c.expect, "\(c.name)")
        }
    }
}
