import OpenMusicCore
import SwiftUI
import UIKit

// Building blocks for the colored detail pages (artist, album, playlist): the cover's palette as the page's
// background, Play / Shuffle in the cover's color, a stretchy cover header, service chips and song rows.

extension ArtworkPalette {
    /// The cover's palette: at once when it was sampled before, else sampled now and remembered.
    @MainActor static func resolved(_ artwork: Artwork?) async -> ArtworkPalette? {
        if let hit = cached(artwork) { return hit }
        guard let sampled = await load(artwork) else { return nil }
        remember(sampled, for: artwork)
        return sampled
    }
}

/// The colors a page takes from its cover. Gray covers (and no cover yet) fall back to the Songless sea green.
struct PageTint: Equatable {
    var palette: ArtworkPalette?
    var scheme: ColorScheme

    /// True when the cover has a color worth showing (its accent isn't a gray).
    var isColorful: Bool {
        guard let palette else { return false }
        let c = palette.accent.resolve(in: EnvironmentValues())
        return max(c.red, c.green, c.blue) - min(c.red, c.green, c.blue) > 0.08
    }

    /// Play's fill, links and the playing song: the cover's color made light on dark (3:1 or better against the
    /// backdrop, see `ArtworkPalette.accent`) and deep on light.
    var accent: Color {
        guard isColorful, let palette else { return .songless }
        return scheme == .dark ? palette.accent : palette.accent.mix(with: .black, by: 0.55)
    }

    /// Text and symbols on `accent`.
    var onAccent: Color { scheme == .dark ? .black.opacity(0.88) : .white }
}

/// A page's whole background in its cover's colors: deep washes on dark, pastel on light, darkest (lightest) at the
/// bottom so the lists read. Fixed behind the scrolling content.
struct PaletteBackground: View {
    let palette: ArtworkPalette?
    @Environment(\.colorScheme) private var scheme

    var body: some View {
        let dark = scheme == .dark
        let stops = colors(dark: dark)
        ZStack {
            (dark ? Color.black : Color(uiColor: .systemBackground))
            LinearGradient(stops: [.init(color: stops[0], location: 0), .init(color: stops[1], location: 0.38),
                                   .init(color: stops[2], location: 0.78), .init(color: stops[3], location: 1)],
                           startPoint: .top, endPoint: .bottom)
            if let palette {
                // A second color from the cover's side, so the wash isn't one flat hue.
                RadialGradient(colors: [palette.colors[5].opacity(dark ? 0.45 : 0.22), .clear],
                               center: UnitPoint(x: 1, y: 0.42), startRadius: 0, endRadius: 380)
            }
        }
        .ignoresSafeArea()
        .animation(.easeInOut(duration: 0.7), value: palette)
        .allowsHitTesting(false)
        .accessibilityHidden(true)
    }

    private func colors(dark: Bool) -> [Color] {
        guard let p = palette else {
            return dark
                ? [Color.songlessGlow.mix(with: .black, by: 0.25), Color.songlessDeep, Color.songlessDeep.mix(with: .black, by: 0.45), .black]
                : [Color.songless.mix(with: .white, by: 0.72), Color.songless.mix(with: .white, by: 0.86),
                   Color.songless.mix(with: .white, by: 0.93), .white]
        }
        return dark
            ? [p.top.mix(with: .black, by: 0.12), p.colors[4].mix(with: .black, by: 0.45),
               p.bottom.mix(with: .black, by: 0.72), p.bottom.mix(with: .black, by: 0.86)]
            : [p.top.mix(with: .white, by: 0.62), p.colors[4].mix(with: .white, by: 0.78),
               p.bottom.mix(with: .white, by: 0.88), p.bottom.mix(with: .white, by: 0.93)]
    }
}

/// Play and Shuffle under a header: Play filled with the cover's color, Shuffle in glass tinted with it.
struct TintedPlayButtons: View {
    let tint: PageTint
    var isCurrentPlaying = false
    var disabled = false
    let play: () -> Void
    let shuffle: () -> Void
    @Environment(\.isShortScreen) private var isShortScreen

