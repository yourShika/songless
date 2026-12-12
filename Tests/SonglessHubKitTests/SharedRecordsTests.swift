import Foundation
import Testing
@testable import SonglessHubKit

/// Small records every device shares (`SharedRecordStore`): the cases in Tests/SonglessLogicTests/Fixtures/
/// shared-records.json, which the C# twin runs too (windows/tests/OpenMusic.Core.Tests/SharedRecordStoreTests.cs), and
/// what is Swift's own (files, observing, speed).
@MainActor
@Suite(.serialized) struct SharedRecordsTests {
    nonisolated struct TestRecord: Codable, Sendable, Equatable {
        var name: String
        var level: Double?
    }

    nonisolated static let test = SharedSpec<TestRecord>("test", cap: 3)
    nonisolated static let full = SharedSpec<TestRecord>("full", cap: 2, whenFull: .refuse)
    nonisolated static let auto = SharedSpec<TestRecord>("auto", cap: 10, isAutomatic: true)
    nonisolated static let specs: [any AnySharedSpec] = [test, full, auto]
    nonisolated static let start: Int64 = 1_773_518_400_000

    // MARK: A hub and devices

    /// As the real hub keeps them (hub/src/Songless.Hub/Storage/LibraryStore.cs), two records a page.
    @MainActor final class Hub {
        let id: String
        private var records: [String: HubLibraryRecord] = [:]
        private var revision: Int64 = 0
        private(set) var fetches = 0

        init(_ id: String) { self.id = id }

        /// What a device sends. A message that is too large ends the connection.
        func take(_ sent: [HubLibraryRecord]) throws {
            let message = try HubEnvelope.encode("library.put", id: "r1", data: LibraryPutData(records: sent))
            guard message.utf8.count <= HubProtocol.maxMessageBytes else { throw HubError.disconnected }
            put(sent)
        }

        func put(_ sent: [HubLibraryRecord]) {
            for record in sent {
                let key = record.collection + "/" + record.id
                if let old = records[key],
                   !(record.updatedAt > old.updatedAt || (record.updatedAt == old.updatedAt && record.isDeleted && !old.isDeleted)) { continue }
                revision += 1
                var stored = record
                stored.revision = revision
                records[key] = stored
            }
        }

        func since(_ asked: Int64) -> HubLibraryPage {
            fetches += 1
            let since = asked > revision ? 0 : asked
            let newer = records.values.filter { $0.revision! > since }.sorted { $0.revision! < $1.revision! }
            let page = Array(newer.prefix(2))
            return HubLibraryPage(records: page, revision: page.last?.revision ?? since, more: newer.count > page.count)
        }

        func reset() {
            records = [:]
            revision = 0
        }

        func live(_ collection: String) -> [String: HubJSON] {
            Dictionary(uniqueKeysWithValues: records.values.filter { $0.collection == collection && !$0.isDeleted }.map { ($0.id, $0.data!) })
        }
    }

    @MainActor final class World {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("shared-records-\(UUID().uuidString)")
        var now = SharedRecordsTests.start
        var hubs: [String: Hub] = ["first": Hub("first")]
        var hub: Hub
        var hubHasLibrary = true
        var devices: [String: Device] = [:]

        init() { hub = hubs["first"]! }

        func device(_ name: String) -> Device {
            if let device = devices[name] { return device }
            let device = Device(name, self)
            devices[name] = device
            return device
        }

        func close() { try? FileManager.default.removeItem(at: folder) }
    }

    /// What HubLibrarySync does around the store.
    @MainActor final class Device {
        let name: String
        unowned let world: World
        var ahead: Int64 = 0
        var isPrivate = false
        var shares = true
        var knows = true
        /// Per hub: the revision seen, and the one kept on disk.
        var seen: [String: Int64] = [:]
        var kept: [String: Int64] = [:]
        private(set) var store: SharedRecordStore!
        var saved: HubJSON?

        init(_ name: String, _ world: World) {
            self.name = name
            self.world = world
            open()
        }

