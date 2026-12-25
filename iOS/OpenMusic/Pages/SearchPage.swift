import OpenMusicCore
import SwiftUI
import UIKit

struct SearchTab: View {
    @Environment(AppModel.self) private var model
    @State private var suggestions = SearchSuggestions()

    var body: some View {
        @Bindable var model = model
        NavigationStack(path: model.path(.search)) {
            SearchContent()
                // The same Songless color as Library and History, behind browsing and results alike.
                .background { SonglessBackdrop(artwork: model.player.current?.artwork) }
                .background { OneClearButton().frame(width: 0, height: 0) }
                .navigationTitle("Search")
                // Results start right under the field and scopes, as in Music; the large title is for browsing.
                .toolbarTitleDisplayMode(model.submittedQuery.isEmpty ? .inlineLarge : .inline)
                .openMusicDestinations()
                .toolbar { ToolbarItem(placement: .topBarTrailing) { AccountButton() } }
        }
        // Always shown, also over Recently Searched (a List, which would otherwise tuck the field away until pulled).
        .searchable(text: $model.searchText, placement: .navigationBarDrawer(displayMode: .always), prompt: "Artists, Songs, Albums and More")
        .searchSuggestions {
            if model.searchText != model.submittedQuery {
                ForEach(suggestions.queries, id: \.self) { query in
                    // A button, not `.searchCompletion`: that only fills the field, which looks the same as typing a
                    // word that happens to be a suggestion.
                    Button {
                        closeKeyboard()
                        model.submitSearch(query)
                    } label: {
                        // Color.primary, not the hierarchical .primary: inside a suggestion that resolves to the tint.
                        Label {
                            Text(query).foregroundStyle(Color.primary)
                        } icon: {
                            Image(systemName: "magnifyingglass").foregroundStyle(.secondaryText)
                        }
                    }
                }
                ForEach(suggestions.items.prefix(4)) { item in
                    SuggestedItemRow(item: item)
                }
            }
        }
        .onSubmit(of: .search) { model.submitSearch() }
        .onAppear { _ = KeyboardWatch.shared }
        .onChange(of: model.searchText) { _, text in
            // A pasted Spotify, YouTube or SoundCloud link opens what it points at.
            if text.contains("/") || text.hasPrefix("spotify:"), let link = ServiceLink.find(in: text) {
                model.searchText = ""
                closeKeyboard()
                model.open(link: link)
                return
            }
            guard text.isEmpty else { return }
            // The field's x on a search that was made: back to the start, and any page opened from the results gone.
            // With the keyboard down (the results were being looked at) it stays down, also when the x would bring it
            // up; deleting the words while typing keeps it for the next search.
            if !model.submittedQuery.isEmpty {
                let typing = KeyboardWatch.shared.isUp
                model.submittedQuery = ""
                model.paths[.search] = []
                if !typing {
                    closeKeyboard()
                    Task { try? await Task.sleep(for: .milliseconds(150)); closeKeyboard() }
                }
            }
        }
        // Search tapped again in the tab bar.
        .onChange(of: model.searchTabTapped) { _, _ in
            closeKeyboard()
            if !(model.paths[.search] ?? []).isEmpty {
                model.paths[.search] = []
            } else {
                model.searchText = ""
                model.submittedQuery = ""
            }
        }
        .task(id: model.searchText) {
            let query = model.searchText.trimmingCharacters(in: .whitespacesAndNewlines)
            guard !query.isEmpty, query != model.submittedQuery else { suggestions = SearchSuggestions(); return }
            try? await Task.sleep(for: .milliseconds(180))
            guard !Task.isCancelled else { return }
            let found = await model.suggestions(query)
            guard !Task.isCancelled else { return }
            suggestions = found
        }
    }
}

