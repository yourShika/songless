import OpenMusicCore
import SwiftUI

// MARK: Shared header

/// The cover, large and centered with a glow in its own color: it stretches when the page is pulled down and
/// drifts and fades as it scrolls away. Then the title, a tappable artist line and a meta line.
private struct CoverHeader: View {
    let artwork: Artwork?
    let title: String
    let artist: String?
    var artistRoute: Route?
    let meta: String?
    var placeholder = "music.note"
    let tint: PageTint
    @Environment(\.isShortScreen) private var isShortScreen
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var appeared = false
    /// Where the cover sits with the page at rest (in the scroll view, under the navigation bar), and how far it has
    /// moved from there: down when the page is pulled, up when it scrolls.
    @State private var rest: CGFloat?
    @State private var moved: CGFloat = 0

    /// Smaller on a short iPhone, so Play / Shuffle and the first songs show above the mini player.
    static func artworkSide(short: Bool) -> CGFloat { short ? 180 : 270 }

    var body: some View {
        let side = Self.artworkSide(short: isShortScreen)
        VStack(spacing: 6) {
            let pull = max(0, moved)
            let push = max(0, -moved)
            ArtworkView(artwork: artwork, points: side, placeholder: placeholder)
                .frame(width: side, height: side)
                .clipShape(.rect(cornerRadius: 14))
                .overlay { RoundedRectangle(cornerRadius: 14).strokeBorder(.white.opacity(0.14), lineWidth: 0.5) }
                .shadow(color: (tint.palette?.colors[4] ?? .black).opacity(0.6), radius: 28, y: 14)
                .shadow(color: .black.opacity(0.2), radius: 8, y: 4)
                .scaleEffect(reduceMotion ? 1 : 1 + pull / 600 - min(push, 240) / 2400, anchor: .bottom)
                .offset(y: reduceMotion ? 0 : push * 0.3)
                .opacity(1 - min(push, side) / (side * 1.6))
                .scaleEffect(appeared || reduceMotion ? 1 : 0.92)
                .opacity(appeared ? 1 : 0)
                .frame(maxWidth: .infinity)
                .onGeometryChange(for: CGFloat.self) { $0.frame(in: .scrollView).minY } action: { minY in
                    if rest == nil { rest = minY }
                    moved = minY - (rest ?? minY)
                }
            .padding(.bottom, isShortScreen ? 10 : 18)
            .accessibilityHidden(true)
            Text(title)
                .font(.title2.bold())
                .multilineTextAlignment(.center)
                .accessibilityAddTraits(.isHeader)
            if let artist, !artist.isEmpty {
                if let artistRoute {
                    NavigationLink(value: artistRoute) {
                        HStack(spacing: 4) {
                            Text(artist).multilineTextAlignment(.center)
                            Image(systemName: "chevron.forward").font(.footnote.weight(.bold)).accessibilityHidden(true)
                        }
                        .font(.title3.weight(.semibold))
                        .foregroundStyle(tint.accent)
                    }
                    .buttonStyle(.plain)
                } else {
                    Text(artist).font(.title3.weight(.semibold)).foregroundStyle(tint.accent).multilineTextAlignment(.center)
                }
            }
            if let meta, !meta.isEmpty {
                Text(meta).font(.footnote.weight(.semibold)).foregroundStyle(.secondaryText).multilineTextAlignment(.center)
            }
        }
        .padding(.horizontal, Metrics.gutter)
        .padding(.top, isShortScreen ? 4 : 12)
        .padding(.bottom, isShortScreen ? 12 : 18)
        .frame(maxWidth: .infinity)
        .onAppear {
            withAnimation(reduceMotion ? .easeOut(duration: 0.2) : .spring(duration: 0.6, bounce: 0.2)) { appeared = true }
        }
    }
}

private func duration(_ tracks: [Track]) -> String? {
    let total = tracks.compactMap(\.duration).reduce(0, +)
    guard total > 0 else { return nil }
    let minutes = Int(total / 60)
    return minutes >= 60
        ? String(localized: "\(minutes / 60) hr \(minutes % 60) min", bundle: .app)
        : String(localized: "\(minutes) min", bundle: .app)
}