        var folder: URL { world.folder.appendingPathComponent(name) }

        func open() {
            seen = kept
            store = SharedRecordStore(directory: folder, specs: SharedRecordsTests.specs, now: { [unowned self] in world.now + ahead },
                                      saveDelay: { _ in 3600 })
            store.isPrivate = { [unowned self] in isPrivate }
        }

        func restart() {
            store.flush()
            open()
        }

        func collection(_ name: String) -> SharedCollection<TestRecord> {
            switch name {
            case "full": store[SharedRecordsTests.full]
            case "auto": store[SharedRecordsTests.auto]
            default: store[SharedRecordsTests.test]
            }
        }

        private func see(_ revision: Int64, _ hub: Hub) {
            seen[hub.id] = revision
            store.whenSaved { [weak self] in self?.kept[hub.id] = revision }
        }

        /// Returns how many records the hub took, and how often it was asked.
        /// - Parameter pages: the connection ends when this many pages of the first reading came.
        func sync(breaksOffAfter pages: Int? = nil) async throws -> (sent: Int, fetched: Int) {
            guard world.hubHasLibrary, shares else { return (0, 0) }
            let hub = world.hub, before = hub.fetches
            var since = seen[hub.id] ?? 0
            let isBehind = knows && store.adopt(hub: hub.id, seen: since)
            while true {
                let page = hub.since(since)
                if knows {
                    if page.revision < since { store.hubStartedOver() }
                    store.apply(page.records)
                }
                since = page.revision
                see(since, hub)
                if page.more != true { break }
            }
            guard knows else { return (0, hub.fetches - before) }
            if isBehind {
                var left = pages ?? .max
                do {
                    try await store.catchUp(hub: hub.id) {
                        guard left > 0 else { throw HubError.disconnected }
                        left -= 1
                        return hub.since($0)
                    }
                } catch { #expect(pages != nil) }
            }
            let sent = try await store.send(hubNow: { world.now }) { records in
                try hub.take(records)
                return records
            }
            return (sent, hub.fetches - before)
        }
    }

    // MARK: The shared cases

    private struct Fixture: Decodable {
        struct Case: Decodable {
            var name: String
            var steps: [Step]
        }
        struct Step: Decodable {
            var on: String?
            var `do`: String?
            var id: String?
            var `in`: String?
            var data: HubJSON?
            var gives: String?
            var byHand: Bool?
            var sent: Int?
            var fetched: Int?
            var changes: Int?
            var ms: Int64?
            var at: Int64?
            /// Not after the start, as it is.
            var exactly: Int64?
            var deleted: Bool?
            var hub: String?
            var `is`: Bool?
            var idLength: Int?
            var nameLength: Int?
            /// What a name of `nameLength` consists of.
            var letter: String?
            var breaksOffAfter: Int?
            var expect: String?
            var records: [String: HubJSON]?
            var readable: [String]?
        }
        var cases: [Case]
    }

    /// The fixture both apps read; it is the other test target's, so it is read where it lies.
    nonisolated static func fixture(_ name: String) throws -> Data {
        try Data(contentsOf: URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent()
            .appendingPathComponent("SonglessLogicTests/Fixtures/\(name).json"))
    }

    @Test func theSharedCasesComeOutAsOnThePC() async throws {
        let cases = try JSONDecoder().decode(Fixture.self, from: Self.fixture("shared-records")).cases
        #expect(cases.count >= 20)
        for one in cases {
            let world = World()
            defer { world.close() }
            for (i, step) in one.steps.enumerated() { try await run(step, world, "\(one.name), step \(i + 1)") }
        }
    }