/// Closes the keyboard of the search field (or any field).
@MainActor func closeKeyboard() {
    UIApplication.shared.sendAction(#selector(UIResponder.resignFirstResponder), to: nil, from: nil, for: nil)
}

/// Whether the keyboard is on screen (it was shown and not hidden since).
@MainActor final class KeyboardWatch {
    static let shared = KeyboardWatch()
    private(set) var isUp = false
    private var observers: [NSObjectProtocol] = []

    private init() {
        let center = NotificationCenter.default
        observers = [
            center.addObserver(forName: UIResponder.keyboardWillShowNotification, object: nil, queue: .main) { _ in
                MainActor.assumeIsolated { KeyboardWatch.shared.isUp = true }
            },
            center.addObserver(forName: UIResponder.keyboardWillHideNotification, object: nil, queue: .main) { _ in
                MainActor.assumeIsolated { KeyboardWatch.shared.isUp = false }
            },
        ]
    }
}

/// An active search field showed two x's: its own clear button and, beside it, the round close button iOS 26 adds
/// to a navigation bar search (the old Cancel). The clear button stays; the close button goes. The keyboard closes
/// with Search or by scrolling the results. SwiftUI has no switch for it, so this sets it on the `UISearchController`
/// `.searchable` installs in the navigation item.
private struct OneClearButton: UIViewControllerRepresentable {
    func makeUIViewController(context: Context) -> Controller { Controller() }
    func updateUIViewController(_ controller: Controller, context: Context) { controller.apply() }

    final class Controller: UIViewController {
        override func viewWillAppear(_ animated: Bool) {
            super.viewWillAppear(animated)
            apply()
        }

        override func didMove(toParent parent: UIViewController?) {
            super.didMove(toParent: parent)
            apply()
        }

        func apply() {
            hideCancel()
            // `.searchable` may attach its controller after this view appears.
            DispatchQueue.main.async { [weak self] in self?.hideCancel() }
        }

        private func hideCancel() {
            var controllers = navigationController?.viewControllers ?? []
            var parent = self.parent
            while let p = parent { controllers.append(p); parent = p.parent }
            for controller in controllers {
                guard let search = controller.navigationItem.searchController else { continue }
                search.automaticallyShowsCancelButton = false
                search.searchBar.setShowsCancelButton(false, animated: false)
            }
        }
    }
}

private struct SuggestedItemRow: View {
    let item: MediaItem
    @Environment(AppModel.self) private var model

    var body: some View {
        Button {
            // The page opens with the keyboard closed; Back comes to this search's results.
            closeKeyboard()
            model.submitSearch(item.title)
            model.open(item: item)
        } label: {
            HStack(spacing: 12) {
                ArtworkView(artwork: item.artwork, points: 44, placeholder: isArtist ? "music.mic" : "music.note")
                    .frame(width: 44, height: 44)
                    .clipShape(isArtist ? AnyShape(Circle()) : AnyShape(.rect(cornerRadius: 5)))
                VStack(alignment: .leading, spacing: 1) {
                    Text(item.displayTitle).foregroundStyle(Color.primary).lineLimit(1)
                    Text(kind + (item.subtitle.map { " · \($0)" } ?? "")).font(.subheadline).foregroundStyle(.secondaryText).lineLimit(1)
                }
            }
        }
    }

    private var isArtist: Bool { if case .artist = item { true } else { false } }

    private var kind: String {
        switch item {
        case .track: String(localized: "Song", bundle: .app)
        case .album: String(localized: "Album", bundle: .app)
        case .artist: String(localized: "Artist", bundle: .app)
        case .playlist: String(localized: "Playlist", bundle: .app)
        }
    }
}

private struct SearchContent: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        @Bindable var model = model
        if model.submittedQuery.isEmpty {
            RecentSearches()
        } else if model.searchMine {
            YourMusicContent(query: model.submittedQuery)
                .safeAreaBar(edge: .top) {
                    ScopeChips(selection: $model.searchScope, mine: $model.searchMine)
                        .padding(.bottom, 10)
                }
        } else {
            // The listener's own songs stand over whatever the services say, also while they are asked and offline.
            OwnHits(query: model.submittedQuery) { hits in
                ServiceResults(hits: hits).id(model.searchScope)
            }
            // The scopes stay under the field with the results, the same capsules while typing and after.
            .safeAreaBar(edge: .top) {
                ScopeChips(selection: $model.searchScope, mine: $model.searchMine)
                    .padding(.bottom, 10)
            }
        }
    }
}

