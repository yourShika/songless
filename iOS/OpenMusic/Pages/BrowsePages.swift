import OpenMusicCore
import SwiftUI

// MARK: Shelves

struct ShelfView: View {
    let shelf: Shelf

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            if shelf.moreToken != nil || shelf.items.count > 12 {
                LinkedSectionHeader(title: ShelfTitles.localized(shelf.title), subtitle: shelf.subtitle.map(ShelfTitles.localized),
                                    route: .shelf(shelf, shelf.items.first?.provider ?? .youtubeMusic))
            } else {
                SectionHeader(title: ShelfTitles.localized(shelf.title), subtitle: shelf.subtitle.map(ShelfTitles.localized))
            }
            if shelf.isCategoryShelf {
                CategoryTiles(categories: shelf.categories)
            } else {
                switch effectiveStyle {
                case .hero: HeroRow(items: shelf.items)
            case .trackList: TrackColumns(shelf: shelf)
            case .artists:
                Carousel {
                    ForEach(artists) { ArtistCircle(artist: $0) }
                }
                case .carousel:
                    Carousel {
                        ForEach(shelf.items) { MediaCard(item: $0) }
                    }
                }
            }
        }
    }

    /// A shelf of only songs reads better as rows than as cards.
    private var effectiveStyle: ShelfStyle {
        if shelf.style == .carousel, !shelf.items.isEmpty, shelf.items.allSatisfy({ if case .track = $0 { true } else { false } }) {
            return .trackList
        }
        if shelf.style == .carousel, !shelf.items.isEmpty, shelf.items.allSatisfy({ if case .artist = $0 { true } else { false } }) {
            return .artists
        }
        return shelf.style
    }

    private var artists: [Artist] {
        shelf.items.compactMap { if case .artist(let a) = $0 { a } else { nil } }
    }
}

/// Songs in pages of four rows that scroll sideways, like Apple Music's Top Songs.
private struct TrackColumns: View {
    let shelf: Shelf
    @Environment(AppModel.self) private var model

    var body: some View {
        let tracks = shelf.items.compactMap { if case .track(let t) = $0 { t } else { nil } }
        let columns = stride(from: 0, to: tracks.count, by: 4).map { Array(tracks[$0..<min($0 + 4, tracks.count)]) }
        ScrollView(.horizontal) {
            LazyHStack(alignment: .top, spacing: 16) {
                ForEach(Array(columns.enumerated()), id: \.offset) { c, column in
                    VStack(spacing: 0) {
                        ForEach(Array(column.enumerated()), id: \.element.id) { r, track in
                            TrackRow(track: track, source: nil) {
                                model.play(tracks, startAt: c * 4 + r, from: PlaybackContext(kind: .other, title: shelf.title))
                            }
                            .padding(.vertical, 5)
                            if r < column.count - 1 { Divider().padding(.leading, 60) }
                        }
                    }
                    .containerRelativeFrame(.horizontal) { width, _ in width - Metrics.gutter * 2 - 24 }
                }
            }
            .scrollTargetLayout()
        }
        .scrollIndicators(.hidden)
        .scrollTargetBehavior(.viewAligned)
        .contentMargins(.horizontal, Metrics.gutter, for: .scrollContent)
    }
}

/// Big cards for featured items: wide artwork with the title over a scrim.
private struct HeroRow: View {
    let items: [MediaItem]
    @Environment(AppModel.self) private var model

    var body: some View {
        ScrollView(.horizontal) {
            LazyHStack(spacing: 12) {
                ForEach(items) { item in
                    Button { model.open(item: item) } label: { card(item) }
                        .buttonStyle(.plain)
                        .contextMenu { ItemMenu(item: item) }
                }
            }
            .scrollTargetLayout()
        }
        .scrollIndicators(.hidden)
        .scrollTargetBehavior(.viewAligned)
        .contentMargins(.horizontal, Metrics.gutter, for: .scrollContent)
    }

    private func card(_ item: MediaItem) -> some View {
        ArtworkView(artwork: item.artwork, points: 340)
            .frame(height: 220)
            .containerRelativeFrame(.horizontal) { width, _ in width - Metrics.gutter * 2 - 24 }
            .overlay(alignment: .bottomLeading) {
                VStack(alignment: .leading, spacing: 2) {
                    Text(item.displayTitle).font(.title3.bold()).lineLimit(2)
                    if let subtitle = item.subtitle { Text(subtitle).font(.subheadline).lineLimit(1).opacity(0.85) }
                }
                .foregroundStyle(.white)
                .padding(16)
                .frame(maxWidth: .infinity, alignment: .leading)
                .padding(.top, 24)
                .background(LinearGradient(stops: [.init(color: .clear, location: 0), .init(color: .black.opacity(0.45), location: 0.45),
                                                    .init(color: .black.opacity(0.7), location: 1)],
                                           startPoint: .top, endPoint: .bottom))
            }
            .clipShape(.rect(cornerRadius: 12))
            .accessibilityElement(children: .combine)
    }
}

