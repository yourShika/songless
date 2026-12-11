import OpenMusicCore
import SwiftUI

extension LibraryKind {
    var title: String {
        switch self {
        case .likedSongs: String(localized: "Liked Songs", bundle: .app)
        case .songs: String(localized: "Songs", bundle: .app)
        case .albums: String(localized: "Albums", bundle: .app)
        case .artists: String(localized: "Artists", bundle: .app)
        case .playlists: String(localized: "Playlists", bundle: .app)
        case .recentlyPlayed: String(localized: "Recently Played", bundle: .app)
        }
    }

    /// The title of the empty list ("No Albums").
    var emptyTitle: LocalizedStringKey {
        switch self {
        case .likedSongs: "No Liked Songs"
        case .songs: "No Songs"
        case .albums: "No Albums"
        case .artists: "No Artists"
        case .playlists: "No Playlists"
        case .recentlyPlayed: "Nothing Played Yet"
        }
    }

    var symbol: String {
        switch self {
        case .likedSongs: "heart.fill"
        case .songs: "music.note"
        case .albums: "opticaldisc.fill"
        case .artists: "person.2.fill"
        case .playlists: "music.note.list"
        case .recentlyPlayed: "clock.fill"
        }
    }

    /// Each kind's tile color in Library.
    var tint: Color {
        switch self {
        case .likedSongs: .pink
        case .songs: .songless
        case .albums: .orange
        case .artists: .purple
        case .playlists: .indigo
        case .recentlyPlayed: .teal
        }
    }
}

struct LibraryTab: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        NavigationStack(path: model.path(.library)) {
            Group {
                if model.libraryProviders.isEmpty {
                    SignedOutLibrary().background { SonglessBackdrop(artwork: model.player.current?.artwork) }
                } else {
                    LibraryHome()
                }
            }
            .navigationTitle("Library")
            // The large title and the account button share one row, as in Music.
            .toolbarTitleDisplayMode(.inlineLarge)
            .toolbar { ToolbarItem(placement: .topBarTrailing) { AccountButton() } }
            .openMusicDestinations()
        }
    }
}

private struct SignedOutLibrary: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        ScrollView {
            VStack(spacing: 28) {
                TileUnavailableView(title: "Your Library", symbol: "music.note.house.fill", color: .songless,
                                    message: Text("Sign in to YouTube Music, Spotify or SoundCloud to see your liked songs, playlists, albums and artists here.")) {
                    // Every service that has a library, not just one.
                    VStack(spacing: 10) {
                        ForEach(model.providers.filter { $0.capabilities.contains(.library) }, id: \.id) { provider in
                            Button {
                                model.signInProvider = provider.id
                            } label: {
                                Label { Text("Sign In to \(provider.id.displayName)") } icon: { ServiceMark(id: provider.id, size: 16) }
                                    .frame(maxWidth: 260)
                            }
                            .buttonStyle(.glassProminent)
                            .tint(Color.songless)
                        }
                    }
                }
                .padding(.top, 24)
                if !model.downloads.songs.isEmpty {
                    NavigationLink(value: Route.downloads) { DownloadsRow.label(model) }
                        .buttonStyle(.plain)
                        .padding(.horizontal, Metrics.gutter)
                }
                SignedOutMixes()
                RecentlyPlayedShelf()
            }
        }
    }
}

private struct LibraryHome: View {
    @Environment(AppModel.self) private var model
    @State private var recentFromServices: [MediaItem] = []

    var body: some View {
        List {
            Section {
                ForEach([LibraryKind.likedSongs, .playlists, .albums, .artists, .songs], id: \.self) { kind in
                    NavigationLink(value: Route.library(kind)) {
                        HStack(spacing: 14) {
                            ColorTile(symbol: kind.symbol, color: kind.tint)
                            Text(kind.title).font(.title3.weight(.medium))
                        }
                        .padding(.vertical, 3)
                    }
                    .listRowBackground(Color.clear)
                }
                DownloadsRow()
            }
            MixSection()
            Section {
                RecentlyPlayedShelf(fromServices: recentFromServices)
                    .listRowInsets(EdgeInsets())
                    .listRowSeparator(.hidden)
                    .listRowBackground(Color.clear)
            }
        }
        .listStyle(.plain)
        .songlessBackdrop(model.player.current?.artwork)
        .task(id: model.refreshTick) { recentFromServices = await RecentlyPlayedShelf.load(model) }
    }
}