/// "12 songs, 48 min".
private func songsLine(_ tracks: [Track], count: Int? = nil) -> String {
    let n = count ?? tracks.count
    if let length = duration(tracks) { return String(localized: "\(n) songs, \(length)", bundle: .app) }
    return String(localized: "\(n) songs", bundle: .app)
}

/// The page's colors, sampled from its cover.
private struct CoverColors: ViewModifier {
    let artwork: Artwork?
    @Binding var palette: ArtworkPalette?

    func body(content: Content) -> some View {
        content
            .background { PaletteBackground(palette: palette) }
            .onAppear { if palette == nil { palette = ArtworkPalette.cached(artwork) } }
            .task(id: artwork?.shownURLNow(minPixels: 64)) {
                guard let sampled = await ArtworkPalette.resolved(artwork) else { return }
                withAnimation(.easeInOut(duration: 0.7)) { palette = sampled }
            }
    }
}

// MARK: Album

struct AlbumPage: View {
    let album: Album
    @Environment(AppModel.self) private var model
    /// The title as loaded, for an album opened from a link (it comes without one).
    @State private var loadedTitle = ""

    var body: some View {
        Loader(key: "album:\(album.id)", reload: { try await load(fresh: true) }) { try await load(fresh: false) } content: { detail in
            AlbumContent(origin: detail)
                .onAppear { loadedTitle = detail.album.title }
        }
        .navigationTitle(album.title.isEmpty ? loadedTitle : album.title)
        .navigationBarTitleDisplayMode(.inline)
    }

    /// `fresh`: pulled down to load again.
    private func load(fresh: Bool) async throws -> AlbumDetail {
        guard let provider = model.provider(album.provider) else { throw ProviderError.notFound }
        return try await model.keptAlbum(album.providerID, from: provider, fresh: fresh)
    }
}

private struct AlbumContent: View {
    /// The album as it was opened.
    let origin: AlbumDetail
    @Environment(AppModel.self) private var model
    @Environment(\.isShortScreen) private var isShortScreen
    @Environment(\.colorScheme) private var scheme
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var palette: ArtworkPalette?
    /// The same album on the other services, as found.
    @State private var copies: [ProviderID: Album] = [:]
    /// The service whose copy is shown and played.
    @State private var shown: ProviderID?
    @State private var loadedCopies: [ProviderID: AlbumDetail] = [:]
    @State private var switching: ProviderID?

    private var detail: AlbumDetail {
        if let shown, let copy = loadedCopies[shown] { return copy }
        return origin
    }