private struct ServiceResults: View {
    let hits: OwnRowsFound
    @Environment(AppModel.self) private var model

    var body: some View {
        Loader(key: model.searchKey(model.submittedQuery, scope: model.searchScope), placeholder: waiting, failed: failed) {
            try await model.search(model.submittedQuery, scope: model.searchScope)
        } content: { (all: SearchResults) in
            let found = hits.join(all.tracks)
            let results = all.with(found.services)
            if all.isEmpty {
                NoResults(query: model.submittedQuery, own: found)
            } else if model.searchScope == .all {
                TopResults(results: results, own: found)
            } else {
                ScopedResults(results: results, scope: model.searchScope, own: found)
            }
        }
    }

    private var waiting: (() -> AnyView)? {
        hits.isEmpty ? nil : { AnyView(OwnHitsPage(found: hits.join([])) { ProgressView().controlSize(.large) }) }
    }

    private var failed: ((String, @escaping () -> Void) -> AnyView)? {
        hits.isEmpty ? nil : { message, retry in AnyView(OwnHitsPage(found: hits.join([])) { LoadFailedView(message: message, retry: retry) }) }
    }
}

/// Nothing found on the service: the note alone in the middle, or above the songs whose kept lyrics hold the words.
private struct NoResults: View {
    let query: String
    let own: OwnSearch
    @Environment(AppModel.self) private var model
    @State private var found: [LyricsLibrary.Found] = []

    var body: some View {
        Group {
            if found.isEmpty, own.own.isEmpty {
                note
            } else {
                ScrollView {
                    OwnHitsSection(found: own).padding(.top, 16)
                    note.padding(.vertical, 40)
                    LyricsHitsList(found: found, query: query)
                }
            }
        }
        .task(id: query) {
            let hits = await model.songsByLyrics(query)
            if !Task.isCancelled { found = hits }
        }
    }

    private var note: some View {
        TileUnavailableView(title: "No Results for “\(query)”", symbol: "magnifyingglass",
                            message: Text("Check the spelling or try a new search."))
    }
}

/// The search scopes as a row of capsules that scrolls sideways, so long names (German, Polish) keep their room
/// instead of squeezing into a segmented control.
private struct ScopeChips: View {
    @Binding var selection: SearchScope
    /// Your Music: a chip of its own at the end; picking a scope leaves it.
    @Binding var mine: Bool

    var body: some View {
        ScrollView(.horizontal) {
            HStack(spacing: 10) {
                ForEach(SearchScope.allCases, id: \.self) { scope in
                    let on = scope == selection && !mine
                    Button {
                        withAnimation(.snappy(duration: 0.25)) { selection = scope; mine = false }
                    } label: {
                        Text(scope.title)
                            .font(.subheadline.weight(.semibold))
                            .lineLimit(1)
                            .padding(.horizontal, 16)
                            .padding(.vertical, 8)
                            .foregroundStyle(on ? Color.onAccent : Color.primary)
                            .background(on ? AnyShapeStyle(Color.songless.gradient) : AnyShapeStyle(.fill.tertiary), in: .capsule)
                            .contentShape(.capsule)
                    }
                    .buttonStyle(PressScale())
                    .accessibilityAddTraits(on ? .isSelected : [])
                }
                Button {
                    withAnimation(.snappy(duration: 0.25)) { mine = true }
                } label: {
                    Label("Your Music", systemImage: "person.crop.circle")
                        .font(.subheadline.weight(.semibold))
                        .lineLimit(1)
                        .padding(.horizontal, 16)
                        .padding(.vertical, 8)
                        .foregroundStyle(mine ? Color.onAccent : Color.primary)
                        .background(mine ? AnyShapeStyle(Color.songless.gradient) : AnyShapeStyle(.fill.tertiary), in: .capsule)
                        .contentShape(.capsule)
                }
                .buttonStyle(PressScale())
                .accessibilityAddTraits(mine ? .isSelected : [])
            }
            .padding(.horizontal, Metrics.gutter)
            .padding(.vertical, 2)
        }
        .scrollIndicators(.hidden)
        .sensoryFeedback(.selection, trigger: selection)
        .sensoryFeedback(.selection, trigger: mine)
        .accessibilityElement(children: .contain)
        .accessibilityLabel("Search In")
    }
}

