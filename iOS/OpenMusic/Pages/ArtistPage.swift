import OpenMusicCore
import SwiftUI

// MARK: Artist

/// An artist across services: a full-bleed portrait over a wash of its colors, Play / Shuffle in them, and the
/// music from every service the listener can use ("All", merged) or from one of them.
struct ArtistPage: View {
    let artist: Artist
    @Environment(AppModel.self) private var model
    @State private var hub: ArtistHub

    init(artist: Artist) {
        self.artist = artist
        _hub = State(initialValue: ArtistHub(origin: artist))
    }

    var body: some View {
        // An artist opened from a link comes without a name: the loaded one has it.
        let shown = artist.name.isEmpty ? hub.originDetail?.artist ?? artist : artist
        ArtistContent(hub: hub)
            .navigationTitle(shown.name)
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                if !shown.name.isEmpty {
                    ToolbarItem(placement: .topBarTrailing) {
                        Menu { ItemMenu(item: .artist(shown)) } label: { Label("More", systemImage: "ellipsis") }
                    }
                }
            }
            .task(id: model.refreshTick) { await hub.load(model, force: false) }
    }
}

/// Which music the page shows.
private enum ArtistSource: Hashable {
    case all
    case service(ProviderID)
}

private struct ArtistContent: View {
    let hub: ArtistHub
    @Environment(AppModel.self) private var model
    @Environment(\.isShortScreen) private var isShortScreen
    @Environment(\.colorScheme) private var scheme
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(\.dynamicTypeSize) private var typeSize
    @State private var source: ArtistSource = .all
    @State private var palette: ArtworkPalette?
    @State private var showsAllSongs = false
    @State private var appeared = false
    @ScaledMetric(relativeTo: .largeTitle) private var nameSize: CGFloat = 46

    private var tint: PageTint { PageTint(palette: palette, scheme: scheme) }
    private var heroHeight: CGFloat { isShortScreen ? 330 : 470 }

    var body: some View {
        let view = ArtistView(hub: hub, source: effectiveSource, main: model.mainService.main)
        ScrollView {
            VStack(alignment: .leading, spacing: 0) {
                hero(view)
                controls(view)
                    .padding(.horizontal, Metrics.gutter)
                    .padding(.top, 14)
                if hub.switcherServices.count > 1 {
                    switcher
                        .padding(.top, 20)
                        .transition(.opacity)
                }
                sections(view)
                    .padding(.top, 30)
            }
            .padding(.bottom, 36)
            .animation(reduceMotion ? .easeOut(duration: 0.2) : .spring(duration: 0.55, bounce: 0.12), value: hub.revision)
            .animation(reduceMotion ? nil : .snappy, value: source)
            .animation(reduceMotion ? nil : .snappy, value: showsAllSongs)
        }
        .ignoresSafeArea(edges: .top)
        .background { PaletteBackground(palette: palette) }
        .tint(tint.accent)
        .refreshable { await hub.load(model, force: true) }
        .collapsingTitle(hub.originDetail?.artist.name ?? hub.origin.name, after: heroHeight - 90, clearsEdge: true)
        .task(id: heroArtwork?.shownURLNow(minPixels: 64)) {
            guard let sampled = await ArtworkPalette.resolved(heroArtwork) else { return }
            withAnimation(.easeInOut(duration: 0.7)) { palette = sampled }
        }
        .onAppear {
            if palette == nil { palette = ArtworkPalette.cached(heroArtwork) }
            withAnimation(reduceMotion ? .easeOut(duration: 0.2) : .smooth(duration: 0.6).delay(0.05)) { appeared = true }
        }
        .sensoryFeedback(.selection, trigger: source)
    }

    /// "All" when the chosen service isn't there (any more).
    private var effectiveSource: ArtistSource {
        if case .service(let id) = source, !hub.loadedServices.contains(id) { return .all }
        return source
    }