/// Shelves stacked in a scrolling page.
struct ShelfStack: View {
    let shelves: [Shelf]
    /// Home's own things above the shelves: the Recap (`HomeStats`), Continue Listening, Your Mix and the like.
    var isHome = false
    @Environment(AppModel.self) private var model
    @State private var scrolled: CGFloat = 0

    var body: some View {
        ScrollView {
            LazyVStack(alignment: .leading, spacing: 30) {
                if isHome {
                    HomeStats()
                    HomeSuggestions()
                }
                ForEach(shelves) { ShelfView(shelf: $0) }
            }
            .padding(.top, 8)
            .padding(.bottom, 24)
        }
        .onScrollGeometryChange(for: CGFloat.self) { $0.contentOffset.y + $0.contentInsets.top } action: { _, y in
            scrolled = y
        }
        // Color at the top: the song playing, else the first cover on the page. Fades as the page scrolls.
        .background(alignment: .top) {
            ColorGlow(artwork: model.player.current?.artwork ?? firstArtwork, fade: max(0, 1 - scrolled / 380))
        }
    }

    private var firstArtwork: Artwork? {
        shelves.lazy.flatMap(\.items).compactMap(\.artwork).first
    }
}

/// A soft wash of a cover's colors behind the top of a page, fading into the black below: two glows from the
/// top corners in the cover's own colors, darkened enough that white titles stay readable.
struct ColorGlow: View {
    let artwork: Artwork?
    var fade: Double = 1
    @State private var palette: ArtworkPalette?

    var body: some View {
        let p = palette ?? ArtworkPalette.cached(artwork)
        ZStack {
            if let p {
                RadialGradient(colors: [p.colors[0].mix(with: .black, by: 0.2), .clear],
                               center: .topLeading, startRadius: 0, endRadius: 460)
                RadialGradient(colors: [p.colors[2].mix(with: .black, by: 0.3), .clear],
                               center: .topTrailing, startRadius: 0, endRadius: 400)
                RadialGradient(colors: [p.colors[4].mix(with: .black, by: 0.35).opacity(0.7), .clear],
                               center: UnitPoint(x: 0.5, y: 0.35), startRadius: 0, endRadius: 300)
            }
        }
        .frame(height: 520)
        .frame(maxWidth: .infinity)
        .mask(LinearGradient(stops: [.init(color: .black, location: 0), .init(color: .black.opacity(0.6), location: 0.45),
                                     .init(color: .clear, location: 1)], startPoint: .top, endPoint: .bottom))
        .opacity(0.9 * fade)
        .animation(.easeInOut(duration: 0.8), value: p)
        .ignoresSafeArea()
        .allowsHitTesting(false)
        .accessibilityHidden(true)
        .task(id: artwork?.shownURLNow(minPixels: 60)) {
            guard let artwork, let sampled = await ArtworkPalette.load(artwork, patience: .view) else { return }
            ArtworkPalette.remember(sampled, for: artwork)
            withAnimation(.easeInOut(duration: 0.8)) { palette = sampled }
        }
    }
}

// MARK: Home / New

/// Loads shelves from every service that can browse (the Main Service first, or it alone), in parallel; what a service
/// before shows isn't shown again (`ShelfMerge`).
@MainActor
func loadShelves(_ model: AppModel, _ capability: ProviderCapabilities) async throws -> [Shelf] {
    await model.resumeSessions()
    let tasks = model.suggestingProviders(capability).map { provider in
        Task { capability == .home ? try await provider.home() : try await provider.explore() }
    }
    var answers: [[Shelf]] = []
    var errors: [any Error] = []
    for task in tasks {
        do { answers.append(try await task.value) } catch { errors.append(error) }
    }
    if answers.allSatisfy(\.isEmpty), let first = errors.first { throw first }
    YouTubePageCheck.tell(ifIn: errors)
    // Hundreds of names: not on the main actor.
    let shelves = answers
    return await Task.detached(priority: .userInitiated) { ShelfMerge.merge(shelves).map(\.shelf) }.value
}