    var body: some View {
        let detail = self.detail
        let album = detail.album
        let tint = PageTint(palette: palette, scheme: scheme)
        let context = PlaybackContext.album(album)
        let isCurrent = model.isSource(context)
        ScrollView {
            LazyVStack(alignment: .leading, spacing: 0) {
                CoverHeader(
                    artwork: origin.album.artwork ?? album.artwork,
                    title: album.title,
                    artist: album.artistLine,
                    artistRoute: album.artists.first(where: { $0.id != nil }).map { .artist(Artist(providerID: $0.id!, provider: album.provider, name: $0.name)) },
                    meta: [releaseKind(album.kind), album.year.map(String.init), songsLine(detail.tracks, count: detail.tracks.count)]
                        .compactMap { $0 }.joined(separator: " · "),
                    tint: tint
                )
                if !copies.isEmpty {
                    serviceChips(tint: tint)
                        .padding(.bottom, 16)
                        .transition(.opacity)
                }
                TintedPlayButtons(
                    tint: tint,
                    isCurrentPlaying: isCurrent && model.player.isPlaying,
                    disabled: detail.tracks.isEmpty,
                    play: {
                        if model.togglesHere(isCurrent) { model.player.togglePlayPause() } else { model.play(detail.tracks, from: context) }
                    },
                    shuffle: { model.play(detail.tracks, shuffled: true, from: context) }
                )
                .padding(.horizontal, Metrics.gutter)
                .padding(.bottom, 12)
                CollectionDownloadRow(tracks: detail.tracks, collection: .item(.album(album)))
                    .padding(.horizontal, Metrics.gutter)
                    .padding(.bottom, isShortScreen ? 12 : 22)
                if let summary = detail.summary, !summary.isEmpty {
                    ExpandableText(text: summary).padding(.horizontal, Metrics.gutter).padding(.bottom, 16)
                }
                ForEach(Array(detail.tracks.enumerated()), id: \.element.id) { i, track in
                    SongRow(track: track, source: context, leading: .number(track.trackNumber ?? i + 1),
                            subtitle: track.artistLine != album.artistLine ? track.artistLine : nil, showsDuration: true) {
                        model.play(detail.tracks, startAt: i, from: context)
                    }
                    .padding(.vertical, 7)
                    .padding(.horizontal, Metrics.gutter)
                    if i < detail.tracks.count - 1 {
                        Divider().opacity(0.5).padding(.leading, Metrics.gutter + 38)
                    }
                }
                VStack(alignment: .leading, spacing: 3) {
                    Text(songsLine(detail.tracks))
                    if let footnote = detail.footnote { Text(footnote) }
                }
                .font(.footnote)
                .foregroundStyle(.secondaryText)
                .padding(.horizontal, Metrics.gutter)
                .padding(.vertical, 18)
                if !detail.moreByArtist.isEmpty {
                    VStack(alignment: .leading, spacing: 14) {
                        SectionHeader(title: String(localized: "More by \(album.artistLine)", bundle: .app))
                        Carousel(spacing: 16) { ForEach(detail.moreByArtist) { ReleaseCard(album: $0) } }
                    }
                    .padding(.top, 14)
                }
            }
            .padding(.bottom, 32)
            .animation(reduceMotion ? .easeOut(duration: 0.2) : .snappy, value: shown)
            .animation(.easeOut(duration: 0.3), value: copies.count)
        }
        .modifier(CoverColors(artwork: origin.album.artwork, palette: $palette))
        .tint(tint.accent)
        .collapsingTitle(album.title, after: CoverHeader.artworkSide(short: isShortScreen) + 60)
        .toolbar {
            ToolbarItem(placement: .topBarTrailing) {
                Menu { ItemMenu(item: .album(album)) } label: { Label("More", systemImage: "ellipsis") }
            }
        }
        .task(id: origin.album.id) { await findCopies() }
        .sensoryFeedback(.selection, trigger: shown)
    }

    /// The album's service and every other one that has it: tap to show and play it from there.
    private func serviceChips(tint: PageTint) -> some View {
        let current = shown ?? origin.album.provider
        let services = [origin.album.provider] + ProviderID.allCases.filter { copies[$0] != nil }
        return ScrollView(.horizontal) {
            HStack(spacing: 8) {
                ForEach(services, id: \.self) { service in
                    ServiceChip(title: service.displayName, service: service, selected: service == current,
                                loading: switching == service, tint: tint) {
                        select(service)
                    }
                    .accessibilityHint(String(localized: "Shows this album from \(service.displayName)", bundle: .app))
                    .transition(.scale(scale: 0.8).combined(with: .opacity))
                }
            }
            .padding(.vertical, 2)
            .frame(maxWidth: .infinity)
        }
        .scrollIndicators(.hidden)
        .scrollBounceBehavior(.basedOnSize, axes: .horizontal)
        .contentMargins(.horizontal, Metrics.gutter, for: .scrollContent)
    }

    private func select(_ service: ProviderID) {
        if service == origin.album.provider { shown = nil; return }
        guard let copy = copies[service], let provider = model.provider(service) else { return }
        if loadedCopies[service] != nil { shown = service; return }
        switching = service
        Task {
            defer { switching = nil }
            do {
                let detail: AlbumDetail = try await model.cached("album:\(copy.id)") { try await model.keptAlbum(copy.providerID, from: provider) }
                loadedCopies[service] = detail
                shown = service
            } catch { model.report(error) }
        }
    }

