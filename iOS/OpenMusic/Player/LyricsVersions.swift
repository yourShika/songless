import OpenMusicCore
import SwiftUI

// Another version of a song's lyrics: every one LRCLIB has, the ones as long as the song first. Windows:
// Controls/LyricsVersionsDialog.cs.

enum LyricsVersions {
    /// `sample`: runs with sample data ask nobody.
    static func client(sample: Bool) -> LRCLibClient {
        guard sample else { return LRCLibClient() }
        return LRCLibClient { request in
            let path = request.url?.path ?? ""
            let one = Int(path.split(separator: "/").last ?? "")
            let records = Self.samples.filter { one == nil || $0["id"] as? Int == one }
            let body: Any = one == nil ? records : records.first ?? [:]
            return (records.isEmpty ? 404 : 200, try JSONSerialization.data(withJSONObject: body))
        }
    }

    /// Neutral lines for the screenshots.
    private nonisolated static var samples: [[String: Any]] {
        func synced(_ step: Int) -> String {
            (0..<24).map { i in String(format: "[%02d:%02d.00]Test line number \(i + 1)", (i * step + 6) / 60, (i * step + 6) % 60) }.joined(separator: "\n")
        }
        return [
            ["id": 101, "trackName": "Sample Song", "artistName": "Sample Artist", "albumName": "Sample Album", "duration": 214, "syncedLyrics": synced(7)],
            ["id": 102, "trackName": "Sample Song (Live)", "artistName": "Sample Artist", "albumName": "Live Sample", "duration": 251, "syncedLyrics": synced(9)],
            ["id": 103, "trackName": "Sample Song", "artistName": "Sample Artist", "duration": 213, "plainLyrics": "First test line\nSecond test line\nThird test line"],
        ]
    }

    /// The song's name without "(Official Video)" and the artist in front of it.
    static func names(_ track: Track) -> (title: String, artist: String) {
        let artist = track.artists.first?.name ?? ""
        var title = TitleNoise.clean(track.title)
        if let dash = title.range(of: " - "), !artist.isEmpty, title[..<dash.lowerBound].localizedCaseInsensitiveContains(artist) {
            title = String(title[dash.upperBound...])
        }
        return (title, artist)
    }
}

struct LyricsVersionsSheet: View {
    let track: Track
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @State private var query = ""
    @State private var results: [LRCLibClient.Record] = []
    @State private var state: LoadState = .loading
    /// Counted up by Search.
    @State private var search = 0

    private enum LoadState: Equatable { case loading, done, failed(String) }

    private var choice: LyricsChoice? { LyricsChoice(model.lyricsRecord(track)?.choice) }

    var body: some View {
        NavigationStack {
            List {
                Section {
                    row(title: Text("Automatic"), detail: Text("What Songless finds by itself"), selected: choice == nil) { pick(nil) }
                    row(title: Text("No Lyrics for This Song"), detail: nil, selected: choice == .off) { pick(.off) }
                }
                Section {
                    switch state {
                    case .loading:
                        ProgressView().frame(maxWidth: .infinity)
                    case .failed(let why):
                        VStack(alignment: .leading, spacing: 8) {
                            Text(verbatim: why).foregroundStyle(.secondaryText)
                            Button("Try Again") { search += 1 }
                        }
                    case .done where results.isEmpty:
                        Text("No lyrics found. Try other words.").foregroundStyle(.secondaryText)
                    case .done:
                        ForEach(results, id: \.id) { record in version(record) }
                    }
                } header: {
                    Text("Found on LRCLIB")
                } footer: {
                    Text("Your choice and the timing are remembered for this song, also on your other devices when they are connected through Songless Hub.")
                }
            }
            .searchable(text: $query, placement: .navigationBarDrawer(displayMode: .always), prompt: Text("Title and artist"))
            .onSubmit(of: .search) { search += 1 }
            .navigationTitle("Choose Lyrics")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .confirmationAction) { Button("Done") { dismiss() } }
            }
        }
        .task(id: search) { await load() }
    }

    private func load() async {
        state = .loading
        let client = LyricsVersions.client(sample: model.options.mock || model.options.demo)
        let typed = query.trimmingCharacters(in: .whitespacesAndNewlines)
        do {
            let found: [LRCLibClient.Record]
            if typed.isEmpty {
                let (title, artist) = LyricsVersions.names(track)
                let exact = try await client.search(title: title, artist: artist)
                // Not under that artist: under any.
                found = exact.isEmpty ? try await client.search(text: "\(artist) \(title)") : exact
            } else {
                found = try await client.search(text: typed)
            }
            guard !Task.isCancelled else { return }
            results = LRCLibClient.choices(in: found, duration: model.player.current?.id == track.id ? model.player.duration ?? track.duration : track.duration)
            state = .done
        } catch {
            guard !Task.isCancelled else { return }
            state = .failed(error.localizedDescription)
        }
    }

    private func pick(_ choice: LyricsChoice?, _ record: LRCLibClient.Record? = nil) {
        model.chooseLyrics(choice, record: record, for: track)
        dismiss()
    }

    private func version(_ record: LRCLibClient.Record) -> some View {
        let lines = (record.syncedLyrics.map { LRCLibClient.parseLRC($0).map(\.text) } ?? record.plainLyrics?.components(separatedBy: .newlines) ?? [])
            .filter { !$0.trimmingCharacters(in: .whitespaces).isEmpty }
        let synced = !(record.syncedLyrics ?? "").isEmpty
        let names = [record.artistName, record.albumName].compactMap { $0 }.filter { !$0.isEmpty }.joined(separator: " · ")
        return row(title: Text(verbatim: record.trackName ?? ""), detail: Text(verbatim: names), selected: choice == .lrclib(record.id),
                   badge: synced ? Text("Synced") : Text("Text Only"), length: record.duration, preview: lines.prefix(2).joined(separator: "\n")) {
            pick(.lrclib(record.id), record)
        }
    }

    private func row(title: Text, detail: Text?, selected: Bool, badge: Text? = nil, length: TimeInterval? = nil, preview: String = "",
                     action: @escaping () -> Void) -> some View {
        Button(action: action) {
            HStack(alignment: .top, spacing: 12) {
                VStack(alignment: .leading, spacing: 3) {
                    title.foregroundStyle(.primary)
                    if let detail { detail.font(.footnote).foregroundStyle(.secondaryText) }
                    if !preview.isEmpty {
                        Text(verbatim: preview).font(.footnote.italic()).foregroundStyle(.secondaryText).lineLimit(2).padding(.top, 2)
                    }
                }
                Spacer(minLength: 8)
                VStack(alignment: .trailing, spacing: 3) {
                    if let length, length > 0 { Text(verbatim: Scrubber.format(length)).font(.footnote.monospacedDigit()).foregroundStyle(.secondaryText) }
                    if let badge { badge.font(.caption2.weight(.semibold)).foregroundStyle(.secondaryText) }
                    if selected { Image(systemName: "checkmark").fontWeight(.semibold).foregroundStyle(.tint) }
                }
            }
            .contentShape(.rect)
        }
        .buttonStyle(.plain)
        .accessibilityAddTraits(selected ? .isSelected : [])
    }
}
