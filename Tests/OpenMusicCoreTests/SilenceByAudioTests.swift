import Foundation
import Testing
@testable import OpenMusicCore

/// The transition editor asks for a song's quiet ending without a stream: by the recording that plays, as playback keeps it.
struct SilenceByAudioTests {
    let folder = FileManager.default.temporaryDirectory.appending(path: "openmusic-tests/silence-\(UUID().uuidString)")
    let listed = Track(providerID: "listed", provider: .spotify, title: "Sample Song", duration: 200)
    let copy = "youtubeMusic:copy"

    @Test func aSongPlayedFromACopyEndsWhereTheCopyDoes() throws {
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        let file = folder.appending(path: "silence.json")
        try JSONEncoder().encode([copy: SilenceInfo(leading: 0, trailing: 9), listed.id: SilenceInfo(leading: 0, trailing: 2)]).write(to: file)
        #expect(SilenceAnalyzer(file: file).cached(for: listed, audioID: copy)?.trailing == 9)
    }

    @Test func whatAnotherDeviceMeasuredCountsToo() {
        let analyzer = SilenceAnalyzer(file: nil)
        #expect(analyzer.cached(for: listed, audioID: copy) == nil)
        analyzer.share(MeasurementHooks(others: { $0 == "youtubeMusic:copy" ? SilenceInfo(leading: 0, trailing: 7) : nil }, othersToShow: { _ in nil }, onMeasured: { _, _ in }))
        #expect(analyzer.cached(for: listed, audioID: copy)?.trailing == 7)
    }
}