    /// Looks for the album on the other services the listener can use, all at once.
    private func findCopies() async {
        let album = origin.album
        let count = origin.tracks.count
        guard count > 0 else { return }
        let others = model.browseProviders(.search).filter { $0.id != album.provider }
        let model = self.model
        let tasks = others.map { provider in
            Task { (provider.id, await AlbumLinks.find(album, trackCount: count, on: provider, model: model)) }
        }
        await withTaskCancellationHandler {
            for task in tasks {
                let (service, copy) = await task.value
                if let copy, !Task.isCancelled { copies[service] = copy }
            }
        } onCancel: {
            for task in tasks { task.cancel() }
        }
    }
}

// MARK: Playlist

struct PlaylistPage: View {
    let playlist: Playlist
    @Environment(AppModel.self) private var model
    /// The playlist as loaded, for one opened from a link (it comes without a name).
    @State private var loaded: Playlist?

    var body: some View {
        let shown = playlist.title.isEmpty ? loaded ?? playlist : playlist
        Loader(key: "playlist:\(playlist.id)", reload: { try await load(fresh: true) }) { try await load(fresh: false) } content: { detail in
            PlaylistContent(detail: detail)
                .onAppear { loaded = detail.playlist }
        }
        .navigationTitle(shown.title)
        .navigationBarTitleDisplayMode(.inline)
        .toolbar {
            if !shown.title.isEmpty {
                ToolbarItem(placement: .topBarTrailing) {
                    Menu { ItemMenu(item: .playlist(shown)) } label: { Label("More", systemImage: "ellipsis") }
                }
            }
        }
    }

    /// `fresh`: pulled down to load again.
    private func load(fresh: Bool) async throws -> PlaylistDetail {
        guard let provider = model.provider(playlist.provider) else { throw ProviderError.notFound }
        return try await model.keptPlaylist(playlist.providerID, from: provider, fresh: fresh)
    }
}

private struct PlaylistContent: View {
    let detail: PlaylistDetail
    @Environment(AppModel.self) private var model
    @Environment(\.isShortScreen) private var isShortScreen
    @Environment(\.colorScheme) private var scheme
    @State private var palette: ArtworkPalette?
    @State private var more: [Track] = []
    /// Where the songs in `more` are in the whole playlist, and how many entries the pages so far listed.
    @State private var morePlaces: [String: Int] = [:]
    @State private var entries = 0
    @State private var continuation: String?
    @State private var loadingMore = false
    /// The next page didn't load, also when asked for again: the page's end says so and offers Try Again.
    @State private var restFailed = false
    /// Songs taken out of the playlist here (the page doesn't load again for it).
    @State private var removed: Set<String> = []
    @State private var reordering = false
    /// The order set in the Edit Order sheet, shown until the page loads again.
    @State private var reordered: [Track]?