/// Home's shelves. When Home loads again because the sign-in changed, the shelves on screen keep their place and the new
/// ones come below them.
@MainActor
func loadHome(_ model: AppModel) async throws -> [Shelf] {
    do {
        let shelves = try await loadShelves(model, .home).keepingOrder(of: model.homeBefore)
        model.homeBefore = []
        model.homeFailed = false
        return shelves
    } catch {
        if !Task.isCancelled { model.homeFailed = true }
        throw error
    }
}

struct HomeTab: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        @Bindable var model = model
        NavigationStack(path: model.path(.home)) {
            Loader(key: "home", placeholder: { AnyView(HomeWaiting()) }, failed: { message, retry in
                AnyView(HomeWithout { LoadFailedView(message: message, retry: retry) })
            }) { try await loadHome(model) } content: { shelves in
                if shelves.isEmpty {
                    HomeWithout {
                        TileUnavailableView(title: "Nothing Here Yet", symbol: "music.note.house",
                                            message: Text("Play some music and Home fills up with picks for you."))
                    }
                    .onAppear { model.homeShown = true }
                } else {
                    ShelfStack(shelves: shelves, isHome: true).onAppear { model.homeShown = true }
                }
            }
            .navigationTitle("Home")
            // The large title and the account button share one row, as in Music.
            .toolbarTitleDisplayMode(.inlineLarge)
            .toolbar {
                ToolbarItem(placement: .topBarTrailing) {
                    // Named, not just a sparkle: it's the only way to New & Charts.
                    NavigationLink { NewPage() } label: { Label("New", systemImage: "sparkles").labelStyle(.titleAndIcon) }
                        .accessibilityLabel("New & Charts")
                }
                ToolbarItem(placement: .topBarTrailing) { AccountButton() }
            }
            .openMusicDestinations()
        }
        // Not on the tile: that one is another while Home loads.
        .fullScreenCover(item: $model.homeRecap) { RecapScreen(span: $0).sheetToasts() }
    }
}

// MARK: See All

struct ShelfPage: View {
    let shelf: Shelf
    let provider: ProviderID
    @Environment(AppModel.self) private var model

    var body: some View {
        Loader(key: "shelf:\(shelf.id)") { try await expanded() } content: { full in
            ShelfContent(shelf: full, provider: provider, categoryHex: CategoryColor.remembered[shelf.id])
        }
        .navigationTitle(ShelfTitles.localized(shelf.title))
        .navigationBarTitleDisplayMode(.inline)
    }

    private func expanded() async throws -> Shelf {
        guard let token = shelf.moreToken, let provider = model.provider(provider) else { return shelf }
        let more = try await provider.shelf(moreToken: token)
        return more.items.isEmpty ? shelf : more
    }
}

/// "See All" and a mood or genre: the title large on a wash of the category's color (or the first cover's colors),
/// then songs as rows with Play / Shuffle, or a grid of covers, portraits or category tiles.
private struct ShelfContent: View {
    let shelf: Shelf
    let provider: ProviderID
    /// The category's own color, when the page is a mood or genre.
    let categoryHex: String?
    @Environment(AppModel.self) private var model
    @Environment(\.colorScheme) private var scheme
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var palette: ArtworkPalette?
    @State private var appeared = false

    private var tracks: [Track] { shelf.items.compactMap { if case .track(let t) = $0 { t } else { nil } } }
    private var isTrackList: Bool { !shelf.items.isEmpty && tracks.count == shelf.items.count }
    private var categoryColor: Color? {
        categoryHex.map { CategoryColor.fill(hex: $0, title: shelf.title).top.mix(with: .white, by: 0.15) }
    }