extension SearchScope {
    var title: LocalizedStringKey {
        switch self {
        case .all: "All"
        case .songs: "Songs"
        case .albums: "Albums"
        case .artists: "Artists"
        case .playlists: "Playlists"
        }
    }
}

/// Search before anything is typed: recent searches, then moods and genres to browse (from the services' explore
/// pages, the same tiles as New).
private struct RecentSearches: View {
    @Environment(AppModel.self) private var model
    @State private var categories: [Playlist] = []

    var body: some View {
        List {
            if !model.recentSearches.isEmpty {
                Section {
                    ForEach(model.recentSearches, id: \.self) { query in
                        Button {
                            model.submitSearch(query)
                        } label: {
                            Label {
                                Text(query).foregroundStyle(.primary)
                            } icon: {
                                Image(systemName: "clock.arrow.circlepath").foregroundStyle(.secondaryText)
                            }
                        }
                        .swipeActions { Button("Remove", role: .destructive) { model.forgetRecentSearch(query) } }
                    }
                } header: {
                    HStack {
                        Text("Recently Searched").font(.headline).foregroundStyle(Color.primary).textCase(nil)
                        Spacer()
                        Button("Clear") { model.clearRecentSearches() }.font(.subheadline)
                    }
                    .padding(.top, 12)
                    .padding(.bottom, 4)
                }
                .listRowBackground(Color.clear)
            }
            if !categories.isEmpty {
                Section {
                    LazyVGrid(columns: [GridItem(.flexible(), spacing: 14), GridItem(.flexible(), spacing: 14)], spacing: 14) {
                        ForEach(categories.prefix(10)) { CategoryTile(category: $0, height: 100) }
                    }
                    .listRowInsets(EdgeInsets(top: 8, leading: Metrics.gutter, bottom: 28, trailing: Metrics.gutter))
                    .listRowSeparator(.hidden)
                    .listRowBackground(Color.clear)
                } header: {
                    Text("Browse Categories")
                        .font(.title2.bold())
                        .foregroundStyle(Color.primary)
                        .textCase(nil)
                        .padding(.top, 24)
                        .padding(.bottom, 6)
                        .accessibilityAddTraits(.isHeader)
                }
            } else if model.recentSearches.isEmpty {
                TileUnavailableView(title: "Search Your Music Services", symbol: "magnifyingglass",
                                    message: Text("Find songs, albums, artists and playlists. Lyrics work too."))
                    .frame(minHeight: 360)
                    .listRowSeparator(.hidden)
                    .listRowBackground(Color.clear)
            }
        }
        .listStyle(.plain)
        .scrollContentBackground(.hidden)
        .task(id: model.refreshTick) {
            // The same page New loads, through the same cache entry.
            let shelves = try? await model.cached("new") { try await loadShelves(model, .explore) }
            categories = shelves?.first(where: \.isCategoryShelf)?.categories ?? []
        }
    }
}

private struct TopResults: View {
    let results: SearchResults
    let own: OwnSearch
    @Environment(AppModel.self) private var model

