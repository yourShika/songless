import Foundation
import Testing
@testable import SonglessLogic

/// What is measured in the middle of a song for a place someone chose (`FlowStretches`), and the whole song's waveform.
/// Windows: FlowStretchesTests.cs.
struct FlowStretchesTests {
    private static let rate = 11025.0
    private static let link = URL(string: "https://example.invalid/audio")!

    /// Clicks at 120 BPM over a hum, every fourth one lower, the first at 0.25 s.
    private static func clicks(from: Double, to: Double, length: Double = 300) -> [Float] {
        let count = max(0, Int(((min(to, length) - from) * rate).rounded()))
        return (0..<count).map { i in
            let t = from + Double(i) / rate
            let beat = Int(((t - 0.25) / 0.5).rounded(.down)), since = t - 0.25 - Double(beat) * 0.5
            let low = beat % 4 == 0
            let click = beat >= 0 && since < 0.06 ? (low ? 0.8 : 0.5) * exp(-since * 60) * sin(2 * .pi * (low ? 70 : 110) * since) : 0
            return Float(0.02 * sin(2 * .pi * 220 * t) + click)
        }
    }

    private static func grid(_ first: Double, _ beats: Int) -> BeatGrid {
        BeatGrid(bpm: 120, firstBeat: first, barPhase: 0, confidence: 1, energy: [Float](repeating: 0.3, count: beats))
    }

    private static let measured = FlowInfo(intro: grid(0.25, 80), tail: grid(240.25, 110), lead: 0, length: 300)

    private static func piece(_ start: Double, _ loud: Float, bin: Double = 0.02) -> FlowWaveform {
        let bins = [Float](repeating: loud, count: Int((10 / bin).rounded()))
        return FlowWaveform(start: start, bin: bin, full: bins, low: bins, mid: bins, high: bins)
    }

    /// Counts what was read, and may answer something else.
    private actor Reader {
        var read: [Double] = []
        var background = false
        var length = 300.0
        private var answer: (@Sendable () async throws -> FlowStretches.Piece?)?

        func instead(_ answer: (@Sendable () async throws -> FlowStretches.Piece?)?) { self.answer = answer }
        func shorter(_ length: Double) { self.length = length }

        func measure(_ start: Double) async throws -> FlowStretches.Piece? {
            read.append(start)
            background = YouTubeBotCheck.background
            if let answer { return try await answer() }
            let grid = BeatAnalyzer.analyze(FlowStretchesTests.clicks(from: start, to: start + TransitionPlaces.stretch, length: length),
                                            sampleRate: FlowStretchesTests.rate, startTime: start)
            return FlowStretches.Piece(grid: grid, wave: FlowWaveform(start: start, bin: 0.02, full: [Float](repeating: 0.5, count: 3000), low: [], mid: [], high: []))
        }
    }

    private func measure(_ store: FlowStretches, _ reader: Reader, _ start: Double, link: URL = link, expiresAt: Date? = nil) async -> BeatGrid? {
        await store.stretch("a", link: link, expiresAt: expiresAt, start: start) { try await reader.measure(start) }
    }

    private func at(_ store: FlowStretches, _ place: Double?, leaving: Bool = true, link: URL? = nil) -> FlowPlace {
        store.at(Self.measured, audioID: "a", place: place, leaving: leaving, length: 300, link: link)
    }

    @Test func thePieceAroundAPlace() async throws {
        let reader = Reader(), store = FlowStretches(file: nil)
        // What is known at the start and the end needs nothing.
        #expect(at(store, 260).info.place == Self.measured.tail && at(store, 260).stretch == nil && at(store, 260).isReady)
        #expect(at(store, 12, leaving: false).info.place == Self.measured.intro)
        #expect(at(store, nil) == FlowPlace(info: Self.measured, stretch: nil, isReady: true))
        #expect(at(store, 130) == FlowPlace(info: Self.measured, stretch: 120, isReady: false))
        #expect(await reader.read.isEmpty)
        let grid = try #require(await measure(store, reader, 120))
        #expect(await reader.read == [120])
        #expect(await reader.background)
        #expect(abs(grid.bpm - 120) < 0.1)
        // The clicks where they are in the song.
        let off = (grid.firstBeat - 0.25).truncatingRemainder(dividingBy: 0.5)
        #expect(min(off, 0.5 - off) < 0.02)
        let after = at(store, 131.5, leaving: false)
        #expect(after.info.place == grid && after.isReady)
        // A place beside it, and another asking for it: nothing is read again.
        #expect(await measure(store, reader, 120) == grid)
        #expect(await reader.read.count == 1)
        // Its waveform is there for the overview.
        #expect(store.wave(of: "a").covers(120, 180) && !store.wave(of: "a").covers(119, 180))
    }

