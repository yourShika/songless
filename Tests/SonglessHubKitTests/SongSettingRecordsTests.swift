import Foundation
import Testing
@testable import SonglessHubKit

/// A song's start and end, tempo and Canvas, and the equalizer, on every device (collections `trim`, `speed`, `canvas`,
/// `setting`). C# twin: SongSettingRecordsTests.cs; the JSON cases are Tests/SonglessLogicTests/Fixtures/
/// setting-records.json for both.
@MainActor
@Suite struct SongSettingRecordsTests {
    private static let song = "youtubeMusic:a"

    @MainActor final class Device {
        var now: Int64 = 1_773_518_400_000
        private(set) var store: SharedRecordStore!

        init() {
            store = SharedRecordStore(directory: nil, now: { [weak self] in self?.now ?? 0 })
            store.adopt(hub: "hub", seen: 0)
        }

        /// Both get what the other has and they haven't.
        func meet(_ other: Device) {
            let mine = store.pending(hubNow: now, limit: .max), theirs = other.store.pending(hubNow: now, limit: .max)
            other.store.apply(mine)
            store.apply(theirs)
            store.sent(mine)
            other.store.sent(theirs)
        }
    }

    @Test func theJSONIsTheSameOnWindows() throws {
        let url = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent()
            .appendingPathComponent("SonglessLogicTests/Fixtures/setting-records.json")
        guard case .object(let cases) = try JSONDecoder().decode(HubJSON.self, from: Data(contentsOf: url)) else { Issue.record("no cases"); return }
        func check<Value>(_ spec: SharedSpec<Value>) throws {
            guard case .array(let list)? = cases[spec.name] else { Issue.record("no cases for \(spec.name)"); return }
            for one in list {
                guard case .object(let fields) = one, let json = fields["json"] else { continue }
                let written = (try? json.decode(Value.self)).flatMap { try? HubJSON.from($0) }
                #expect((written ?? .null) == (fields["written"] ?? json), "\(spec.name): \(json)")
            }
        }
        try check(SharedSpec<TrimRecord>.trim)
        try check(SharedSpec<SpeedRecord>.speed)
        try check(SharedSpec<HubJSON>.canvas)
        try check(SharedSpec<EqualizerRecord>.setting)
    }

    /// The player's records as the app has them, with the rules of `SongRecords` (SonglessLogic).
    @MainActor final class Tempos {
        typealias Dated = SharedCollection<SpeedRecord>.Dated
        var records: [String: Dated] = [:]
        var sharing: SongRecordSharing<SpeedRecord>!

        func start(_ device: Device) -> Tempos {
            sharing = SongRecordSharing(device.store[.speed], here: records) { [weak self] in self?.records.merge($0) { _, new in new } }
            return self
        }

        func set(_ rate: Double?, _ device: Device, song: String = SongSettingRecordsTests.song) {
            records[song] = Dated(rate.map { SpeedRecord(rate: $0, keepPitch: false) }, at: max(device.now, (records[song]?.at ?? 0) + 1))
            sharing.push(records)
        }

        func rate(_ song: String = SongSettingRecordsTests.song) -> Double? { records[song]?.value?.rate }
    }

    @Test func aSongsTempoIsTheSameOnEveryDevice() {
        let a = Device(), b = Device()
        let one = Tempos(), two = Tempos()
        // Set before anything was shared, at different times: the later one counts, whichever device is first on the hub.
        one.records = [Self.song: .init(SpeedRecord(rate: 1.25, keepPitch: true), at: a.now - 5000),
                       "youtubeMusic:only": .init(SpeedRecord(rate: 0.8, keepPitch: true), at: a.now - 5000)]
        two.records = [Self.song: .init(SpeedRecord(rate: 1.5, keepPitch: true), at: a.now - 9000)]
        _ = one.start(a)
        _ = two.start(b)
        a.meet(b)
        #expect(two.rate() == 1.25 && one.rate() == 1.25 && two.rate("youtubeMusic:only") == 0.8)

        a.now += 1000; b.now = a.now
        two.set(2, b)
        a.meet(b)
        #expect(one.rate() == 2 && one.records[Self.song]?.value?.keepPitch == false)

        a.now += 1000; b.now = a.now
        one.set(nil, a)
        a.meet(b)
        #expect(two.rate() == nil)
        // The next change of another song doesn't bring it back.
        two.set(1.1, b, song: "youtubeMusic:b")
        a.meet(b)
        #expect(one.rate() == nil && one.rate("youtubeMusic:b") == 1.1)
    }

    /// A clock that was ahead: the hub's clock sets the time right, and what another device changed after that isn't lost.
    @Test func aClockThatIsAheadDoesntKeepOtherChangesOut() {
        let a = Device(), b = Device()
        let one = Tempos().start(a), two = Tempos().start(b)
        let real = b.now
        a.now = real + 3_600_000
        one.set(1.25, a)
        let sent = a.store.pending(hubNow: real, limit: 100)
        b.store.apply(sent)
        a.store.sent(sent)
        #expect(two.rate() == 1.25)
        b.now = real + 600_000
        two.set(1.75, b)
        a.store.apply(b.store.pending(hubNow: b.now, limit: 100))
        #expect(one.rate() == 1.75)
        one.sharing.push(one.records)
        #expect(one.rate() == 1.75)
    }

