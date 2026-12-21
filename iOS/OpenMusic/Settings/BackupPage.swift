import OpenMusicCore
import SwiftUI
import UniformTypeIdentifiers

struct BackupFile: FileDocument {
    static let readableContentTypes: [UTType] = [.json]
    var data: Data

    init(data: Data) { self.data = data }
    init(configuration: ReadConfiguration) throws {
        guard let data = configuration.file.regularFileContents else { throw CocoaError(.fileReadCorruptFile) }
        self.data = data
    }

    func fileWrapper(configuration: WriteConfiguration) throws -> FileWrapper { FileWrapper(regularFileWithContents: data) }
}

struct BackupSettingsPage: View {
    @Environment(AppModel.self) private var model
    @State private var exporting: BackupFile?
    @State private var importing = false
    /// What is picked: the folder of the automatic backup, else a backup to restore. One picker for both, as SwiftUI may
    /// leave out the second one in a page.
    @State private var picksFolder = false
    @State private var message: String?
    @State private var pending: SonglessBackup?

    var body: some View {
        Form {
            Section {
                Button {
                    Task {
                        do { exporting = BackupFile(data: try await BackupService.make(from: model)) } catch { message = error.localizedDescription }
                    }
                } label: {
                    SettingsTile(title: "Save Backup…", symbol: "square.and.arrow.up", color: .orange)
                }
                Button { pick(folder: false) } label: {
                    SettingsTile(title: "Restore from Backup…", symbol: "square.and.arrow.down", color: .blue)
                }
            } footer: {
                Text("A backup holds your playlists (\(model.mixes.mixes.count)), your listening history and your settings, in one file you can keep in Files or iCloud Drive. Sign-ins aren't in it: after restoring on a new phone, sign in to the services again.")
            }
            if let message {
                Section { Text(message) }
            }
            AutoBackupSection { pick(folder: true) }
        }
        .navigationTitle("Backup")
        .fileExporter(isPresented: Binding(get: { exporting != nil }, set: { if !$0 { exporting = nil } }),
                      document: exporting, contentType: .json,
                      defaultFilename: "Songless Backup \(Date().formatted(.iso8601.year().month().day()))") { result in
            if case .failure(let error) = result { message = error.localizedDescription } else { message = String(localized: "Backup saved.", bundle: .app) }
        }
        .fileImporter(isPresented: $importing, allowedContentTypes: picksFolder ? [.folder] : [.json]) { result in
            switch result {
            case .success(let folder) where picksFolder: withAnimation { model.autoBackup.choose(folder, in: model) }
            case .success(let url): read(url)
            case .failure(let error): message = error.localizedDescription
            }
        }
        .confirmationDialog("Restore this backup?", isPresented: Binding(get: { pending != nil }, set: { if !$0 { pending = nil } }),
                            titleVisibility: .visible, presenting: pending) { backup in
            Button("Restore", role: .destructive) { restore(backup) }
        } message: { backup in
            Text(verbatim: ([String(localized: "From \(backup.created.formatted(Date.FormatStyle(date: .abbreviated, time: .shortened, locale: model.locale))): \(backup.playlists.count) playlists, \(backup.history.count) songs of history and your settings. Playlists that are in it and on this iPhone are replaced by the backup's.", bundle: .app)]
                + Self.leftOut(backup)).joined(separator: "\n\n"))
        }
    }

    /// What of the file can't be read and stays out (audit 2026-12-20, BUG-27): said, not skipped without a word.
    private static func leftOut(_ backup: SonglessBackup) -> [String] {
        var lines: [String] = []
        switch backup.unreadablePlaylists {
        case 0: break
        case 1: lines.append(String(localized: "1 playlist in the file can't be read and is left out.", bundle: .app))
        case let n: lines.append(String(localized: "\(n) playlists in the file can't be read and are left out.", bundle: .app))
        }
        switch backup.unreadableSongs {
        case 0: break
        case 1: lines.append(String(localized: "1 song in the file can't be used and is left out.", bundle: .app))
        case let n: lines.append(String(localized: "\(n) songs in the file can't be used and are left out.", bundle: .app))
        }
        return lines
    }

    private func pick(folder: Bool) {
        picksFolder = folder
        importing = true
    }

    /// Reads the file, then asks before anything changes.
    private func read(_ url: URL) {
        let scoped = url.startAccessingSecurityScopedResource()
        defer { if scoped { url.stopAccessingSecurityScopedResource() } }
        do {
            pending = try BackupService.decode(Data(contentsOf: url))
        } catch {
            message = String(localized: "That file isn't a Songless backup (\(error.localizedDescription)).", bundle: .app)
        }
    }

    private func restore(_ backup: SonglessBackup) {
        BackupService.restore(backup, into: model)
        message = String(localized: "Restored \(backup.playlists.count) playlists, your history and your settings.", bundle: .app)
    }
}
