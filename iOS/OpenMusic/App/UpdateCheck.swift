import Foundation
import OpenMusicCore
import SwiftUI
import UIKit

/// A newer Songless in the SideStore source than the one running. iPhone apps can't install themselves; this only
/// tells, and links to the release.
struct AvailableUpdate: Equatable, Sendable {
    /// Every version after the running one, newest first; never empty.
    var releases: [AppRelease]

    var newest: AppRelease { releases[0] }
    var version: String { newest.version }
    var build: Int { newest.number.build }
    var download: URL? { newest.download }

    init?(_ releases: [AppRelease]) {
        guard !releases.isEmpty else { return nil }
        self.releases = releases
    }
}

/// The versions whose notes the What's New sheet shows.
struct ReleaseNotes: Identifiable {
    let id = UUID()
    var releases: [AppRelease]
}

enum UpdateCheck {
    static let source = URL(string: "https://raw.githubusercontent.com/yourShika/songless/main/sidestore/source.json")!
    private static let checkedKey = "update.lastCheck"
    private static let toldKey = "update.toldVersion"
    /// The versions the source had when it was last read, so what was found stays after a restart.
    private static let releasesKey = "update.releases"
    /// The version whose What's New was shown (or that was installed first): "1.73.01 16".
    private static let seenKey = "update.lastRunVersion"

    /// What asking the source gave.
    enum Result: Equatable {
        case upToDate, failed
        case found(version: String)
    }

    static var running: AppRelease.Number {
        let info = Bundle.main.infoDictionary
        return .init(version: info?["CFBundleShortVersionString"] as? String ?? "0", build: Int(info?["CFBundleVersion"] as? String ?? "0") ?? 0)
    }

    static var lastCheck: Date? { UserDefaults.standard.object(forKey: checkedKey) as? Date }

    /// Asked within the last twelve hours: not again by itself.
    static var checkedRecently: Bool { lastCheck.map { Date().timeIntervalSince($0) < 12 * 3600 } ?? false }

    /// The versions the source had last time, newest first.
    static var known: [AppRelease] {
        UserDefaults.standard.data(forKey: releasesKey).flatMap { try? JSONDecoder().decode([AppRelease].self, from: $0) } ?? []
    }

    /// Reads the source and keeps its versions (the newest 40); nil when it couldn't be read.
    static func fetch() async -> [AppRelease]? {
        var request = URLRequest(url: source, cachePolicy: .reloadIgnoringLocalCacheData, timeoutInterval: 15)
        request.setValue("Songless-iOS", forHTTPHeaderField: "User-Agent")
        guard let (data, response) = try? await URLSession.shared.data(for: request),
              (response as? HTTPURLResponse)?.statusCode == 200,
              let all = AppReleases.parse(data), !all.isEmpty else { return nil }
        let releases = Array(all.prefix(40))
        UserDefaults.standard.set(Date(), forKey: checkedKey)
        if let kept = try? JSONEncoder().encode(releases) { UserDefaults.standard.set(kept, forKey: releasesKey) }
        return releases
    }

    /// What is newer than the running version among `releases`.
    static func update(in releases: [AppRelease]) -> AvailableUpdate? {
        AvailableUpdate(AppReleases.between(running, and: nil, in: releases))
    }

    /// Whether the launch toast already told about this version.
    static func shouldTell(_ update: AvailableUpdate) -> Bool {
        let key = "\(update.version) (\(update.build))"
        guard UserDefaults.standard.string(forKey: toldKey) != key else { return false }
        UserDefaults.standard.set(key, forKey: toldKey)
        return true
    }

    static var seen: AppRelease.Number? {
        get {
            let parts = (UserDefaults.standard.string(forKey: seenKey) ?? "").split(separator: " ")
            guard parts.count == 2, let build = Int(parts[1]) else { return nil }
            return .init(version: String(parts[0]), build: build)
        }
        set { UserDefaults.standard.set(newValue.map { "\($0.version) \($0.build)" }, forKey: seenKey) }
    }
}

extension AppModel {
    /// Asks the source, at most twice a day unless `force`; nil when it wasn't time.
    @discardableResult
    func checkForUpdate(force: Bool = false) async -> UpdateCheck.Result? {
        guard !options.mock, !options.isSnapshot else { return nil }
        guard force || !UpdateCheck.checkedRecently else { return nil }
        guard let releases = await UpdateCheck.fetch() else { return .failed }
        updateCheckedAt = UpdateCheck.lastCheck
        availableUpdate = UpdateCheck.update(in: releases)
        guard let found = availableUpdate else { return .upToDate }
        // Asked by hand, the answer is on the page.
        if UpdateCheck.shouldTell(found), !force {
            show(Toast(text: String(localized: "Songless \(found.version) is available. See Settings.", bundle: .app),
                       symbol: "arrow.down.app.fill"), seconds: 5)
        }
        return .found(version: found.version)
    }

    /// At launch: an update found earlier is still one until it is installed.
    func restoreFoundUpdate() {
        guard !options.mock, !options.isSnapshot else { return }
        availableUpdate = UpdateCheck.update(in: UpdateCheck.known)
    }

