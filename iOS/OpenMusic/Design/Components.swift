import OpenMusicCore
import SwiftUI
import UIKit

// Direction: Apple Music for iPhone on iOS 26. System type with Dynamic Type, system materials and Liquid Glass
// controls, artwork carries the color. One accent (AccentColor, a warm red-pink) for links, the playing
// indicator and the primary Play button. No custom fonts, card shadows or gradient decoration.

extension EnvironmentValues {
    /// True on a short iPhone (SE class, under 740 points tall): headers shrink so music shows on the first screen.
    /// Set once by `RootView` from the window's height.
    @Entry var isShortScreen = false
    /// Items shown in Library's lists are in the listener's library: their menus offer Remove from Library / Unfollow.
    @Entry var isInLibrary = false
    /// The playlist whose page this is: its songs' menus don't offer to add them to it again.
    @Entry var openPlaylist: AppModel.AddTarget? = nil
}

extension ShapeStyle where Self == Color {
    /// Secondary text (artists, metadata, captions, footers): 4.5:1 or better on the system backgrounds, the grouped
    /// gray included: #636366 in light (about 5.4:1 on #F2F2F7, 6:1 on white), Apple's increased-contrast #AEAEB2 in
    /// dark. The plain `.secondary` label measured about 3.3:1 to 3.4:1.
    static var secondaryText: Color {
        // `@Sendable`: SwiftUI also asks for the color on its own render thread, and a closure of the main actor ends the app there.
        Color(UIColor { @Sendable traits in
            traits.userInterfaceStyle == .dark
                ? UIColor(red: 0xAE / 255, green: 0xAE / 255, blue: 0xB2 / 255, alpha: 1)
                : UIColor(red: 0x63 / 255, green: 0x63 / 255, blue: 0x66 / 255, alpha: 1)
        })
    }
}

enum Metrics {
    static let gutter: CGFloat = 20
    static let card: CGFloat = 160
    static let artistCircle: CGFloat = 120
    static let artworkRadius: CGFloat = 8
}

// MARK: Loading

enum LoadPhase<Value> {
    case loading
    case loaded(Value)
    case failed(String)
}

/// Loads a value through the page cache and shows it, with loading, error and retry states.
/// Cached values appear at once. Pull to refresh reloads (the child's scroll view picks up `.refreshable`).
struct Loader<Value: Sendable, Content: View>: View {
    let key: String
    let load: () async throws -> Value
    /// What pulling down loads, when that isn't `load` (a page that may come from this iPhone otherwise).
    private let reload: (() async throws -> Value)?
    @ViewBuilder let content: (Value) -> Content
    @Environment(AppModel.self) private var model
    @State private var phase: LoadPhase<Value> = .loading
    /// The key `phase` belongs to. The same Loader is reused when its key changes (a new search), and a result for
    /// an older key must never show under the new one.
    @State private var phaseKey: String?
    /// Bumped by every load; only the newest one may publish.
    @State private var generation = 0
    /// Shown while loading instead of the spinner (Home's shelves sketched out).
    private let placeholder: (() -> AnyView)?
    /// Shown when it couldn't load, with the reason and what tries again, instead of `LoadFailedView` alone.
    private let failed: ((String, @escaping () -> Void) -> AnyView)?

    init(key: String, placeholder: (() -> AnyView)? = nil, failed: ((String, @escaping () -> Void) -> AnyView)? = nil,
         reload: (() async throws -> Value)? = nil, load: @escaping () async throws -> Value,
         @ViewBuilder content: @escaping (Value) -> Content) {
        self.key = key
        self.placeholder = placeholder
        self.failed = failed
        self.reload = reload
        self.load = load
        self.content = content
    }

    var body: some View {
        Group {
            switch resolvedPhase {
            case .loading:
                if let placeholder {
                    placeholder()
                } else {
                    ProgressView()
                        .controlSize(.large)
                        .frame(maxWidth: .infinity, maxHeight: .infinity)
                }
            case .failed(let message):
                if let failed {
                    failed(message) { Task { await run(force: true) } }
                } else {
                    LoadFailedView(message: message) { Task { await run(force: true) } }
                }
            case .loaded(let value):
                content(value)
            }
        }
        .refreshable { await run(force: true) }
        .task(id: "\(key)#\(model.refreshTick)") { await run(force: false) }
    }

