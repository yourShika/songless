import OpenMusicCore
import SwiftUI

/// Search › Your Music: the query in what is already yours — Songless playlists and their songs, downloads, liked
/// songs, saved albums and playlists on each service, and everything played (History, Stats).
struct YourMusicResults {
    var mixes: [Mix] = []
    var tracks: [Track] = []
    var items: [MediaItem] = []
    var isEmpty: Bool { mixes.isEmpty && tracks.isEmpty && items.isEmpty }

    /// Every word of the query appears in the text (case and accents ignored).
    static func matches(_ words: [String], _ text: String) -> Bool {
        let folded = text.folding(options: [.caseInsensitive, .diacriticInsensitive], locale: nil)
        return words.allSatisfy { folded.contains($0) }
    }

    static func words(_ query: String) -> [String] {
        query.folding(options: [.caseInsensitive, .diacriticInsensitive], locale: nil)
            .split(whereSeparator: \.isWhitespace).map(String.init)
    }
}

extension AppModel {
    func searchYourMusic(_ query: String) async -> YourMusicResults {
        let words = YourMusicResults.words(query)
        guard !words.isEmpty else { return YourMusicResults() }
        func text(_ t: Track) -> String { "\(t.title) \(t.artistLine) \(t.album?.title ?? "")" }

        var results = YourMusicResults()
        results.mixes = mixes.mixes.filter { YourMusicResults.matches(words, $0.title) }

        // Songs: own playlists first, then downloads, liked songs, then everything played (most played first).
        var seen = Set<String>()
        func add(_ tracks: [Track]) {
            for t in tracks where YourMusicResults.matches(words, text(t)) && seen.insert(t.id).inserted {
                results.tracks.append(t)
            }
        }
        add(mixes.mixes.flatMap(\.tracks))
        add(downloads.songs.map(\.track))
        var counts: [String: Int] = [:]
        var byID: [String: Track] = [:]
        for play in playLog.plays {
            counts[play.track.id, default: 0] += 1
            byID[play.track.id] = play.track
        }
        for play in player.recentlyPlayed { byID[play.track.id] = byID[play.track.id] ?? play.track }

        // Saved things on each service (their first page, kept a while in the page cache).
        for provider in providers where provider.isSignedIn {
            for kind in [LibraryKind.likedSongs, .playlists, .albums, .artists] {
                let page: Page<MediaItem>
                do {
                    page = try await cached("yours:\(provider.id.rawValue):\(kind.rawValue)", { try await provider.library(kind, continuation: nil) })
                } catch {
                    YouTubePageCheck.tell(ifIn: [error])
                    continue
                }
                for item in page.items {
                    switch item {
                    case .track(let t): add([t])
                    case .playlist(let p) where YourMusicResults.matches(words, "\(p.title) \(p.owner ?? "")"): results.items.append(item)
                    case .album(let a) where YourMusicResults.matches(words, "\(a.title) \(a.artistLine)"): results.items.append(item)
                    case .artist(let a) where YourMusicResults.matches(words, a.name): results.items.append(item)
                    default: break
                    }
                }
            }
        }
        add(byID.values.sorted { counts[$0.id, default: 0] > counts[$1.id, default: 0] })
        if results.tracks.count > 200 { results.tracks = Array(results.tracks.prefix(200)) }
        return results
    }
}

struct YourMusicContent: View {
    let query: String
    @Environment(AppModel.self) private var model
    @State private var results: YourMusicResults?

    var body: some View {
        Group {
            if let results {
                if results.isEmpty {
                    TileUnavailableView(title: "Nothing of Yours Matches “\(query)”", symbol: "magnifyingglass",
                                        message: Text("Your Music looks through your playlists, downloads, liked songs and everything you played."))
                } else {
                    list(results)
                }
            } else {
                ProgressView().frame(maxWidth: .infinity, minHeight: 200)
            }
        }
        .task(id: query) { results = await model.searchYourMusic(query) }
    }

    private func list(_ results: YourMusicResults) -> some View {
        ScrollView {
            LazyVStack(alignment: .leading, spacing: 0) {
                if !results.mixes.isEmpty || !results.items.isEmpty {
                    SectionTitle("Playlists, Albums and Artists")
                    ForEach(results.mixes) { mix in
                        NavigationLink(value: Route.mix(mix.id)) { MixRow(mix: mix) }
                            .buttonStyle(.plain)
                            .padding(.vertical, 6).padding(.horizontal, Metrics.gutter)
                    }
                    ScrollView(.horizontal) {
                        HStack(alignment: .top, spacing: 16) {
                            ForEach(results.items) { MediaCard(item: $0, width: 150) }
                        }
                        .padding(.horizontal, Metrics.gutter)
                    }
                    .scrollIndicators(.hidden)
                    .padding(.vertical, 8)
                }
                if !results.tracks.isEmpty {
                    SectionTitle("Songs")
                    ForEach(Array(results.tracks.enumerated()), id: \.element.id) { i, track in
                        SongRow(track: track, subtitle: track.artistLine, service: track.provider, showsDuration: true) {
                            model.play(Array(results.tracks[i...]), startAt: 0, from: PlaybackContext(kind: .search, title: query))
                        }
                        .padding(.vertical, 6)
                        .padding(.horizontal, Metrics.gutter)
                    }
                }
            }
            .padding(.top, 8)
            .padding(.bottom, 24)
        }
        .scrollDismissesKeyboard(.immediately)
    }
}

private struct SectionTitle: View {
    let title: LocalizedStringKey
    init(_ title: LocalizedStringKey) { self.title = title }

    var body: some View {
        Text(title)
            .font(.title3.weight(.bold))
            .padding(.horizontal, Metrics.gutter)
            .padding(.top, 14)
            .padding(.bottom, 4)
    }
}