/// Albums, playlists and songs played lately: this device's own history first, then what the signed-in services
/// remember (YouTube Music's history, Spotify's recently played), so a new install isn't empty. Works signed out.
private struct RecentlyPlayedShelf: View {
    /// What the services remember (`RecentlyPlayedShelf.load`), after this device's own history.
    var fromServices: [MediaItem] = []
    @Environment(AppModel.self) private var model

    var body: some View {
        let recent = recentItems
        if !recent.isEmpty {
            VStack(alignment: .leading, spacing: 12) {
                // The albums and playlists heard lately; every single song is in the History tab.
                SectionHeader(title: String(localized: "Recently Played", bundle: .app)) {
                    Button("History") { model.tab = .history }
                        .font(.body.weight(.semibold))
                }
                Carousel { ForEach(recent) { MediaCard(item: $0, width: 150) } }
            }
            .padding(.top, 24)
            .padding(.bottom, 12)
        }
    }

    /// The signed-in services' recently played, first page each, through the page cache.
    static func load(_ model: AppModel) async -> [MediaItem] {
        let providers = model.libraryProviders
        guard !providers.isEmpty else { return [] }
        // When every service failed (offline), nothing is cached, so the next visit asks again.
        let items = try? await model.cached("library:recent") {
            var items: [MediaItem] = []
            var failure: (any Error)?
            var answered = false
            for provider in providers {
                do {
                    items += try await provider.library(.recentlyPlayed, continuation: nil).items
                    answered = true
                } catch {
                    failure = failure ?? error
                }
            }
            if !answered, let failure { throw failure }
            return items
        }
        return items ?? []
    }

    private var recentItems: [MediaItem] {
        var seen = Set<String>()
        var out: [MediaItem] = []
        func add(_ item: MediaItem) {
            if out.count < 12, seen.insert(item.id).inserted { out.append(item) }
        }
        for played in model.player.listeningHistory {
            if let context = played.context, let id = context.id, let provider = context.provider, context.kind == .album {
                add(.album(Album(providerID: id, provider: provider, title: context.title, artists: played.track.artists, artwork: played.track.artwork)))
            } else if let context = played.context, let id = context.id, let provider = context.provider, context.kind == .playlist {
                add(.playlist(Playlist(providerID: id, provider: provider, title: context.title, artwork: played.track.artwork)))
            } else {
                add(.track(played.track))
            }
        }
        for item in fromServices {
            // A song the service remembers shows as its album when it names one, as Apple Music does.
            if case .track(let track) = item, let ref = track.album, let id = ref.id {
                add(.album(Album(providerID: id, provider: track.provider, title: ref.title, artists: track.artists, artwork: track.artwork)))
            } else {
                add(item)
            }
        }
        return out
    }
}

/// One library list, merged across signed-in services, loading more pages as it scrolls: a header with the kind's
/// tile on a wash of its color, songs as rows, albums and playlists as a grid of covers, artists as portraits.
struct LibraryListPage: View {
    let kind: LibraryKind
    @Environment(AppModel.self) private var model
    @Environment(\.colorScheme) private var scheme
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var items: [MediaItem] = []
    @State private var continuations: [ProviderID: String] = [:]
    @State private var phase: LoadPhase<Void> = .loading
    @State private var loadingMore = false
    /// Find, sort and the one service to show: all on this page, the list itself stays as the service sent it.
    @State private var filter = ""
    @State private var sort: LibrarySort = .recent
    @State private var onlyService: ProviderID?

    enum LibrarySort: Hashable { case recent, title, artist }