    /// A cache hit renders on the first frame, before `.task` runs. A phase for another key reads as loading.
    private var resolvedPhase: LoadPhase<Value> {
        let current: LoadPhase<Value> = phaseKey == key ? phase : .loading
        if case .loading = current, let hit: Value = model.cachedValue(key) { return .loaded(hit) }
        return current
    }

    private func run(force: Bool) async {
        let requestKey = key
        generation += 1
        let mine = generation
        if !force, let hit: Value = model.cachedValue(requestKey) {
            publish(.loaded(hit), key: requestKey)
            return
        }
        do {
            let value = try await model.cached(requestKey, force: force, force ? reload ?? load : load)
            // A newer load started (the key changed or the user refreshed): this answer is stale.
            guard mine == generation, !Task.isCancelled else { return }
            publish(.loaded(value), key: requestKey)
        } catch is CancellationError {
        } catch {
            guard mine == generation, !Task.isCancelled else { return }
            if case .loaded = phase, force, phaseKey == requestKey { model.report(error); return }
            publish(.failed(error.localizedDescription), key: requestKey)
        }
    }

    private func publish(_ new: LoadPhase<Value>, key: String) {
        phase = new
        phaseKey = key
    }
}

// MARK: Headers

struct SectionHeader<Trailing: View>: View {
    let title: String
    var subtitle: String?
    @ViewBuilder var trailing: Trailing

    var body: some View {
        HStack(alignment: .firstTextBaseline) {
            VStack(alignment: .leading, spacing: 2) {
                if let subtitle {
                    Text(subtitle.uppercased()).font(.caption.weight(.semibold)).foregroundStyle(.secondaryText)
                }
                Text(title).font(.title2.bold()).lineLimit(2)
            }
            Spacer(minLength: 8)
            trailing
        }
        .padding(.horizontal, Metrics.gutter)
        .accessibilityElement(children: .combine)
        .accessibilityAddTraits(.isHeader)
    }
}

extension SectionHeader where Trailing == EmptyView {
    init(title: String, subtitle: String? = nil) {
        self.init(title: title, subtitle: subtitle) { EmptyView() }
    }
}

/// Header that pushes a route with a chevron, like Apple Music's "Recently Played ›".
struct LinkedSectionHeader: View {
    let title: String
    var subtitle: String?
    let route: Route

    var body: some View {
        NavigationLink(value: route) {
            // Last baseline: the chevron sits on the title, not on the caption above it.
            HStack(alignment: .lastTextBaseline, spacing: 4) {
                VStack(alignment: .leading, spacing: 2) {
                    if let subtitle {
                        Text(subtitle.uppercased()).font(.caption.weight(.semibold)).foregroundStyle(.secondaryText)
                    }
                    Text(title).font(.title2.bold()).foregroundStyle(.primary).lineLimit(2)
                }
                Image(systemName: "chevron.forward").font(.title3.weight(.semibold)).foregroundStyle(.secondaryText)
                Spacer(minLength: 0)
            }
            .contentShape(.rect)
        }
        .buttonStyle(.plain)
        .padding(.horizontal, Metrics.gutter)
        .accessibilityAddTraits(.isHeader)
    }
}

// MARK: Cards

/// Album, playlist or song card: square artwork with title and subtitle underneath.
struct MediaCard: View {
    let item: MediaItem
    var width: CGFloat = Metrics.card
    /// Under the title instead of the item's own subtitle.
    var line: String?

    var body: some View {
        Group {
            if case .track = item {
                CardButton(item: item) { label }
            } else {
                NavigationLink(value: route) { label }.buttonStyle(.plain)
            }
        }
        .contextMenu { ItemMenu(item: item) }
    }

    private var route: Route {
        switch item {
        case .album(let a): .album(a)
        case .artist(let a): .artist(a)
        case .playlist(let p): .playlist(p)
        case .track: .library(.songs)
        }
    }

    private var label: some View {
        VStack(alignment: .leading, spacing: 6) {
            ArtworkView(artwork: item.artwork, points: width, placeholder: placeholder)
                .frame(width: width, height: width)
                .clipShape(.rect(cornerRadius: Metrics.artworkRadius))
                .overlay { RoundedRectangle(cornerRadius: Metrics.artworkRadius).strokeBorder(.separator.opacity(0.4), lineWidth: 0.5) }
            VStack(alignment: .leading, spacing: 1) {
                Text(item.displayTitle).font(.subheadline).foregroundStyle(.primary).lineLimit(2)
                if let subtitle = line ?? item.subtitle, !subtitle.isEmpty {
                    Text(subtitle).font(.subheadline).foregroundStyle(.secondaryText).lineLimit(1)
                }
            }
            .frame(width: width, alignment: .leading)
        }
        .contentShape(.rect)
        .accessibilityElement(children: .combine)
    }

