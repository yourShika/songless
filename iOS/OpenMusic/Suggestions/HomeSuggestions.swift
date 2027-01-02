import OpenMusicCore
import SwiftUI

/// The top of Home, from this iPhone alone: Continue Listening, then For You (Your Mix and Finds) and Release Radar. It is
/// there before the services answered, and when they don't. Each part has its switch in Settings › Suggestions. The parts
/// are rows of the stack it is in. Windows: HomeSuggestions.cs.
struct HomeSuggestions: View {
    var body: some View {
        ContinueSection()
        ForYouSection()
        RadarSection()
    }
}

/// Home while it loads, with what is known here above the sketched shelves.
struct HomeWaiting: View {
    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 30) {
                HomeStats()
                HomeSuggestions()
                ShelfSkeleton().accessibilityLabel("Loading")
            }
            .padding(.top, 8)
        }
    }
}

/// Home that couldn't load, or has nothing: what is known here above the reason, else the reason alone.
struct HomeWithout<Reason: View>: View {
    @ViewBuilder let reason: Reason
    @Environment(AppModel.self) private var model
    @AppStorage(HomeStats.key) private var showsStats = true

    var body: some View {
        if model.suggestions.hasSomethingForHome || (showsStats && !model.playLog.plays.isEmpty) {
            ScrollView {
                VStack(alignment: .leading, spacing: 30) {
                    HomeStats()
                    HomeSuggestions()
                    reason
                }
                .padding(.top, 8)
                .padding(.bottom, 24)
            }
        } else {
            reason
        }
    }
}

extension SuggestionCenter {
    fileprivate var hasSomethingForHome: Bool {
        makesMix || !places.isEmpty || (showsContinue && model?.downloads.isOffline == true && model?.downloads.songs.isEmpty == false)
            || (keepsFinds && !finds.isEmpty) || (watchesReleases && !releases.isEmpty)
    }
}

// MARK: Continue Listening

private struct ContinueSection: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        let places = model.suggestions.places
        // Without a connection: everything downloaded, shuffled.
        let saved = model.suggestions.showsContinue && model.downloads.isOffline ? model.downloads.songs.count : 0
        let tiles = places.map(Tile.place) + (saved > 0 ? [.downloads(saved)] : [])
        if !tiles.isEmpty {
            VStack(alignment: .leading, spacing: 12) {
                SectionHeader(title: String(localized: "Continue Listening", bundle: .app))
                ScrollView(.horizontal) {
                    LazyHStack(alignment: .top, spacing: 12) {
                        ForEach(stride(from: 0, to: tiles.count, by: 2).map { Array(tiles[$0..<min($0 + 2, tiles.count)]) }, id: \.first!.id) { column in
                            VStack(spacing: 10) {
                                ForEach(column) { ContinueTile(tile: $0) }
                            }
                            .containerRelativeFrame(.horizontal) { width, _ in min(340, width - Metrics.gutter * 2 - (tiles.count > 2 ? 24 : 0)) }
                        }
                    }
                    .scrollTargetLayout()
                }
                .scrollIndicators(.hidden)
                .scrollTargetBehavior(.viewAligned)
                .contentMargins(.horizontal, Metrics.gutter, for: .scrollContent)
            }
            // How far the song in the player is may have changed.
            .onAppear { model.suggestions.refreshPlaces() }
        }
    }

    enum Tile: Identifiable {
        case place(ContinuePlace)
        case downloads(Int)

        var id: String {
            switch self {
            case .place(let place): place.id
            case .downloads: "downloads"
            }
        }
    }
}

/// A cover with two lines beside it; the whole tile is the button.
private struct ContinueTile: View {
    let tile: ContinueSection.Tile
    @Environment(AppModel.self) private var model
    @ScaledMetric(relativeTo: .body) private var side: CGFloat = 60

    var body: some View {
        switch tile {
        case .place(let place):
            let pinned = pinnedMix(place)
            button(place.title, place.detail) {
                if let pinned { MixArtwork(mix: pinned, side: side) } else { ArtworkView(artwork: place.song.artwork, points: side) }
            } action: { model.suggestions.start(place) }
                .contextMenu { if let pinned { MixMenu(mix: pinned) } else { TrackMenu(track: place.song) } }
        case .downloads(let count):
            button(String(localized: "Shuffle Downloads", bundle: .app), count == 1 ? String(localized: "1 song", bundle: .app) : String(localized: "\(count) songs", bundle: .app)) {
                Image(systemName: "arrow.down.circle.fill")
                    .font(.title2)
                    .foregroundStyle(Color.onAccent)
                    .frame(width: side, height: side)
                    .background(Color.songless.gradient)
            } action: { _ = model.playDownloads(shuffled: true) }
        }
    }

