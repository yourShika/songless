import ImageIO
import Observation
import OpenMusicCore
import SwiftUI
import UIKit
import UniformTypeIdentifiers

/// Songs from a file, a text or a screenshot that aren't on a service yet: Convert Playlist's session looks them up
/// (`ConvertSource.list`).
nonisolated struct SongList: Hashable, Sendable {
    let id = UUID()
    var name: String
    var entries: [PlaylistFileEntry]
    /// Songs of which some are on a service already and stay as they are (Stats with an imported history), instead of
    /// `entries`.
    var tracks: [Track]?

    /// The songs as `ConvertSession` takes them.
    func songs(on service: ProviderID) -> [Track] {
        tracks?.map { $0.lookedUp(on: service) } ?? entries.map { Track(listed: $0, service: service) }
    }
}

/// Playlists in and out as files: `.songless` (docs/songless-file.md), M3U8 and CSV, the same as on Windows
/// (Services/PlaylistTransfer.cs and SonglessFiles.cs), and songs from text or screenshots. `AppModel.transfer` holds it,
/// `TransferSheets` (RootView) shows its sheet.
@Observable final class PlaylistTransfer {
    enum Sheet: Identifiable {
        /// Export Playlist File…
        case export(ConvertSource)
        /// Import Playlist.
        case importing
        /// A `.songless` file somebody sent.
        case file(SharedPlaylist)
        /// The songs of an M3U8 or CSV file opened from Files.
        case list(SongList)

        var id: String {
            switch self {
            case .export(let source): "export \(source.hashValue)"
            case .importing: "import"
            case .file(let file): "file \(file.id)"
            case .list(let list): "list \(list.id)"
            }
        }
    }

    var sheet: Sheet? {
        didSet { if sheet?.id != oldValue?.id { holdsWork = false } }
    }
    /// The import sheet has something that would be lost with it: a text, pictures being read, songs being checked.
    @ObservationIgnored var holdsWork = false
    @ObservationIgnored private var opening: Task<Void, Never>?

    /// A file opened in Files, Mail or a messenger.
    func open(_ url: URL, in model: AppModel) {
        opening?.cancel()
        opening = Task {
            let next: Sheet
            switch await PlaylistFileReader.read(url, wasOpened: true) {
            case .shared(let file): next = .file(file)
            case .list(let list): next = .list(list)
            case .problem(let text):
                model.show(AppModel.Toast(text: text, symbol: "exclamationmark.triangle.fill"), seconds: 4)
                return
            }
            await clearTheWay(in: model)
            guard !Task.isCancelled else { return }
            sheet = next
        }
    }

    /// Now Playing and Settings give way; what the listener is in the middle of is waited for.
    private func clearTheWay(in model: AppModel) async {
        func isBusy() -> Bool {
            (sheet != nil && holdsWork) || model.firstRun != nil || model.convertRequest != nil || model.signInProvider != nil || model.whatsNew != nil || !model.fileProblems.isEmpty
                || model.mixPrompt != nil || model.mixEdit != nil || model.addSongsTo != nil || model.songSelection != nil
        }
        var waited = false
        while isBusy(), !Task.isCancelled {
            waited = true
            try? await Task.sleep(for: .milliseconds(500))
        }
        guard !Task.isCancelled, waited || model.isNowPlayingPresented || model.isSettingsPresented || sheet != nil else { return }
        model.isNowPlayingPresented = false
        model.isSettingsPresented = false
        sheet = nil
        // Until what was in front is gone: a sheet asked for before that doesn't come.
        try? await Task.sleep(for: .milliseconds(700))
    }

    // MARK: Adding a received playlist

    /// Adds a file's playlist. One that is already here is replaced only when the listener chose that (the version before
    /// stays in Earlier Versions); else it becomes a playlist of its own.
    func add(_ file: SharedPlaylist, cover: Data?, transitions: Bool, replace: Bool, to model: AppModel) {
        let here = model.mixes.mix(file.id)
        var mix = Mix(id: here == nil || replace ? file.id : UUID(), title: file.title, tracks: file.tracks)
        mix.about = file.about
        mix.cover = cover
        if replace, let here {
            mix.created = here.created
            mix.pinned = here.pinned
        }
        model.mixes.restore([mix])
        if transitions {
            let settings = model.playback.settings
            let pairs = file.transitions(beside: settings.pairTransitions, replacing: replace)
            settings.setTransitions(songs: [:], pairs: pairs.mapValues { Optional($0) })
            if file.flow { settings.setFlow(true, for: mix.context) }
        }
        diag("transfer", "added a playlist from a file: \(file.tracks.count) songs, \(file.transitions.count) transitions\(replace ? ", replaced" : "")")
        model.show(AppModel.Toast(text: String(localized: "Added “\(mix.title)”", bundle: .app)))
        model.open(.mix(mix.id))
    }
}