    var body: some View {
        let playlist = detail.playlist
        let tracks = self.tracks
        let own = model.editablePlaylists[playlist.provider]?.contains { $0.id == playlist.id } == true
        let tint = PageTint(palette: palette, scheme: scheme)
        let context = PlaybackContext.playlist(playlist)
        let isCurrent = model.isSource(context)
        let flowOn = model.playback.settings.isFlowOn(context)
        let count = playlist.trackCount.map { String(localized: "\($0) songs", bundle: .app) }
        ScrollView {
            LazyVStack(alignment: .leading, spacing: 0) {
                CoverHeader(artwork: playlist.artwork, title: playlist.title, artist: playlist.owner,
                            meta: [playlist.provider.displayName, count].compactMap { $0 }.joined(separator: " · "),
                            placeholder: "music.note.list", tint: tint)
                TintedPlayButtons(
                    tint: tint,
                    isCurrentPlaying: isCurrent && model.player.isPlaying,
                    disabled: tracks.isEmpty,
                    play: {
                        if model.togglesHere(isCurrent) { model.player.togglePlayPause() } else {
                            Task { await model.playPlaylist(tracks, continuation: continuation, playlist: playlist) }
                        }
                    },
                    shuffle: { Task { await model.playPlaylist(tracks, continuation: continuation, playlist: playlist, shuffled: true) } }
                )
                .padding(.horizontal, Metrics.gutter)
                .padding(.bottom, 12)
                CollectionDownloadRow(tracks: tracks, collection: .item(.playlist(playlist)), isPartial: continuation != nil,
                                      total: playlist.trackCount, rest: { await loadRest(asking: $0) })
                    .padding(.horizontal, Metrics.gutter)
                    .padding(.bottom, 4)
                HStack(spacing: 22) {
                    if own, model.canReorder(playlist), !tracks.isEmpty {
                        Button { reordering = true } label: {
                            Label("Edit Order", systemImage: "arrow.up.arrow.down").font(.subheadline.weight(.semibold))
                        }
                        .buttonStyle(.plain)
                        .foregroundStyle(tint.accent)
                    }
                    if !tracks.isEmpty { FlowPlaylistToggle(context: context) }
                }
                .padding(.horizontal, Metrics.gutter)
                .padding(.bottom, isShortScreen ? 12 : 22)
                if let summary = playlist.summary, !summary.isEmpty {
                    ExpandableText(text: summary).padding(.horizontal, Metrics.gutter).padding(.bottom, 16)
                }
                ForEach(Array(tracks.enumerated()), id: \.element.id) { i, track in
                    // One view per song: a lazy stack mixes up two views under one id when Flow adds or removes the
                    // line under each song.
                    VStack(alignment: .leading, spacing: 0) {
                        SongRow(track: track, source: context, subtitle: track.artistLine, showsDuration: true,
                                remove: own ? { remove(track, from: playlist) } : nil) {
                            Task { await model.playPlaylist(tracks, continuation: continuation, playlist: playlist, startAt: i) }
                        }
                        .padding(.vertical, 5)
                        .padding(.horizontal, Metrics.gutter)
                        .modifier(SwipeToRemove(remove: own ? { remove(track, from: playlist) } : nil))
                        if flowOn {
                            FlowSongLine(track: track, next: i + 1 < tracks.count ? tracks[i + 1] : nil)
                                .padding(.leading, Metrics.gutter + 60)
                                .padding(.trailing, Metrics.gutter)
                                .padding(.bottom, 6)
                        }
                    }
                    .onAppear { if i == tracks.count - 1 { loadMore() } }
                }
                if loadingMore {
                    ProgressView().frame(maxWidth: .infinity).padding()
                } else if restFailed, continuation != nil {
                    VStack(spacing: 10) {
                        Text("The rest couldn't be loaded.").foregroundStyle(.secondaryText)
                        Button("Try Again") {
                            restFailed = false
                            loadMore()
                        }
                        .buttonStyle(.glass)
                    }
                    .font(.subheadline)
                    .frame(maxWidth: .infinity)
                    .padding()
                }
            }
            .padding(.bottom, 32)
        }
        .modifier(CoverColors(artwork: playlist.artwork, palette: $palette))
        .environment(\.openPlaylist, .service(playlist.id))
        .tint(tint.accent)
        .collapsingTitle(playlist.title, after: CoverHeader.artworkSide(short: isShortScreen) + 60)
        .onAppear { if continuation == nil, more.isEmpty, reordered == nil { continuation = detail.continuation } }
        // Loaded again: the first page is the new one, and the pages after it stay.
        .onChange(of: detail) { _, new in
            let first = Set(new.tracks.map(\.id))
            more.removeAll { first.contains($0.id) }
            restFailed = false
            if more.isEmpty, reordered == nil { continuation = new.continuation }
        }
        .sheet(isPresented: $reordering) {
            ServicePlaylistOrderSheet(playlist: playlist) { order in
                reordered = order
                removed = []
                continuation = nil
            }
            .sheetToasts()
        }
    }

    /// The songs loaded so far, without the ones removed here.
    private var tracks: [Track] {
        (reordered ?? (detail.tracks + more)).filter { !removed.contains($0.id) }
    }

    private func remove(_ track: Track, from playlist: Playlist) {
        let place = place(of: track)
        withAnimation { _ = removed.insert(track.id) }
        Task {
            let gone = await model.remove(track, fromServicePlaylist: playlist, at: place) {
                withAnimation { _ = removed.remove(track.id) }
            }
            if !gone { withAnimation { _ = removed.remove(track.id) } }
        }
    }

