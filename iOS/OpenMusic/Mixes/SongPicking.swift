import OpenMusicCore
import SwiftUI

// MARK: Add Songs

/// "Add Songs" on a Songless playlist: search in your own music and on the services, or pick from what played lately and
/// your liked songs. Each row's plus turns into a check; the sheet stays open until Done.
struct AddSongsSheet: View {
    let mix: Mix
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @State private var text = ""
    /// What the services are asked for: set with Search, not on every letter.
    @State private var asked = ""
    @State private var mine: [Track] = []
    @State private var found: LoadPhase<[Track]> = .loading
    /// Bumped by Try Again.
    @State private var tries = 0
    /// Added in this sheet: tapping the check takes them out again.
    @State private var added: Set<String> = []
    @State private var choice: OwnChoice?
    /// The listener's own songs, the last added first.
    @State private var own: [Track] = []

    private var query: String { text.trimmingCharacters(in: .whitespacesAndNewlines) }

    var body: some View {
        // As it is now, with the songs added here.
        let inside = Set((model.mixes.mix(mix.id) ?? mix).tracks.map(\.id))
        NavigationStack {
            List {
                if query.isEmpty {
                    let recent = recent
                    let liked = liked
                    ownFiles(inside: inside)
                    songs("Recently Played", recent, inside: inside)
                    songs("Liked Songs", liked, inside: inside)
                    if recent.isEmpty, liked.isEmpty { hint("Search for songs to add them to this playlist.") }
                } else {
                    songs("Your Music", mine, inside: inside)
                    services(inside: inside)
                }
            }
            .listStyle(.plain)
            .scrollDismissesKeyboard(.immediately)
            .navigationTitle("Add Songs")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .confirmationAction) { Button("Done") { dismiss() } }
            }
            .searchable(text: $text, placement: .navigationBarDrawer(displayMode: .always), prompt: "Find Songs")
            .onSubmit(of: .search) { asked = query }
        }
        .tint(Color.songless)
        .environment(\.locale, model.locale)
        .modifier(OwnImporter(choice: $choice, mix: mix.id))
        .modifier(OwnSpaceQuestion(active: true))
        .task(id: model.own.version) {
            // While files are copied this changes several times a second.
            if model.own.run != nil { try? await Task.sleep(for: .milliseconds(300)) }
            guard !Task.isCancelled else { return }
            let made = await OwnListing.make(model.own.library, .all, sort: .added, search: "", now: OwnCenter.now)
            own = Array(made.tracks.prefix(Self.ownRows))
        }
        .task(id: query) {
            guard !query.isEmpty else { mine = []; asked = ""; return }
            try? await Task.sleep(for: .milliseconds(250))
            guard !Task.isCancelled else { return }
            // Only what is on this iPhone: typing asks the services nothing.
            let results = await model.yourSongs(query)
            guard !Task.isCancelled else { return }
            mine = Array(Self.unique(results.tracks).prefix(30))
        }
        .task(id: "\(asked)#\(tries)") {
            guard !asked.isEmpty else { return }
            found = .loading
            do {
                let results = try await model.search(asked, scope: .songs)
                found = .loaded(Self.unique(results.tracks))
            } catch {
                guard !Task.isCancelled else { return }
                found = .failed(error.localizedDescription)
            }
        }
        .sensoryFeedback(.impact(weight: .light), trigger: added)
    }

    private static let ownRows = 15

    /// Your Files first: the files chosen here go into this playlist too.
    private func ownFiles(inside: Set<String>) -> some View {
        Section {
            Button { choice = .files } label: { Label("Add Files…", systemImage: "plus") }
            OwnRunRow()
            OwnResultRow(mix: mix.id)
            ForEach(own) { row($0, inside: inside) }
        } header: {
            Text("Your Files")
        }
    }

    /// The songs played last, newest first.
    private var recent: [Track] { Array(Self.unique(model.player.recentlyPlayed.prefix(60).map(\.track)).prefix(15)) }

    /// The songs liked last, the services taking turns.
    private var liked: [Track] {
        let lists = ProviderID.allCases.map { Array(model.likedSongs.tracks($0).prefix(30)) }
        var out: [Track] = []
        for i in 0..<30 { for list in lists where list.indices.contains(i) { out.append(list[i]) } }
        return Array(out.prefix(60))
    }

    /// The chosen songs (never a stand-in), each once.
    private static func unique(_ tracks: [Track]) -> [Track] { Mix.unique(tracks.map(\.chosen).filter(\.isPlayable)) }

    @ViewBuilder
    private func songs(_ title: LocalizedStringKey, _ tracks: [Track], inside: Set<String>) -> some View {
        if !tracks.isEmpty {
            Section {
                ForEach(tracks) { row($0, inside: inside) }
            } header: {
                Text(title)
            }
        }
    }

    private func services(inside: Set<String>) -> some View {
        Section {
            if asked != query {
                Button { asked = query } label: {
                    Label("Search for “\(query)” on your services", systemImage: "magnifyingglass")
                }
            } else {
                switch found {
                case .loading:
                    ProgressView().frame(maxWidth: .infinity)
                case .failed(let message):
                    VStack(alignment: .leading, spacing: 8) {
                        Text(message).foregroundStyle(.secondaryText)
                        Button("Try Again") { tries += 1 }
                    }
                case .loaded(let tracks):
                    if tracks.isEmpty { hint("No songs found.") }
                    ForEach(tracks) { row($0, inside: inside) }
                }
            }
        } header: {
            Text("Search Results")
        }
    }

    private func hint(_ text: LocalizedStringKey) -> some View {
        Text(text).foregroundStyle(.secondaryText).listRowSeparator(.hidden)
    }

    private func row(_ track: Track, inside: Set<String>) -> some View {
        let isIn = inside.contains(track.id)
        let hint: LocalizedStringKey = !isIn ? "Adds it to the playlist"
            : added.contains(track.id) ? "Takes it out of the playlist again" : "Already in this playlist"
        return Button {
            if !isIn {
                model.mixes.add([track], to: mix.id)
                model.lastPlaylist = .mix(mix.id)
                added.insert(track.id)
            } else if added.contains(track.id) {
                model.mixes.remove(track, from: mix.id)
                added.remove(track.id)
            }
        } label: {
            HStack(spacing: 12) {
                SongLabel(track: track)
                Image(systemName: isIn ? "checkmark.circle.fill" : "plus.circle")
                    .font(.title2)
                    .foregroundStyle(isIn ? AnyShapeStyle(.tint) : AnyShapeStyle(.secondaryText))
                    .contentTransition(.symbolEffect(.replace))
                    .frame(width: 44, height: 44)
                    .accessibilityHidden(true)
            }
            .contentShape(.rect)
        }
        .buttonStyle(.plain)
        .accessibilityAddTraits(isIn ? .isSelected : [])
        .accessibilityHint(Text(hint))
    }
}