    var body: some View {
        // Long words ("Wiedergeben", "Odtwarzaj") or more buttons beside it (Radio, Follow): rather than breaking a
        // word over lines, Shuffle and then Play give up their word and keep the symbol.
        ViewThatFits(in: .horizontal) {
            row(playWord: true, shuffleWord: true)
            row(playWord: true, shuffleWord: false)
            row(playWord: false, shuffleWord: false)
        }
        .controlSize(.large)
        .disabled(disabled)
        .sensoryFeedback(.impact(weight: .light), trigger: isCurrentPlaying)
    }

    private func row(playWord: Bool, shuffleWord: Bool) -> some View {
        HStack(spacing: 12) {
            Button(action: play) {
                label(isCurrentPlaying ? "Pause" : "Play", symbol: isCurrentPlaying ? "pause.fill" : "play.fill", word: playWord)
                    .foregroundStyle(tint.onAccent)
                    .frame(maxWidth: .infinity, minHeight: isShortScreen ? 22 : 30)
            }
            .buttonStyle(.glassProminent)
            .tint(tint.accent)
            .accessibilityLabel(isCurrentPlaying ? "Pause" : "Play")
            Button(action: shuffle) {
                label("Shuffle", symbol: "shuffle", word: shuffleWord)
                    .foregroundStyle(tint.accent)
                    .frame(maxWidth: .infinity, minHeight: isShortScreen ? 22 : 30)
            }
            .buttonStyle(.glass)
            .accessibilityLabel("Shuffle")
        }
    }

    @ViewBuilder
    private func label(_ title: LocalizedStringKey, symbol: String, word: Bool) -> some View {
        if word {
            Label(title, systemImage: symbol).font(.headline).lineLimit(1)
        } else {
            Image(systemName: symbol).font(.headline).frame(minWidth: 30)
        }
    }
}

/// A pill to pick a service ("All", "Spotify", …), with the service's mark.
struct ServiceChip: View {
    let title: String
    var service: ProviderID?
    var symbol = "square.stack.fill"
    let selected: Bool
    var loading = false
    let tint: PageTint
    let action: () -> Void

    var body: some View {
        Button(action: action) {
            HStack(spacing: 7) {
                if loading {
                    ProgressView().controlSize(.mini)
                } else if let service {
                    ServiceMark(id: service, size: 20)
                } else {
                    Image(systemName: symbol).font(.caption.weight(.bold))
                }
                Text(title).font(.subheadline.weight(.semibold)).lineLimit(1)
            }
            .padding(.leading, 7)
            .padding(.trailing, 12)
            .padding(.vertical, 6)
            .foregroundStyle(selected ? tint.onAccent : Color.primary)
            .background {
                Capsule().fill(selected ? AnyShapeStyle(tint.accent) : AnyShapeStyle(.thinMaterial))
            }
            .overlay { Capsule().strokeBorder(.white.opacity(selected ? 0 : 0.12), lineWidth: 0.5) }
            .contentShape(.capsule)
        }
        .buttonStyle(.plain)
        .disabled(loading)
        .accessibilityAddTraits(selected ? .isSelected : [])
    }
}

/// A song in a detail page's list: a number (album) or rank and artwork (artist), the title with its marks, a
/// subtitle with the service tag, and on the right downloaded, liked, the length and the menu.
struct SongRow: View {
    enum Leading { case number(Int), rankedArtwork(Int), artwork }

    let track: Track
    /// The page's own context: the row marks the song only while the music plays from there. Nil for a list without one (a
    /// search, a shelf, the History), which marks it wherever it plays from. No default, so every list says which it is.
    let source: PlaybackContext?
    var leading: Leading = .artwork
    var subtitle: String?
    var service: ProviderID?
    var showsDuration = false
    /// "Remove from This Playlist" in the song's menus (a playlist of the listener's own on its service).
    var remove: (() -> Void)? = nil
    let play: () -> Void
    @Environment(AppModel.self) private var model
    @ScaledMetric(relativeTo: .body) private var artSide: CGFloat = 46