    /// The portrait: the page's own service's, else the first one found.
    private var heroArtwork: Artwork? {
        if case .service(let id) = effectiveSource, let art = hub.detail(id)?.artist.artwork { return art }
        return hub.originDetail?.artist.artwork ?? hub.origin.artwork
            ?? hub.loadedServices.lazy.compactMap { hub.detail($0)?.artist.artwork }.first
    }

    // MARK: Header

    private func hero(_ view: ArtistView) -> some View {
        ZStack(alignment: .bottomLeading) {
            GeometryReader { geo in
                let minY = geo.frame(in: .scrollView).minY
                let stretch = max(0, minY)
                // Scrolling up, the portrait moves at 60 % of the page's speed.
                let parallax = reduceMotion ? 0 : max(0, -minY) * 0.4
                ArtworkView(artwork: heroArtwork, points: 440, placeholder: "music.mic")
                    .frame(width: geo.size.width, height: geo.size.height + stretch)
                    .clipped()
                    .mask {
                        LinearGradient(stops: [.init(color: .black, location: 0), .init(color: .black, location: 0.45),
                                               .init(color: .black.opacity(0.55), location: 0.72), .init(color: .clear, location: 1)],
                                       startPoint: .top, endPoint: .bottom)
                    }
                    .offset(y: -stretch + parallax)
                    .accessibilityHidden(true)
            }
            .frame(height: heroHeight)

            VStack(alignment: .leading, spacing: 8) {
                Text(view.name)
                    .font(.system(size: nameSize, weight: .heavy))
                    .foregroundStyle(.primary)
                    .lineLimit(typeSize.isAccessibilitySize ? 4 : 2)
                    .minimumScaleFactor(0.5)
                    .shadow(color: scheme == .dark ? .black.opacity(0.45) : .white.opacity(0.6), radius: 14)
                    .accessibilityAddTraits(.isHeader)
                if !view.stats.isEmpty {
                    ViewThatFits(in: .horizontal) {
                        HStack(spacing: 14) { statItems(view.stats) }
                        VStack(alignment: .leading, spacing: 4) { statItems(view.stats) }
                    }
                }
            }
            .padding(.horizontal, Metrics.gutter)
            .padding(.bottom, 4)
            .opacity(appeared ? 1 : 0)
            .offset(y: appeared || reduceMotion ? 0 : 16)
        }
    }

    @ViewBuilder
    private func statItems(_ stats: [ArtistStats.Stat]) -> some View {
        ForEach(stats) { stat in
            HStack(spacing: 6) {
                ServiceMark(id: stat.service, size: 16)
                Text(stat.text)
                    .font(.subheadline.weight(.semibold))
                    .foregroundStyle(.secondaryText)
            }
            .accessibilityElement(children: .combine)
            .accessibilityLabel(Text(verbatim: "\(stat.service.displayName): \(stat.text)"))
        }
    }

    private func controls(_ view: ArtistView) -> some View {
        let context = view.context
        let isCurrent = model.isSource(context)
        return HStack(spacing: 10) {
            TintedPlayButtons(
                tint: tint,
                isCurrentPlaying: isCurrent && model.player.isPlaying,
                disabled: view.playable.isEmpty,
                play: {
                    if model.togglesHere(isCurrent) { model.player.togglePlayPause() } else { model.play(view.playable, from: context) }
                },
                shuffle: { model.play(view.playable, shuffled: true, from: context) }
            )
            if let radio = view.radio, model.can(.radio, radio.service) {
                Button {
                    model.startRadio(seedID: radio.seed, title: view.name, provider: radio.service)
                } label: {
                    Image(systemName: "dot.radiowaves.left.and.right")
                        .font(.headline)
                        .foregroundStyle(tint.accent)
                        .frame(minWidth: 30, minHeight: isShortScreen ? 22 : 30)
                }
                .buttonStyle(.glass)
                .buttonBorderShape(.circle)
                .controlSize(.large)
                .accessibilityLabel("Start Radio")
            }
            followButton(view)
        }
        .opacity(appeared ? 1 : 0)
    }

