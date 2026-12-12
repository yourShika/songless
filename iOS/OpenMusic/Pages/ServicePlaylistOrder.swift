import SwiftUI
import OpenMusicCore

/// Edit Order for one of the listener's own YouTube Music or Spotify playlists: the whole list, fresh from the
/// service, with drag handles. Each move is saved on the service at once; a failed one goes back.
struct ServicePlaylistOrderSheet: View {
    let playlist: Playlist
    /// The order when the sheet closes, after at least one move went through.
    var onDone: ([Track]) -> Void
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @State private var tracks: [Track] = []
    @State private var loading = true
    @State private var failure: String?
    @State private var saving = false
    @State private var moved = false

    /// YouTube caps a playlist at 5,000 songs, 100 a page.
    private static let pageLimit = 60

    var body: some View {
        NavigationStack {
            Group {
                if loading {
                    ProgressView().frame(maxWidth: .infinity, maxHeight: .infinity)
                } else if let failure {
                    ContentUnavailableView("Couldn’t Load the Playlist", systemImage: "exclamationmark.triangle", description: Text(failure))
                } else {
                    List {
                        Section {
                            ForEach(Array(tracks.enumerated()), id: \.offset) { _, track in
                                HStack(spacing: 12) {
                                    ArtworkView(artwork: track.artwork, points: 40)
                                        .frame(width: 40, height: 40)
                                        .clipShape(.rect(cornerRadius: 5))
                                    VStack(alignment: .leading, spacing: 2) {
                                        Text(verbatim: track.displayTitle).font(.body).lineLimit(1)
                                        Text(verbatim: track.artistLine).font(.footnote).foregroundStyle(.secondary).lineLimit(1)
                                    }
                                }
                            }
                            .onMove(perform: move)
                        } footer: {
                            Text("Drag a song by its handle. Each move is saved on \(playlist.provider.displayName) right away.")
                        }
                    }
                    .environment(\.editMode, .constant(.active))
                    .disabled(saving)
                }
            }
            .navigationTitle("Edit Order")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .confirmationAction) {
                    if saving { ProgressView() } else { Button("Done") { dismiss() } }
                }
            }
        }
        .task { await load() }
        .onDisappear { if moved { onDone(tracks) } }
    }

    private func load() async {
        guard let provider = model.provider(playlist.provider) else { failure = ProviderError.notFound.localizedDescription; loading = false; return }
        do {
            let detail = try await provider.uncachedPlaylist(id: playlist.providerID)
            var all = detail.tracks
            var token = detail.continuation
            var pages = 0
            while let next = token, pages < Self.pageLimit {
                let page = try await provider.uncachedPlaylistTracks(continuation: next)
                all += page.items
                token = page.continuation
                pages += 1
            }
            tracks = all
        } catch {
            failure = error.localizedDescription
        }
        loading = false
    }

    private func move(_ source: IndexSet, _ destination: Int) {
        guard source.count == 1, let from = source.first else { return }
        // onMove's destination counts in the list before the move.
        let to = destination > from ? destination - 1 : destination
        guard to != from else { return }
        let before = tracks
        let track = tracks[from]
        withAnimation { tracks.move(fromOffsets: source, toOffset: destination) }
        saving = true
        Task {
            if await model.move(track, inServicePlaylist: playlist, from: from, to: to) {
                moved = true
            } else {
                withAnimation { tracks = before }
            }
            saving = false
        }
    }
}