    var body: some View {
        let isCurrent = model.isPlaying(track, from: source)
        let own = model.ownRow(track)
        let services = services(own)
        Button { tapped(own) } label: {
            HStack(spacing: 12) {
                switch leading {
                case .number(let n):
                    number(n, isCurrent: isCurrent)
                case .rankedArtwork(let n):
                    Text("\(n)")
                        .font(.callout.weight(.semibold).monospacedDigit())
                        .foregroundStyle(.secondaryText)
                        .frame(minWidth: 22, alignment: .center)
                    art(isCurrent: isCurrent)
                case .artwork:
                    art(isCurrent: isCurrent)
                }
                VStack(alignment: .leading, spacing: 3) {
                    HStack(spacing: 4) {
                        Text(track.displayTitle)
                            .foregroundStyle(isCurrent ? AnyShapeStyle(.tint) : AnyShapeStyle(.primary))
                            .lineLimit(1)
                        if track.isExplicit { ExplicitBadge() }
                    }
                    if !services.isEmpty || !(subtitle ?? "").isEmpty || own.problem != nil {
                        HStack(spacing: 5) {
                            ForEach(services, id: \.self) { ServiceTag(provider: $0) }
                            if let subtitle = own.problem ?? subtitle, !subtitle.isEmpty {
                                Text(subtitle).font(.subheadline).foregroundStyle(.secondaryText).lineLimit(1)
                            }
                        }
                    }
                }
                Spacer(minLength: 4)
                if model.downloads.isDownloaded(track) {
                    Image(systemName: "arrow.down.circle.fill").font(.caption).foregroundStyle(.secondaryText).accessibilityLabel("Downloaded")
                }
                if model.isLiked(track) {
                    Image(systemName: "heart.fill").font(.caption).foregroundStyle(.tint).accessibilityLabel("Liked")
                }
                if showsDuration, let length = track.duration, length > 0 {
                    Text(Duration.seconds(length).formatted(.time(pattern: .minuteSecond)))
                        .font(.subheadline.monospacedDigit())
                        .foregroundStyle(.secondaryText)
                }
                Menu {
                    TrackMenu(track: track)
                    removeButton
                } label: {
                    Image(systemName: "ellipsis")
                        .font(.body.weight(.semibold))
                        .foregroundStyle(.secondaryText)
                        .frame(width: 30, height: 44)
                        .contentShape(.rect)
                }
                .accessibilityLabel(Text("More for \(track.displayTitle)"))
            }
            .opacity(track.isPlayable && own.problem == nil ? 1 : 0.45)
            .contentShape(.rect)
        }
        .buttonStyle(.plain)
        // A song that can't play here still has its menu (Go to Artist, Add to Playlist, Share).
        .contextMenu {
            TrackMenu(track: track)
            removeButton
        }
    }

    @ViewBuilder
    private var removeButton: some View {
        if let remove {
            Divider()
            Button("Remove from This Playlist", systemImage: "minus.circle", role: .destructive, action: remove)
        }
    }

    /// The marks before the artist: where it plays from, and the other services that have the song (a search lists it once).
    private func services(_ own: AppModel.OwnRow) -> [ProviderID] {
        if case .plays(let from) = own { return [from] }
        guard service != nil || track.provider == .local else { return [] }
        return [service].compactMap(\.self) + track.alsoOn.filter { $0 != service }
    }

    private func tapped(_ own: AppModel.OwnRow) {
        if let problem = own.problem {
            model.show(AppModel.Toast(text: model.own.song(track)?.state ?? .missing == .missing
                                      ? String(localized: "The file isn't on this device, and it has no match.", bundle: .app) : problem,
                                      symbol: "nosign", undo: { model.ownMatching = track }, action: String(localized: "Change Match…", bundle: .app)), seconds: 5)
        } else if track.isPlayable {
            play()
        } else {
            model.show(AppModel.Toast(text: String(localized: "\(track.displayTitle) isn't available.", bundle: .app), symbol: "nosign"))
        }
    }

