import Foundation
import SonglessLogic
import Testing

struct LateFileTests {
    private final class Disk: @unchecked Sendable {
        private let lock = NSLock()
        private var all: [Int] = []
        private var isFull = false
        var written: [Int] { lock.withLock { all } }
        func fill(_ full: Bool) { lock.withLock { isFull = full } }
        func write(_ value: Int) throws {
            try lock.withLock {
                if isFull { throw CocoaError(.fileWriteOutOfSpace) }
                all.append(value)
            }
        }
    }

    @Test func manyChangesAreOneWriteOfTheNewest() async throws {
        let disk = Disk()
        let file = LateFile<Int>(delay: 0.2) { try disk.write($0) }
        for value in 1...300 { file.set(value) }
        #expect(disk.written.isEmpty)
        for _ in 0..<100 where disk.written.isEmpty { try await Task.sleep(for: .milliseconds(50)) }
        #expect(disk.written == [300])
        // And the next ones again.
        file.set(301)
        for _ in 0..<100 where disk.written.count < 2 { try await Task.sleep(for: .milliseconds(50)) }
        #expect(disk.written == [300, 301])
    }

    @Test func flushWritesWhatWaitsAndOnlyOnce() {
        let disk = Disk()
        let file = LateFile<Int>(delay: 60) { try disk.write($0) }
        file.flush()
        #expect(disk.written.isEmpty)
        file.set(1)
        file.set(2)
        file.flush()
        file.flush()
        #expect(disk.written == [2])
    }

    @Test func whatMustNotWaitIsWrittenAtOnce() {
        let disk = Disk()
        let file = LateFile<Int>(delay: 60) { try disk.write($0) }
        file.set(1)
        file.set(2, atOnce: true)
        file.flush()
        #expect(disk.written.last == 2)
        #expect(!disk.written.contains(1))
    }

    @Test func aFailedWriteIsTriedAgainWithTheNewestValue() {
        let disk = Disk()
        disk.fill(true)
        let file = LateFile<Int>(delay: 60) { try disk.write($0) }
        file.set(1)
        #expect(!file.flush())
        disk.fill(false)
        #expect(file.flush())
        #expect(disk.written == [1])
        disk.fill(true)
        file.set(2)
        file.flush()
        file.set(3)
        disk.fill(false)
        file.flush()
        #expect(disk.written == [1, 3])
    }

    /// The downloads: a song is in the index before the list of waiting ones lets go of it, so one that is in neither can't
    /// happen, wherever the app ends.
    @Test func aFileCanWaitForAnotherOne() {
        let disk = Disk()
        let index = LateFile<Int>(delay: 60) { try disk.write($0) }
        let line = LateFile<Int>(delay: 60) { value in
            guard index.flush() else { throw CocoaError(.fileWriteOutOfSpace) }
            try disk.write(value)
        }
        index.set(1)
        line.set(2)
        disk.fill(true)
        #expect(!line.flush())
        disk.fill(false)
        #expect(line.flush())
        #expect(disk.written == [1, 2])
    }
}
