import Foundation
import Testing
@testable import OpenMusicCore

/// `TitleNoise`: upload noise out of shown titles. The cases are the C# tests' fixture
/// (`windows/tests/OpenMusic.Core.Tests/Fixtures/title-noise-cases.json`), so both platforms clean every title the same way.
struct TitleNoiseTests {
    struct Case: Decodable {
        var title: String
        var clean: String?
    }

    struct Cases: Decodable {
        var cases: [Case]
    }

    static func cases() throws -> [Case] {
        let url = URL(fileURLWithPath: #filePath)
            .deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
            .appendingPathComponent("windows/tests/OpenMusic.Core.Tests/Fixtures/title-noise-cases.json")
        return try JSONDecoder().decode(Cases.self, from: Data(contentsOf: url)).cases
    }

    @Test func cleansLikeTheSharedCases() throws {
        let cases = try Self.cases()
        #expect(cases.count >= 40)
        for c in cases {
            let expected = c.clean ?? c.title
            #expect(TitleNoise.clean(c.title) == expected, "\(c.title)")
            #expect(TitleNoise.clean(expected) == expected, "cleaning twice: \(c.title)")
        }
    }

    @Test func displayTitleFollowsTheSettingAndTheTitleStays() {
        let track = Track(providerID: "dQw4w9WgXcQ", provider: .youtubeMusic,
                          title: "Never Gonna Give You Up (Official Music Video)")
        let before = TitleNoise.isEnabled
        defer { TitleNoise.isEnabled = before }
        TitleNoise.isEnabled = true
        #expect(track.displayTitle == "Never Gonna Give You Up")
        #expect(track.title == "Never Gonna Give You Up (Official Music Video)")
        TitleNoise.isEnabled = false
        #expect(track.displayTitle == "Never Gonna Give You Up (Official Music Video)")
    }
}
