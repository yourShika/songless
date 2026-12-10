import OpenMusicCore
import SwiftUI
import UniformTypeIdentifiers

/// One file with everything Songless keeps on the phone: playlists, history and settings. Sign-ins are not in it
/// (they stay in the Keychain), so the file can be kept anywhere without giving access to an account.
struct SonglessBackup: Codable {
    var version = 1
    var created = Date()
    var playlists: [Mix]
    var history: [PlayedTrack]
    /// Settings as stored (`playback.*`, `canvas.*`), with simple values only.
    var settings: [String: SettingValue]

    enum SettingValue: Codable {
        case bool(Bool), number(Double), text(String)

        init(_ any: Any) throws {
            switch any {
            case let b as Bool: self = .bool(b)
            case let n as NSNumber: self = .number(n.doubleValue)
            case let t as String: self = .text(t)
            default: throw CocoaError(.coderInvalidValue)
            }
        }

        var any: Any {
            switch self {
            case .bool(let b): b
            case .number(let n): n
            case .text(let t): t
            }
        }
    }

    static let prefixes = ["playback.", "canvas."]
}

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
    @State private var message: String?

    var body: some View {
        Form {
            Section {
                Button {
                    do { exporting = BackupFile(data: try makeBackup()) } catch { message = error.localizedDescription }
                } label: {
                    SettingsTile(title: "Save Backup…", symbol: "square.and.arrow.up", color: .orange)
                }
                Button { importing = true } label: {
                    SettingsTile(title: "Restore from Backup…", symbol: "square.and.arrow.down", color: .blue)
                }
            } footer: {
                Text("A backup holds your playlists (\(model.mixes.mixes.count)), your listening history and your settings, in one file you can keep in Files or iCloud Drive. Sign-ins aren't in it: after restoring on a new phone, sign in to the services again.")
            }
            if let message {
                Section { Text(message) }
            }
        }
        .navigationTitle("Backup")
        .fileExporter(isPresented: Binding(get: { exporting != nil }, set: { if !$0 { exporting = nil } }),
                      document: exporting, contentType: .json,
                      defaultFilename: "Songless Backup \(Date().formatted(.iso8601.year().month().day()))") { result in
            if case .failure(let error) = result { message = error.localizedDescription } else { message = String(localized: "Backup saved.", bundle: .app) }
        }
        .fileImporter(isPresented: $importing, allowedContentTypes: [.json]) { result in
            switch result {
            case .success(let url): restore(from: url)
            case .failure(let error): message = error.localizedDescription
            }
        }
    }

    private func makeBackup() throws -> Data {
        var settings: [String: SonglessBackup.SettingValue] = [:]
        for (key, value) in UserDefaults.standard.dictionaryRepresentation()
        where SonglessBackup.prefixes.contains(where: key.hasPrefix) {
            if let v = try? SonglessBackup.SettingValue(value) { settings[key] = v }
        }
        let backup = SonglessBackup(playlists: model.mixes.mixes, history: model.player.recentlyPlayed, settings: settings)
        let encoder = JSONEncoder()
        encoder.dateEncodingStrategy = .iso8601
        encoder.outputFormatting = [.prettyPrinted, .sortedKeys]
        return try encoder.encode(backup)
    }

    private func restore(from url: URL) {
        let scoped = url.startAccessingSecurityScopedResource()
        defer { if scoped { url.stopAccessingSecurityScopedResource() } }
        do {
            let decoder = JSONDecoder()
            decoder.dateDecodingStrategy = .iso8601
            let backup = try decoder.decode(SonglessBackup.self, from: Data(contentsOf: url))
            model.mixes.restore(backup.playlists)
            for (key, value) in backup.settings where SonglessBackup.prefixes.contains(where: key.hasPrefix) {
                UserDefaults.standard.set(value.any, forKey: key)
            }
            message = String(localized: "Restored \(backup.playlists.count) playlists. Settings take effect the next time Songless starts.", bundle: .app)
        } catch {
            message = String(localized: "That file isn't a Songless backup (\(error.localizedDescription)).", bundle: .app)
        }
    }
}