    private func run(_ step: Fixture.Step, _ world: World, _ at: Comment) async throws {
        let collection = step.in ?? "test"
        if let who = step.expect {
            let records = who == "hub" ? world.hub.live(collection) : world.device(who).collection(collection).backup()
            if records != step.records { print("✘ failed: \(at): \(who) has \(records)") }
            #expect(records == step.records, at)
            if who != "hub" {
                let typed = world.device(who).collection(collection)
                let readable = step.readable.map(Set.init) ?? Set(records.keys)
                #expect(Set(typed.all.keys) == readable, at)
                #expect(records.keys.allSatisfy { (typed[$0] != nil) == readable.contains($0) }, at)
                #expect(typed.count == records.count, at)
            }
            return
        }
        guard let name = step.on else {
            switch step.do {
            case "wait": world.now += step.ms!
            case "hubReset": world.hub.reset()
            case "hubLibrary": world.hubHasLibrary = step.is!
            case "hub":
                let hub = world.hubs[step.hub!] ?? Hub(step.hub!)
                world.hubs[step.hub!] = hub
                world.hub = hub
            case "hubPut":
                world.hub.put([HubLibraryRecord(collection: collection, id: step.id!, updatedAt: step.exactly ?? Self.start + step.at!,
                                                deleted: step.deleted == true, data: step.data)])
            default: Issue.record("unknown step \(step.do ?? "")")
            }
            return
        }
        let device = world.device(name)
        switch step.do {
        case "set":
            let id = step.id ?? String(repeating: "i", count: step.idLength!)
            let value = try step.nameLength.map { TestRecord(name: String(repeating: step.letter ?? "n", count: $0)) } ?? step.data!.decode(TestRecord.self)
            let result = device.collection(collection).set(value, for: id, byHand: step.byHand == true)
            if let gives = step.gives { #expect("\(result)" == gives, at) }
        case "remove": #expect(device.collection(collection).remove(step.id!), at)
        case "sync":
            let result = try await device.sync(breaksOffAfter: step.breaksOffAfter)
            if let sent = step.sent { #expect(result.sent == sent, at) }
            if let fetched = step.fetched { #expect(result.fetched == fetched, at) }
        case "restart": device.restart()
        case "crash": device.open()
        case "ahead": device.ahead = step.ms!
        case "private": device.isPrivate = step.is!
        case "share": device.shares = step.is!
        case "knows": device.knows = step.is!
        case "backup": device.saved = device.store.backup()
        case "restore":
            let changed = device.store.restore(device.saved)
            #expect(changed == step.changes, at)
        case "damage":
            device.store.flush()
            try Data("{ \"records\": ".utf8).write(to: device.folder.appendingPathComponent("test.json"))
            device.open()
            #expect(device.store.problems.count == 1, at)
        default: Issue.record("unknown step \(step.do ?? "")")
        }
    }

    // MARK: Observing, saving

    private func store(_ folder: URL?, delay: TimeInterval = 0.01, specs: [any AnySharedSpec] = SharedRecordsTests.specs,
                       files: any SharedRecordFiles = PlainRecordFiles()) -> SharedRecordStore {
        SharedRecordStore(directory: folder, files: files, specs: specs, now: { Self.start }, saveDelay: { _ in delay })
    }

    @Test func aChangeIsToldOnceWithItsRecords() throws {
        let store = store(nil), test = store[Self.test]
        var changes: [SharedChange] = [], local = 0
        let observer = test.onChange { changes.append($0) }
        store.onLocalChange = { local += 1 }
        test.set(["a": TestRecord(name: "a"), "b": TestRecord(name: "b")])
        test.set(TestRecord(name: "a"), for: "a")
        test.remove(["b", "gone"])
        #expect(changes == [SharedChange(ids: ["a", "b"], isRemote: false), SharedChange(ids: ["b"], isRemote: false)])
        #expect(local == 2)
        // From the hub: told, not sent on.
        store.apply([HubLibraryRecord(collection: "test", id: "c", updatedAt: Self.start, data: .object(["name": .string("c")])),
                     HubLibraryRecord(collection: "unknown", id: "c", updatedAt: Self.start, data: .object([:]))])
        #expect(changes.last == SharedChange(ids: ["c"], isRemote: true))
        #expect(local == 2)
        test.removeObserver(observer)
        test.remove("c")
        #expect(changes.count == 3)
        #expect(test.all == ["a": TestRecord(name: "a")])
        #expect(test.removedAt("c") == Self.start + 1)
    }

    /// Counts the writes; a file can refuse them.
    private final class CountingFiles: SharedRecordFiles, @unchecked Sendable {
        private let lock = NSLock()
        private var _writes = 0
        private var _fails = false
        private var _failsFor: String?
        var writes: Int { lock.withLock { _writes } }
        var fails: Bool {
            get { lock.withLock { _fails } }
            set { lock.withLock { _fails = newValue } }
        }
        var failsFor: String? {
            get { lock.withLock { _failsFor } }
            set { lock.withLock { _failsFor = newValue } }
        }

        func read<Value>(_ url: URL, decode: (Data) throws -> (value: Value, skipped: Int)) -> (value: Value?, problem: SharedFileProblem?) {
            PlainRecordFiles().read(url, decode: decode)
        }

        func write(_ data: Data, to url: URL) throws {
            if fails || failsFor == url.lastPathComponent { throw CocoaError(.fileWriteOutOfSpace) }
            lock.withLock { _writes += 1 }
            try PlainRecordFiles().write(data, to: url)
        }
    }

    @Test func changesInARowAreWrittenTogetherAndOffTheMainThread() async throws {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("shared-records-\(UUID().uuidString)")
        defer { try? FileManager.default.removeItem(at: folder) }
        let files = CountingFiles()
        let store = store(folder, delay: 0.1, files: files), test = store[Self.test]
        var saved = false
        for i in 0..<100 { test.set(TestRecord(name: "\(i)"), for: "a") }
        store.whenSaved { saved = true }
        #expect(files.writes == 0 && !saved)
        let done = await eventually { saved }
        #expect(done && files.writes == 1)
        // Nothing to write: at once.
        var now = false
        store.whenSaved { now = true }
        #expect(now)
        let again = self.store(folder)
        #expect(again[Self.test]["a"]?.name == "99")
    }

    @Test func whatCouldntBeWrittenIsWrittenLater() async throws {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("shared-records-\(UUID().uuidString)")
        defer { try? FileManager.default.removeItem(at: folder) }
        let files = CountingFiles()
        let store = store(folder, files: files), test = store[Self.test]
        var failures = 0, saved = false
        store.onDiagnostic = { _ in failures += 1 }
        files.fails = true
        test.set(TestRecord(name: "x"), for: "a")
        store.whenSaved { saved = true }
        let failed = await eventually { failures > 0 }
        #expect(failed && !saved)
        files.fails = false
        // The next try is half a minute away; going to the background doesn't wait for it.
        test.set(TestRecord(name: "y"), for: "a")
        store.flush()
        #expect(saved)
        #expect(self.store(folder)[Self.test]["a"]?.name == "y")
    }

    @Test func aWriteThatFailsWhileTheAppGoesAwayIsWrittenLater() async throws {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("shared-records-\(UUID().uuidString)")
        defer { try? FileManager.default.removeItem(at: folder) }
        let files = CountingFiles()
        let store = SharedRecordStore(directory: folder, files: files, specs: Self.specs, now: { Self.start }, saveDelay: { _ in 3600 }, retryDelay: 0.05)
        let test = store[Self.test]
        var saved = false
        files.fails = true
        test.set(TestRecord(name: "x"), for: "a")
        store.whenSaved { saved = true }
        store.save()
        store.flush()  // the write is still on its way, and fails
        #expect(!saved && files.writes == 0)
        files.fails = false
        let done = await eventually { saved }
        #expect(done && files.writes == 1)
        #expect(self.store(folder)[Self.test]["a"]?.name == "x")
    }

    @Test func whatWaitsForALaterWriteWaitsForAFailedOneToo() async throws {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("shared-records-\(UUID().uuidString)")
        defer { try? FileManager.default.removeItem(at: folder) }
        let files = CountingFiles()
        let store = SharedRecordStore(directory: folder, files: files, specs: Self.specs, now: { Self.start }, saveDelay: { _ in 3600 }, retryDelay: 3600)
        var failures = 0, saved = false
        store.onDiagnostic = { _ in failures += 1 }
        files.failsFor = "test.json"
        store[Self.test].set(TestRecord(name: "x"), for: "a")
        store.save()
        store[Self.auto].set(TestRecord(name: "y"), for: "b")
        store.whenSaved { saved = true }
        store.save()
        let failed = await eventually { failures == 1 && files.writes == 1 }
        try await Task.sleep(for: .milliseconds(60))
        #expect(failed && !saved)
        files.failsFor = nil
        store.flush()
        #expect(saved && files.writes == 2)
    }

    @Test func aFileThatCouldntBeOpenedIsLeftAlone() async throws {
        struct Locked: SharedRecordFiles {
            func read<Value>(_ url: URL, decode: (Data) throws -> (value: Value, skipped: Int)) -> (value: Value?, problem: SharedFileProblem?) {
                (nil, SharedFileProblem(savesBlocked: true))
            }
            func write(_ data: Data, to url: URL) throws { Issue.record("written") }
        }
        let store = store(FileManager.default.temporaryDirectory, files: Locked())
        var saved = false
        store.adopt(hub: "h", seen: 0)
        store.apply([HubLibraryRecord(collection: "test", id: "c", updatedAt: Self.start, data: .object(["name": .string("c")]))])
        store.whenSaved { saved = true }
        #expect(store[Self.test]["c"]?.name == "c")
        store.flush()
        try await Task.sleep(for: .milliseconds(60))
        // The hub's revision isn't kept, so the next launch fetches the record again.
        #expect(!saved)
    }

    /// What another app or a damaged disk left in a file.
    @Test func numbersThatCantBeTimesAreLeftOutOfAFile() throws {
        let read = try SharedLedger.decode(Data("""
            {"version":1,"hub":"h","missing":{"from":2,"to":6},"records":{"a":{"at":10.0,"data":{"name":"a"}},"b":{"at":9223372036854775807,"data":{"name":"b"}}},
             "removed":{"c":20,"d":1e19,"e":"x"},"pending":{"a":5,"c":9223372036854775807}}
            """.utf8))
        #expect(read.skipped == 1)
        #expect(read.value.records["a"]?.at == 10 && read.value.removals == ["c": 20] && read.value.pending == ["a": 5])
        #expect(read.value.missing == SharedLedger.Missing(from: 2, to: 6))
        #expect(try SharedLedger.decode(read.value.encoded()).value == read.value)
    }

    // MARK: Speed

    @Test func fiveThousandRecordsDontHoldUpTheMainThread() async throws {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("shared-records-\(UUID().uuidString)")
        defer { try? FileManager.default.removeItem(at: folder) }
        let spec = SharedSpec<TestRecord>("many", cap: 5000)
        let clock = ContinuousClock()
        let first = store(folder, delay: 3600, specs: [spec])
        first[spec].set(Dictionary(uniqueKeysWithValues: (0..<5000).map { ("youtubeMusic:\($0)", TestRecord(name: "Song \($0)", level: Double($0))) }))
        first.flush()
        let store = store(folder, delay: 3600, specs: [spec]), many = store[spec]
        let opening = clock.measure { #expect(many.count == 5000) }
        let reading = clock.measure { #expect(many.all.count == 5000) }
        let writing = clock.measure { for i in 0..<100 { many.set(TestRecord(name: "changed"), for: "youtubeMusic:\(i)") } }
        store.adopt(hub: "h", seen: 0)
        let sending = clock.measure { #expect(store.pending(hubNow: Self.start).count == 400) }
        print("shared records, 5000: opening \(opening), reading all \(reading), 100 changes \(writing), a message \(sending)")
        // Generous: a slow test machine. A change must not copy or write the whole collection.
        #expect(reading < .milliseconds(100))
        #expect(writing < .milliseconds(500))
        #expect(sending < .milliseconds(500))
    }
}