    /// One service: a toggle. "All": a menu with each service the listener can follow on.
    @ViewBuilder
    private func followButton(_ view: ArtistView) -> some View {
        let services = view.services.filter { hub.canFollow($0, model) }
        if services.count == 1, let service = services.first {
            let followed = hub.isFollowed(service) == true
            Button {
                hub.toggleFollow(service, model)
            } label: {
                Image(systemName: followed ? "person.crop.circle.badge.checkmark" : "person.crop.circle.badge.plus")
                    .font(.headline)
                    .foregroundStyle(tint.accent)
                    .contentTransition(.symbolEffect(.replace))
                    .frame(minWidth: 30, minHeight: isShortScreen ? 22 : 30)
            }
            .buttonStyle(.glass)
            .buttonBorderShape(.circle)
            .controlSize(.large)
            .accessibilityLabel(followed ? "Following" : "Follow")
            .accessibilityValue(service.displayName)
            .sensoryFeedback(.success, trigger: followed)
        } else if services.count > 1 {
            let all = services.allSatisfy { hub.isFollowed($0) == true }
            Menu {
                ForEach(services, id: \.self) { service in
                    let followed = hub.isFollowed(service) == true
                    Button(followed ? String(localized: "Unfollow on \(service.displayName)", bundle: .app)
                                    : String(localized: "Follow on \(service.displayName)", bundle: .app),
                           systemImage: followed ? "person.crop.circle.badge.minus" : "person.crop.circle.badge.plus") {
                        hub.toggleFollow(service, model)
                    }
                }
            } label: {
                Image(systemName: all ? "person.crop.circle.badge.checkmark" : "person.crop.circle.badge.plus")
                    .font(.headline)
                    .foregroundStyle(tint.accent)
                    .frame(minWidth: 30, minHeight: isShortScreen ? 22 : 30)
            }
            .buttonStyle(.glass)
            .buttonBorderShape(.circle)
            .controlSize(.large)
            .accessibilityLabel(all ? "Following" : "Follow")
        }
    }

    private var switcher: some View {
        ScrollView(.horizontal) {
            HStack(spacing: 8) {
                ServiceChip(title: String(localized: "All", bundle: .app), selected: effectiveSource == .all, tint: tint) {
                    source = .all
                }
                ForEach(hub.switcherServices, id: \.self) { service in
                    let loading = hub.detail(service) == nil
                    ServiceChip(title: service.displayName, service: service, selected: effectiveSource == .service(service),
                                loading: loading, tint: tint) {
                        source = .service(service)
                    }
                    .accessibilityLabel(loading ? String(localized: "\(service.displayName), loading", bundle: .app) : service.displayName)
                    .transition(.scale(scale: 0.8).combined(with: .opacity))
                }
            }
            .padding(.vertical, 2)
        }
        .scrollIndicators(.hidden)
        .contentMargins(.horizontal, Metrics.gutter, for: .scrollContent)
    }

    // MARK: Sections

