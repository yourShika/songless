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
                                    .onAccentLabel()
                                    .frame(maxWidth: 260)
                            }
                            .buttonStyle(.glassProminent)
                            .tint(Color.songless)
                        }
                    }
                }
                .padding(.top, 24)
                NavigationLink(value: Route.stats) {
                    HStack {
                        StatsRowLabel()
                        Spacer()
                        Image(systemName: "chevron.right").font(.footnote.weight(.semibold)).foregroundStyle(.tertiary)
                    }
                    .contentShape(.rect)
                }
                .buttonStyle(.plain)
                .padding(.horizontal, Metrics.gutter)
                NavigationLink(value: Route.own(.all)) {
                    HStack {
                        OwnRowLabel()
                        Image(systemName: "chevron.right").font(.footnote.weight(.semibold)).foregroundStyle(.tertiary)
                    }
                    .contentShape(.rect)
                }
                .buttonStyle(.plain)
                .padding(.horizontal, Metrics.gutter)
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
                NavigationLink(value: Route.stats) { StatsRowLabel() }
                    .listRowBackground(Color.clear)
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
                NavigationLink(value: Route.own(.all)) { OwnRowLabel() }
                    .listRowBackground(Color.clear)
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
            var errors: [any Error] = []
            var answered = false
            for provider in providers {
                do {
                    items += try await provider.library(.recentlyPlayed, continuation: nil).items
                    answered = true
                } catch {
                    errors.append(error)
                }
            }
            YouTubePageCheck.tell(ifIn: errors)
            if !answered, let first = errors.first { throw first }
            return items
        }
        return items ?? []
    }

    private var recentItems: [MediaItem] {
        let here = model.player.listeningHistory.map { played in
            let tile: MediaItem
            if let context = played.context, let id = context.id, let provider = context.provider, context.kind == .album {
                tile = .album(Album(providerID: id, provider: provider, title: context.title, artists: played.track.artists, artwork: played.track.artwork))
            } else if let context = played.context, let id = context.id, let provider = context.provider, context.kind == .playlist {
                tile = .playlist(Playlist(providerID: id, provider: provider, title: context.title, artwork: played.track.artwork))
            } else {
                tile = .track(played.track)
            }
            return HeardOnce.Heard(song: played.track, tile: tile)
        }
        let remembered = fromServices.compactMap { item -> HeardOnce.Heard? in
            guard case .track(let track) = item else { return nil }
            // A song the service remembers shows as its album when it names one, as Apple Music does.
            guard let ref = track.album, let id = ref.id else { return HeardOnce.Heard(song: track, tile: item, isRemembered: true) }
            return HeardOnce.Heard(song: track, tile: .album(Album(providerID: id, provider: track.provider, title: ref.title,
                                                                   artists: track.artists, artwork: track.artwork)), isRemembered: true)
        }
        // What was heard on two services stands there once.
        return HeardOnce.shelf(here + remembered, main: model.mainService.main, limit: 12)
    }
}

/// One library list, merged across signed-in services, loading more pages as it scrolls: a header with the kind's
/// tile on a wash of its color, songs as rows, albums and playlists as a grid of covers, artists as portraits.
///
/// Play, Shuffle and a tapped song take the whole list, not just the pages loaded so far: in the services' order the
/// loaded part starts at once and the later pages join the queue as they arrive; shuffled, sorted or found, every page
/// loads first ("Loading the whole list…"). Find and a sort other than Recently Added load every page too, and the
/// count shows once the list is complete.
struct LibraryListPage: View {
    let kind: LibraryKind
    @Environment(AppModel.self) private var model
    @Environment(\.colorScheme) private var scheme
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var items: [MediaItem] = []
    @State private var continuations: [ProviderID: String] = [:]
    @State private var phase: LoadPhase<Void> = .loading
    @State private var loadingMore = false
    /// Every page is loading (for Find, a sort, Shuffle or a sorted Play).
    @State private var loadingAll = false
    /// Pages loaded per service, against `maxPages`.
    @State private var pages: [ProviderID: Int] = [:]
    /// Services stopped at `maxPages` with pages left: their part of the list isn't complete, so no count.
    @State private var cutShort: Set<ProviderID> = []
    /// Services whose last page failed: scrolling loads the other services' pages first.
    @State private var failedServices: Set<ProviderID> = []
    /// Bumped by every reload: a page asked for before it belongs to the old list.
    @State private var listGeneration = 0
    /// What the list was loaded for: coming back to the page loads it again only when this changed.
    @State private var loadedTick: Int?
    @State private var loadedAccounts: [ProviderID: String] = [:]
    /// How many of `AppModel.libraryEdits` the list has in it.
    @State private var editsSeen = 0
    /// Find, sort and the one service to show: all on this page, the list itself stays as the service sent it.
    @State private var filter = ""
    @State private var sort: LibrarySort = .recent
    @State private var onlyService: ProviderID?