    var body: some View {
        Group {
            switch phase {
            case .loading:
                ProgressView().controlSize(.large).frame(maxWidth: .infinity, maxHeight: .infinity)
            case .failed(let message):
                LoadFailedView(message: message) { Task { await reload() } }
            case .loaded:
                if items.isEmpty {
                    TileUnavailableView(title: kind.emptyTitle, symbol: kind.symbol, color: kind.tint, message: Text(emptyMessage))
                } else {
                    page
                }
            }
        }
        .background { ColorWash(color: kind.tint) }
        .environment(\.isInLibrary, true)
        .navigationTitle(kind.title)
        .navigationBarTitleDisplayMode(.inline)
        .searchable(text: $filter, placement: .navigationBarDrawer(displayMode: .automatic), prompt: Text("Find in \(kind.title)"))
        .toolbar {
            ToolbarItem(placement: .topBarTrailing) {
                Menu {
                    Picker("Sort By", selection: $sort) {
                        Text("Recently Added").tag(LibrarySort.recent)
                        Text(kind == .artists ? "Name" : "Title").tag(LibrarySort.title)
                        if kind != .artists && kind != .playlists { Text("Artist").tag(LibrarySort.artist) }
                    }
                    if allServices.count > 1 {
                        Picker("Service", selection: $onlyService) {
                            Text("All Services").tag(ProviderID?.none)
                            ForEach(allServices, id: \.self) { Text(verbatim: $0.displayName).tag(Optional($0)) }
                        }
                    }
                } label: {
                    Image(systemName: sort == .recent && onlyService == nil ? "line.3.horizontal.decrease" : "line.3.horizontal.decrease.circle.fill")
                }
                .accessibilityLabel("Sort and Filter")
            }
        }
        .refreshable { await reload() }
        .task(id: model.refreshTick) { await reload() }
    }

    /// The items as shown: found, from the chosen service, in the chosen order.
    private var shown: [MediaItem] {
        let words = filter.trimmingCharacters(in: .whitespaces)
        var list = items.filter { item in
            (onlyService == nil || item.provider == onlyService)
                && (words.isEmpty || item.title.localizedStandardContains(words)
                    || item.displayTitle.localizedStandardContains(words) || (item.subtitle ?? "").localizedStandardContains(words))
        }
        switch sort {
        case .recent: break
        case .title: list.sort { $0.displayTitle.localizedStandardCompare($1.displayTitle) == .orderedAscending }
        case .artist: list.sort { ($0.subtitle ?? "").localizedStandardCompare($1.subtitle ?? "") == .orderedAscending }
        }
        return list
    }

    private var tracks: [Track] { shown.compactMap { if case .track(let t) = $0 { t } else { nil } } }
    private var context: PlaybackContext { PlaybackContext(kind: kind == .likedSongs ? .likedSongs : .library, title: kind.title) }
    private var allServices: [ProviderID] { ProviderID.allCases.filter { id in items.contains { $0.provider == id } } }
    private var services: [ProviderID] { onlyService.map { [$0] } ?? allServices }

    private var page: some View {
        let tracks = tracks
        let items = shown
        let tags = services.count > 1
        return ScrollView {
            LazyVStack(alignment: .leading, spacing: 0) {
                header(tracks)
                switch kind {
                case .albums, .playlists:
                    LazyVGrid(columns: [GridItem(.adaptive(minimum: 150), spacing: 16, alignment: .top)], alignment: .leading, spacing: 22) {
                        ForEach(Array(items.enumerated()), id: \.element.id) { i, item in
                            gridCard(item, tags: tags).onAppear { if i == items.count - 1 { Task { await loadMore() } } }
                        }
                    }
                    .padding(.horizontal, Metrics.gutter)
                case .artists:
                    LazyVGrid(columns: [GridItem(.adaptive(minimum: 104), spacing: 14, alignment: .top)], spacing: 22) {
                        ForEach(Array(items.enumerated()), id: \.element.id) { i, item in
                            if case .artist(let artist) = item {
                                ArtistCircle(artist: artist, size: 104).onAppear { if i == items.count - 1 { Task { await loadMore() } } }
                            }
                        }
                    }
                    .padding(.horizontal, Metrics.gutter)
                default:
                    ForEach(Array(items.enumerated()), id: \.element.id) { i, item in
                        row(item, tracks: tracks, tags: tags)
                            .padding(.horizontal, Metrics.gutter)
                            .padding(.vertical, 5)
                            .onAppear { if i == items.count - 1 { Task { await loadMore() } } }
                    }
                }
                if loadingMore { ProgressView().frame(maxWidth: .infinity).padding() }
            }
            .padding(.bottom, 32)
        }
        .collapsingTitle(kind.title, after: 70)
    }