extension UTType {
    /// `.songless`, as Info.plist declares it.
    nonisolated static let songlessPlaylist = UTType("dev.openmusic.songless-playlist") ?? UTType(filenameExtension: SharedPlaylist.fileExtension) ?? .data
}

/// Reads a playlist file off the main thread, from wherever it lies (iCloud Drive loads it first).
nonisolated enum PlaylistFileReader {
    enum Outcome: Sendable {
        case shared(SharedPlaylist)
        case list(SongList)
        case problem(String)
    }

    /// - Parameter wasOpened: another app handed the file over, so it may be a copy made for Songless.
    @concurrent static func read(_ url: URL, wasOpened: Bool = false) async -> Outcome {
        let scoped = url.startAccessingSecurityScopedResource()
        defer { if scoped { url.stopAccessingSecurityScopedResource() } }
        let isShared = url.pathExtension.lowercased() == SharedPlaylist.fileExtension
        var data: Data?
        var tooLarge = false
        var coordination: NSError?
        NSFileCoordinator().coordinate(readingItemAt: url, options: .withoutChanges, error: &coordination) { url in
            let size = (try? url.resourceValues(forKeys: [.fileSizeKey]))?.fileSize ?? 0
            tooLarge = size > (isShared ? SharedPlaylist.maxBytes : PlaylistFiles.maxBytes)
            if !tooLarge { data = try? Data(contentsOf: url) }
        }
        // A copy iOS made for Songless isn't needed any more. A file opened in place is the listener's own and stays.
        if wasOpened, PlaylistFiles.isHandedCopy(url, documents: .documentsDirectory) { try? FileManager.default.removeItem(at: url) }
        if tooLarge { return .problem(String(localized: "This file is too large.", bundle: .app)) }
        let name = url.lastPathComponent
        guard let data else { return .problem(String(localized: "Couldn't read \(name).", bundle: .app)) }
        if isShared {
            do {
                return .shared(try SharedPlaylist.read(data))
            } catch {
                return .problem(text(error))
            }
        }
        let text = PlaylistFiles.text(of: data)
        let entries = PlaylistFiles.read(text, fileName: name).filter { !$0.title.isEmpty }
        guard !entries.isEmpty else { return .problem(String(localized: "No songs found in \(name).", bundle: .app)) }
        return .list(SongList(name: PlaylistFiles.name(in: text, fileName: name) ?? "", entries: entries))
    }

    private static func text(_ error: SharedPlaylist.ReadError) -> String {
        switch error {
        case .tooLarge: String(localized: "This file is too large.", bundle: .app)
        case .newerVersion: String(localized: "This playlist was made with a newer Songless. Update Songless to open it.", bundle: .app)
        case .noSongs: String(localized: "This playlist has no songs Songless can use.", bundle: .app)
        case .notAPlaylist: String(localized: "This file isn't a Songless playlist.", bundle: .app)
        }
    }
}

/// Pictures made no larger than needed while they are read, so a huge one can't fill the memory.
nonisolated enum PictureReader {
    static func image(_ data: Data, maxSize: Int) -> CGImage? {
        guard let source = CGImageSourceCreateWithData(data as CFData, nil) else { return nil }
        let options: [CFString: Any] = [
            kCGImageSourceCreateThumbnailFromImageAlways: true,
            // Turned the way it was photographed.
            kCGImageSourceCreateThumbnailWithTransform: true,
            kCGImageSourceThumbnailMaxPixelSize: maxSize,
        ]
        return CGImageSourceCreateThumbnailAtIndex(source, 0, options as CFDictionary)
    }
}

// MARK: Where it shows

/// The sheet of `PlaylistTransfer`, on the root.
struct TransferSheets: ViewModifier {
    @Environment(AppModel.self) private var model

    func body(content: Content) -> some View {
        content.sheet(item: Bindable(model.transfer).sheet) { sheet in
            Group {
                switch sheet {
                case .export(let source): PlaylistExportSheet(source: source)
                case .importing: PlaylistImportSheet()
                case .file(let file): SongFileSheet(file: file)
                case .list(let list): PlaylistImportSheet(opened: list)
                }
            }
            .sheetToasts()
            .environment(\.locale, model.locale)
        }
    }
}

/// "Export Playlist File…" in album, playlist and Songless playlist menus.
struct ExportMenuButton: View {
    let source: ConvertSource
    @Environment(AppModel.self) private var model

    var body: some View {
        Button("Export Playlist File…", systemImage: "square.and.arrow.up.on.square") { model.transfer.sheet = .export(source) }
    }
}

/// "Import…" beside the heading of the Songless playlists in Library.
struct ImportPlaylistButton: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        Button { model.transfer.sheet = .importing } label: {
            Text("Import…")
                .font(.subheadline)
                // 44 points to hit without a taller heading.
                .padding(.vertical, 12)
                .padding(.leading, 20)
                .contentShape(.rect)
        }
        .foregroundStyle(.tint)
        .textCase(nil)
        .padding(.vertical, -12)
        .accessibilityLabel("Import Playlist")
    }
}
