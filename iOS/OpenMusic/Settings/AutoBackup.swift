import OpenMusicCore
import SwiftUI
import UniformTypeIdentifiers
import UIKit

/// A backup every week into a folder the listener picked (iCloud Drive, On My iPhone, any Files provider), off until
/// switched on. It is made while Songless is in use: when the app opens or is left. iOS gives no promise of a run in the
/// background, and a plain backup file needs none. What is due and which old files go is `AutoBackupPlan`.
///
/// The folder belongs to this iPhone (a security-scoped bookmark), so nothing of this is in a backup. The pages are in
/// this file, `AppModel.autoBackup` holds it, OpenMusicApp calls `sceneChanged`.
@Observable final class AutoBackup {
    private enum Keys {
        static let on = "autoBackup.on"
        static let folder = "autoBackup.folder"
        static let folderName = "autoBackup.folderName"
        static let last = "autoBackup.last"
        static let offered = "autoBackup.offered"
        /// The names of the files this iPhone wrote: only those are ever deleted.
        static let written = "autoBackup.written"
    }

    /// Why the last attempt made no file. Shown on the page, and once as a note.
    enum Problem: Equatable {
        case folderGone
        case failed(String)
    }

    @ObservationIgnored private let defaults: UserDefaults
    private(set) var isOn: Bool
    private(set) var folderName: String?
    private(set) var last: Date?
    private(set) var problem: Problem?
    private(set) var isRunning = false
    /// The offer on the Backup page was answered (or the switch used): it doesn't come back.
    private(set) var wasOffered: Bool
    /// The problem the note was shown for.
    @ObservationIgnored private var told: Problem?

    init(defaults: UserDefaults = .standard) {
        self.defaults = defaults
        isOn = defaults.bool(forKey: Keys.on)
        folderName = defaults.string(forKey: Keys.folderName)
        last = defaults.object(forKey: Keys.last) as? Date
        wasOffered = defaults.bool(forKey: Keys.offered)
    }

    var hasFolder: Bool { defaults.data(forKey: Keys.folder) != nil }

    // MARK: Settings

    func answerOffer() {
        wasOffered = true
        defaults.set(true, forKey: Keys.offered)
    }

    func turnOff() {
        isOn = false
        problem = nil
        defaults.set(false, forKey: Keys.on)
    }

    /// On again, into the folder picked before.
    func turnOn(in model: AppModel) {
        answerOffer()
        isOn = true
        defaults.set(true, forKey: Keys.on)
        runIfDue(model)
    }

    /// Takes the folder from the file picker, turns the backup on and makes the first one.
    func choose(_ folder: URL, in model: AppModel) {
        let scoped = folder.startAccessingSecurityScopedResource()
        defer { if scoped { folder.stopAccessingSecurityScopedResource() } }
        do {
            let bookmark = try folder.bookmarkData(options: [], includingResourceValuesForKeys: nil, relativeTo: nil)
            defaults.set(bookmark, forKey: Keys.folder)
            folderName = Self.name(of: folder)
            defaults.set(folderName, forKey: Keys.folderName)
        } catch {
            problem = .failed(error.localizedDescription)
            return
        }
        answerOffer()
        isOn = true
        defaults.set(true, forKey: Keys.on)
        run(model)
    }

    /// "iCloud Drive" and "On My iPhone" are folders with names nobody knows (`com~apple~CloudDocs`, `File Provider
    /// Storage`); the rest are called what Files calls them.
    private static func name(of folder: URL) -> String {
        if folder.lastPathComponent == "com~apple~CloudDocs" { return "iCloud Drive" }
        let values = try? folder.resourceValues(forKeys: [.localizedNameKey])
        return values?.localizedName ?? folder.lastPathComponent
    }

    // MARK: Making one

    /// The app came to the front or was left (a song may go on playing).
    func sceneChanged(_ phase: ScenePhase, model: AppModel) {
        guard phase != .inactive else { return }
        runIfDue(model)
    }

    func runIfDue(_ model: AppModel) {
        guard isOn, hasFolder, AutoBackupPlan.isDue(last: last, now: Date()) else { return }
        run(model)
    }

    func run(_ model: AppModel) {
        // Before the launch is through, the queue and History aren't there yet: the file would miss them.
        guard !isRunning, model.isLaunched, !model.options.mock, let bookmark = defaults.data(forKey: Keys.folder) else { return }
        isRunning = true
        // Leaving the app gives a few seconds, this asks for the rest of what iOS allows.
        var task = UIBackgroundTaskIdentifier.invalid
        func endTask() {
            guard task != .invalid else { return }
            UIApplication.shared.endBackgroundTask(task)
            task = .invalid
        }
        task = UIApplication.shared.beginBackgroundTask(withName: "Songless backup") { MainActor.assumeIsolated { endTask() } }
        let written = defaults.stringArray(forKey: Keys.written) ?? []
        Task {
            let backup = await BackupService.content(of: model)
            let result = await Task.detached(priority: .utility) { AutoBackupWriter.write(backup, bookmark: bookmark, written: written, now: Date()) }.value
            isRunning = false
            switch result {
            case .saved(let date, let written, let renewed):
                if let renewed { defaults.set(renewed, forKey: Keys.folder) }
                defaults.set(written, forKey: Keys.written)
                last = date
                defaults.set(date, forKey: Keys.last)
                problem = nil
                told = nil
                diag("backup", "automatic backup saved")
            case .folderGone:
                fail(.folderGone, model)
            case .failed(let text):
                fail(.failed(text), model)
            }
            endTask()
        }
    }