    var body: some View {
        let tint = PageTint(palette: palette, scheme: scheme)
        let context = PlaybackContext(kind: .other, title: shelf.title)
        let isCurrent = model.isSource(context)
        let cover = shelf.items.lazy.compactMap(\.artwork).first
        ScrollView {
            LazyVStack(alignment: .leading, spacing: 0) {
                header(tint: tint)
                if shelf.isCategoryShelf {
                    LazyVGrid(columns: [GridItem(.adaptive(minimum: 160), spacing: 12)], spacing: 12) {
                        ForEach(shelf.categories) { CategoryTile(category: $0) }
                    }
                    .padding(.horizontal, Metrics.gutter)
                } else if isTrackList {
                    let tracks = tracks
                    TintedPlayButtons(
                        tint: tint,
                        isCurrentPlaying: isCurrent && model.player.isPlaying,
                        play: { if model.togglesHere(isCurrent) { model.player.togglePlayPause() } else { model.play(tracks, from: context) } },
                        shuffle: { model.play(tracks, shuffled: true, from: context) }
                    )
                    .padding(.horizontal, Metrics.gutter)
                    .padding(.bottom, 18)
                    ForEach(Array(tracks.enumerated()), id: \.element.id) { i, track in
                        SongRow(track: track, source: context, subtitle: track.artistLine, showsDuration: true) { model.play(tracks, startAt: i, from: context) }
                            .padding(.vertical, 5)
                            .padding(.horizontal, Metrics.gutter)
                    }
                } else {
                    LazyVGrid(columns: [GridItem(.adaptive(minimum: 150), spacing: 16, alignment: .top)], spacing: 24) {
                        ForEach(shelf.items) { cell($0) }
                    }
                    .padding(.horizontal, Metrics.gutter)
                }
            }
            .padding(.bottom, 32)
            .opacity(appeared ? 1 : 0)
            .offset(y: appeared || reduceMotion ? 0 : 18)
        }
        .background {
            if let categoryColor { ColorWash(color: categoryColor) } else { PaletteBackground(palette: palette) }
        }
        .tint(accent(tint))
        .collapsingTitle(ShelfTitles.localized(shelf.title), after: 70)
        .task(id: cover?.shownURLNow(minPixels: 64)) {
            guard categoryHex == nil else { return }
            if palette == nil { palette = ArtworkPalette.cached(cover) }
            guard let sampled = await ArtworkPalette.resolved(cover) else { return }
            withAnimation(.easeInOut(duration: 0.7)) { palette = sampled }
        }
        .onAppear { withAnimation(reduceMotion ? .easeOut(duration: 0.2) : .spring(duration: 0.55, bounce: 0.15)) { appeared = true } }
    }

    private func accent(_ tint: PageTint) -> Color {
        guard let categoryColor else { return tint.accent }
        return scheme == .dark ? categoryColor.mix(with: .white, by: 0.35) : categoryColor
    }

    @ViewBuilder
    private func cell(_ item: MediaItem) -> some View {
        switch item {
        case .artist(let a): ArtistCircle(artist: a)
        case .album(let a): ReleaseCard(album: a, subtitle: a.artistLine, width: 160)
        default: MediaCard(item: item, width: 160)
        }
    }

    private func header(tint: PageTint) -> some View {
        HStack(spacing: 16) {
            if let categoryColor {
                ColorTile(symbol: "music.note", color: categoryColor, size: 64)
            }
            VStack(alignment: .leading, spacing: 4) {
                Text(ShelfTitles.localized(shelf.title))
                    .font(.largeTitle.bold())
                    .lineLimit(3)
                    .minimumScaleFactor(0.7)
                    .accessibilityAddTraits(.isHeader)
                HStack(spacing: 6) {
                    ServiceMark(id: provider, size: 16)
                    Text(shelf.subtitle.flatMap { $0.isEmpty || $0 == provider.displayName ? nil : $0 } ?? provider.displayName)
                        .font(.subheadline.weight(.semibold))
                        .foregroundStyle(.secondaryText)
                        .lineLimit(1)
                }
            }
        }
        .padding(.horizontal, Metrics.gutter)
        .padding(.top, 8)
        .padding(.bottom, 22)
    }
}

// MARK: Moods & genres

extension Playlist {
    /// Providers mark mood/genre entries (not real playlists) with `extra["category"]`.
    var isCategory: Bool { extra["category"] != nil }
}

extension Shelf {
    var categories: [Playlist] { items.compactMap { if case .playlist(let p) = $0, p.isCategory { p } else { nil } } }
    var isCategoryShelf: Bool { !items.isEmpty && categories.count == items.count }
}

/// Moods and genres as two rows of colored tiles that scroll sideways.
private struct CategoryTiles: View {
    let categories: [Playlist]

    var body: some View {
        let rows = categories.count > 6 ? 2 : 1
        let columns = stride(from: 0, to: categories.count, by: rows).map { Array(categories[$0..<min($0 + rows, categories.count)]) }
        Carousel(spacing: 12) {
            ForEach(Array(columns.enumerated()), id: \.offset) { _, column in
                VStack(spacing: 12) {
                    ForEach(column) { CategoryTile(category: $0).frame(width: 180) }
                }
            }
        }
    }
}

/// A tile in the category's color with its name in white. Opens the category's playlists.
struct CategoryTile: View {
    let category: Playlist
    /// Search's grid uses taller tiles than New's carousel.
    var height: CGFloat = 84
    @Environment(AppModel.self) private var model