    /// The song's place in the playlist as it is now on the service, entries the page leaves out and songs removed here
    /// counted, so Undo puts it back there.
    private func place(of track: Track) -> Int? {
        var places = morePlaces
        if let reordered {
            places = Dictionary(reordered.enumerated().map { ($1.id, $0) }, uniquingKeysWith: { first, _ in first })
        } else {
            for (i, song) in detail.tracks.enumerated() {
                places[song.id] = detail.positions.flatMap { $0.indices.contains(i) ? $0[i] : nil } ?? i
            }
        }
        guard let place = places[track.id] else { return nil }
        return place - removed.filter { id in places[id].map { $0 < place } ?? false }.count
    }

    /// The next page, as the list scrolls to its end.
    private func loadMore() {
        guard continuation != nil, !loadingMore, !restFailed else { return }
        loadingMore = true
        Task {
            _ = await loadPage()
            loadingMore = false
        }
    }

    /// Loads one more page into the list, trying again when it fails. Its token stays when it keeps failing.
    private func loadPage() async -> Bool {
        guard let token = continuation, let provider = model.provider(detail.playlist.provider) else { return false }
        do {
            let page = try await Retry.run { try await model.keptTracks(token, from: provider) }
            guard continuation == token else { return true }
            let seen = Set((detail.tracks + more).map(\.id))
            let base = max(entries, detail.entryCount ?? detail.tracks.count)
            for (i, song) in page.items.enumerated() where !seen.contains(song.id) {
                more.append(song)
                morePlaces[song.id] = page.positions.flatMap { $0.indices.contains(i) ? $0[i] : nil } ?? base + i
            }
            entries = base + (page.entryCount ?? page.items.count)
            continuation = page.continuation == token ? nil : page.continuation
            restFailed = false
            return true
        } catch {
            if !Task.isCancelled, continuation == token { restFailed = true }
            return false
        }
    }

    /// Loads every page left into the list and returns all its songs. When that fails: nil, or with `asking` the part
    /// that loaded if the listener takes it.
    private func loadRest(asking: Bool) async -> [Track]? {
        while loadingMore {
            try? await Task.sleep(for: .milliseconds(150))
            if Task.isCancelled { return nil }
        }
        loadingMore = true
        var pages = 0
        while continuation != nil, pages < AppModel.maxPlaylistPages, await loadPage() { pages += 1 }
        loadingMore = false
        guard continuation != nil else { return tracks }
        guard asking else { return nil }
        let part = AppModel.TrackList(tracks: tracks, isPartial: true, total: detail.playlist.trackCount)
        return await model.confirmed(part) ? part.tracks : nil
    }
}

// MARK: Text

struct ExpandableText: View {
    let text: String
    var lineLimit = 3
    @State private var expanded = false
    /// Heights of the text at its line limit and in full: "More" shows only when the limit cuts something off.
    @State private var limitedHeight: CGFloat = 0
    @State private var fullHeight: CGFloat = 0

    private var isTruncated: Bool { fullHeight > limitedHeight + 1 }

    var body: some View {
        Button {
            guard isTruncated || expanded else { return }
            withAnimation(.snappy) { expanded.toggle() }
        } label: {
            VStack(alignment: .leading, spacing: 4) {
                Text(text)
                    .font(.subheadline)
                    .foregroundStyle(.secondaryText)
                    .lineLimit(expanded ? nil : lineLimit)
                    .multilineTextAlignment(.leading)
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .onGeometryChange(for: CGFloat.self) { $0.size.height } action: { if !expanded { limitedHeight = $0 } }
                    .background(alignment: .topLeading) {
                        Text(text)
                            .font(.subheadline)
                            .multilineTextAlignment(.leading)
                            .fixedSize(horizontal: false, vertical: true)
                            .frame(maxWidth: .infinity, alignment: .leading)
                            .hidden()
                            .onGeometryChange(for: CGFloat.self) { $0.size.height } action: { fullHeight = $0 }
                    }
                if !expanded, isTruncated { Text("More").font(.subheadline.weight(.semibold)).foregroundStyle(.tint) }
            }
            .frame(maxWidth: .infinity, alignment: .leading)
            .contentShape(.rect)
        }
        .buttonStyle(.plain)
        .accessibilityHint(isTruncated && !expanded ? "Shows the full text" : "")
    }
}