    private func fail(_ problem: Problem, _ model: AppModel) {
        self.problem = problem
        diag("backup", "automatic backup failed: \(problem == .folderGone ? "folder gone" : "not written")")
        guard told != problem else { return }
        told = problem
        model.show(AppModel.Toast(text: String(localized: "Automatic backup didn't work", bundle: .app), symbol: "exclamationmark.triangle.fill",
                                  undo: { model.openSettings([.backup]) }, action: String(localized: "Show", bundle: .app)), seconds: 6)
    }

    /// What the page says about a problem.
    static func text(_ problem: Problem) -> String {
        switch problem {
        case .folderGone: String(localized: "The backup folder is gone. Choose a folder again.", bundle: .app)
        case .failed(let reason): String(localized: "The last backup couldn't be saved. \(reason)", bundle: .app)
        }
    }
}

/// The part that runs off the main thread: encoding (a long play log takes a moment) and the file.
private nonisolated enum AutoBackupWriter {
    enum Outcome: Sendable {
        case saved(Date, written: [String], renewedBookmark: Data?)
        case folderGone
        case failed(String)
    }

    static func write(_ backup: SonglessBackup, bookmark: Data, written: [String], now: Date) -> Outcome {
        var stale = false
        guard let folder = try? URL(resolvingBookmarkData: bookmark, options: [], relativeTo: nil, bookmarkDataIsStale: &stale) else { return .folderGone }
        let scoped = folder.startAccessingSecurityScopedResource()
        defer { if scoped { folder.stopAccessingSecurityScopedResource() } }
        // A bookmark follows its folder into the bin.
        guard !folder.pathComponents.contains(".Trash"), (try? folder.checkResourceIsReachable()) == true else { return .folderGone }
        do {
            let data = try BackupService.encode(backup)
            let name = AutoBackupPlan.fileName(.iPhone, at: now)
            let file = folder.appending(path: name, directoryHint: .notDirectory)
            var coordination: NSError?
            var failure: (any Error)?
            NSFileCoordinator().coordinate(writingItemAt: file, options: .forReplacing, error: &coordination) { url in
                do { try data.write(to: url, options: .atomic) } catch { failure = error }
            }
            if let error = failure ?? coordination { return .failed(error.localizedDescription) }
            let names = (try? FileManager.default.contentsOfDirectory(atPath: folder.path(percentEncoded: false))) ?? []
            let surplus = AutoBackupPlan.surplus(names, source: .iPhone, written: written + [name])
            for old in surplus {
                NSFileCoordinator().coordinate(writingItemAt: folder.appending(path: old), options: .forDeleting, error: nil) { try? FileManager.default.removeItem(at: $0) }
            }
            let renewed = stale ? try? folder.bookmarkData(options: [], includingResourceValuesForKeys: nil, relativeTo: nil) : nil
            return .saved(now, written: AutoBackupPlan.remembered(written, adding: name, without: surplus), renewedBookmark: renewed)
        } catch {
            return .failed(error.localizedDescription)
        }
    }
}

// MARK: Pages

/// The Backup page's part for it: the one-time offer, or the switch with the folder and the last backup.
struct AutoBackupSection: View {
    /// Asks for a folder, which then goes to `AutoBackup.choose` (the page has the picker).
    let chooseFolder: () -> Void
    @Environment(AppModel.self) private var model

    private var auto: AutoBackup { model.autoBackup }

    var body: some View {
        Group {
            if !auto.wasOffered, !auto.isOn {
                Section {
                    VStack(alignment: .leading, spacing: 6) {
                        Label("Back up every week by itself?", systemImage: "clock.arrow.circlepath").font(.headline)
                        Text("Pick a folder, for example in iCloud Drive. Songless saves a backup there once a week.")
                            .font(.subheadline).foregroundStyle(.secondaryText)
                    }
                    .accessibilityElement(children: .combine)
                    Button("Choose Folder…", action: chooseFolder)
                    Button("Not Now") { withAnimation { auto.answerOffer() } }
                }
            }
            Section {
                Toggle(isOn: Binding(get: { auto.isOn }, set: turn)) {
                    SettingsTile(title: "Back Up Every Week", symbol: "clock.arrow.circlepath", color: .teal)
                }
                if auto.isOn {
                    if let problem = auto.problem {
                        Label(AutoBackup.text(problem), systemImage: "exclamationmark.triangle.fill")
                            .foregroundStyle(.orange)
                    }
                    Button(action: chooseFolder) {
                        LabeledContent("Folder", value: auto.folderName ?? "")
                    }
                    .foregroundStyle(.primary)
                    .accessibilityHint(Text("Choose Folder…"))
                    LabeledContent("Last Backup") {
                        if auto.isRunning {
                            ProgressView()
                        } else if let last = auto.last {
                            Text(last, format: .dateTime.day().month().year().hour().minute().locale(AppLanguage.locale))
                        } else {
                            Text("None yet")
                        }
                    }
                    Button("Back Up Now") { auto.run(model) }.disabled(auto.isRunning)
                }
            } header: {
                Text("Automatic Backup")
            } footer: {
                Text("Once a week, when you open or leave Songless. The folder keeps the last \(AutoBackupPlan.keep) backups of this iPhone, older ones are deleted.")
            }
        }
    }

    /// On without a folder asks for one first; closing the picker leaves it off.
    private func turn(_ on: Bool) {
        if !on { withAnimation { auto.turnOff() } } else if auto.hasFolder { withAnimation { auto.turnOn(in: model) } } else { chooseFolder() }
    }
}