    /// The kind's tile, its name large, how many and from where, and Play / Shuffle for song lists.
    private func header(_ tracks: [Track]) -> some View {
        VStack(alignment: .leading, spacing: 16) {
            HStack(spacing: 16) {
                ColorTile(symbol: kind.symbol, color: kind.tint, size: 72)
                VStack(alignment: .leading, spacing: 4) {
                    Text(kind.title)
                        .font(.largeTitle.bold())
                        .lineLimit(2)
                        .minimumScaleFactor(0.7)
                        .accessibilityAddTraits(.isHeader)
                    HStack(spacing: 6) {
                        ForEach(services, id: \.self) { ServiceMark(id: $0, size: 16) }
                        Text(countLine)
                            .font(.subheadline.weight(.semibold))
                            .foregroundStyle(.secondaryText)
                    }
                }
            }
            if !tracks.isEmpty {
                TintedPlayButtons(
                    tint: PageTint(palette: nil, scheme: scheme),
                    isCurrentPlaying: model.player.currentContext == context && model.player.isPlaying,
                    play: {
                        if model.player.currentContext == context { model.player.togglePlayPause() } else { model.play(tracks, from: context) }
                    },
                    shuffle: { model.play(tracks, shuffled: true, from: context) }
                )
            }
        }
        .padding(.horizontal, Metrics.gutter)
        .padding(.top, 8)
        .padding(.bottom, 22)
    }

    /// "120 songs", "24 albums", once every page is in.
    private var countLine: String {
        guard continuations.isEmpty else { return "" }
        let n = items.count
        switch kind {
        case .likedSongs, .songs, .recentlyPlayed: return String(localized: "\(n) songs", bundle: .app)
        case .albums: return String(localized: "\(n) albums", bundle: .app)
        case .artists: return String(localized: "\(n) artists", bundle: .app)
        case .playlists: return String(localized: "\(n) playlists", bundle: .app)
        }
    }

    @ViewBuilder
    private func gridCard(_ item: MediaItem, tags: Bool) -> some View {
        switch item {
        case .album(let album):
            ReleaseCard(album: album, showsServices: tags, subtitle: album.artistLine, width: 150)
        default:
            MediaCard(item: item, width: 150)
        }
    }

    @ViewBuilder
    private func row(_ item: MediaItem, tracks: [Track], tags: Bool) -> some View {
        switch item {
        case .track(let track):
            SongRow(track: track, subtitle: track.artistLine, service: tags ? track.provider : nil) {
                let index = tracks.firstIndex { $0.id == track.id } ?? 0
                model.play(tracks, startAt: index, from: context)
            }
        default:
            if let route = item.route {
                NavigationLink(value: route) {
                    HStack(spacing: 12) {
                        ArtworkView(artwork: item.artwork, points: 56, placeholder: kind.symbol).frame(width: 56, height: 56).clipShape(.rect(cornerRadius: 8))
                        VStack(alignment: .leading, spacing: 2) {
                            Text(item.title).lineLimit(1)
                            if let subtitle = item.subtitle { Text(subtitle).font(.subheadline).foregroundStyle(.secondaryText).lineLimit(1) }
                        }
                        Spacer(minLength: 0)
                    }
                    .contentShape(.rect)
                }
                .buttonStyle(.plain)
                .contextMenu { ItemMenu(item: item) }
            }
        }
    }

    private var emptyMessage: LocalizedStringKey {
        switch kind {
        case .likedSongs: "Songs you like show up here."
        case .playlists: "Playlists you make or save show up here."
        default: "Things you add to your library show up here."
        }
    }

    private func reload() async {
        let providers = model.libraryProviders
        let tasks = providers.map { provider in (provider.id, Task { try await provider.library(kind, continuation: nil) }) }
        var merged: [MediaItem] = []
        var next: [ProviderID: String] = [:]
        var firstError: (any Error)?
        for (id, task) in tasks {
            do {
                let page = try await task.value
                merged += page.items
                if let c = page.continuation { next[id] = c }
            } catch {
                firstError = firstError ?? error
            }
        }
        if merged.isEmpty, let firstError, !(firstError is CancellationError) {
            phase = .failed(firstError.localizedDescription)
            return
        }
        items = merged
        continuations = next
        phase = .loaded(())
    }

    private func loadMore() async {
        guard !loadingMore, let (id, token) = continuations.first, let provider = model.provider(id) else { return }
        loadingMore = true
        defer { loadingMore = false }
        guard let page = try? await provider.library(kind, continuation: token) else {
            continuations[id] = nil
            return
        }
        let seen = Set(items.map(\.id))
        items += page.items.filter { !seen.contains($0.id) }
        continuations[id] = page.continuation
    }
}

extension MediaItem {
    var route: Route? {
        switch self {
        case .album(let a): .album(a)
        case .artist(let a): .artist(a)
        case .playlist(let p): .playlist(p)
        case .track: nil
        }
    }
}
