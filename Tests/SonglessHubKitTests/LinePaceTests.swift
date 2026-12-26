import Foundation
import Testing
@testable import SonglessHubKit

/// How much goes into one message, by what the line carried: the same cases as the hub's (C# `LinePace`, SlowLineTests).
@Suite struct LinePaceTests {
    private struct Fixture: Decodable {
        struct After: Decodable, Equatable {
            var page: Int, put: Int, patience: Int, slow: Bool, limit: Int?
        }
        struct Step: Decodable {
            var did: String, bytes: Int?, records: Int?, ms: Int, after: After
        }
        struct Case: Decodable {
            var name: String, steps: [Step]
        }
        struct Quiet: Decodable {
            struct Case: Decodable { var failures: Int, usualMs: Int, bytes: Int, ms: Int }
            var cases: [Case]
        }
        var numbers: [String: Int]
        var quiet: Quiet
        var cases: [Case]
    }

    private let fixture: Fixture

    init() throws {
        let file = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent()
            .appendingPathComponent("SonglessLogicTests/Fixtures/hub-line-pace.json")
        fixture = try JSONDecoder().decode(Fixture.self, from: Data(contentsOf: file))
    }

    @Test func theNumbersAreTheSharedOnes() {
        #expect(fixture.numbers == ["fullPage": LinePace.fullPage, "fullPut": LinePace.fullPut, "least": LinePace.least,
                                    "quickMs": LinePace.quickMs, "slowMs": LinePace.slowMs, "aimMs": LinePace.aimMs,
                                    "faultMs": LinePace.faultMs, "mostPatience": LinePace.mostPatience,
                                    "bytesPerSecond": LinePace.bytesPerSecond])
    }

    @Test func itWaitsForWhatMayBeUnderWay() {
        #expect(fixture.quiet.cases.count >= 7)
        for test in fixture.quiet.cases {
            var pace = LinePace()
            for _ in 0..<test.failures { pace.putFailed(ms: 60_000) }
            #expect(pace.quietMs(usual: test.usualMs, bytes: test.bytes) == test.ms, "\(test)")
        }
    }

    @Test func itFollowsTheLine() {
        #expect(fixture.cases.count >= 7)
        for test in fixture.cases {
            var pace = LinePace()
            for (at, step) in test.steps.enumerated() {
                switch step.did {
                case "page": pace.pageCame(bytes: step.bytes ?? 0, records: step.records ?? 0, ms: step.ms)
                case "put": pace.putCame(bytes: step.bytes ?? 0, ms: step.ms)
                case "pageFailed": pace.pageFailed(ms: step.ms)
                case "putFailed": pace.putFailed(ms: step.ms)
                default: Issue.record("\(step.did)")
                }
                let limit = pace.ask(byBytes: false)
                #expect(limit.maxBytes == nil)
                let now = Fixture.After(page: pace.page, put: pace.put, patience: pace.patience, slow: pace.isSlow, limit: limit.limit)
                #expect(now == step.after, "\(test.name), step \(at)")
                let bytes = pace.ask(byBytes: true)
                #expect(bytes.maxBytes == (pace.page == LinePace.fullPage ? nil : pace.page))
                #expect(bytes.limit == nil)
            }
        }
    }

    @Test func aPutTakesAtLeastOneRecordAndNoMoreThanFit() {
        let records = (0..<10).map { HubLibraryRecord(collection: "folder", id: "r\($0)", updatedAt: 1, data: .object(["a": .string(String(repeating: "x", count: 1000))])) }
        #expect(HubLibraryRecord.count(in: records, from: 0, limit: 400, bytes: 700_000) == 10)
        #expect(HubLibraryRecord.count(in: records, from: 0, limit: 4, bytes: 700_000) == 4)
        #expect((2...3).contains(HubLibraryRecord.count(in: records, from: 0, limit: 400, bytes: 3300)))
        #expect(HubLibraryRecord.count(in: records, from: 9, limit: 400, bytes: 10) == 1)
    }
}

/// A hub's library behind a line that carries so many bytes a second each way. As on the iPhone, a message is seen once it is
/// whole.
private final class SlowHub: HubTransport, @unchecked Sendable {
    /// How many times faster than real everything runs.
    static let speed = 15.0