    @ViewBuilder
    private func sections(_ view: ArtistView) -> some View {
        LazyVStack(alignment: .leading, spacing: 36) {
            if let failure = hub.failure {
                LoadFailedView(message: failure) { Task { await hub.load(model, force: true) } }
                    .frame(minHeight: 240)
            } else if view.isEmpty {
                ProgressView()
                    .controlSize(.large)
                    .frame(maxWidth: .infinity, minHeight: 200)
            }
            if !view.songs.isEmpty {
                topSongs(view).arrivingSection(reduceMotion)
            }
            releaseRow(String(localized: "Albums", bundle: .app), view.albums, view)
            releaseRow(String(localized: "Singles & EPs", bundle: .app), view.singles, view)
            if !view.playlists.isEmpty {
                VStack(alignment: .leading, spacing: 14) {
                    SectionHeader(title: String(localized: "Playlists", bundle: .app))
                    Carousel { ForEach(view.playlists) { MediaCard(item: .playlist($0)) } }
                }
                .arrivingSection(reduceMotion)
            }
            if !view.soundCloudTracks.isEmpty || !view.soundCloudPlaylists.isEmpty {
                soundCloudSection(view).arrivingSection(reduceMotion)
            }
            releaseRow(String(localized: "Appears On", bundle: .app), view.appearsOn, view)
            if !view.related.isEmpty {
                VStack(alignment: .leading, spacing: 14) {
                    SectionHeader(title: String(localized: "Similar Artists", bundle: .app))
                    Carousel { ForEach(view.related) { ArtistCircle(artist: $0) } }
                }
                .arrivingSection(reduceMotion)
            }
            if let bio = view.bio {
                VStack(alignment: .leading, spacing: 10) {
                    SectionHeader(title: String(localized: "About \(view.name)", bundle: .app))
                    VStack(alignment: .leading, spacing: 10) {
                        ExpandableText(text: bio.text, lineLimit: 5)
                        if view.showsTags { ServiceTag(provider: bio.service) }
                    }
                    .padding(16)
                    .background(.thinMaterial, in: .rect(cornerRadius: 18))
                    .padding(.horizontal, Metrics.gutter)
                }
                .arrivingSection(reduceMotion)
            }
        }
    }

    private func topSongs(_ view: ArtistView) -> some View {
        let limit = showsAllSongs ? 25 : 10
        let shown = Array(view.songs.prefix(limit))
        let tracks = view.songs.map(\.track)
        return VStack(alignment: .leading, spacing: 6) {
            SectionHeader(title: String(localized: "Top Songs", bundle: .app)) {
                if view.songs.count > 10 {
                    Button(showsAllSongs ? String(localized: "Show Less", bundle: .app) : String(localized: "Show More", bundle: .app)) {
                        showsAllSongs.toggle()
                    }
                    .font(.subheadline.weight(.semibold))
                }
            }
            .padding(.bottom, 4)
            ForEach(Array(shown.enumerated()), id: \.element.id) { i, song in
                SongRow(track: song.track, source: view.context, leading: .rankedArtwork(i + 1), subtitle: song.track.album?.title,
                        service: view.showsTags ? song.track.provider : nil) {
                    model.play(tracks, startAt: i, from: view.context)
                }
                .padding(.horizontal, Metrics.gutter)
                .padding(.vertical, 4)
                .transition(.opacity)
            }
        }
    }

    @ViewBuilder
    private func releaseRow(_ title: String, _ releases: [ArtistMerge.Release], _ view: ArtistView) -> some View {
        if !releases.isEmpty {
            VStack(alignment: .leading, spacing: 14) {
                SectionHeader(title: title)
                Carousel(spacing: 16) {
                    ForEach(releases) { release in
                        ReleaseCard(album: release.album, others: release.others, showsServices: view.showsTags)
                    }
                }
            }
            .arrivingSection(reduceMotion)
        }
    }

    private func soundCloudSection(_ view: ArtistView) -> some View {
        VStack(alignment: .leading, spacing: 10) {
            SectionHeader(title: String(localized: "More on SoundCloud", bundle: .app)) {
                ServiceMark(id: .soundcloud, size: 24)
            }
            ForEach(Array(view.soundCloudTracks.enumerated()), id: \.element.id) { i, track in
                SongRow(track: track, source: view.context, subtitle: track.artistLine) {
                    model.play(view.soundCloudTracks, startAt: i, from: view.context)
                }
                .padding(.horizontal, Metrics.gutter)
                .padding(.vertical, 4)
            }
            if !view.soundCloudPlaylists.isEmpty {
                Carousel { ForEach(view.soundCloudPlaylists) { MediaCard(item: .playlist($0)) } }
                    .padding(.top, 8)
            }
        }
    }
}

