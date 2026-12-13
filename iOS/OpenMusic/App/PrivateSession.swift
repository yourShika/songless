import Foundation
import OpenMusicCore
import SwiftUI

/// Private Session: for a while nothing goes to History, Stats or the Recap, and Discord shows no status.
/// Spotify's own list of played songs is not filled back in for those times either.
@MainActor @Observable
final class PrivateSession {
    /// Until when it runs (`.distantFuture`: until turned off). Nil: off.
    private(set) var until: Date?
    var isOn: Bool { until.map { $0 > Date() } ?? false }

    @ObservationIgnored var onChange: (() -> Void)?
    @ObservationIgnored private var endTask: Task<Void, Never>?
    @ObservationIgnored private let defaults: UserDefaults
    /// Earlier private times (start, end), kept for over a year, so later imports leave them out too: Spotify's recently
    /// played, and the listening histories the services hand out weeks later.
    @ObservationIgnored private var windows: [[Double]]

    private static let untilKey = "privateSession.until"
    private static let windowsKey = "privateSession.windows"

    init(defaults: UserDefaults = .standard) {
        self.defaults = defaults
        let stored = defaults.double(forKey: Self.untilKey)
        until = stored > Date().timeIntervalSince1970 ? Date(timeIntervalSince1970: stored) : nil
        windows = (defaults.array(forKey: Self.windowsKey) as? [[Double]]) ?? []
        scheduleEnd()
    }

    enum Length: CaseIterable, Identifiable {
        case hour, threeHours, untilTomorrow, untilOff
        var id: Self { self }
        var title: LocalizedStringKey {
            switch self {
            case .hour: "For 1 Hour"
            case .threeHours: "For 3 Hours"
            case .untilTomorrow: "Until Tomorrow"
            case .untilOff: "Until I Turn It Off"
            }
        }
        var end: Date {
            let now = Date()
            switch self {
            case .hour: return now.addingTimeInterval(3600)
            case .threeHours: return now.addingTimeInterval(3 * 3600)
            case .untilTomorrow:
                let morning = Calendar.current.date(bySettingHour: 6, minute: 0, second: 0, of: now) ?? now
                return morning > now ? morning : Calendar.current.date(byAdding: .day, value: 1, to: morning) ?? now
            case .untilOff: return .distantFuture
            }
        }
    }

    func start(_ length: Length) { start(until: length.end) }

    /// On until `end` (a songless:// link's "for two hours").
    func start(until end: Date) {
        if isOn, !windows.isEmpty {
            windows[windows.count - 1][1] = end.timeIntervalSince1970
        } else {
            windows.append([Date().timeIntervalSince1970, end.timeIntervalSince1970])
        }
        until = end
        save()
    }

    func stop() {
        guard until != nil else { return }
        if isOn, !windows.isEmpty { windows[windows.count - 1][1] = Date().timeIntervalSince1970 }
        until = nil
        save()
    }

    /// Whether a play at `date` was during a private time.
    func covers(_ date: Date) -> Bool {
        let t = date.timeIntervalSince1970
        return windows.contains { $0.count == 2 && t >= $0[0] && t <= $0[1] }
    }

    /// The private times in Unix seconds, for `ListeningImport`.
    var times: [(start: Double, end: Double)] { windows.filter { $0.count == 2 }.map { (start: $0[0], end: $0[1]) } }

    private func save() {
        let longAgo = Date().addingTimeInterval(-400 * 86400).timeIntervalSince1970
        windows.removeAll { $0.count != 2 || $0[1] < longAgo }
        defaults.set(windows, forKey: Self.windowsKey)
        defaults.set(until?.timeIntervalSince1970 ?? 0, forKey: Self.untilKey)
        scheduleEnd()
        onChange?()
    }

    private func scheduleEnd() {
        endTask?.cancel()
        guard let until, until < .distantFuture else { return }
        endTask = Task { [weak self] in
            try? await Task.sleep(for: .seconds(max(0, until.timeIntervalSinceNow) + 1))
            guard !Task.isCancelled, let self, self.until == until else { return }
            self.until = nil
            self.save()
        }
    }
}

/// The Private Session row: a menu to start it for a while, or to end it.
struct PrivateSessionMenu: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        let session = model.privateSession
        Menu {
            if session.isOn {
                Button("End Private Session", systemImage: "eye") { session.stop() }
            } else {
                ForEach(PrivateSession.Length.allCases) { length in
                    Button(length.title) { session.start(length) }
                }
            }
        } label: {
            HStack {
                SettingsTile(title: "Private Session", symbol: "eye.slash.fill", color: .gray,
                             value: session.isOn ? until(session.until) : Text("Off"))
                Spacer(minLength: 0)
            }
            .contentShape(.rect)
        }
        .tint(.primary)
    }

    private func until(_ date: Date?) -> Text {
        guard let date, date < .distantFuture else { return Text("On") }
        return Text("Until \(date.formatted(Date.FormatStyle(date: .omitted, time: .shortened, locale: AppLanguage.locale)))")
    }
}