    var body: some View {
        ScrollView {
            LazyVStack(alignment: .leading, spacing: 28) {
                OwnHitsSection(found: own)
                if let top = results.top {
                    VStack(alignment: .leading, spacing: 12) {
                        SectionHeader(title: String(localized: "Top Result", bundle: .app))
                        TopResultCard(item: top, tracks: results.tracks).padding(.horizontal, Metrics.gutter)
                    }
                }
                if !results.tracks.isEmpty {
                    VStack(alignment: .leading, spacing: 6) {
                        HStack {
                            SectionHeader(title: String(localized: "Songs", bundle: .app))
                            if results.tracks.count > 4 {
                                Button("All Songs") { model.searchScope = .songs }.padding(.trailing, Metrics.gutter)
                            }
                        }
                        ForEach(Array(results.tracks.prefix(4).enumerated()), id: \.element.id) { i, track in
                            SongRow(track: track, source: nil, subtitle: track.artistLine, service: results.isMixed ? track.provider : nil) { play(i) }
                                .padding(.vertical, 5)
                                .padding(.horizontal, Metrics.gutter)
                        }
                    }
                }
                MissingServicesNote()
                if !results.artists.isEmpty {
                    VStack(alignment: .leading, spacing: 14) {
                        SectionHeader(title: String(localized: "Artists", bundle: .app))
                        Carousel { ForEach(results.artists) { ArtistCircle(artist: $0) } }
                    }
                }
                if !results.albums.isEmpty {
                    VStack(alignment: .leading, spacing: 14) {
                        SectionHeader(title: String(localized: "Albums", bundle: .app))
                        Carousel(spacing: 16) {
                            ForEach(results.albums) { ReleaseCard(album: $0, showsServices: results.isMixed, subtitle: $0.artistLine) }
                        }
                    }
                }
                if !results.playlists.isEmpty {
                    VStack(alignment: .leading, spacing: 14) {
                        SectionHeader(title: String(localized: "Playlists", bundle: .app))
                        Carousel { ForEach(results.playlists) { MediaCard(item: .playlist($0)) } }
                    }
                }
                LyricsHitsSection(query: model.submittedQuery)
            }
            .padding(.top, 16)
            .padding(.bottom, 28)
        }
        .scrollDismissesKeyboard(.immediately)
    }

    private func play(_ index: Int) {
        let track = results.tracks[index]
        // A song from search starts its radio, the way YouTube Music does, so playback keeps going.
        model.play([track], from: PlaybackContext(kind: .search, title: model.submittedQuery))
    }
}

private struct TopResultCard: View {
    let item: MediaItem
    let tracks: [Track]
    @Environment(AppModel.self) private var model
    @Environment(\.isShortScreen) private var isShortScreen
    @State private var palette: ArtworkPalette?

    var body: some View {
        Button {
            if case .track(let t) = item {
                model.play([t], from: PlaybackContext(kind: .search, title: model.submittedQuery))
            } else {
                model.open(item: item)
            }
        } label: {
            let side: CGFloat = isShortScreen ? 64 : 88
            HStack(spacing: 14) {
                ArtworkView(artwork: item.artwork, points: side, placeholder: isArtist ? "music.mic" : "music.note")
                    .frame(width: side, height: side)
                    .clipShape(isArtist ? AnyShape(Circle()) : AnyShape(.rect(cornerRadius: 8)))
                VStack(alignment: .leading, spacing: 3) {
                    Text(item.displayTitle).font(.title3.bold()).foregroundStyle(.primary).lineLimit(2)
                    Text(kind + (item.subtitle.map { " · \($0)" } ?? "")).font(.subheadline).foregroundStyle(.secondaryText).lineLimit(1)
                }
                Spacer(minLength: 0)
            }
            .padding(isShortScreen ? 12 : 14)
            // A wash of the result's own colors.
            .background {
                PaletteBackground(palette: palette)
                    .clipShape(.rect(cornerRadius: 18))
                    .overlay { RoundedRectangle(cornerRadius: 18).strokeBorder(.white.opacity(0.1), lineWidth: 0.5) }
            }
            .contentShape(.rect)
        }
        .buttonStyle(.plain)
        .contextMenu { ItemMenu(item: item) }
        .task(id: item.artwork?.shownURLNow(minPixels: 64)) {
            if palette == nil { palette = ArtworkPalette.cached(item.artwork) }
            guard let sampled = await ArtworkPalette.resolved(item.artwork) else { return }
            withAnimation(.easeInOut(duration: 0.6)) { palette = sampled }
        }
    }