    /// Once after an update: what it changed. Without the notes (offline) it waits for the next launch; on a new
    /// install there is nothing to show.
    func showWhatsNew(usedBefore: Bool) {
        guard !options.mock, !options.isSnapshot, options.selfTest == nil else { return }
        let running = UpdateCheck.running
        let news = WhatsNew.decide(seen: UpdateCheck.seen, running: running, usedBefore: usedBefore)
        guard news != .nothing else {
            UpdateCheck.seen = running
            return
        }
        Task {
            var releases = news.releases(running: running, in: UpdateCheck.known)
            if releases.isEmpty {
                guard let fetched = await UpdateCheck.fetch() else { return }
                updateCheckedAt = UpdateCheck.lastCheck
                availableUpdate = UpdateCheck.update(in: fetched)
                releases = news.releases(running: running, in: fetched)
            }
            guard !releases.isEmpty else {
                // A build the source doesn't have: nothing to tell about it.
                UpdateCheck.seen = running
                return
            }
            // After the launch curtain, and never over something the listener already opened.
            try? await Task.sleep(for: .seconds(2))
            guard firstRun == nil, !isNowPlayingPresented, !isSettingsPresented, signInProvider == nil, convertRequest == nil, transfer.sheet == nil,
                  mixPrompt == nil, mixEdit == nil, fileProblems.isEmpty,
                  UIApplication.shared.applicationState == .active else { return }
            whatsNew = ReleaseNotes(releases: releases)
        }
    }

    /// The language the release notes are shown in.
    var notesLanguage: String { locale.language.languageCode?.identifier ?? "en" }
}

/// At the top of Settings while a newer version is out.
struct UpdateSection: View {
    let update: AvailableUpdate
    @Environment(AppModel.self) private var model
    @Environment(\.openURL) private var openURL

    /// So many versions' notes are shown here; the page has the rest.
    private static let shown = 3

    var body: some View {
        Section {
            VStack(alignment: .leading, spacing: 6) {
                Label {
                    Text("Songless \(update.version) is available")
                } icon: {
                    Image(systemName: "arrow.down.app.fill")
                }
                .font(.headline)
                ForEach(update.releases.prefix(Self.shown)) { release in
                    let notes = release.notes(in: model.notesLanguage)
                    if !notes.isEmpty {
                        // Which version it was only matters when several came together.
                        if update.releases.count > 1 {
                            Text(verbatim: release.version).font(.subheadline.weight(.semibold)).padding(.top, 4)
                        }
                        Text(verbatim: notes).font(.subheadline).foregroundStyle(.secondaryText)
                    }
                }
            }
            .padding(.vertical, 4)
            if update.releases.count > Self.shown {
                NavigationLink("Show All Changes", value: SettingsRoute.whatsNew)
            }
            if let download = update.download {
                Button("Download the Update") { openURL(download) }
            }
        } footer: {
            Text("Install it with SideStore (or the app you installed Songless with). Your library and settings stay.")
                .foregroundStyle(.secondaryText)
        }
    }
}

/// Versions with what they changed, one after the other.
private struct ReleaseNotesList: View {
    let releases: [AppRelease]
    @Environment(AppModel.self) private var model

    var body: some View {
        List(releases) { release in
            let notes = release.notes(in: model.notesLanguage)
            VStack(alignment: .leading, spacing: 6) {
                Text("Version \(release.version)").font(.headline).accessibilityAddTraits(.isHeader)
                if !notes.isEmpty { Text(verbatim: notes).font(.subheadline) }
            }
            .padding(.vertical, 4)
        }
    }
}

/// Shown once after an update.
struct WhatsNewSheet: View {
    let notes: ReleaseNotes
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        NavigationStack {
            ReleaseNotesList(releases: notes.releases)
                .navigationTitle("What's New")
                .navigationBarTitleDisplayMode(.inline)
                .toolbar {
                    ToolbarItem(placement: .confirmationAction) {
                        Button("Done", systemImage: "checkmark") { dismiss() }
                    }
                }
        }
        .presentationDetents([.medium, .large])
        // Only now: a sheet that didn't come up (something else was open) is tried again at the next launch.
        .onAppear { UpdateCheck.seen = UpdateCheck.running }
    }
}

/// Settings › About › What's New: every version in the source, newest first.
struct ReleaseNotesPage: View {
    @Environment(AppModel.self) private var model
    @State private var releases = UpdateCheck.known
    @State private var failed = false

    var body: some View {
        Group {
            if !releases.isEmpty {
                ReleaseNotesList(releases: releases)
            } else if failed {
                ContentUnavailableView {
                    Label("Couldn't load the list of changes.", systemImage: "wifi.exclamationmark")
                } actions: {
                    Button("Try Again") { Task { await load() } }
                }
            } else {
                ProgressView()
            }
        }
        .navigationTitle("What's New")
        .navigationBarTitleDisplayMode(.inline)
        .task { if releases.isEmpty { await load() } }
    }

    private func load() async {
        failed = false
        await model.checkForUpdate(force: true)
        releases = UpdateCheck.known
        failed = releases.isEmpty
    }
}