    private func pinnedMix(_ place: ContinuePlace) -> Mix? {
        guard case .pinned(let id) = place.start else { return nil }
        return model.mixes.mix(id)
    }

    private func button(_ title: String, _ detail: String, @ViewBuilder cover: () -> some View, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            HStack(spacing: 12) {
                cover()
                    .frame(width: side, height: side)
                    .clipped()
                    .accessibilityHidden(true)
                VStack(alignment: .leading, spacing: 2) {
                    Text(title).font(.subheadline.weight(.semibold)).foregroundStyle(.primary).lineLimit(1)
                    Text(detail).font(.footnote).foregroundStyle(.secondaryText).lineLimit(2)
                }
                .multilineTextAlignment(.leading)
                Spacer(minLength: 8)
            }
            .background(.fill.quaternary)
            .clipShape(.rect(cornerRadius: Metrics.artworkRadius))
            .contentShape(.rect)
        }
        .buttonStyle(.plain)
    }
}

// MARK: For You

private struct ForYouSection: View {
    @Environment(AppModel.self) private var model
    @AppStorage(HomeStats.key) private var showsStats = true

    var body: some View {
        let suggestions = model.suggestions
        let finds = suggestions.keepsFinds ? suggestions.finds : []
        let yearAgo = YearAgo.songs(model.playLog.plays)
        // With the Recap: in December, and switched off with it.
        let ofYear = showsStats ? suggestions.ofYear : nil
        if suggestions.makesMix || !finds.isEmpty || yearAgo != nil || ofYear != nil {
            // A row of covers like Home's other playlists; what the mix holds is on its page.
            VStack(alignment: .leading, spacing: 12) {
                SectionHeader(title: String(localized: "For You", bundle: .app))
                ScrollView(.horizontal) {
                    HStack(alignment: .top, spacing: 12) {
                        if let ofYear {
                            SuggestionTile(title: ofYear.title, line: String(localized: "\(ofYear.tracks.count) songs", bundle: .app), songs: ofYear.tracks,
                                           route: .yearMix, play: { suggestions.play(ofYear) })
                        }
                        if suggestions.makesMix {
                            let mix = suggestions.mix
                            SuggestionTile(title: String(localized: "Your Mix", bundle: .app), line: suggestions.mixLine, songs: mix?.tracks ?? [],
                                           route: .yourMix, play: mix == nil ? nil : { suggestions.playMix() })
                        }
                        if !finds.isEmpty {
                            SuggestionTile(title: String(localized: "Finds", bundle: .app),
                                           line: finds.count == 1 ? String(localized: "1 song", bundle: .app) : String(localized: "\(finds.count) songs", bundle: .app),
                                           songs: finds, route: .finds, play: { suggestions.playFinds() })
                        }
                        if let yearAgo {
                            SuggestionTile(title: String(localized: "A Year Ago Today", bundle: .app), line: YearAgoPage.line(yearAgo),
                                           songs: yearAgo.songs, route: .yearAgo, play: { YearAgoPage.play(yearAgo, model: model) })
                        }
                    }
                }
                .scrollIndicators(.hidden)
                .contentMargins(.horizontal, Metrics.gutter, for: .scrollContent)
            }
        }
    }
}

/// A card as Home's playlists have them: the covers, the name and one line under it, Play on the covers; the card opens
/// the page.
private struct SuggestionTile: View {
    let title: String
    let line: String
    let songs: [Track]
    let route: Route
    let play: (() -> Void)?

