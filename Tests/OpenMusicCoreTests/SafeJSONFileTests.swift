import Foundation
import Testing
@testable import OpenMusicCore

/// A damaged file of the app's own is set aside and kept, never silently written over; the .bak of the last good
/// version stands in for it. The Windows twin: windows/tests/OpenMusic.Core.Tests/JsonFileStoreTests.cs.
struct SafeJSONFileTests {
    let folder = FileManager.default.temporaryDirectory.appending(path: "openmusic-tests/files-\(UUID().uuidString)")

    func file(_ name: String = "list.json") throws -> URL {
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        return folder.appending(path: name)
    }

    static func decode(_ data: Data) throws -> (value: [String], skipped: Int) {
        try (JSONDecoder().decode([String].self, from: data), 0)
    }

    func broken(_ stem: String) throws -> [String] {
        try FileManager.default.contentsOfDirectory(atPath: folder.path).filter { $0.hasPrefix(stem + ".broken-") }
    }

    @Test func missingFileIsNoProblem() throws {
        let url = try file()
        let read = SafeJSONFile.read(url, decode: Self.decode)
        #expect(read.value == nil)
        #expect(read.problem == nil)
    }

    /// A save that stopped between its steps can leave only the .bak: it is read and put back, not written over.
    @Test func missingFileIsPutBackFromTheBak() throws {
        let url = try file()
        try Data("[\"old\"]".utf8).write(to: SafeJSONFile.backupURL(for: url))
        let read = SafeJSONFile.read(url, decode: Self.decode)
        #expect(read.value == ["old"])
        let problem = try #require(read.problem)
        #expect(problem.wasMissing && problem.fromBackup && !problem.savesBlocked && problem.brokenCopy == nil)
        let again = SafeJSONFile.read(url, decode: Self.decode)
        #expect(again.value == ["old"] && again.problem == nil)
    }

    @Test func missingFileWithADamagedBakIsNothingSaved() throws {
        let url = try file()
        try Data("nope".utf8).write(to: SafeJSONFile.backupURL(for: url))
        let read = SafeJSONFile.read(url, decode: Self.decode)
        #expect(read.value == nil && read.problem == nil)
    }

    /// After something was removed on purpose the .bak holds the same, so it can't bring it back.
    @Test func alsoAsBackupWritesTheBakToo() throws {
        let url = try file()
        try SafeJSONFile.write(Data("[\"secret\"]".utf8), to: url)
        try SafeJSONFile.write(Data("[\"other\"]".utf8), to: url)
        try SafeJSONFile.write(Data("[]".utf8), to: url, alsoAsBackup: true)
        #expect(try Data(contentsOf: url) == Data("[]".utf8))
        #expect(try Data(contentsOf: SafeJSONFile.backupURL(for: url)) == Data("[]".utf8))
        try SafeJSONFile.write(Data("[\"next\"]".utf8), to: url)
        #expect(try Data(contentsOf: SafeJSONFile.backupURL(for: url)) == Data("[]".utf8))
    }

    @Test func savesKeepTheLastVersionAsBak() throws {
        let url = try file()
        try SafeJSONFile.write(Data("[\"one\"]".utf8), to: url)
        try SafeJSONFile.write(Data("[\"two\"]".utf8), to: url)
        #expect(SafeJSONFile.read(url, decode: Self.decode).value == ["two"])
        #expect(try Data(contentsOf: SafeJSONFile.backupURL(for: url)) == Data("[\"one\"]".utf8))
    }

    @Test func damagedFileIsSetAsideAndNotOverwritten() throws {
        let url = try file()
        try Data("[\"half a fi".utf8).write(to: url)
        let read = SafeJSONFile.read(url, decode: Self.decode)
        #expect(read.value == nil)
        let problem = try #require(read.problem)
        #expect(!problem.fromBackup && !problem.savesBlocked)
        let copyName = try #require(problem.brokenCopy)
        let copy = folder.appending(path: copyName)
        #expect(!FileManager.default.fileExists(atPath: url.path))
        try SafeJSONFile.write(Data("[\"new\"]".utf8), to: url)
        #expect(try String(contentsOf: copy, encoding: .utf8) == "[\"half a fi")
        #expect(try broken("list").count == 1)
    }

