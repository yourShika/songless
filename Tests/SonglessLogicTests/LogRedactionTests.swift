import Foundation
import Testing
@testable import SonglessLogic

/// What reaches the log, from the list the Windows LogRedactionTests read too (Fixtures/log-redaction.json; audit
/// 2026-12-20, TECH-01).
@Suite struct LogRedactionTests {
    struct List: Decodable {
        struct Secret: Decodable { var line: String; var logged: String }
        var secrets: [Secret]
        var ordinary: [String]
    }

    private func list() throws -> List { try JSONDecoder().decode(List.self, from: fixture("log-redaction")) }

    @Test func everySecretOnTheListIsBlanked() throws {
        for secret in try list().secrets {
            #expect(LogRedaction.redact(secret.line) == secret.logged)
        }
    }

    @Test func ordinaryLinesStayAsTheyAre() throws {
        for line in try list().ordinary {
            #expect(LogRedaction.redact(line) == line)
        }
    }

    @Test func theLogBlanksWhatItKeeps() {
        let log = DiagnosticsLog.shared
        log.add("redaction-test", "GET /x?access_token=abc")
        #expect(log.snapshot.contains { $0.area == "redaction-test" && $0.text == "GET /x?access_token=<redacted>" })
        #expect(!log.snapshot.contains { $0.text.contains("access_token=abc") })
    }
}