    private var placeholder: String {
        switch item {
        case .playlist: "music.note.list"
        case .artist: "music.mic"
        default: "music.note"
        }
    }
}

/// Plays a song card on tap.
private struct CardButton<Label: View>: View {
    let item: MediaItem
    @ViewBuilder let label: Label
    @Environment(AppModel.self) private var model

    var body: some View {
        Button { model.open(item: item) } label: { label }
            .buttonStyle(.plain)
    }
}

struct ArtistCircle: View {
    let artist: Artist
    var size: CGFloat = Metrics.artistCircle

    var body: some View {
        NavigationLink(value: Route.artist(artist)) {
            VStack(spacing: 8) {
                ArtworkView(artwork: artist.artwork, points: size, placeholder: "music.mic")
                    .frame(width: size, height: size)
                    .clipShape(Circle())
                Text(artist.name)
                    .font(.subheadline)
                    .foregroundStyle(.primary)
                    .lineLimit(2)
                    .multilineTextAlignment(.center)
                    .frame(width: size)
            }
            .contentShape(.rect)
        }
        .buttonStyle(.plain)
        .contextMenu { ItemMenu(item: .artist(artist)) }
    }
}

/// A horizontally scrolling row with the page gutter and view-aligned snapping.
struct Carousel<Content: View>: View {
    var spacing: CGFloat = 14
    @ViewBuilder let content: Content

    var body: some View {
        ScrollView(.horizontal) {
            LazyHStack(alignment: .top, spacing: spacing) { content }
                .scrollTargetLayout()
        }
        .scrollIndicators(.hidden)
        .scrollTargetBehavior(.viewAligned)
        .contentMargins(.horizontal, Metrics.gutter, for: .scrollContent)
    }
}

// MARK: Track rows

/// A song in a list: `SongRow`, so every list looks the same (cover scaled with the text size, menu, marks).
struct TrackRow: View {
    let track: Track
    /// `SongRow.source`.
    let source: PlaybackContext?
    /// Track number for album lists; nil shows artwork.
    var number: Int?
    var showsArtist = true
    /// Shows which service the song plays from (in the listener's own playlists, which mix both).
    var service: ProviderID?
    let play: () -> Void

    var body: some View {
        SongRow(track: track, source: source, leading: number.map { .number($0) } ?? .artwork,
                subtitle: showsArtist ? track.artistLine : nil, service: service, play: play)
    }
}

struct ExplicitBadge: View {
    var body: some View {
        Image(systemName: "e.square.fill")
            .font(.caption)
            .foregroundStyle(.secondaryText)
            .accessibilityLabel("Explicit")
    }
}

/// Animated bars for the playing row; still while paused, so a paused app draws nothing.
struct PlayingIndicator: View {
    let isPlaying: Bool

    var body: some View {
        Image(systemName: "waveform")
            .font(.body.weight(.semibold))
            .foregroundStyle(.tint)
            .symbolEffect(.variableColor.iterative.dimInactiveLayers, options: .repeating, isActive: isPlaying)
            .accessibilityLabel(isPlaying ? "Playing" : "Paused")
    }
}

// MARK: Menus

struct TrackMenu: View {
    let track: Track
    /// Off where `AdjustMenu` stands beside it, which has Remove Start and End itself.
    var removesTrim = true
    @Environment(AppModel.self) private var model

    var body: some View {
        let isOwn = model.isOwn(track)
        Button("Play Next", systemImage: "text.line.first.and.arrowtriangle.forward") { model.playNext(.track(track)) }
        Button("Add to Queue", systemImage: "text.line.last.and.arrowtriangle.forward") { model.addToQueue(.track(track)) }
        RemoteQueueItems(item: .track(track))
        AddToMixMenu(item: .track(track))
        if model.canLike(track) {
            let liked = model.isLiked(track)
            Button(liked ? "Unlike" : "Like", systemImage: liked ? "heart.slash" : "heart") { model.toggleLike(track) }
        }
        DownloadMenuItem(track: track)
        if removesTrim { RemoveTrimButton(track: track) }
        Divider()
        if let seed = isOwn ? model.sharedMatch(of: track) : track, model.can(.radio, seed.provider) {
            Button("Start Radio", systemImage: "dot.radiowaves.left.and.right") { model.startRadio(track) }
        }
        GoToItems(track: track)
        VersionsMenuItems(track: track)
        if isOwn { OwnMenuItems(track: track) }
        if model.isPlayingHere(track) {
            Button("Stream Info", systemImage: "info.circle") { model.isStreamInfoPresented = true }
        }
        ShareItems(url: model.link(of: track), title: track.displayTitle + (track.artists.isEmpty ? "" : " – " + track.artistLine), item: .track(track))
        Button("Share as Picture…", systemImage: "photo") { model.cardTrack = track }
        BlockButton(what: .song(track))
    }
}