    @Test func damagedFileFallsBackToTheBak() throws {
        let url = try file()
        try SafeJSONFile.write(Data("[\"good\"]".utf8), to: url)
        try SafeJSONFile.write(Data("[\"newer\"]".utf8), to: url)
        try Data("garbage".utf8).write(to: url)
        let read = SafeJSONFile.read(url, decode: Self.decode)
        #expect(read.value == ["good"])
        #expect(read.problem?.fromBackup == true)
        // Back as the file for the next launch.
        let again = SafeJSONFile.read(url, decode: Self.decode)
        #expect(again.value == ["good"] && again.problem == nil)
    }

    @Test func entriesLeftOutKeepTheRestAndCopyTheFile() throws {
        let url = try file()
        try Data("[\"a\", 1, \"b\"]".utf8).write(to: url)
        let read = SafeJSONFile.read(url) { (data: Data) throws -> (value: [String], skipped: Int) in
            let all = try JSONSerialization.jsonObject(with: data) as? [Any] ?? []
            let strings = all.compactMap { $0 as? String }
            return (value: strings, skipped: all.count - strings.count)
        }
        #expect(read.value == ["a", "b"])
        #expect(read.problem?.partlyRead == true)
        #expect(FileManager.default.fileExists(atPath: url.path))
        #expect(try broken("list").count == 1)
    }

    /// What an older version put aside is looked into once.
    @Test func copiesPutAsideAreToldOnce() throws {
        let url = try file()
        #expect(SafeJSONFile.unreadCopies(of: url).isEmpty)
        try Data("[]".utf8).write(to: url)
        let first = try #require(SafeJSONFile.setAside(url, keepOriginal: true, now: Date(timeIntervalSince1970: 1000)))
        let second = try #require(SafeJSONFile.setAside(url, keepOriginal: true, now: Date(timeIntervalSince1970: 90_000)))
        #expect(SafeJSONFile.unreadCopies(of: url).map(\.lastPathComponent) == [first, second].map(\.lastPathComponent))
        SafeJSONFile.markRead([first], of: url)
        #expect(SafeJSONFile.unreadCopies(of: url).map(\.lastPathComponent) == [second.lastPathComponent])
        SafeJSONFile.markRead([second], of: url)
        #expect(SafeJSONFile.unreadCopies(of: url).isEmpty && FileManager.default.fileExists(atPath: first.path))
    }

    /// A partly read index is written back at once: the next launch reads a clean file, tells nothing and makes no
    /// second copy.
    @Test func partlyReadDownloadsIndexIsWrittenBackOnce() throws {
        let downloads = try file("Downloads")
        try FileManager.default.createDirectory(at: downloads, withIntermediateDirectories: true)
        try Data([1]).write(to: downloads.appending(path: "a.m4a"))
        let song = DownloadedSong(track: Track(providerID: "a", provider: .youtubeMusic, title: "A"), source: nil, file: "a.m4a", bytes: 1)
        let good = try String(decoding: JSONEncoder().encode(song), as: UTF8.self)
        try Data("[\(good), {\"file\": 1}]".utf8).write(to: downloads.appending(path: "index.json"))

        let first = DownloadStore(folder: downloads)
        #expect(first.loadProblem?.partlyRead == true)
        #expect(first.all.map(\.id) == [song.id])
        let second = DownloadStore(folder: downloads)
        #expect(second.loadProblem == nil)
        #expect(second.all.map(\.id) == [song.id])
        let copies = try FileManager.default.contentsOfDirectory(atPath: downloads.path).filter { $0.hasPrefix("index.broken-") }
        #expect(copies.count == 1)
    }
}