    private var isArtist: Bool { if case .artist = item { true } else { false } }

    private var kind: String {
        switch item {
        case .track: String(localized: "Song", bundle: .app)
        case .album: String(localized: "Album", bundle: .app)
        case .artist: String(localized: "Artist", bundle: .app)
        case .playlist: String(localized: "Playlist", bundle: .app)
        }
    }
}

/// The services that didn't answer this search, so some of what they have may be missing, and Try Again. Nothing when
/// every service answered.
private struct MissingServicesNote: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        if let missing = model.searchMissing[model.searchKey(model.submittedQuery, scope: model.searchScope)], !missing.isEmpty {
            let names = missing.map(\.displayName).formatted(.list(type: .and).locale(AppLanguage.locale))
            HStack(alignment: .center, spacing: 12) {
                Text(String(localized: "No answer from \(names). Some results may be missing.", bundle: .app))
                    .foregroundStyle(.secondaryText)
                    .fixedSize(horizontal: false, vertical: true)
                Spacer(minLength: 8)
                Button("Try Again") { model.searchAttempt += 1 }
                    .fontWeight(.semibold)
                    .frame(minHeight: 44)
            }
            .font(.footnote)
            .padding(.horizontal, Metrics.gutter)
        }
    }
}

private struct ScopedResults: View {
    let results: SearchResults
    let scope: SearchScope
    let own: OwnSearch
    @Environment(AppModel.self) private var model

    var body: some View {
        ScrollView {
            OwnHitsSection(found: own).padding(.top, 16)
            MissingServicesNote().padding(.top, 12)
            switch scope {
            case .songs, .all:
                LazyVStack(spacing: 0) {
                    ForEach(Array(results.tracks.enumerated()), id: \.element.id) { i, track in
                        SongRow(track: track, source: nil, subtitle: track.artistLine, service: results.isMixed ? track.provider : nil, showsDuration: true) {
                            model.play([track], from: PlaybackContext(kind: .search, title: model.submittedQuery))
                        }
                        .padding(.vertical, 6)
                        .padding(.horizontal, Metrics.gutter)
                    }
                }
                .padding(.top, 8)
                .padding(.bottom, 24)
            case .artists:
                // Three a row, like Library › Artists.
                grid(minimum: 104) { ForEach(results.artists) { ArtistCircle(artist: $0, size: 104) } }
            case .albums:
                grid { ForEach(results.albums) { ReleaseCard(album: $0, showsServices: results.isMixed, subtitle: $0.artistLine) } }
            case .playlists:
                grid { ForEach(results.playlists) { MediaCard(item: .playlist($0)) } }
            }
        }
        .scrollDismissesKeyboard(.immediately)
    }

    private func grid<C: View>(minimum: CGFloat = 150, @ViewBuilder _ content: () -> C) -> some View {
        LazyVGrid(columns: [GridItem(.adaptive(minimum: minimum), spacing: 18, alignment: .top)], spacing: 26) { content() }
            .padding(.horizontal, Metrics.gutter)
            .padding(.top, 14)
            .padding(.bottom, 28)
    }
}

extension Track {
    /// The other services a search found this same song on.
    var alsoOn: [ProviderID] {
        (extra["alsoOn"] ?? "").split(separator: ",").compactMap { ProviderID(rawValue: String($0)) }
    }
}

extension SearchResults {
    func with(_ tracks: [Track]) -> SearchResults {
        var results = self
        results.tracks = tracks
        return results
    }

    /// Results from more than one service: rows and cards say which.
    var isMixed: Bool {
        let services = Set(tracks.flatMap { [$0.provider] + $0.alsoOn } + albums.map(\.provider) + artists.map(\.provider) + playlists.map(\.provider))
        return services.count > 1
    }
}