/// Go to Album and Go to Artist; for one of the listener's files inside Your Files, where its file names them.
struct GoToItems: View {
    let track: Track
    @Environment(AppModel.self) private var model

    var body: some View {
        if model.hasOwnAlbum(track) || !model.isOwn(track) {
            Button("Go to Album", systemImage: "square.stack") { model.goToAlbum(track) }
        }
        if model.ownArtist(of: track) != nil || !model.isOwn(track) {
            Button("Go to Artist", systemImage: "music.mic") { model.goToArtist(track) }
        }
    }
}

/// Copy Link and Share… for an item with a public web page (a stand-in shares its original's page).
struct ShareItems: View {
    let url: URL?
    let title: String
    /// A song, an album or a playlist with its links for all services.
    var item: MediaItem?
    @Environment(AppModel.self) private var model

    var body: some View {
        if let url {
            Divider()
            Button("Copy Link", systemImage: "link") { model.copyLink(url) }
            ShareLink(item: url, subject: Text(title), preview: SharePreview(title)) {
                Label("Share…", systemImage: "square.and.arrow.up")
            }
        }
        if let item, hasLinks(item) {
            Button("Links for All Services…", systemImage: "link.badge.plus") { model.linksItem = model.shared(item) }
        }
    }

    /// A playlist without a page (Liked Songs) has none to share.
    private func hasLinks(_ item: MediaItem) -> Bool {
        switch item {
        // One of the listener's files only has its match's.
        case .track(let track): url != nil || !model.isOwn(track)
        case .album: true
        case .playlist: url != nil
        case .artist: false
        }
    }
}

struct ItemMenu: View {
    let item: MediaItem
    @Environment(AppModel.self) private var model
    @Environment(\.isInLibrary) private var isInLibrary

    var body: some View {
        if case .track(let track) = item {
            TrackMenu(track: track)
        } else {
            Button("Play", systemImage: "play") { model.play(item) }
            if case .artist = item {} else {
                Button("Shuffle", systemImage: "shuffle") { model.play(item, shuffled: true) }
            }
            Divider()
            Button("Play Next", systemImage: "text.line.first.and.arrowtriangle.forward") { model.playNext(item) }
            Button("Add to Queue", systemImage: "text.line.last.and.arrowtriangle.forward") { model.addToQueue(item) }
            RemoteQueueItems(item: item)
            if case .artist = item {} else {
                AddToMixMenu(item: item)
                ConvertMenuButton(source: .item(item))
                ExportMenuButton(source: .item(item))
                Button("Download", systemImage: "arrow.down.circle") { model.download(item) }
                ListedItemMenu(item: item)
            }
            if let provider = model.provider(item.provider), provider.isSignedIn, provider.capabilities.contains(.library) {
                Divider()
                // Known saved: shown in Library, or added here since. Otherwise only Add is offered.
                if model.savedOverrides[item.id] ?? isInLibrary {
                    Button(removeTitle, systemImage: "minus.circle", role: .destructive) { model.setSaved(item, saved: false) }
                } else {
                    Button(saveTitle, systemImage: "plus") { model.setSaved(item, saved: true) }
                }
            }
            ShareItems(url: item.webURL, title: item.title, item: item)
            if case .artist(let artist) = item, !artist.name.isEmpty { BlockButton(what: .artist(artist.name)) }
        }
    }

    private var saveTitle: LocalizedStringKey {
        if case .artist = item { return "Follow" }
        return "Add to Library"
    }

    private var removeTitle: LocalizedStringKey {
        if case .artist = item { return "Unfollow" }
        return "Remove from Library"
    }
}

// MARK: Buttons

/// Apple Music's pair of wide Play / Shuffle buttons under a collection header.
struct PlayShuffleButtons: View {
    let play: () -> Void
    let shuffle: () -> Void
    var isCurrentPlaying = false
    @Environment(\.isShortScreen) private var isShortScreen

