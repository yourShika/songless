import OpenMusicCore
import SwiftUI

/// Export Playlist File…: the playlist as a `.songless` file for somebody else's Songless, as M3U8 or as CSV, each
/// handed to the share sheet (Messages, AirDrop, Save to Files).
struct PlaylistExportSheet: View {
    let source: ConvertSource
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @State private var files: [PlaylistExport.File] = []
    @State private var title = ""
    @State private var detail = ""
    @State private var problem: String?

    var body: some View {
        NavigationStack {
            Group {
                if let problem {
                    TileUnavailableView(title: "Can't Export", symbol: "exclamationmark.triangle.fill", color: .orange, message: Text(verbatim: problem))
                } else if files.isEmpty {
                    VStack(spacing: 18) {
                        ProgressView()
                        Text("Loading the songs…").foregroundStyle(.secondaryText)
                    }
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
                } else {
                    list
                }
            }
            .navigationTitle("Export Playlist")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("Done") { dismiss() } }
            }
        }
        .tint(Color.songless)
        .presentationDetents([.medium, .large])
        .task { await prepare() }
    }

    private var list: some View {
        List {
            Section {
                VStack(alignment: .leading, spacing: 4) {
                    Text(verbatim: title).font(.headline)
                    Text(verbatim: detail).font(.subheadline).foregroundStyle(.secondaryText)
                }
                .padding(.vertical, 2)
            }
            Section {
                ForEach(files) { file in
                    ShareLink(item: file.url) {
                        HStack(spacing: 12) {
                            ColorTile(symbol: file.kind.symbol, color: file.kind.color, size: 34)
                            VStack(alignment: .leading, spacing: 2) {
                                Text(file.kind.title).foregroundStyle(.primary)
                                Text(file.kind.note).font(.footnote).foregroundStyle(.secondaryText)
                            }
                            Spacer(minLength: 0)
                            Image(systemName: "square.and.arrow.up").foregroundStyle(.tint)
                        }
                    }
                }
            } footer: {
                Text("The files hold names and links, no music.")
            }
        }
    }

    private func prepare() async {
        guard files.isEmpty, problem == nil else { return }
        var mix: Mix
        var note: String?
        switch source {
        case .mix(let id):
            guard let own = model.mixes.mix(id) else { return dismiss() }
            mix = own
        case .item(let item):
            guard let list = await model.allTracks(for: item) else {
                if !Task.isCancelled { problem = String(localized: "Couldn't load the songs.", bundle: .app) }
                return
            }
            // A service's playlist goes out as a Songless playlist of its own.
            mix = Mix(title: item.title, tracks: list.tracks)
            if list.isPartial { note = AppModel.TrackList.note(loaded: list.tracks.count, total: list.total) }
        case .list:
            return dismiss()
        }
        guard !mix.tracks.isEmpty else {
            problem = String(localized: "This playlist has no songs.", bundle: .app)
            return
        }
        let settings = model.playback.settings
        let shared = SharedPlaylist(mix, flow: settings.isFlowOn(mix.context), songs: settings.transitions, pairs: settings.pairTransitions,
                                    match: model.sharedMatch(of:))
        do {
            let made = try await PlaylistExport.write(shared, name: mix.title, entries: mix.tracks.map { PlaylistFileEntry($0, match: model.sharedMatch(of: $0)) })
            guard !Task.isCancelled else { return }
            title = mix.title
            let without = shared.notIncluded > 0 ? String(localized: "\(shared.notIncluded) of your files aren't included", bundle: .app) : nil
            let transitions = shared.transitionsLeftOut ? String(localized: "Transitions with your files aren't included.", bundle: .app) : nil
            detail = [mix.summary, note, without, transitions].compactMap { $0 }.joined(separator: "\n")
            files = made
            diag("transfer", "export files ready: \(mix.tracks.count) songs, \(shared.transitions.count) transitions")
        } catch {
            problem = error.localizedDescription
        }
    }
}

nonisolated enum PlaylistExport {
    enum Kind: String, CaseIterable, Sendable {
        case songless, m3u8, csv

        var title: LocalizedStringKey {
            switch self {
            case .songless: "Songless Playlist"
            case .m3u8: "M3U8 Playlist"
            case .csv: "CSV Spreadsheet"
            }
        }

        var note: LocalizedStringKey {
            switch self {
            case .songless: "For somebody else's Songless: with cover, description and transitions."
            case .m3u8: "For other players: names and links."
            case .csv: "For Excel, Numbers and other services."
            }
        }

        var symbol: String {
            switch self {
            case .songless: "music.note.list"
            case .m3u8: "list.bullet"
            case .csv: "tablecells"
            }
        }

        @MainActor var color: Color {
            switch self {
            case .songless: .songless
            case .m3u8: .indigo
            case .csv: .green
            }
        }
    }

    struct File: Identifiable, Sendable {
        let kind: Kind
        let url: URL
        var id: String { kind.rawValue }
    }

    /// Writes all three into a folder of their own (the share sheet hands the file on by its name). What earlier exports
    /// left is cleared first, once it is an hour old: an app may still be reading it.
    @concurrent static func write(_ shared: SharedPlaylist, name: String, entries: [PlaylistFileEntry]) async throws -> [File] {
        let files = FileManager.default
        let base = files.temporaryDirectory.appending(path: "Playlist Export", directoryHint: .isDirectory)
        for old in (try? files.contentsOfDirectory(at: base, includingPropertiesForKeys: [.contentModificationDateKey])) ?? [] {
            let date = (try? old.resourceValues(forKeys: [.contentModificationDateKey]))?.contentModificationDate ?? .distantPast
            if date < Date(timeIntervalSinceNow: -3600) { try? files.removeItem(at: old) }
        }
        let folder = base.appending(path: UUID().uuidString, directoryHint: .isDirectory)
        try files.createDirectory(at: folder, withIntermediateDirectories: true)
        return try Kind.allCases.map { kind in
            let data = switch kind {
            case .songless: try shared.encoded()
            case .m3u8: Data(PlaylistFiles.writeM3U8(name: name, entries: entries).utf8)
            case .csv: PlaylistFiles.csvData(entries)
            }
            let ending = kind == .songless ? SharedPlaylist.fileExtension : kind.rawValue
            let url = folder.appending(path: PlaylistFiles.safeFileName(name) + "." + ending, directoryHint: .notDirectory)
            try data.write(to: url)
            return File(kind: kind, url: url)
        }
    }
}