    private func number(_ n: Int, isCurrent: Bool) -> some View {
        ZStack {
            if isCurrent {
                PlayingIndicator(isPlaying: model.player.isPlaying)
            } else {
                Text("\(n)").font(.body.monospacedDigit()).foregroundStyle(.secondaryText)
            }
        }
        .frame(minWidth: 26, alignment: .center)
    }

    private func art(isCurrent: Bool) -> some View {
        ArtworkView(artwork: track.artwork, points: artSide)
            .frame(width: artSide, height: artSide)
            .clipShape(.rect(cornerRadius: 6))
            .overlay {
                if isCurrent {
                    RoundedRectangle(cornerRadius: 6).fill(.black.opacity(0.35))
                    PlayingIndicator(isPlaying: model.player.isPlaying).foregroundStyle(.white)
                }
            }
    }
}

/// A release card for the colored pages: cover, title, and under it the year and kind (or a subtitle), with the
/// marks of every service that has it. Opens the first; the menu opens the others.
struct ReleaseCard: View {
    let album: Album
    var others: [Album] = []
    var showsServices = false
    var subtitle: String?
    var width: CGFloat = Metrics.card
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(AppModel.self) private var model

    var body: some View {
        NavigationLink(value: Route.album(album)) {
            VStack(alignment: .leading, spacing: 7) {
                ArtworkView(artwork: album.artwork ?? others.first?.artwork, points: width)
                    .frame(width: width, height: width)
                    .clipShape(.rect(cornerRadius: 10))
                    .overlay { RoundedRectangle(cornerRadius: 10).strokeBorder(.white.opacity(0.12), lineWidth: 0.5) }
                    .overlay(alignment: .bottomLeading) {
                        if showsServices {
                            HStack(spacing: 3) {
                                ForEach([album.provider] + others.map(\.provider), id: \.self) { ServiceMark(id: $0, size: 18) }
                            }
                            .padding(6)
                        }
                    }
                    .shadow(color: .black.opacity(0.22), radius: 10, y: 6)
                VStack(alignment: .leading, spacing: 1) {
                    Text(album.title).font(.subheadline.weight(.medium)).foregroundStyle(.primary).lineLimit(2, reservesSpace: false)
                    if let line = subtitle ?? releaseLine, !line.isEmpty {
                        Text(line).font(.subheadline).foregroundStyle(.secondaryText).lineLimit(1)
                    }
                }
                .frame(width: width, alignment: .leading)
            }
            .contentShape(.rect)
            .accessibilityElement(children: .combine)
        }
        .buttonStyle(.plain)
        .contextMenu {
            ItemMenu(item: .album(album))
            if !others.isEmpty {
                Divider()
                ForEach(others) { other in
                    Button(String(localized: "Open on \(other.provider.displayName)", bundle: .app), systemImage: "arrow.up.forward.square") {
                        model.open(.album(other))
                    }
                }
            }
        }
        .scrollTransition(.interactive, axis: .horizontal) { content, phase in
            content
                .scaleEffect(reduceMotion || phase.isIdentity ? 1 : 0.94)
                .opacity(phase.isIdentity ? 1 : 0.75)
        }
    }

    /// "2021 · Single".
    private var releaseLine: String? {
        let year = album.year ?? others.compactMap(\.year).first
        return [year.map(String.init), releaseKind(album.kind)].compactMap { $0 }.joined(separator: " · ")
    }
}

func releaseKind(_ kind: AlbumKind) -> String? {
    switch kind {
    case .album: String(localized: "Album", bundle: .app)
    case .single: String(localized: "Single", bundle: .app)
    case .ep: String(localized: "EP", bundle: .app)
    case .compilation: String(localized: "Compilation", bundle: .app)
    case .unknown: nil
    }
}

