import Foundation
import Testing
@testable import SonglessLogic

/// The accent's shades. The cases are the ones the C# twin reads too (AccentShadesTests.cs), so an accent looks the same on
/// the phone and the PC.
@Suite struct AccentShadesTests {
    private struct Cases: Decodable {
        struct Shades: Decodable { var color: String; var shades: [String] }
        struct Pick: Decodable { var colors: [String]; var pick: String? }
        struct Valid: Decodable { var choice: String; var valid: String }
        var shades: [Shades]
        var picks: [Pick]
        var valid: [Valid]
    }

    private let cases: Cases

    init() throws { cases = try JSONDecoder().decode(Cases.self, from: fixture("accent-cases")) }

    @Test func shadesMatchTheSharedCases() throws {
        #expect(cases.shades.count >= 10)
        for c in cases.shades {
            let s = AccentShades.from(try #require(AccentShades.RGB(hex: c.color)))
            #expect([s.light3, s.light2, s.light1, s.base, s.dark1, s.dark2, s.dark3].map(\.hex) == c.shades, "\(c.color)")
        }
    }

    @Test func picksTheMostColorful() {
        for c in cases.picks { #expect(AccentShades.pick(c.colors.compactMap { AccentShades.RGB(hex: $0) })?.hex == c.pick) }
    }

    @Test func anythingUnknownIsAutomatic() {
        for c in cases.valid { #expect(AccentShades.valid(c.choice) == c.valid, "\(c.choice)") }
        #expect(AccentShades.valid(nil) == "auto")
    }
}