    private final class Socket: HubSocket, @unchecked Sendable {
        private let hub: SlowHub
        private let continuation: AsyncStream<HubSocketEvent>.Continuation
        private let lock = NSLock()
        private var closed = false
        private var upFree = Date(), downFree = Date()

        init(_ hub: SlowHub, _ continuation: AsyncStream<HubSocketEvent>.Continuation) {
            (self.hub, self.continuation) = (hub, continuation)
            continuation.yield(.opened)
        }

        /// When the last byte of a message is through that waits its turn.
        private func through(_ bytes: Int, _ free: inout Date) -> TimeInterval {
            free = max(free, Date()).addingTimeInterval(Double(bytes) / hub.bytesPerSecond)
            return free.timeIntervalSinceNow
        }

        func send(_ text: String) {
            let wait = lock.withLock { through(text.utf8.count, &upFree) }
            hub.after(wait) { [self] in
                guard !lock.withLock({ closed }), !hub.isDead, let answer = hub.answer(text) else { return }
                if let coming = hub.coming(answer) { say(coming) }
                say(answer)
            }
        }

        private func say(_ text: String) {
            let wait = lock.withLock { through(text.utf8.count, &downFree) }
            hub.after(wait) { [self] in
                guard !lock.withLock({ closed }), !hub.isDead else { return }
                hub.count(text.utf8.count)
                continuation.yield(.message(text))
            }
        }

        func close(code: Int) {
            guard !lock.withLock({ let was = closed; closed = true; return was }) else { return }
            continuation.yield(.closed(code: code, reason: nil))
            continuation.finish()
        }
    }

    private struct Sync: Decodable { var since: Int, limit: Int?, maxBytes: Int? }
    private struct Put: Decodable { var records: [HubLibraryRecord] }

    let bytesPerSecond: Double
    /// Hubs from before don't know `maxBytes`, and don't tell of a large message.
    let old: Bool
    private let records: [String]
    private let lock = NSLock()
    private let queue = DispatchQueue(label: "slow-hub")
    private var _connections = 0, _down = 0, _dead = false, _put: [String] = [], _asked: [String] = []
    var connections: Int { lock.withLock { _connections } }
    var down: Int { lock.withLock { _down } }
    var put: [String] { lock.withLock { _put } }
    var asked: [String] { lock.withLock { _asked } }
    var isDead: Bool { lock.withLock { _dead } }

    init(bytesPerSecond: Double = 8 * 1024, old: Bool = false, records: [HubLibraryRecord] = []) throws {
        self.bytesPerSecond = bytesPerSecond * Self.speed
        self.old = old
        self.records = try records.map { String(decoding: try JSONEncoder().encode($0), as: UTF8.self) }
    }

    func die() { lock.withLock { _dead = true } }
    func count(_ bytes: Int) { lock.withLock { _down += bytes } }

    func after(_ seconds: TimeInterval, _ body: @escaping @Sendable () -> Void) {
        queue.asyncAfter(deadline: .now() + max(0, seconds), execute: body)
    }

    func connect(to url: URL, pin: String?) -> (socket: any HubSocket, events: AsyncStream<HubSocketEvent>) {
        lock.withLock { _connections += 1 }
        let (stream, continuation) = AsyncStream.makeStream(of: HubSocketEvent.self)
        return (Socket(self, continuation), stream)
    }

    func coming(_ answer: String) -> String? {
        old || answer.utf8.count <= 64 * 1024 ? nil : #"{"type":"library.coming","data":{"bytes":\#(answer.utf8.count)}}"#
    }