    var body: some View {
        let fill = CategoryColor.fill(hex: category.extra["color"], title: category.title)
        let radius: CGFloat = height >= 100 ? 14 : 12
        Button(action: open) {
            Text(category.title)
                .font(.headline)
                .foregroundStyle(.white)
                .lineLimit(2)
                .minimumScaleFactor(0.85)
                .multilineTextAlignment(.leading)
                .padding(height >= 100 ? 14 : 12)
                .frame(maxWidth: .infinity, minHeight: height, alignment: .bottomLeading)
                .background {
                    ZStack {
                        LinearGradient(colors: [fill.top, fill.bottom], startPoint: .topLeading, endPoint: .bottomTrailing)
                        RadialGradient(colors: [.white.opacity(0.16), .clear], center: .topTrailing, startRadius: 0, endRadius: 140)
                        // A large, faint note leaning out of the top right corner.
                        Image(systemName: "music.note")
                            .font(.system(size: height * 0.55, weight: .bold))
                            .foregroundStyle(.white.opacity(0.13))
                            .rotationEffect(.degrees(18))
                            .offset(x: 10, y: -6)
                            .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topTrailing)
                            .accessibilityHidden(true)
                    }
                }
                .clipShape(.rect(cornerRadius: radius))
                .contentShape(.rect(cornerRadius: radius))
        }
        .buttonStyle(PressScale())
        .accessibilityHint("Shows playlists for this mood or genre")
    }

    private func open() {
        if let token = category.extra["moreToken"] {
            CategoryColor.remembered[category.providerID] = category.extra["color"] ?? ""
            model.open(.shelf(Shelf(id: category.providerID, title: category.title, style: .carousel, items: [], moreToken: token), category.provider))
        } else {
            model.open(.playlist(category))
        }
    }
}

/// Tile colors from the provider's "#RRGGBB" color, darkened (hue kept) so the white label reads.
/// Categories without a usable color get a stable hue from their name.
nonisolated enum CategoryColor {
    struct Fill { let top: Color; let bottom: Color }

    /// The provider's color of each category opened this run, by shelf id ("" for none), for its page's wash.
    @MainActor static var remembered: [String: String] = [:]

    static func fill(hex: String?, title: String) -> Fill {
        let rgb = hex.flatMap(parse).flatMap { saturation($0) >= 0.22 ? $0 : nil } ?? fallback(title)
        let base = darkened(rgb, toLuminance: 0.24)
        let deep = darkened(base, toLuminance: 0.12)
        return Fill(top: color(base), bottom: color(deep))
    }

    static func parse(_ hex: String) -> (Double, Double, Double)? {
        var s = hex.trimmingCharacters(in: .whitespaces)
        if s.hasPrefix("#") { s.removeFirst() }
        if s.count == 8 { s.removeFirst(2) }
        guard s.count == 6, let v = UInt32(s, radix: 16) else { return nil }
        return (Double((v >> 16) & 0xFF) / 255, Double((v >> 8) & 0xFF) / 255, Double(v & 0xFF) / 255)
    }

    static func luminance(_ c: (Double, Double, Double)) -> Double {
        func ch(_ v: Double) -> Double { v <= 0.04045 ? v / 12.92 : pow((v + 0.055) / 1.055, 2.4) }
        return 0.2126 * ch(c.0) + 0.7152 * ch(c.1) + 0.0722 * ch(c.2)
    }

    static func darkened(_ c: (Double, Double, Double), toLuminance target: Double) -> (Double, Double, Double) {
        var c = c
        var steps = 0
        while luminance(c) > target, steps < 60 {
            c = (c.0 * 0.95, c.1 * 0.95, c.2 * 0.95)
            steps += 1
        }
        return c
    }

    static func saturation(_ c: (Double, Double, Double)) -> Double {
        let mx = max(c.0, c.1, c.2), mn = min(c.0, c.1, c.2)
        return mx == 0 ? 0 : (mx - mn) / mx
    }

    /// A stable hue from the title (FNV-1a), at a fixed saturation and value.
    static func fallback(_ title: String) -> (Double, Double, Double) {
        var hash: UInt32 = 2_166_136_261
        for byte in title.utf8 { hash = (hash ^ UInt32(byte)) &* 16_777_619 }
        let h = Double(hash % 360) / 60, s = 0.55, v = 0.85
        let i = Int(h) % 6, f = h - Double(Int(h))
        let p = v * (1 - s), q = v * (1 - s * f), t = v * (1 - s * (1 - f))
        switch i {
        case 0: return (v, t, p)
        case 1: return (q, v, p)
        case 2: return (p, v, t)
        case 3: return (p, q, v)
        case 4: return (t, p, v)
        default: return (v, p, q)
        }
    }

    static func color(_ c: (Double, Double, Double)) -> Color { Color(.sRGB, red: c.0, green: c.1, blue: c.2) }
}