    var body: some View {
        NavigationLink(value: route) {
            VStack(alignment: .leading, spacing: 6) {
                MixArtwork(mix: Mix(title: title, tracks: songs), side: Metrics.card)
                    .frame(width: Metrics.card, height: Metrics.card)
                    .clipShape(.rect(cornerRadius: Metrics.artworkRadius))
                    .overlay { RoundedRectangle(cornerRadius: Metrics.artworkRadius).strokeBorder(.separator.opacity(0.4), lineWidth: 0.5) }
                VStack(alignment: .leading, spacing: 1) {
                    Text(title).font(.subheadline).foregroundStyle(.primary).lineLimit(2)
                    Text(line).font(.subheadline).foregroundStyle(.secondaryText).lineLimit(1)
                }
                .frame(width: Metrics.card, alignment: .leading)
            }
            .contentShape(.rect)
        }
        .buttonStyle(.plain)
        .overlay(alignment: .topTrailing) {
            if let play {
                Button(action: play) {
                    Image(systemName: "play.fill")
                        .font(.subheadline.weight(.semibold))
                        .foregroundStyle(.white)
                        .frame(width: 34, height: 34)
                        .background(.black.opacity(0.45), in: .circle)
                        .contentShape(.circle)
                }
                .buttonStyle(.plain)
                .padding(.top, Metrics.card - 42)
                .padding(.trailing, 8)
                .accessibilityLabel("Play \(title)")
            }
        }
    }
}

extension SuggestionCenter {
    /// Under Your Mix on Home: "40 songs · Today", or in a word why there is none.
    var mixLine: String {
        guard let mix else {
            if !makesMix { return String(localized: "Switched off", bundle: .app) }
            return isMakingMix ? String(localized: "Being made…", bundle: .app) : String(localized: "Coming soon", bundle: .app)
        }
        let songs = mix.tracks.count == 1 ? String(localized: "1 song", bundle: .app) : String(localized: "\(mix.tracks.count) songs", bundle: .app)
        return mix.isToday ? songs + " · " + String(localized: "Today", bundle: .app) : songs
    }

    /// "40 songs, 13 of them new to you. With Queen, ABBA and Sanah.", or why there is no mix.
    var mixText: String {
        guard let mix else { return noMixText }
        let songs = mix.tracks.count == 1 ? String(localized: "1 song", bundle: .app) : String(localized: "\(mix.tracks.count) songs", bundle: .app)
        let fresh = mix.tracks.count(where: mix.isNew)
        var text = switch fresh {
        case 0: songs + "."
        case 1: String(localized: "\(songs), one of them new to you.", bundle: .app)
        default: String(localized: "\(songs), \(fresh) of them new to you.", bundle: .app)
        }
        var artists: [String] = []
        for track in mix.tracks where artists.count < 3 && !mix.isNew(track) {
            if let name = track.artists.first?.name, !artists.contains(name) { artists.append(name) }
        }
        if artists.count == 3 { text += " " + String(localized: "With \(artists[0]), \(artists[1]) and \(artists[2]).", bundle: .app) }
        if mix.isToday { return text }
        if makesMix, !isMakingMix, model?.ownLoads.obstacle == .offline {
            return String(localized: "From another day. Today's comes when you're online.", bundle: .app) + " " + text
        }
        // Switched off, there is no new one to wait for.
        return String(localized: "From another day.", bundle: .app) + " " + (makesMix ? waitText + " " : "") + text
    }

    private var noMixText: String {
        if !makesMix { return String(localized: "Your Mix is switched off in Settings › Suggestions.", bundle: .app) }
        if knowsTooLittle, !isMakingMix {
            return String(localized: "Play or like a few songs first. Then there is a mix of them here every day, with new ones in it.", bundle: .app)
        }
        return waitText
    }

    /// What today's mix waits for.
    private var waitText: String {
        // Also on mobile data, when the listener opened its page.
        if isMakingMix { return String(localized: "Today's mix is being put together…", bundle: .app) }
        return switch model?.ownLoads.obstacle {
        case .privateSession?: String(localized: "No mix is made while Private Session is on.", bundle: .app)
        case .offline?: String(localized: "Today's mix comes when you're online.", bundle: .app)
        case .metered?: String(localized: "Today's mix waits for a connection without a data limit. Open Your Mix to make it now.", bundle: .app)
        case .lowPower?: String(localized: "Today's mix waits while Low Power Mode is on. Open Your Mix to make it now.", bundle: .app)
        case nil: String(localized: "Today's mix comes in a moment.", bundle: .app)
        }
    }
}

// MARK: Release Radar

private struct RadarSection: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        let releases = model.suggestions.watchesReleases ? model.suggestions.releases : []
        if !releases.isEmpty {
            VStack(alignment: .leading, spacing: 12) {
                LinkedSectionHeader(title: String(localized: "Release Radar", bundle: .app), route: .releaseRadar)
                Carousel {
                    ForEach(releases.prefix(20), id: \.item.id) { release in
                        MediaCard(item: release.item, line: SuggestionCenter.line(release))
                    }
                }
            }
        }
    }
}