    func answer(_ text: String) -> String? {
        guard let message = try? HubEnvelope.parse(text) else { return nil }
        let id = message.id ?? ""
        switch message.type {
        case HubMessageType.hello:
            let features = old ? #"["library"]"# : #"["library","pages"]"#
            return #"{"type":"welcome","re":"\#(id)","data":{"protocol":1,"deviceId":"me","hub":{"id":"h1","name":"Test Hub","version":"0.1.0"},"serverTime":1765396800000,"heartbeatSeconds":1,"presenceTimeoutSeconds":3,"features":\#(features),"snapshot":{"devices":[],"states":[]}}}"#
        case HubMessageType.ping:
            return #"{"type":"ok","re":"\#(id)","data":{"serverTime":1765396800000}}"#
        case HubMessageType.librarySync:
            guard let ask = message.data(as: Sync.self) else { return nil }
            lock.withLock { _asked.append("\(ask.since) \(ask.limit.map(String.init) ?? "-") \(ask.maxBytes.map(String.init) ?? "-")") }
            let most = old ? 768 * 1024 : ask.maxBytes ?? 768 * 1024
            var page: [String] = [], bytes = 0
            for record in records.dropFirst(ask.since).prefix(ask.limit ?? 500) {
                if !page.isEmpty, bytes + record.utf8.count > most { break }
                page.append(record)
                bytes += record.utf8.count
            }
            let revision = ask.since + page.count
            return #"{"type":"ok","re":"\#(id)","data":{"records":[\#(page.joined(separator: ","))],"revision":\#(revision),"more":\#(revision < records.count)}}"#
        case HubMessageType.libraryPut:
            guard let data = message.data(as: Put.self) else { return nil }
            lock.withLock { _put += data.records.map(\.id) }
            return #"{"type":"ok","re":"\#(id)","data":{"revision":1,"applied":\#(data.records.count)}}"#
        default:
            return nil
        }
    }
}

/// The app's side of it.
@MainActor
private enum SlowPhone {
    nonisolated static func record(_ id: String, _ bytes: Int) -> HubLibraryRecord {
        HubLibraryRecord(collection: "folder", id: id, updatedAt: 1, data: .object(["a": .string(String(repeating: "x", count: bytes))]))
    }

    /// Many small ones, some with covers, and the largest a hub takes.
    nonisolated static let library = (0..<300).map { record("small\($0)", 400) } + (0..<2).map { record("cover\($0)", 100_000) }
        + [record("largest", 512 * 1024 - 8)] + (0..<100).map { record("last\($0)", 400) }

    static func phone(_ hub: SlowHub) -> HubClient {
        var options = HubClient.Options()
        options.minReconnectDelay = 0.03
        options.maxReconnectDelay = 0.1
        options.connectTimeout = 5
        options.requestTimeout = 30 / SlowHub.speed
        options.paceSpeed = SlowHub.speed
        let credentials = HubCredentials(hubURL: URL(string: "http://192.168.1.5:7843")!, deviceId: "me", token: "slh1_secret",
                                         fingerprint: nil, hubId: "h1", hubName: "Test Hub")
        return HubClient(credentials: credentials, device: HubDeviceInfo(kind: "iphone", model: "iPhone17,1", appVersion: "1.1.0"),
                         transport: hub, options: options)
    }

    /// As the app does it: after every welcome from where it is. What came, in order.
    static func catchUp(_ client: HubClient, _ hub: SlowHub) async -> [String] {
        var since: Int64 = 0, got: [String] = []
        for _ in 0..<12 {
            guard await eventually(5, { client.connectionState == .connected }) else { break }
            do {
                while true {
                    let page = try await client.librarySync(since: since)
                    got += page.records.map(\.id)
                    since = page.revision
                    if page.more != true { return got }
                }
            } catch { _ = await eventually(5) { client.connectionState != .connected } }
        }
        return got
    }
}

/// A phone on 64 kbit/s.
@MainActor
@Suite(.serialized) struct SlowLineTests {
    private static let library = SlowPhone.library
    private static func record(_ id: String, _ bytes: Int) -> HubLibraryRecord { SlowPhone.record(id, bytes) }
    private func phone(_ hub: SlowHub) -> HubClient { SlowPhone.phone(hub) }
    private func catchUp(_ client: HubClient, _ hub: SlowHub) async -> [String] { await SlowPhone.catchUp(client, hub) }

    @Test func everythingComesOver64kbits() async throws {
        let hub = try SlowHub(records: Self.library)
        let client = phone(hub)
        client.start()
        let got = await catchUp(client, hub)
        #expect(got == Self.library.map(\.id), "\(hub.asked)")
        // The largest record takes longer than the usual patience, but the hub told of it.
        #expect(hub.connections == 1, "\(hub.asked)")
        client.stop()
    }

