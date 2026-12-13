import Foundation

/// Songs that were uploaded several times over in one file. Some artists do that on SoundCloud until the file is longer
/// than ten minutes: the same two-minute song five times. Songless plays and shows it once. Found by the song's waveform,
/// which then repeats itself exactly, and kept by `Track.id`. Port: windows/src/OpenMusic.Core/Support/LoopedUploads.cs.
public final class LoopedUploads: @unchecked Sendable {
    public static let shared = LoopedUploads(
        file: FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first?.appendingPathComponent("looped.json"))

    /// Shorter files aren't looked at (s): these uploads are made to pass ten minutes.
    public static let minLength: Double = 590
    /// A song is at least this long (s); anything shorter that repeats is music made of loops.
    private static let minPass: Double = 60
    /// How alike the waveform and itself one pass later must be. Passes of one song reach 0.96 and more, other songs stay
    /// below 0.65.
    private static let alike = 0.93
    private static let cap = 2000

    private let lock = NSLock()
    private let file: URL?
    /// The length of one pass; 0 for a song that was looked at and plays through.
    private var songs: [String: Double] = [:]
    /// Found in a Private Session: never written.
    private var unsaved: Set<String> = []
    private var found: (@MainActor @Sendable (String, Double) -> Void)?

    public init(file: URL?) {
        self.file = file
        if let file, let data = try? Data(contentsOf: file), let saved = try? JSONDecoder().decode([String: Double].self, from: data) {
            songs = saved.filter { $0.value.isFinite && $0.value >= 0 }
        }
    }

    /// A song turned out to be looped: its id and the length of one pass.
    public var onFound: (@MainActor @Sendable (String, Double) -> Void)? {
        get { lock.withLock { found } }
        set { lock.withLock { found = newValue } }
    }

    /// The length of one pass (s); nil for a song that plays through, or that nobody looked at.
    public func pass(of id: String) -> Double? {
        lock.withLock { songs[id].flatMap { $0 > 0 ? $0 : nil } }
    }

    /// Every looped song known.
    public var all: [String: Double] { lock.withLock { songs.filter { $0.value > 0 } } }

    public func knows(_ id: String) -> Bool { lock.withLock { songs[id] != nil } }

    /// `pass`: the length of one pass; nil: the song plays through. `keep`: false in a Private Session.
    public func put(_ id: String, pass: Double?, keep: Bool = true) {
        lock.withLock {
            songs[id] = pass ?? 0
            if songs.count > Self.cap, let plain = songs.first(where: { $0.value <= 0 && $0.key != id })?.key { songs[plain] = nil }
            guard keep else { return _ = unsaved.insert(id) }
            unsaved.remove(id)
            guard let file, let data = try? JSONEncoder().encode(songs.filter { !unsaved.contains($0.key) }) else { return }
            try? FileManager.default.createDirectory(at: file.deletingLastPathComponent(), withIntermediateDirectories: true)
            try? data.write(to: file, options: .atomic)
        }
    }

    /// Whether a song is worth looking at. Who writes "1 hour" or "loop" in the title means the repeats.
    public static func mayLoop(length: Double?, title: String?) -> Bool {
        guard let length, length >= minLength, length < 3 * 3600 else { return false }
        return (title ?? "").range(of: meant, options: [.regularExpression, .caseInsensitive]) == nil
    }

    private static let meant = #"\b(loop\w*|repeat\w*|extended|hours?|\d+\s*(h|hrs?|hours?|mins?|minutes?|minuten|minut\w*|stunden?|godzin\w*))\b"#

    /// The length of one pass of a song whose file holds it several times; nil when the waveform doesn't repeat.
    /// `samples`: the loudness over the whole file, evenly spaced (SoundCloud gives 1800).
    public static func pass(in samples: [Double], length: Double) -> Double? {
        guard samples.count >= 300, length.isFinite, length >= minLength else { return nil }
        let mean = samples.reduce(0, +) / Double(samples.count)
        let s = samples.map { $0 - mean }
        // The shortest pass that fits: four passes also repeat after two.
        for passes in stride(from: Int(min(30, length / minPass)), through: 2, by: -1)
        where likeness(s, lag: Double(s.count) / Double(passes)) >= alike {
            return length / Double(passes)
        }
        return nil
    }

    /// Correlation of the waveform with itself `lag` samples later.
    private static func likeness(_ s: [Double], lag: Double) -> Double {
        var (both, here, there) = (0.0, 0.0, 0.0)
        var i = 0
        while Double(i) + lag <= Double(s.count - 1) {
            let at = Double(i) + lag
            let low = Int(at)
            let part = at - Double(low)
            let later = part > 0 ? s[low] * (1 - part) + s[low + 1] * part : s[low]
            both += s[i] * later
            here += s[i] * s[i]
            there += later * later
            i += 1
        }
        return here > 0 && there > 0 ? both / (here * there).squareRoot() : 0
    }
}