    @Test func twoWhoAskShareOneAndTheLastOneToLeaveStopsIt() async throws {
        let reader = Reader(), store = FlowStretches(file: nil)
        // Goes on until it is stopped.
        await reader.instead {
            try await Task.sleep(for: .seconds(60))
            return nil
        }
        let first = Task { await measure(store, reader, 60) }, second = Task { await measure(store, reader, 60) }
        while await reader.read.isEmpty { try await Task.sleep(for: .milliseconds(2)) }
        try await Task.sleep(for: .milliseconds(30))
        first.cancel()
        try await Task.sleep(for: .milliseconds(30))
        #expect(store.isMeasuring("a", start: 60))
        second.cancel()
        #expect(await first.value == nil)
        #expect(await second.value == nil)
        #expect(!store.isMeasuring("a", start: 60))
        #expect(await reader.read.count == 1)
        // Nobody waited: that is no failure, and it can be asked for again at once.
        #expect(!at(store, 75).isReady)
        await reader.instead(nil)
        #expect(await measure(store, reader, 60) != nil)
    }

    @Test func whatCantBeHadGoesByTime() async {
        struct Refused: LocalizedError { var errorDescription: String? { "HTTP 403" } }
        for refuse in [false, true] {
            let reader = Reader(), store = FlowStretches(file: nil)
            await reader.instead { if refuse { throw Refused() } else { return nil } }
            #expect(await measure(store, reader, 60) == nil)
            let place = at(store, 75, link: Self.link)
            #expect(place.isReady && place.info.place == nil)
            #expect(await measure(store, reader, 60) == nil)
            #expect(await reader.read.count == 1)
            // Another link is another try.
            let other = URL(string: "https://example.invalid/again")!
            #expect(!at(store, 75, link: other).isReady)
            await reader.instead(nil)
            #expect(await measure(store, reader, 60, link: other) != nil)
        }
        // A link that is about to run out isn't begun with, nor looked up again.
        let reader = Reader(), late = FlowStretches(file: nil)
        #expect(await measure(late, reader, 60, expiresAt: Date().addingTimeInterval(30)) == nil)
        #expect(await reader.read.isEmpty)
        #expect(at(late, 75).isReady)
        // Too little sound for a beat is an answer too.
        let brief = FlowStretches(file: nil)
        await reader.shorter(65)
        #expect(await measure(brief, reader, 60) == nil)
        #expect(at(brief, 75).isReady && at(brief, 75).info.place == nil)
    }

    @Test func theBotChecksPauseIsNotThePlacesFailure() async {
        struct Bot: LocalizedError { var errorDescription: String? { "Sign in to confirm you're not a bot" } }
        final class Pause: @unchecked Sendable { var isOn = true }
        let pause = Pause(), reader = Reader(), store = FlowStretches(file: nil, isPaused: { pause.isOn })
        await reader.instead { throw Bot() }
        #expect(await measure(store, reader, 60) == nil)
        #expect(at(store, 75, link: Self.link).isReady)
        await reader.instead(nil)
        #expect(await measure(store, reader, 60) == nil)
        #expect(await reader.read.count == 1)
        pause.isOn = false
        #expect(!at(store, 75, link: Self.link).isReady)
        #expect(await measure(store, reader, 60) != nil)
    }

