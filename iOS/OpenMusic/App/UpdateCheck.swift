import Foundation
import OpenMusicCore
import SwiftUI

/// A newer Songless in the SideStore source than the one running. iPhone apps can't install themselves; this only
/// tells, and links to the release.
struct AvailableUpdate: Equatable, Sendable {
    var version: String
    var build: Int
    var notes: String?
    var download: URL?
}

enum UpdateCheck {
    static let source = URL(string: "https://raw.githubusercontent.com/yourShika/songless/main/sidestore/source.json")!
    private static let checkedKey = "update.lastCheck"
    private static let toldKey = "update.toldVersion"

    static var running: (version: String, build: Int) {
        let info = Bundle.main.infoDictionary
        return (info?["CFBundleShortVersionString"] as? String ?? "0", Int(info?["CFBundleVersion"] as? String ?? "0") ?? 0)
    }

    /// Newer than `version`/`build`: by version numbers, then by build.
    static func isNewer(_ version: String, _ build: Int, than current: (version: String, build: Int)) -> Bool {
        let a = version.split(separator: ".").map { Int($0) ?? 0 }, b = current.version.split(separator: ".").map { Int($0) ?? 0 }
        for i in 0..<max(a.count, b.count) {
            let x = i < a.count ? a[i] : 0, y = i < b.count ? b[i] : 0
            if x != y { return x > y }
        }
        return build > current.build
    }

    /// At most twice a day unless `force`.
    static func check(force: Bool = false) async -> AvailableUpdate? {
        let defaults = UserDefaults.standard
        if !force, let last = defaults.object(forKey: checkedKey) as? Date, Date().timeIntervalSince(last) < 12 * 3600 { return nil }
        var request = URLRequest(url: source, cachePolicy: .reloadIgnoringLocalCacheData, timeoutInterval: 15)
        request.setValue("Songless-iOS", forHTTPHeaderField: "User-Agent")
        guard let (data, response) = try? await URLSession.shared.data(for: request),
              (response as? HTTPURLResponse)?.statusCode == 200,
              let root = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
              let app = (root["apps"] as? [[String: Any]])?.first,
              let latest = (app["versions"] as? [[String: Any]])?.first,
              let version = latest["version"] as? String else { return nil }
        defaults.set(Date(), forKey: checkedKey)
        let build = Int(latest["buildVersion"] as? String ?? "") ?? 0
        guard isNewer(version, build, than: running) else { return nil }
        return AvailableUpdate(version: version, build: build, notes: latest["localizedDescription"] as? String,
                               download: (latest["downloadURL"] as? String).flatMap(URL.init(string:)))
    }

    /// Whether the launch toast already told about this version.
    static func shouldTell(_ update: AvailableUpdate) -> Bool {
        let key = "\(update.version) (\(update.build))"
        guard UserDefaults.standard.string(forKey: toldKey) != key else { return false }
        UserDefaults.standard.set(key, forKey: toldKey)
        return true
    }
}

extension AppModel {
    func checkForUpdate(force: Bool = false) async {
        guard !options.mock, !options.isSnapshot else { return }
        guard let found = await UpdateCheck.check(force: force) else { return }
        availableUpdate = found
        if UpdateCheck.shouldTell(found) {
            show(Toast(text: String(localized: "Songless \(found.version) is available. See Settings.", bundle: .app),
                       symbol: "arrow.down.app.fill"), seconds: 5)
        }
    }
}

/// At the top of Settings while a newer version is out.
struct UpdateSection: View {
    let update: AvailableUpdate
    @Environment(\.openURL) private var openURL

    var body: some View {
        Section {
            VStack(alignment: .leading, spacing: 6) {
                Label {
                    Text("Songless \(update.version) is available")
                } icon: {
                    Image(systemName: "arrow.down.app.fill")
                }
                .font(.headline)
                if let notes = update.notes, !notes.isEmpty {
                    Text(notes).font(.subheadline).foregroundStyle(.secondaryText)
                }
            }
            .padding(.vertical, 4)
            if let download = update.download {
                Button("Download the Update") { openURL(download) }
            }
        } footer: {
            Text("Install it with SideStore (or the app you installed Songless with). Your library and settings stay.")
                .foregroundStyle(.secondaryText)
        }
    }
}