/// Cover, title, artist and service of a song, for the lists that pick songs.
private struct SongLabel: View {
    let track: Track

    var body: some View {
        HStack(spacing: 12) {
            ArtworkView(artwork: track.artwork, points: 44)
                .frame(width: 44, height: 44)
                .clipShape(.rect(cornerRadius: 6))
            VStack(alignment: .leading, spacing: 3) {
                Text(track.displayTitle).lineLimit(1)
                HStack(spacing: 5) {
                    ServiceTag(provider: track.provider)
                    if !track.artists.isEmpty {
                        Text(track.artistLine).font(.subheadline).foregroundStyle(.secondaryText).lineLimit(1)
                    }
                }
            }
            Spacer(minLength: 4)
        }
    }
}

// MARK: Select Songs

/// The list "Select Songs" picks from.
struct SongSelection: Identifiable {
    enum Source {
        case item(MediaItem)
        case mix(UUID)
        /// A list that loads its pages left first. Nil when it was cancelled.
        case list(@MainActor () async -> AppModel.TrackList?)
    }

    let id = UUID()
    let title: String
    let source: Source
}

/// Several songs of a list at once: into a playlist, next, into the queue or downloaded.
struct SelectSongsSheet: View {
    let selection: SongSelection
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @State private var phase: LoadPhase<[Track]> = .loading
    /// Part of the list didn't load: the sheet says so, and asks before all of it is kept somewhere.
    @State private var isPartial = false
    /// The songs the whole list has, when that is known.
    @State private var total: Int?
    @State private var picked: Set<String> = []