    enum LibrarySort: Hashable { case recent, title, artist }

    /// Pages per service at most (as many as the downloads' liked songs read): thousands of songs.
    static let maxPages = 50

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
                    if kind == .likedSongs || kind == .songs, !items.isEmpty {
                        Button("Select Songs…", systemImage: "checkmark.circle") { selectSongs() }
                    }
                } label: {
                    Image(systemName: sort == .recent && onlyService == nil ? "line.3.horizontal.decrease" : "line.3.horizontal.decrease.circle.fill")
                }
                .accessibilityLabel("Sort and Filter")
            }
        }
        .refreshable { await reload() }
        .task(id: model.refreshTick) {
            // Back from a page or another tab: the list stays as it is, where it is, with what was changed meanwhile.
            if loadedTick == model.refreshTick, case .loaded = phase { applyEdits() } else { await reload() }
        }
        // Find and sorting work on the whole list: every page loads while either is in use.
        .task(id: rearranged) { if rearranged { await loadAll() } }
    }

    /// Find or a sort other than Recently Added is in use: the shown order isn't the services' own.
    private var rearranged: Bool {
        !filter.trimmingCharacters(in: .whitespaces).isEmpty || sort != .recent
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
        return oneRows(list)
    }

    /// A song liked on several services is one row, the Main Service's or else one that its service plays itself (the
    /// others' marks beside it); without a connection the downloaded one.
    private func oneRows(_ list: [MediaItem]) -> [MediaItem] {
        guard onlyService == nil, kind == .likedSongs || kind == .songs, allServices.count > 1 else { return list }
        let tracks = list.compactMap { if case .track(let t) = $0 { t } else { nil } }
        guard tracks.count == list.count else { return list }
        let main = model.mainService, offline = model.downloads.isOffline
        let saved = offline ? model.downloads.downloadedIDs : []
        return SameSongs.oneRow(tracks) {
            main.rowWorth($0, playsElsewhere: model.player.playsElsewhere?($0) == true, isDownloaded: saved.contains($0.id), isOffline: offline)
        }.map { .track($0) }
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
                header(tracks, count: items.count)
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
                if loadingMore, !loadingAll { ProgressView().frame(maxWidth: .infinity).padding() }
            }
            .padding(.bottom, 32)
        }
        .collapsingTitle(kind.title, after: 70)
    }

    /// The kind's tile, its name large, how many and from where, and Play / Shuffle for song lists.
    private func header(_ tracks: [Track], count: Int) -> some View {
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
                        Text(countLine(count))
                            .font(.subheadline.weight(.semibold))
                            .foregroundStyle(.secondaryText)
                    }
                    if loadingAll {
                        HStack(spacing: 6) {
                            ProgressView().controlSize(.mini)
                            Text("Loading the whole list…")
                        }
                        .font(.footnote)
                        .foregroundStyle(.secondaryText)
                        .accessibilityElement(children: .combine)
                    }
                }
            }
            if !tracks.isEmpty {
                TintedPlayButtons(
                    tint: PageTint(palette: nil, scheme: scheme),
                    isCurrentPlaying: model.player.currentContext == context && model.player.isPlaying,
                    play: {
                        if model.togglesHere(model.player.currentContext == context) { model.player.togglePlayPause() } else { playAll() }
                    },
                    shuffle: { playAll(shuffled: true) }
                )
            }
        }
        .padding(.horizontal, Metrics.gutter)
        .padding(.top, 8)
        .padding(.bottom, 22)
    }

    /// "120 songs", "24 albums": how many the list shows (found, of the chosen service), once every page of the
    /// services it shows is in.
    private func countLine(_ n: Int) -> String {
        if let only = onlyService {
            guard continuations[only] == nil, !cutShort.contains(only) else { return "" }
        } else {
            guard continuations.isEmpty, cutShort.isEmpty else { return "" }
        }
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
                playAll(from: track)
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

    /// Plays the whole list as shown, from `track` (or the top), or shuffled. In the services' order the loaded part
    /// starts at once and `AppModel.playLibrary` appends the later pages as they arrive, while this is still what plays
    /// (its own progress, so it ends when this page is gone too); shuffled, sorted or found, every page loads first, as
    /// a sorted playlist does.
    private func playAll(from track: Track? = nil, shuffled: Bool = false) {
        let ticket = model.takePlayTicket()
        Task {
            if shuffled || rearranged { await model.withLoadingHint(ticket) { await loadAll() } }
            let list = tracks
            guard !list.isEmpty, model.isCurrent(ticket) else { return }
            if shuffled {
                model.play(list, shuffled: true, from: context)
                return
            }
            let index = track.map { t in list.firstIndex { $0.id == t.id } ?? 0 }
            guard !rearranged else { return model.play(list, startAt: index, from: context) }
            await model.playLibrary(list, startAt: index, kind: kind, context: context, continuations: continuations,
                                    pagesDone: pages, only: onlyService, maxPages: Self.maxPages)
        }
    }

    /// Select Songs for the whole list as shown: the sheet opens at once and the pages left load in it.
    private func selectSongs() {
        model.songSelection = SongSelection(title: kind.title, source: .list {
            await loadAll(retries: 2)
            guard !Task.isCancelled else { return nil }
            return AppModel.TrackList(tracks: tracks, isPartial: isPartial, total: likedTotal)
        })
    }

    /// Songs of the services shown are missing: pages left, or a service that didn't answer.
    private var isPartial: Bool {
        let missing = Set(continuations.keys).union(cutShort).union(failedServices)
        return onlyService.map(missing.contains) ?? !missing.isEmpty
    }

    /// How many songs are liked on the services shown, as the liked songs' index knows. Nil for other lists, while
    /// finding, and when a service isn't known in full.
    private var likedTotal: Int? {
        guard kind == .likedSongs, filter.trimmingCharacters(in: .whitespaces).isEmpty else { return nil }
        let ids = onlyService.map { [$0] } ?? model.libraryProviders.map(\.id)
        guard ids.allSatisfy({ model.likedSongs.isComplete($0) }) else { return nil }
        return ids.reduce(0) { $0 + model.likedSongs.tracks($1).count }
    }

    /// Loads every page left of every service (at most `maxPages` each). Waits for a load already under way, then
    /// goes on with whatever it left. A page that fails keeps its token (the list stays incomplete, without a count).
    /// Its progress is kept here, not only in the page's state, so it ends even if that state stops changing: each
    /// service at its last page, a token handed out twice, a failure or `maxPages`. `retries`: how often a page that
    /// fails is asked for again.
    private func loadAll(retries: Int = 0) async {
        while loadingAll {
            try? await Task.sleep(for: .milliseconds(150))
            if Task.isCancelled { return }
        }
        guard !continuations.isEmpty else { return }
        loadingAll = true
        defer { loadingAll = false }
        let generation = listGeneration
        var tokens = continuations
        var loaded = pages
        let order = ProviderID.allCases.filter { tokens[$0] != nil }
        for id in order {
            while !Task.isCancelled, generation == listGeneration, let token = tokens[id] {
                guard (loaded[id] ?? 1) < Self.maxPages else {
                    // Pages left past the limit: the list stays without a count.
                    continuations[id] = nil
                    cutShort.insert(id)
                    break
                }
                guard let next = await fetchPage(id, token, retries: retries) else { break }
                loaded[id] = (loaded[id] ?? 1) + 1
                tokens[id] = next.continuation
            }
        }
    }

    /// One more page of a service's list, added to the list. Nil when it failed (its token kept, the service marked
    /// failed); otherwise the token after this page (nil at the end, at `maxPages` or for a token handed out twice),
    /// also when the list was reloaded meanwhile or another load took this page already, so a caller can go on.
    private func fetchPage(_ id: ProviderID, _ token: String, retries: Int = 0) async -> (added: [MediaItem], continuation: String?)? {
        guard let provider = model.provider(id) else {
            continuations[id] = nil
            return ([], nil)
        }
        guard (pages[id] ?? 1) < Self.maxPages else {
            continuations[id] = nil
            cutShort.insert(id)
            return ([], nil)
        }
        let generation = listGeneration
        let page: Page<MediaItem>
        do {
            page = try await Retry.run(retries) { try await provider.library(kind, continuation: token) }
        } catch {
            if !(error is CancellationError), !Task.isCancelled {
                diag("library", "\(kind) page of \(id.displayName): \(error.localizedDescription)")
                failedServices.insert(id)
                YouTubePageCheck.tell(ifIn: [error])
            }
            return nil
        }
        failedServices.remove(id)
        // A token handed out twice ends the list.
        let next = page.continuation == token ? nil : page.continuation
        // Reloaded meanwhile, or another load took this page already.
        guard generation == listGeneration, continuations[id] == token else { return ([], next) }
        let seen = Set(items.map(\.id))
        let added = page.items.filter { !seen.contains($0.id) }
        items += added
        pages[id] = (pages[id] ?? 1) + 1
        continuations[id] = next
        return (added, next)
    }

    /// Likes, saves and new playlists made in the app since the list loaded.
    private func applyEdits() {
        let edits = model.libraryEdits
        for edit in edits.dropFirst(editsSeen) where edit.belongs(in: kind) { items = edit.applied(to: items) }
        editsSeen = edits.count
    }

    /// One service's part of the list while it loads.
    private struct Part {
        var items: [MediaItem] = []
        var next: String?
        var pages = 1
        var cutShort = false
        var failed = false
    }

    /// Loads the list again. The one on screen stays until the new one is there in full: with Find or a sort in use
    /// that is every page, otherwise the first of each service. A service that doesn't answer keeps its part.
    private func reload() async {
        await model.resumeSessions()
        let tick = model.refreshTick
        let accounts = model.signedInAccounts
        let edits = model.libraryEdits.count
        let providers = model.libraryProviders
        let kind = kind
        let whole = rearranged
        let tasks = providers.map { provider in (provider.id, Task { try await Self.part(of: provider, kind: kind, whole: whole) }) }
        var parts: [ProviderID: Part] = [:]
        var errors: [any Error] = []
        for (id, task) in tasks {
            do { parts[id] = try await task.value } catch { errors.append(error) }
        }
        let keeps = loadedAccounts == accounts && !items.isEmpty
        if parts.values.allSatisfy(\.items.isEmpty), let firstError = errors.first {
            guard !(firstError is CancellationError) else { return }
            if keeps { model.report(firstError) } else { phase = .failed(firstError.localizedDescription) }
            return
        }
        YouTubePageCheck.tell(ifIn: errors)
        var merged: [MediaItem] = []
        var next: [ProviderID: String] = [:]
        var loaded: [ProviderID: Int] = [:]
        var cut: Set<ProviderID> = []
        var failed: Set<ProviderID> = []
        for id in providers.map(\.id) {
            if let part = parts[id] {
                merged += part.items
                next[id] = part.next
                loaded[id] = part.pages
                if part.cutShort { cut.insert(id) }
                if part.failed { failed.insert(id) }
            } else if keeps {
                merged += items.filter { $0.provider == id }
                next[id] = continuations[id]
                loaded[id] = pages[id]
                if cutShort.contains(id) { cut.insert(id) }
                if failedServices.contains(id) { failed.insert(id) }
            } else {
                // None of its songs are in the list: Select Songs says so.
                failed.insert(id)
            }
        }
        listGeneration += 1
        items = merged
        continuations = next
        pages = loaded
        cutShort = cut
        failedServices = failed
        loadedTick = tick
        loadedAccounts = accounts
        editsSeen = edits
        applyEdits()
        phase = .loaded(())
        // Find or a sort came into use meanwhile.
        if rearranged, !whole { await loadAll() }
    }

    /// A service's first page, or with `whole` every page of its list.
    private static func part(of provider: any MusicProvider, kind: LibraryKind, whole: Bool) async throws -> Part {
        let first = try await provider.library(kind, continuation: nil)
        var part = Part(items: first.items, next: first.continuation)
        guard whole, first.continuation != nil else { return part }
        var loaded = 1
        let rest = await PagedLoad<MediaItem>.rest(after: first.continuation, maxPages: maxPages - 1) { token in
            let page = try await provider.library(kind, continuation: token)
            loaded += 1
            return (page.items, page.continuation)
        }
        var seen = Set(part.items.map(\.id))
        part.items += rest.items.filter { seen.insert($0.id).inserted }
        part.pages = loaded
        part.cutShort = rest.end == .limit
        part.failed = rest.end == .failed
        part.next = rest.end == .failed ? rest.next : nil
        return part
    }

    /// The next page, as the list scrolls to its end: of a service whose last page didn't fail if there is one (so one
    /// failing service doesn't hold up the others), otherwise the failed one again. Only the chosen service's when one is.
    private func loadMore() async {
        let waiting = continuations.filter { onlyService == nil || $0.key == onlyService }
        guard !loadingMore, !loadingAll,
              let (id, token) = waiting.first(where: { !failedServices.contains($0.key) }) ?? waiting.first else { return }
        loadingMore = true
        defer { loadingMore = false }
        _ = await fetchPage(id, token)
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