    @Test func theyAreKeptInAFileOfTheirOwn() async throws {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("stretches-\(UUID().uuidString)")
        defer { try? FileManager.default.removeItem(at: folder) }
        let file = folder.appendingPathComponent("flow-places.json")
        func open() -> FlowStretches { FlowStretches(file: file, saveDelay: .milliseconds(10)) }
        func saved(_ count: Int, _ audio: String = "a") async throws {
            for _ in 0..<500 {
                if let data = try? Data(contentsOf: file), let json = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
                   let places = json["places"] as? [[String: Any]], places.count == count, places.contains(where: { $0["audio"] as? String == audio }) { return }
                try await Task.sleep(for: .milliseconds(20))
            }
            Issue.record("not saved")
        }
        let reader = Reader(), store = open()
        let grid = await measure(store, reader, 60)
        _ = await measure(store, reader, 75)
        try await saved(2)
        #expect(at(open(), 75).info.place == grid)
        // Another analyzer's, and a damaged file: measured again. A damaged piece costs only itself.
        var json = try #require(try JSONSerialization.jsonObject(with: Data(contentsOf: file)) as? [String: Any])
        json["version"] = 1
        try JSONSerialization.data(withJSONObject: json).write(to: file)
        #expect(!at(open(), 75).isReady)
        json["version"] = 2
        var places = try #require(json["places"] as? [[String: Any]])
        var damaged = try #require(places[0]["grid"] as? [String: Any])
        damaged["bpm"] = 0
        places[0]["grid"] = damaged
        json["places"] = places
        try JSONSerialization.data(withJSONObject: json).write(to: file)
        #expect(!at(open(), 75).isReady && at(open(), 86).isReady)
        try Data(#"{"version":2,"places":[null,{"audio":null},{"audio":"a","start":60,"grid":{"bpm":120,"energy":null}}]}"#.utf8).write(to: file)
        #expect(!at(open(), 75).isReady)
        try Data(#"{"version":2,"#.utf8).write(to: file)
        #expect(!at(open(), 75).isReady)
        // The ones used longest ago go; asking for one is using it.
        let all = (0..<FlowStretches.most).map { #"{"audio":"s\#($0)","start":60}"# }.joined(separator: ",")
        try Data(#"{"version":2,"places":[\#(all)]}"#.utf8).write(to: file)
        let full = open()
        func isKnown(_ audio: String) -> Bool { full.at(Self.measured, audioID: audio, place: 75, leaving: true, length: 300).isReady }
        #expect(isKnown("s0"))
        _ = await measure(full, reader, 60)
        #expect(isKnown("s0") && !isKnown("s1") && isKnown("s2"))
        try await saved(FlowStretches.most)
    }

    /// One an older analyzer measured counts until the new one is there, and is asked for again like one that is missing: put on
    /// the beat of an old piece, a song could come half a beat beside the other one.
    @Test func anOlderAnalyzersPieceIsMeasuredAgain() async throws {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("stretches-\(UUID().uuidString)")
        defer { try? FileManager.default.removeItem(at: folder) }
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        let file = folder.appendingPathComponent("flow-places.json")
        func grid(_ confidence: Double) -> String { #"{"bpm":120,"firstBeat":60.5,"barPhase":0,"confidence":\#(confidence),"energy":[0.1]}"# }
        try Data(#"{"version":2,"places":[{"audio":"a","start":60,"grid":\#(grid(0.9))},{"audio":"a","start":120,"grid":\#(grid(0.1))},{"audio":"a","start":180}]}"#.utf8).write(to: file)
        struct Refused: Error {}
        let gone = Reader(), refused = FlowStretches(file: file, saveDelay: .seconds(60)), reader = Reader(), store = FlowStretches(file: file, saveDelay: .seconds(60))
        await gone.instead { throw Refused() }
        let old = at(store, 75)
        #expect(old.isReady && old.isOld && !old.isSettled && old.stretch == 60 && old.info.place?.firstBeat == 60.5)
        // Nothing to gain where there was no clear beat.
        #expect(at(store, 135).isSettled && at(store, 195).isSettled)
        _ = await measure(store, reader, 120)
        #expect(await reader.read.isEmpty)

        // It can't be had: the old one stays, and nobody asks on and on.
        #expect(await measure(refused, gone, 60)?.firstBeat == 60.5)
        #expect(at(refused, 75, link: Self.link).isSettled && at(refused, 75, link: Self.link).info.place?.firstBeat == 60.5)
        _ = await measure(refused, gone, 60)
        #expect(await gone.read.count == 1)

        let now = await measure(store, reader, 60)
        #expect(now != nil && now?.firstBeat != 60.5 && at(store, 75).isSettled)
        _ = await measure(store, reader, 60)
        #expect(await reader.read.count == 1)
    }

    @Test func piecesAreDrawnAgainstTheLoudestOfTheSong() throws {
        let wave = SongWaveform.empty.with(Self.piece(0, 0.2)).with(Self.piece(40, 0.8))
        #expect(wave.loudest == 0.8)
        #expect(wave.peak(\.full, from: 2, to: 4) == 0.25 && wave.peak(\.low, from: 41, to: 42) == 1)
        #expect(wave.peak(\.full, from: 20, to: 30) == nil)
        #expect(wave.covers(1, 9) && !wave.covers(1, 41))
        // The same again changes nothing; a coarse one goes when a fine one covers it.
        #expect(wave.with(Self.piece(0, 0.2)).pieces.count == 2 && wave.with(Self.piece(0, 0.2, bin: 0.2)).pieces.count == 2)
        #expect(SongWaveform.empty.with(Self.piece(0, 0.2, bin: 0.2)).with(Self.piece(0, 0.2)).pieces.count == 1)
        #expect(SongWaveform.bin(of: 600) == 0.02 && SongWaveform.bin(of: 3600) == 0.2)
        // Where a fine piece lies in a coarse one, it alone is drawn.
        let both = SongWaveform.empty.with(Self.piece(0, 0.8, bin: 0.2)).with(FlowWaveform(start: 2, bin: 0.02, full: [Float](repeating: 0.4, count: 300), low: [], mid: [], high: []))
        #expect(both.peak(\.full, from: 4, to: 4.1) == 0.5 && both.peak(\.full, from: 1.5, to: 4) == 1)
        #expect(SongWaveform.empty.loudest == 0 && SongWaveform.empty.with(nil).pieces.isEmpty)
        let store = FlowStretches(file: nil)
        for i in 0..<13 { store.add([Self.piece(0, 1)], of: "s\(i)") }
        #expect(store.wave(of: "s0").pieces.isEmpty && store.wave(of: "s12").pieces.count == 1)
    }

    @Test func theWholeSongsWaveformPieceByPiece() {
        func minute(_ start: Double, _ length: Double) -> FlowWaveform {
            let bin = SongWaveform.bin(of: length, at: start), bins = [Float](repeating: 1, count: Int((min(60, length - start) / bin).rounded(.down)))
            return FlowWaveform(start: start, bin: bin, full: bins, low: bins, mid: bins, high: bins)
        }
        func read(_ length: Double, near place: Double, from known: SongWaveform = .empty) -> [Double] {
            var wave = known, read: [Double] = []
            while let start = wave.next(near: place, length: length), read.count < 100 {
                read.append(start)
                wave = wave.with(minute(start, length))
            }
            #expect(wave.covers(0, length - 0.5))
            return read
        }
        // The one around the place first, then the ones beside it.
        #expect(read(200, near: 100) == [60, 120, 0, 180])
        #expect(read(0.4, near: 0) == [] && read(20, near: 5) == [0])
        // What was measured around a place isn't read again where it covers a piece.
        #expect(read(200, near: 0, from: SongWaveform.empty.with(minute(60, 200))) == [0, 120, 180])
        // An hour: each minute once; fine at its two ends, where songs meet.
        #expect(read(3600, near: 1800).count == 60)
        #expect([0, 60, 1800, 3420, 3480, 3540].map { SongWaveform.bin(of: 3600, at: $0) } == [0.02, 0.2, 0.2, 0.2, 0.02, 0.02])
    }

    /// The first sample of a piece is the one asked for, however the decoder hands it over.
    @Test func aPieceBeginsOnTheSample() {
        let all = (0..<2000).map { Float($0) }
        for size in [1, 7, 300, 2000] {
            for begins in [0, 40, 99] {
                var piece = SoundPiece(from: 1, to: 5, rate: 100)
                for at in stride(from: begins, to: 2000, by: size) where !piece.isFull { piece.add(all[at..<min(2000, at + size)], at: Double(at) / 100) }
                #expect(piece.samples == Array(all[100..<500]), "\(size) \(begins)")
            }
        }
        // Begun late: silence until then. The song ends before the piece does: what there is.
        var late = SoundPiece(from: 1, to: 2, rate: 100)
        late.add([5, 5], at: 1.03)
        #expect(late.samples == [0, 0, 0, 5, 5] && !late.isFull)
    }

    @Test func theSegmentsOfAPiece() {
        let durations = [Double](repeating: 10, count: 6) + [4]
        func covering(_ from: Double, _ to: Double) -> [Double] {
            let part = SoundPiece.covering(durations, from: from, to: to)
            return [Double(part.segments.lowerBound), Double(part.segments.upperBound), part.start]
        }
        #expect(covering(0, 5) == [0, 1, 0])
        #expect(covering(10, 30) == [1, 3, 10])
        #expect(covering(9.75, 30.1) == [0, 4, 0])
        #expect(covering(45, 200) == [4, 7, 40])
        #expect(covering(80, 90) == [6, 7, 60])
    }
}
