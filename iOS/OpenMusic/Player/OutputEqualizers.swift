import AVFoundation
import Foundation
import OpenMusicCore

/// Settings › Equalizer › Remember per Output Device: AirPods, the car and the speaker each keep the equalizer they were
/// last used with. Switching to an output used before brings its equalizer back; a new one starts with what plays now.
/// iOS keeps their volume itself. The Windows and Android apps: OpenMusic.Core's OutputMemory.
@MainActor
final class OutputEqualizers {
    static let shared = OutputEqualizers()
    static let key = "eq.perOutput"
    private static let bookKey = "eq.outputs"
    /// Outputs kept; the ones unused longest go first.
    private static let kept = 16

    private struct Sound: Codable {
        var on: Bool
        var gains: [Double]
        var preset: String?
        var used: Date
    }

    private var output: String?
    private var restoring = false
    private var observer: NSObjectProtocol?

    private var isOn: Bool { UserDefaults.standard.bool(forKey: Self.key) }

    private var book: [String: Sound] {
        get { UserDefaults.standard.data(forKey: Self.bookKey).flatMap { try? JSONDecoder().decode([String: Sound].self, from: $0) } ?? [:] }
        set { UserDefaults.standard.set(try? JSONEncoder().encode(newValue), forKey: Self.bookKey) }
    }

    func start() {
        guard observer == nil else { return }
        observer = NotificationCenter.default.addObserver(forName: AVAudioSession.routeChangeNotification, object: nil, queue: .main) { _ in
            MainActor.assumeIsolated { OutputEqualizers.shared.follow() }
        }
        follow()
    }

    /// The route changed: the output playing now, by its port's id (the speaker's is the same on every iPhone).
    private func follow() {
        guard let now = AVAudioSession.sharedInstance().currentRoute.outputs.first else { return }
        switched(to: "\(now.portType.rawValue):\(now.uid)")
    }

    private func switched(to now: String) {
        guard now != output else { return }
        output = now
        guard isOn else { return }
        guard var sound = book[now] else { return note() }
        restoring = true
        if Equalizer.shared.take(isOn: sound.on, gains: sound.gains, preset: sound.preset) { diag("eq", "this output's own") }
        restoring = false
        sound.used = Date()
        book[now] = sound
    }

    /// The equalizer changed, or the switch went on: kept for the output playing now.
    func changed() {
        guard !restoring, output != nil, isOn else { return }
        note()
    }

    private func note() {
        guard let output else { return }
        let eq = Equalizer.shared
        var all = book
        if let known = all[output], known.on == eq.isOn, known.gains == eq.gains, known.preset == eq.preset?.rawValue { return }
        all[output] = Sound(on: eq.isOn, gains: eq.gains, preset: eq.preset?.rawValue, used: Date())
        for old in all.sorted(by: { $0.value.used > $1.value.used }).dropFirst(Self.kept) { all[old.key] = nil }
        book = all
    }
}
