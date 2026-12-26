import Foundation
import Testing
@testable import SonglessHubKit

/// What one device measured in a song, for the others (collections `beats` and `silence`). Windows twin:
/// windows/tests/OpenMusic.Core.Tests/MeasurementsTests.cs; the cases are Tests/SonglessLogicTests/Fixtures/measurements.json.
@MainActor
struct MeasurementsTests {
    private struct Cases: Decodable {
        struct Beats: Decodable { var name: String; var json: HubJSON; var usable: Bool; var energy: [Double]? }
        struct Offsets: Decodable { var name: String; var pairs: [[Double]]; var offset: Double? }
        struct Earlier: Decodable { var name: String; var grid: GridRecord; var by: Double; var firstBeat: Double; var barPhase: Int; var beats: Int; var bands: String? }
        struct Silence: Decodable { var name: String; var json: HubJSON; var device: String; var used: [Double?]? }
        var beats: [Beats]
        var offsets: [Offsets]
        var earlier: [Earlier]
        var silence: [Silence]
    }

    private static func cases() throws -> Cases {
        let file = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent()
            .appendingPathComponent("SonglessLogicTests/Fixtures/measurements.json")
        return try JSONDecoder().decode(Cases.self, from: Data(contentsOf: file))
    }

    @Test func aRecordIsReadAsOnWindows() throws {
        for one in try Self.cases().beats {
            let record = try one.json.decode(BeatsRecord.self)
            #expect(record.isUsable == one.usable, "\(one.name)")
            if let energy = one.energy {
                for (expected, actual) in zip(energy, try #require(record.intro?.values).energy) { #expect(abs(expected - Double(actual)) < 0.0005) }
            }
            guard record.isUsable else { continue }
            func again(_ grid: GridRecord?) -> GridRecord? {
                grid?.values.map { GridRecord(bpm: $0.bpm, firstBeat: $0.firstBeat, barPhase: $0.barPhase, confidence: $0.confidence, energy: $0.energy, bands: $0.bands,
                                               chroma: $0.chroma, barSure: $0.barSure) }
            }
            let written = BeatsRecord(by: record.by, intro: again(record.intro), tail: again(record.tail), lead: record.lead ?? 0, length: record.length,
                                      analyzer: record.analyzer, introNow: again(record.introNow), tailNow: again(record.tailNow))
            #expect(try HubJSON.from(written) == one.json, "\(one.name)")
        }
    }

    @Test func theAppsFindOutHowFarApartTheyAre() throws {
        func song(_ pair: [Double], _ at: Int, _ by: String) -> BeatsRecord {
            BeatsRecord(by: by, intro: GridRecord(bpm: pair[at + 2], firstBeat: pair[at], barPhase: 0, confidence: pair[4], energy: []), tail: nil, lead: 0, length: nil,
                        analyzer: pair.count > 5 && pair[at + 5] > 0 ? Int(pair[at + 5]) : nil)
        }
        for one in try Self.cases().offsets {
            let offsets = BeatOffsets.between(one.pairs.map { (song($0, 0, Measured.windows), song($0, 1, Measured.iPhone)) })
            #expect(offsets.tail == nil)
            if let expected = one.offset { #expect(abs(try #require(offsets.intro) - expected) < 0.0002, "\(one.name)") } else { #expect(offsets.intro == nil, "\(one.name)") }
        }
    }

    @Test func timesMoveTogether() throws {
        for one in try Self.cases().earlier {
            let grid = try #require(one.grid.earlier(by: one.by).values)
            #expect(abs(grid.firstBeat - one.firstBeat) < 0.0005)
            #expect(grid.barPhase == one.barPhase)
            #expect(grid.energy.count == one.beats)
            if let bands = one.bands { #expect(grid.bands?.base64EncodedString() == bands) }
        }
    }

    @Test func silenceOfTheOtherAppNeverCutsCloser() throws {
        for one in try Self.cases().silence {
            let info = try one.json.decode(SilenceRecord.self).usable(on: one.device)
            guard let used = one.used else {
                #expect(info == nil, "\(one.name)")
                continue
            }
            for (a, b) in zip(used, [try #require(info).leading, info?.trailing, info?.soundEnd]) {
                #expect((a == nil) == (b == nil) && abs((a ?? 0) - (b ?? 0)) < 0.0001, "\(one.name)")
            }
        }
    }

    private static let now: Int64 = 1_773_518_400_000

    private final class Own: @unchecked Sendable { var beats: [String: BeatsRecord] = [:] }

    @MainActor
    private final class Device {
        let own = Own()
        let store: SharedRecordStore
        let sharing: MeasurementSharing
        let kind: String
        var isPrivate = false

        init(_ kind: String) {
            self.kind = kind
            store = SharedRecordStore(directory: nil, now: { MeasurementsTests.now })
            let own = own
            sharing = MeasurementSharing(store, device: kind) { own.beats[$0] }
            store.isPrivate = { [weak self] in self?.isPrivate == true }
            _ = store.adopt(hub: "hub", seen: 0)
        }

        func measure(_ id: String, _ first: Double, analyzer: Int? = nil) {
            let record = BeatsRecord(by: kind, intro: GridRecord(bpm: 120, firstBeat: first, barPhase: 0, confidence: 0.8, energy: [0.1, 0.2]), tail: nil, lead: 0.3, length: 200,
                                     analyzer: analyzer)
            own.beats[id] = record
            sharing.share(id, beats: record, silence: nil)
        }
    }

    @Test func aSongIsMeasuredOnceForAllDevices() throws {
        let (phone, tablet, pc) = (Device(Measured.iPhone), Device(Measured.iPhone), Device(Measured.windows))
        for i in 0..<5 { pc.measure("youtubeMusic:s\(i)", 0.5 + Double(i) * 0.01) }
        #expect(pc.store[.beats].all.count == 5)
        // They don't go with the rest, which is sent at once and everywhere.
        #expect(pc.store.pending(hubNow: Self.now).isEmpty)
        #expect(pc.store.hasBulk)
        // Nor does anything wait for them.
        #expect(!pc.store.hasUnsent)
        let records = pc.store.pending(hubNow: Self.now, limit: .max, bulk: true)
        #expect(records.count == 5)
        phone.store.apply(records)
        pc.store.sent(records)
        #expect(!pc.store.hasBulk)

        // The other app: the tempo can be shown, the beat isn't mixed on until three songs say how far apart the apps are.
        #expect(phone.sharing.shownBeats(of: "youtubeMusic:s0")?.intro?.bpm == 120)
        #expect(phone.sharing.beats(of: "youtubeMusic:s4") == nil)
        for i in 0..<3 { phone.measure("youtubeMusic:s\(i)", 0.454 + Double(i) * 0.01) }
        let found = try #require(phone.sharing.beats(of: "youtubeMusic:s4"))
        #expect(abs(try #require(found.intro?.firstBeat) - 0.494) < 0.0005)
        #expect(abs(try #require(found.lead) - 0.254) < 0.0005)
        // What is there isn't replaced, and nothing goes back.
        #expect(phone.store[.beats]["youtubeMusic:s0"]?.by == Measured.windows)
        #expect(!phone.store.hasBulk)
        #expect(phone.sharing.beats(of: "soundcloud:s4") == nil)

        // The same app: as it is.
        phone.measure("youtubeMusic:new", 0.7)
        tablet.store.apply(phone.store.pending(hubNow: Self.now, limit: .max, bulk: true))
        #expect(tablet.sharing.beats(of: "youtubeMusic:new")?.intro?.firstBeat == 0.7)
    }

    /// A beat found by a newer analyzer takes the place of an older one's, never the other way round, and until then the
    /// older one is used.
    @Test func aNewerAnalyzersBeatTakesTheOldOnesPlace() {
        let (old, phone) = (Device(Measured.iPhone), Device(Measured.iPhone)), id = "youtubeMusic:a"
        func send(_ from: Device, _ to: Device) {
            let records = from.store.pending(hubNow: Self.now, limit: .max, bulk: true)
            to.store.apply(records)
            from.store.sent(records)
        }
        old.measure(id, 0.5)
        send(old, phone)
        #expect(phone.sharing.beats(of: id)?.intro?.firstBeat == 0.5)
        phone.measure(id, 0.75, analyzer: 3)
        #expect(phone.sharing.beats(of: id)?.analyzer == 3)
        #expect(phone.store.hasBulk)
        send(phone, old)
        #expect(old.sharing.beats(of: id)?.intro?.firstBeat == 0.75)
        old.measure(id, 0.5)
        #expect(old.store[.beats][id]?.intro?.firstBeat == 0.75)
    }

    /// Where a beat is found now goes along with where it was first found, which is what an app from before reads, and both come
    /// into this app's time.
    @Test func aBeatFoundElsewhereSaysWhereItWas() throws {
        func grid(_ first: Double) -> GridRecord { GridRecord(bpm: 120, firstBeat: first, barPhase: 0, confidence: 0.8, energy: [0.1, 0.2, 0.3]) }
        let record = BeatsRecord(by: Measured.windows, intro: grid(0.75), tail: nil, lead: 0.3, length: 200, analyzer: 3, introNow: grid(0.5))
        let here = try #require(record.inTime(of: BeatOffsets(intro: 0.046)))
        #expect(abs(try #require(here.intro?.firstBeat) - 0.704) < 0.0005)
        #expect(abs(try #require(here.introNow?.firstBeat) - 0.454) < 0.0005)
        #expect(record.inTime(of: BeatOffsets()) == nil)
        // An app from before reads what it would have measured itself: transitions moved by beats stay where they are there.
        struct Before: Decodable { var v: Int, intro: GridRecord? }
        let before = try JSONDecoder().decode(Before.self, from: JSONEncoder().encode(record))
        #expect(before.v == 2 && before.intro?.firstBeat == 0.75)
        // The apps are compared by the beat both looked for alike.
        let pairs = [0.0, 0.01, 0.02].map { by in
            (other: BeatsRecord(by: Measured.windows, intro: grid(0.75 + by), tail: nil, lead: 0, length: 200, analyzer: 3, introNow: grid(0.5 + by)),
             own: BeatsRecord(by: Measured.iPhone, intro: grid(0.704 + by), tail: nil, lead: 0, length: 200, analyzer: 3))
        }
        #expect(abs(try #require(BeatOffsets.between(pairs).intro) - 0.046) < 0.0005)
    }

    @Test func nothingIsSharedFromAPrivateSession() {
        let phone = Device(Measured.iPhone)
        phone.isPrivate = true
        phone.measure("youtubeMusic:a", 0.5)
        phone.sharing.share("youtubeMusic:a", beats: nil, silence: SilenceRecord(by: Measured.iPhone, leading: 1, trailing: 2, soundEnd: nil, length: nil))
        #expect(phone.store[.beats].all.isEmpty && phone.store[.silence].all.isEmpty)
        // Played again later, openly: now it is.
        phone.isPrivate = false
        phone.sharing.share("youtubeMusic:a", beats: phone.own.beats["youtubeMusic:a"], silence: nil)
        #expect(phone.store[.beats].all.count == 1)
    }

    @Test func aWholeFilesSilenceReplacesAStreamsPieces() {
        let phone = Device(Measured.iPhone)
        func share(_ leading: Double, whole: Bool = false) {
            phone.sharing.share("youtubeMusic:a", beats: nil, silence: SilenceRecord(by: Measured.iPhone, leading: leading, trailing: 2, soundEnd: whole ? 180 : nil, length: whole ? 182 : nil))
        }
        share(1)
        share(1.1)
        #expect(phone.sharing.silence(of: "youtubeMusic:a")?.leading == 1)
        share(1.1, whole: true)
        share(1)
        #expect(phone.sharing.silence(of: "youtubeMusic:a")?.leading == 1.1)
    }

    @Test func measurementsGoAFewAtATime() async throws {
        let phone = Device(Measured.iPhone)
        for i in 0..<150 { phone.measure("youtubeMusic:\(i)", 0.5) }
        @MainActor final class Sizes { var all: [Int] = [] }
        let sizes = Sizes()
        let put: @MainActor ([HubLibraryRecord]) async throws -> [HubLibraryRecord] = { records in
            sizes.all.append(records.count)
            return records
        }
        #expect(try await phone.store.send(hubNow: { Self.now }, put: put) == 0)
        #expect(try await phone.store.sendBulk(hubNow: { Self.now }, put: put))
        #expect(try await !phone.store.sendBulk(hubNow: { Self.now }, put: put))
        #expect(sizes.all == [SharedRecordStore.bulkPerPut, 50])
    }
}