    @Test func aHubFromBeforeIsAskedForFewerRecords() async throws {
        // 500 of these take a minute: too much for the usual patience.
        let records = (0..<500).map { Self.record("r\($0)", 1000) }
        let hub = try SlowHub(old: true, records: records)
        let client = phone(hub)
        client.start()
        #expect(await catchUp(client, hub) == records.map(\.id), "\(hub.asked)")
        #expect(hub.connections <= 2, "\(hub.asked)")
        #expect(hub.asked.allSatisfy { $0.hasSuffix(" -") })
        #expect(hub.asked.last?.contains(" - -") == false)
        client.stop()
    }

    @Test func everythingGetsOutOver64kbits() async throws {
        let hub = try SlowHub()
        let client = phone(hub)
        client.start()
        var next = 0
        for _ in 0..<40 where next < Self.library.count {
            #expect(await eventually(5) { client.connectionState == .connected })
            let count = HubLibraryRecord.count(in: Self.library, from: next, limit: 400, bytes: client.putBytes)
            do {
                try await client.libraryPut(Array(Self.library[next..<(next + count)]))
                next += count
            } catch { _ = await eventually(5) { client.connectionState != .connected } }
        }
        #expect(next == Self.library.count)
        #expect(hub.put == Self.library.map(\.id))
        #expect(hub.connections == 1)
        client.stop()
    }

    @Test func aDeadLineIsStillNoticed() async throws {
        let hub = try SlowHub(records: Self.library)
        let client = phone(hub)
        client.start()
        #expect(await eventually { client.connectionState == .connected })
        hub.die()
        await #expect(throws: HubError.self) { try await client.librarySync(since: 0) }
        // The first ping, and two heartbeats without anything (3 s at this speed).
        #expect(await eventually(3) { hub.connections == 2 })
        client.stop()
    }

    @Test func aFastLineSoonGetsWholePages() async throws {
        let hub = try SlowHub(bytesPerSecond: 4 * 1024 * 1024, records: (0..<900).map { Self.record("r\($0)", 4000) })
        let client = phone(hub)
        client.start()
        _ = await catchUp(client, hub)
        #expect(hub.connections == 1)
        #expect(hub.asked.first == "0 - 196608")
        #expect(hub.asked.dropFirst().allSatisfy { $0.hasSuffix("- -") })
        #expect(client.putBytes == LinePace.fullPut / 4)
        client.stop()
    }
}

/// The largest record alone, over lines that carry even less.
@MainActor
@Suite struct ThinLineTests {
    private static let largest = [SlowPhone.record("largest", 512 * 1024 - 8)]

    /// 128 s for the record, and 171 s from a hub from before: longer than a client may wait that doesn't know how large it is.
    @Test(arguments: [false, true]) func theLargestRecordComesOver32kbitsAndLess(old: Bool) async throws {
        let hub = try SlowHub(bytesPerSecond: old ? 3 * 1024 : 4 * 1024, old: old, records: Self.largest)
        let client = SlowPhone.phone(hub)
        client.start()
        #expect(await eventually(5) { client.connectionState == .connected })
        // Right before a heartbeat, so that the ping goes out just after the request.
        try? await Task.sleep(nanoseconds: 900_000_000)
        #expect(await SlowPhone.catchUp(client, hub) == ["largest"], "\(hub.asked)")
        // From a hub that tells of it with the second try, from one before once a single record is asked for.
        #expect(hub.connections <= (old ? 3 : 2), "\(hub.asked)")
        client.stop()
    }

    @Test func itGoesOutOver32kbits() async throws {
        let hub = try SlowHub(bytesPerSecond: 4 * 1024)
        let client = SlowPhone.phone(hub)
        client.start()
        for _ in 0..<4 where hub.put.isEmpty {
            #expect(await eventually(5) { client.connectionState == .connected })
            do { try await client.libraryPut(Self.largest) } catch { _ = await eventually(5) { client.connectionState != .connected } }
        }
        #expect(hub.put.last == "largest")
        #expect(hub.connections <= 2)
        client.stop()
    }
}
