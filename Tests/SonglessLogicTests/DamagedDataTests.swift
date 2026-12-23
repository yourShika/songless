import Foundation
import Testing
@testable import SonglessLogic

/// Files other people send, and backups somebody edited or that got damaged: a value that can't be right costs only itself, and
/// stops nothing. The Windows twin is windows/tests/OpenMusic.Core.Tests/DamagedDataTests.cs; both read Fixtures/damaged-data.json.
@Suite struct DamagedDataTests {
    private struct Cases: Decodable {
        struct Choice: Decodable {
            var name: String, json: String
            var style: TransitionStyle
            var beats: Int, outShift: Int, inShift: Int
        }
        struct Curve: Decodable { var name: String, json: String, a: [Double], b: [Double] }
        struct Taste: Decodable {
            var name: String, json: String
            var intensity: Int
            var bassHandover: Bool, harmony: Bool
        }
        struct Files: Decodable { var plain: [String], leadingOut: [String] }
        var choices: [Choice]
        var curves: [Curve]
        var tastes: [Taste]
        var files: Files
    }

    private let cases: Cases
    init() throws { cases = try JSONDecoder().decode(Cases.self, from: fixture("damaged-data")) }

    /// All of them in one object, as a backup and the settings keep them: none takes the others with it.
    private func choices() throws -> [String: TransitionChoice] {
        let all = "{" + cases.choices.map { "\"\($0.name)\":\($0.json)" }.joined(separator: ",") + "}"
        return try JSONDecoder().decode([String: TransitionChoice].self, from: Data(all.utf8))
    }

    @Test func aTransitionIsReadWithinItsRange() throws {
        let read = try choices()
        #expect(read.count == cases.choices.count)
        for c in cases.choices {
            let choice = try #require(read[c.name])
            #expect(choice.style == c.style && choice.beats == c.beats && choice.outShift == c.outShift && choice.inShift == c.inShift, "\(c.name): \(choice)")
        }
    }

    @Test func everyTransitionThatIsReadCanBePlanned() throws {
        let songs = try FlowExperimentalTests.cases()
        var planned = 0
        for (name, choice) in try choices() {
            for style in TransitionStyle.allCases {
                for c in songs.prefix(12) {
                    for taste in [nil, FlowTaste()] {
                        var choice = choice
                        choice.style = style
                        guard let plan = FlowPlanner.plan(a: c.a, b: c.b, aEnd: 180, choice: choice, effects: true, taste: taste) else { continue }
                        planned += 1
                        #expect(plan.outStart >= 0 && plan.outStart < 180 && plan.outEnd <= 180.1 && plan.inStart >= 0 && plan.inStart.isFinite, "\(name), \(style)")
                    }
                }
            }
        }
        #expect(planned > 500)
    }

    /// Not only as it is read: `clean` also sees what goes out.
    @Test func aTransitionMovedAsFarAsANumberGoesIsNotTaken() {
        for far in [Int.min, Int.max, -65, 65] {
            #expect(SharedPlaylist.clean(TransitionChoice(style: .cut, beats: 4, outShift: far)) == nil)
            #expect(SharedPlaylist.clean(TransitionChoice(style: .cut, beats: 4, inShift: far)) == nil)
        }
        #expect(SharedPlaylist.clean(TransitionChoice(style: .cut, beats: 4, outShift: -64, inShift: 64)) != nil)
    }

    /// A level drawn by hand is never above the song's own, and half a pair of them is none.
    @Test func aDrawnCurveIsHeldToWhatCanBeDrawn() throws {
        for c in cases.curves {
            let mix = try #require(try JSONDecoder().decode(TransitionChoice.self, from: Data(c.json.utf8)).mix)
            for i in 0..<3 {
                let l = mix.layers(beatsIn: Double(4 * i), of: 8, beat: 0.5)
                #expect(abs(Double(l.volumeA) - c.a[i]) < 1e-6 && abs(Double(l.volumeB) - c.b[i]) < 1e-6, "\(c.name), \(i): \(l.volumeA), \(l.volumeB)")
            }
        }
    }

    @Test func oneValueOfFlowsTasteDoesNotTakeTheOthers() throws {
        for c in cases.tastes {
            let taste = try JSONDecoder().decode(FlowTaste.self, from: Data(c.json.utf8))
            #expect(taste == FlowTaste(intensity: c.intensity, bassHandover: c.bassHandover, harmony: c.harmony), "\(c.name): \(taste)")
        }
    }

    /// Removing a song deletes its files: only those in the Downloads folder.
    @Test func aSavedSongNamesAFileInItsFolder() {
        func saved(_ file: String, canvas: String? = nil) -> DownloadedSong {
            DownloadedSong(track: song("A", "X", id: "a"), source: nil, file: file, bytes: 5, date: Date(timeIntervalSince1970: 0), canvasFile: canvas)
        }
        for name in cases.files.plain {
            #expect(saved(name, canvas: name).checked == saved(name, canvas: name), "\(name)")
        }
        for name in cases.files.leadingOut {
            #expect(saved(name).checked == nil, "\(name)")
            #expect(saved("a.m4a", canvas: name).checked == saved("a.m4a"), "\(name)")
        }
    }
}