// MARK: What the page shows

/// The lists for the chosen source: one service's page as it is, or every service's merged.
@MainActor
private struct ArtistView {
    var name: String
    var services: [ProviderID]
    var context: PlaybackContext
    var stats: [ArtistStats.Stat] = []
    var songs: [ArtistMerge.Song] = []
    var albums: [ArtistMerge.Release] = []
    var singles: [ArtistMerge.Release] = []
    var appearsOn: [ArtistMerge.Release] = []
    var playlists: [Playlist] = []
    var related: [Artist] = []
    var bio: (text: String, service: ProviderID)?
    var radio: (seed: String, service: ProviderID)?
    var soundCloudTracks: [Track] = []
    var soundCloudPlaylists: [Playlist] = []
    /// More than one service in the lists: rows and cards say where they play from.
    var showsTags = false

    var playable: [Track] { songs.map(\.track).filter(\.isPlayable) }
    var isEmpty: Bool { songs.isEmpty && albums.isEmpty && singles.isEmpty && playlists.isEmpty && related.isEmpty && bio == nil }

    /// - Parameter main: the Main Service, whose copy of a song or release is the one shown.
    init(hub: ArtistHub, source: ArtistSource, main: ProviderID?) {
        let origin = hub.originDetail?.artist ?? hub.origin
        name = origin.name.isEmpty ? hub.origin.name : origin.name
        switch source {
        case .service(let id):
            services = [id]
        case .all:
            services = hub.loadedServices
        }
        let details = services.compactMap { hub.detail($0) }
        context = .artist(source == .all ? origin : details.first?.artist ?? origin)
        stats = details.compactMap(ArtistStats.stat)
        for d in details {
            if bio == nil, let text = d.bio, !text.isEmpty { bio = (text, d.artist.provider) }
            if radio == nil, let seed = d.radioSeed { radio = (seed, d.artist.provider) }
        }

        guard details.count > 1 else {
            // One service: its page as the service has it.
            guard let d = details.first else { return }
            songs = ArtistMerge.topSongs([(d.artist.provider, d.topTracks)])
            albums = d.albums.map { ArtistMerge.Release(album: $0, others: []) }
            singles = d.singles.map { ArtistMerge.Release(album: $0, others: []) }
            appearsOn = d.appearsOn.map { ArtistMerge.Release(album: $0, others: []) }
            playlists = d.playlists
            related = d.related
            return
        }

        showsTags = true
        let soundCloud = details.first { $0.artist.provider == .soundcloud }
        let others = details.filter { $0.artist.provider != .soundcloud }
        let ordered = MainService(main: main).shown(details) { $0.artist.provider }
        songs = Array(ArtistMerge.topSongs(ordered.map { ($0.artist.provider, $0.topTracks) }).prefix(25))
        albums = ArtistMerge.releases(ordered.map(\.albums))
        singles = ArtistMerge.releases(ordered.map(\.singles), excluding: Set(albums.map { ArtistMerge.releaseKey($0.album) }))
        appearsOn = ArtistMerge.releases(ordered.map(\.appearsOn))
        related = Array(ArtistMerge.related(ordered.map(\.related), excludingName: name).prefix(24))
        playlists = ArtistMerge.playlists(others.map(\.playlists))
        if let soundCloud, !others.isEmpty {
            // SoundCloud's own: uploads no other service has (and Top Songs didn't take), and its playlists.
            let elsewhere = Set(others.flatMap { $0.topTracks.map(ArtistMerge.songKey) })
            let shown = Set(songs.prefix(10).map(\.key))
            soundCloudTracks = Array(soundCloud.topTracks.filter { track in
                let key = ArtistMerge.songKey(track)
                return !elsewhere.contains(key) && !shown.contains(key)
            }.prefix(8))
            soundCloudPlaylists = soundCloud.playlists
        }
    }
}