    var body: some View {
        NavigationStack {
            Group {
                switch phase {
                case .loading:
                    ProgressView().controlSize(.large).frame(maxWidth: .infinity, maxHeight: .infinity)
                case .failed(let message):
                    LoadFailedView(message: message) { Task { await load() } }
                case .loaded(let tracks):
                    list(tracks)
                }
            }
            .navigationTitle(picked.isEmpty ? Text("Select Songs") : Text("\(picked.count) selected"))
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("Cancel", role: .cancel) { dismiss() } }
                if case .loaded(let tracks) = phase, !tracks.isEmpty {
                    ToolbarItem(placement: .primaryAction) {
                        let all = picked.count == tracks.count
                        Button(all ? "Select None" : "Select All") { picked = all ? [] : Set(tracks.map(\.id)) }
                    }
                    ToolbarItemGroup(placement: .bottomBar) { actions(tracks.filter { picked.contains($0.id) }) }
                }
            }
        }
        .tint(Color.songless)
        .environment(\.locale, model.locale)
        .modifier(PartialListAlert(active: true))
        .task { await load() }
    }

    private func list(_ tracks: [Track]) -> some View {
        List(selection: $picked) {
            Section {
                ForEach(tracks) { SongLabel(track: $0) }
            } header: {
                VStack(alignment: .leading, spacing: 4) {
                    Text(verbatim: selection.title)
                    if isPartial {
                        Label(AppModel.TrackList.note(loaded: tracks.count, total: total), systemImage: "exclamationmark.triangle.fill")
                            .font(.footnote)
                            .foregroundStyle(.secondaryText)
                    }
                }
            }
        }
        .listStyle(.plain)
        .environment(\.editMode, .constant(.active))
    }

    @ViewBuilder
    private func actions(_ tracks: [Track]) -> some View {
        playlists(tracks)
            .disabled(tracks.isEmpty)
        Spacer()
        Button("Play Next", systemImage: "text.line.first.and.arrowtriangle.forward") { done { model.playNext(tracks) } }
            .disabled(tracks.isEmpty)
        Spacer()
        Button("Add to Queue", systemImage: "text.line.last.and.arrowtriangle.forward") { done { model.addToQueue(tracks) } }
            .disabled(tracks.isEmpty)
        RemoteQueueMenu(tracks: tracks) { done {} }
        Spacer()
        // The listener's own files are here already.
        let downloadable = CollectionDownloads.downloadable(tracks)
        if tracks.isEmpty || !downloadable.isEmpty {
            Button("Download", systemImage: "arrow.down.circle") { keep(tracks) { download(downloadable) } }
                .disabled(tracks.isEmpty)
        }
        if case .mix(let id) = selection.source {
            Spacer()
            Button("Remove from This Playlist", systemImage: "trash", role: .destructive) { done { remove(tracks, from: id) } }
                .disabled(tracks.isEmpty)
        }
    }

    private func playlists(_ tracks: [Track]) -> some View {
        // A service's playlist holds only that service's songs.
        let service = tracks.first?.provider
        let own = tracks.allSatisfy { $0.provider == service } ? service.flatMap { model.editablePlaylists[$0] } ?? [] : []
        return Menu {
            Button("New Playlist…", systemImage: "plus") { keep(tracks) { newPlaylist(tracks) } }
            if !model.mixesToAddTo.isEmpty {
                Section("Songless Playlists") {
                    ForEach(model.mixesToAddTo) { mix in
                        Button(mix.title) { keep(tracks) { model.add(tracks, toMix: mix.id) } }
                    }
                }
            }
            if let service, !own.isEmpty {
                Section(String(localized: "Your \(service.displayName) Playlists", bundle: .app)) {
                    ForEach(own) { playlist in
                        Button(playlist.title) { keep(tracks) { add(tracks, to: playlist) } }
                    }
                }
            }
        } label: {
            Label("Add to Playlist", systemImage: "text.badge.plus")
        }
    }

    private func done(_ action: () -> Void) {
        action()
        dismiss()
    }

    /// For a playlist or a download: all songs of a list that didn't load in full are taken only after the question.
    private func keep(_ tracks: [Track], _ action: @escaping () -> Void) {
        guard isPartial, case .loaded(let all) = phase, tracks.count == all.count else { return done(action) }
        Task {
            if await model.confirmed(AppModel.TrackList(tracks: tracks, isPartial: true, total: total)) { done(action) }
        }
    }

    private func newPlaylist(_ tracks: [Track]) {
        let model = model
        // After this sheet has gone: the next one wouldn't show while it is still leaving.
        Task {
            try? await Task.sleep(for: .milliseconds(600))
            model.newMix(tracks: tracks)
        }
    }

    private func add(_ tracks: [Track], to playlist: Playlist) {
        let model = model
        Task { await model.add(tracks, toServicePlaylist: playlist) }
    }

    private func download(_ tracks: [Track]) {
        model.downloads.download(tracks)
        model.show(AppModel.Toast(text: tracks.count == 1 ? String(localized: "Downloading 1 song", bundle: .app)
                                                          : String(localized: "Downloading \(tracks.count) songs", bundle: .app),
                                  symbol: "arrow.down.circle"))
    }

    private func remove(_ tracks: [Track], from mix: UUID) {
        model.remove(tracks, fromMix: mix)
    }

    private func load() async {
        phase = .loading
        switch selection.source {
        case .mix(let id):
            phase = .loaded(model.mixes.mix(id)?.tracks ?? [])
        case .item(let item):
            show(await model.allTracks(for: item))
        case .list(let songs):
            show(await songs())
        }
    }

    private func show(_ list: AppModel.TrackList?) {
        // Closed meanwhile.
        guard !Task.isCancelled else { return }
        guard let list else {
            phase = .failed(String(localized: "Couldn't load the songs.", bundle: .app))
            return
        }
        isPartial = list.isPartial
        total = list.total
        phase = .loaded(Mix.unique(list.tracks))
    }
}