extension View {
    /// A section that slides up as it arrives; only fades with Reduce Motion.
    func arrivingSection(_ reduceMotion: Bool) -> some View {
        transition(reduceMotion ? .opacity : .opacity.combined(with: .offset(y: 28)))
    }
}

// MARK: Plain-colored pages

/// A page's background in one color (a Library kind's, the brand's): the color washing down from the top into the
/// deep (light) base, like `PaletteBackground` for pages without a cover.
struct ColorWash: View {
    let color: Color
    @Environment(\.colorScheme) private var scheme

    var body: some View {
        let dark = scheme == .dark
        ZStack {
            (dark ? Color.black : Color(uiColor: .systemBackground))
            LinearGradient(stops: [
                .init(color: dark ? color.mix(with: .black, by: 0.45) : color.mix(with: .white, by: 0.72), location: 0),
                .init(color: dark ? color.mix(with: .black, by: 0.7).mix(with: .songlessDeep, by: 0.3) : color.mix(with: .white, by: 0.86), location: 0.4),
                .init(color: dark ? Color.songlessDeep.mix(with: .black, by: 0.5) : color.mix(with: .white, by: 0.95), location: 1),
            ], startPoint: .top, endPoint: .bottom)
            RadialGradient(colors: [color.opacity(dark ? 0.35 : 0.18), .clear], center: .topTrailing, startRadius: 0, endRadius: 420)
        }
        .ignoresSafeArea()
        .allowsHitTesting(false)
        .accessibilityHidden(true)
    }
}

/// An empty, offline or error state: the symbol on a color tile, a title, a line of text and the actions, rising in
/// gently (fading only with Reduce Motion).
struct TileUnavailableView<Actions: View>: View {
    let title: LocalizedStringKey
    let symbol: String
    var color: Color = .songless
    var message: Text?
    @ViewBuilder var actions: Actions
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var shown = false

    var body: some View {
        VStack(spacing: 14) {
            ColorTile(symbol: symbol, color: color, size: 76)
                .padding(.bottom, 6)
                .scaleEffect(shown || reduceMotion ? 1 : 0.8)
            Text(title)
                .font(.title2.bold())
                .multilineTextAlignment(.center)
            if let message {
                message
                    .font(.body)
                    .foregroundStyle(.secondaryText)
                    .multilineTextAlignment(.center)
            }
            VStack(spacing: 10) { actions }
                .controlSize(.large)
                .padding(.top, 8)
        }
        .padding(.horizontal, 36)
        .padding(.vertical, 28)
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .opacity(shown ? 1 : 0)
        .offset(y: shown || reduceMotion ? 0 : 14)
        .onAppear { withAnimation(reduceMotion ? .easeOut(duration: 0.2) : .spring(duration: 0.55, bounce: 0.25)) { shown = true } }
    }
}

extension TileUnavailableView where Actions == EmptyView {
    init(title: LocalizedStringKey, symbol: String, color: Color = .songless, message: Text? = nil) {
        self.init(title: title, symbol: symbol, color: color, message: message) { EmptyView() }
    }
}

/// The brand's own backdrop for pages about Songless itself (the first run): the icon's deep blue with the
/// ribbon's sea-green light, pastel on light.
struct BrandBackdrop: View {
    @Environment(\.colorScheme) private var scheme

    var body: some View {
        ZStack {
            if scheme == .dark {
                Color.songlessDeep
                RadialGradient(colors: [Color.songlessGlow.opacity(0.75), .clear], center: .top, startRadius: 0, endRadius: 520)
                RadialGradient(colors: [Color.songless.opacity(0.22), .clear], center: .bottomLeading, startRadius: 0, endRadius: 420)
            } else {
                ColorWash(color: .songless)
                RadialGradient(colors: [Color.songless.opacity(0.16), .clear], center: .bottomLeading, startRadius: 0, endRadius: 420)
            }
        }
        .ignoresSafeArea()
        .allowsHitTesting(false)
        .accessibilityHidden(true)
    }
}