    /// The chosen Canvases as the app has them.
    @MainActor final class Canvases {
        var choices: [String: HubJSON] = [:]
        var sharing: CanvasSharing!

        func start(_ device: Device) {
            sharing = CanvasSharing(device.store[.canvas], here: { self.choices }, take: { changes in
                for (song, choice) in changes { self.choices[song] = choice }
                self.sharing?.restored()
            }, isReadable: { choice in
                guard case .object(let fields) = choice else { return false }
                return fields["off"] != nil || fields["video"] != nil
            })
        }

        func set(_ song: String, _ video: String?) {
            choices[song] = video.map(Self.video)
            sharing.changed(song, to: choices[song])
        }

        nonisolated static func video(_ id: String) -> HubJSON { .object(["video": .object(["id": .string(id), "start": .number(1)])]) }
    }

    @Test func aChosenCanvasIsTheSameOnEveryDevice() {
        let a = Device(), b = Device()
        let one = Canvases(), two = Canvases()
        one.choices[Self.song] = Canvases.video("old")
        two.start(b)
        two.set(Self.song, "new")
        // Nobody knows when "old" was chosen: the choice with a time counts.
        one.start(a)
        a.meet(b)
        #expect(one.choices[Self.song] == Canvases.video("new") && two.choices[Self.song] == Canvases.video("new"))

        a.now += 1000; b.now = a.now
        one.set(Self.song, nil)
        one.set("youtubeMusic:b", "b")
        a.meet(b)
        #expect(two.choices[Self.song] == nil && two.choices["youtubeMusic:b"] == Canvases.video("b"))

        // A kind of choice this version doesn't know stays as it is for the devices that do.
        a.now += 1000; b.now = a.now
        b.store[.canvas].set(.object(["picture": .number(1)]), for: "youtubeMusic:c")
        a.meet(b)
        #expect(one.choices["youtubeMusic:c"] == nil)
        one.set("youtubeMusic:b", "other")
        a.meet(b)
        #expect(b.store[.canvas]["youtubeMusic:c"] != nil && two.choices["youtubeMusic:b"] == Canvases.video("other"))
    }

    /// A choice that is gone here without the listener (its file was lost) goes nowhere else.
    @Test func aLostCanvasFileTakesNothingFromTheOtherDevices() {
        let a = Device(), b = Device()
        let one = Canvases(), two = Canvases()
        one.start(a)
        two.start(b)
        one.set(Self.song, "a")
        one.set("youtubeMusic:b", "b")
        a.meet(b)

        a.now += 1000; b.now = a.now
        one.choices = [:]
        one.set("youtubeMusic:c", "c")
        a.meet(b)
        #expect(two.choices == [Self.song: Canvases.video("a"), "youtubeMusic:b": Canvases.video("b"), "youtubeMusic:c": Canvases.video("c")])

        // Nor does a restored backup remove any; it adds its own.
        a.now += 1000; b.now = a.now
        one.choices = ["youtubeMusic:d": Canvases.video("d")]
        one.sharing.restored()
        a.meet(b)
        #expect(two.choices.count == 4 && two.choices["youtubeMusic:d"] == Canvases.video("d"))

        // The next start has them all again.
        one.start(a)
        #expect(one.choices == two.choices)
    }

    @MainActor final class Equalizers {
        var here = EqualizerRecord(on: false, preset: "flat", gains: Array(repeating: 0, count: 10))
        var isOn = false
        var sharing: EqualizerSharing!

        func start(_ device: Device) -> Equalizers {
            sharing = EqualizerSharing(device.store[.setting], isOn: { self.isOn }, here: { self.here }, take: {
                self.here = $0
                self.sharing?.changed()
            })
            return self
        }

        func pick(_ preset: String, _ gain: Double) {
            here = EqualizerRecord(on: true, preset: preset, gains: Array(repeating: gain, count: 10))
            sharing.changed()
        }
    }

    @Test func theEqualizerIsSharedOnlyWhereItIsWanted() {
        let a = Device(), b = Device()
        let one = Equalizers().start(a), two = Equalizers().start(b)
        one.pick("rock", 3)
        a.meet(b)
        #expect(b.store[.setting].isEmpty)

        // The first device with the switch on gives its equalizer; the second takes it.
        one.isOn = true
        one.sharing.turnedOn()
        a.meet(b)
        #expect(two.here.preset == "flat")
        two.here.preset = "jazz"
        b.now += 1000
        two.isOn = true
        two.sharing.turnedOn()
        #expect(two.here.preset == "rock" && two.here.on == true)
        a.meet(b)
        #expect(one.here.preset == "rock")

        // Off again: what changes here stays here.
        a.now += 1000; b.now = a.now
        one.isOn = false
        one.pick("pop", 1)
        two.pick("classical", 2)
        a.meet(b)
        #expect(one.here.preset == "pop" && two.here.preset == "classical")
        #expect(a.store.backup() == nil)
    }
}
