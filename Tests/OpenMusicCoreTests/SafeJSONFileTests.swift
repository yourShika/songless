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
        try Data("[\"old\"]".utf8).write(to: SafeJSONFile.backupURL(for: url))
        let read = SafeJSONFile.read(url, decode: Self.decode)
        #expect(read.value == nil)
        #expect(read.problem == nil)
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
}
