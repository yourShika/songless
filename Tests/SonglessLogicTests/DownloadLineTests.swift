import Foundation
import SonglessLogic
import Testing

/// The same cases as in DownloadLineTests.cs.
struct DownloadLineTests {
    private func song(_ id: String, minute: Double = 0, file: String? = nil) -> DownloadedSong {
        DownloadedSong(track: Track(providerID: id, provider: .youtubeMusic, title: "Song \(id)"), source: nil, file: file ?? "\(id).m4a", bytes: 100,
                       date: Date(timeIntervalSince1970: minute * 60))
    }

    @Test func whatTheIndexLacksIsKnown() {
        let listed = ListedDownloads()
        let (a, b, c) = (song("a", minute: 3), song("b", minute: 2), song("c", minute: 1))
        #expect(listed.missing(from: [a, b, c]) == [c, b, a])
        listed.wrote([a, b])
        #expect(listed.missing(from: [a, b, c]) == [c])
        #expect(listed.missing(from: [a, b, c], besides: [c.id]).isEmpty)
        // Downloaded again into another file: the index names the one that is gone.
        let again = song("a", minute: 3, file: "a.mp3")
        #expect(listed.missing(from: [again, b]) == [again])
    }

    @Test func theListenerIsToldOnceWhenSomebodyLooks() {
        var refused = RefusedWrites()
        #expect(!refused.cameBack())
        var tells = refused.refused(isSeen: true)
        #expect(tells)
        tells = refused.refused(isSeen: true)
        #expect(!tells)
        #expect(!refused.cameBack())
        // It worked in between: told again the next time.
        refused.wrote()
        #expect(!refused.isRefused)
        tells = refused.refused(isSeen: false)
        #expect(!tells)
        tells = refused.refused(isSeen: false)
        #expect(!tells)
        #expect(refused.cameBack())
        tells = refused.refused(isSeen: true)
        #expect(tells)
        #expect(!refused.cameBack())
        // Nobody looked, and it works again: nothing to tell.
        refused.wrote()
        _ = refused.refused(isSeen: false)
        refused.wrote()
        #expect(!refused.cameBack())
    }

    @Test func onlyWholeFilesAreTakenIn() throws {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("songless-line-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: folder) }
        try Data(count: 100).write(to: folder.appendingPathComponent("whole.m4a"))
        try Data(count: 60).write(to: folder.appendingPathComponent("half.m4a"))
        #expect(song("whole").isWhole(in: folder))
        #expect(!song("half").isWhole(in: folder))
        #expect(!song("gone").isWhole(in: folder))
    }

    @Test func aFullDiskIsKnownByItsError() {
        #expect(RefusedWrites.isDiskFull(CocoaError(.fileWriteOutOfSpace)))
        #expect(RefusedWrites.isDiskFull(NSError(domain: NSPOSIXErrorDomain, code: Int(ENOSPC))))
        #expect(RefusedWrites.isDiskFull(CocoaError(.fileWriteUnknown, userInfo: [NSUnderlyingErrorKey: NSError(domain: NSPOSIXErrorDomain, code: Int(ENOSPC))])))
        #expect(!RefusedWrites.isDiskFull(CocoaError(.fileWriteNoPermission)))
    }
}