    var body: some View {
        HStack(spacing: 14) {
            Button(action: play) {
                Label(isCurrentPlaying ? "Pause" : "Play", systemImage: isCurrentPlaying ? "pause.fill" : "play.fill")
                    .font(.headline)
                    .frame(maxWidth: .infinity, minHeight: isShortScreen ? 22 : 30)
            }
            Button(action: shuffle) {
                Label("Shuffle", systemImage: "shuffle")
                    .font(.headline)
                    .frame(maxWidth: .infinity, minHeight: isShortScreen ? 22 : 30)
            }
        }
        .buttonStyle(.glass)
        .tint(Color.songless)
        .foregroundStyle(.tint)
        .controlSize(.large)
        .padding(.horizontal, Metrics.gutter)
        .sensoryFeedback(.impact(weight: .light), trigger: isCurrentPlaying)
    }
}

/// Opens Settings: the account button in Home, New and Library toolbars.
struct AccountButton: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        Button {
            model.isSettingsPresented = true
        } label: {
            // A Private Session shows here, on every tab.
            Label("Account and Settings", systemImage: model.privateSession.isOn ? "eye.slash.circle" : "person.crop.circle")
        }
        .contextMenu {
            if model.privateSession.isOn {
                Button("End Private Session", systemImage: "eye") { model.privateSession.stop() }
            } else {
                Menu("Private Session", systemImage: "eye.slash") {
                    ForEach(PrivateSession.Length.allCases) { length in
                        Button(length.title) { model.privateSession.start(length) }
                    }
                }
            }
        }
    }
}

extension View {
    /// Standard destinations for every tab's stack.
    func openMusicDestinations() -> some View {
        navigationDestination(for: Route.self) { route in
            RoutePage(route: route)
                // Only the library's lists have a field to type in. The other pages make no room for a keyboard that
                // belongs to a sheet over them, or to the page before.
                .ignoresSafeArea(route.hasSearchField ? [] : .keyboard, edges: .bottom)
        }
    }
}

private extension Route {
    var hasSearchField: Bool {
        switch self {
        case .library, .own: true
        default: false
        }
    }
}

private struct RoutePage: View {
    let route: Route

    var body: some View {
        switch route {
        case .album(let a): AlbumPage(album: a)
        case .artist(let a): ArtistPage(artist: a)
        case .playlist(let p): PlaylistPage(playlist: p)
        case .shelf(let s, let provider): ShelfPage(shelf: s, provider: provider)
        case .library(let kind): LibraryListPage(kind: kind)
        case .mix(let id): MixPage(id: id)
        case .deletedMixes: RecentlyDeletedPage()
        case .downloads: DownloadsPage()
        case .own(let list): OwnListPage(list: list)
        case .stats: StatsPage()
        case .yourMix: YourMixPage()
        case .yearMix: YourMixPage(ofYear: true)
        case .finds: FindsPage()
        case .yearAgo: YearAgoPage()
        case .releaseRadar: ReleaseRadarPage()
        case .versions(let song, let mix): VersionsPage(song: song, mixID: mix)
        }
    }
}

// MARK: Collapsing title

/// A page whose header already shows its name (album, playlist, artist): the navigation bar stays empty at the top
/// and shows the title, centered, once the header has scrolled away, like Apple Music. Apply to the page's
/// `ScrollView`. `clearsEdge` hides the top scroll-edge blur until then, for a photo that runs under the bar.
struct CollapsingTitle: ViewModifier {
    let title: String
    /// Scroll distance (points from the top of the content) after which the title shows.
    let threshold: CGFloat
    var clearsEdge = false
    @State private var shown = false
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    func body(content: Content) -> some View {
        content
            .onScrollGeometryChange(for: Bool.self) { geo in
                geo.contentOffset.y + geo.contentInsets.top > threshold
            } action: { _, new in
                withAnimation(reduceMotion ? nil : .easeInOut(duration: 0.2)) { shown = new }
            }
            .scrollEdgeEffectHidden(clearsEdge && !shown, for: .top)
            .toolbar {
                ToolbarItem(placement: .principal) {
                    Text(title)
                        .font(.headline)
                        .lineLimit(1)
                        .opacity(shown ? 1 : 0)
                        .accessibilityHidden(!shown)
                }
            }
    }
}

extension View {
    func collapsingTitle(_ title: String, after threshold: CGFloat, clearsEdge: Bool = false) -> some View {
        modifier(CollapsingTitle(title: title, threshold: threshold, clearsEdge: clearsEdge))
    }
}
