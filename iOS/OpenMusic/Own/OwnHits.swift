import OpenMusicCore
import SwiftUI

nonisolated struct OwnRowsFound: Sendable {
    /// The songs shown, at most three.
    fileprivate var hits: [OwnHit] = []
    fileprivate var hasMore = false

    var isEmpty: Bool { hits.isEmpty }

    /// Them with the services' songs, without those that are the same recording.
    func join(_ services: [Track]) -> OwnSearch {
        var found = OwnSearch.join(hits, services)
        found.hasMore = hasMore
        return found
    }

    @concurrent fileprivate static func search(_ library: OwnLibrary, _ query: String) async -> OwnRowsFound {
        let hits = library.search(query).map { OwnHit($0, isHere: $0.isHere) }
        guard !hits.isEmpty else { return OwnRowsFound() }
        let rows = OwnSearch.join(hits, [])
        return OwnRowsFound(hits: rows.own.compactMap { library.song($0.id).map { OwnHit($0, isHere: $0.isHere) } }, hasMore: rows.hasMore)
    }
}

/// The listener's own songs a search finds, from memory: they don't wait for the services.
struct OwnHits<Content: View>: View {
    let query: String
    @ViewBuilder let content: (OwnRowsFound) -> Content
    @Environment(AppModel.self) private var model
    @State private var found = OwnRowsFound()
    @State private var foundFor = ""

    var body: some View {
        content(foundFor == query ? found : OwnRowsFound())
            .task(id: "\(query)#\(model.own.version)") {
                let made = await OwnRowsFound.search(model.own.library, query)
                guard !Task.isCancelled else { return }
                found = made
                foundFor = query
            }
    }
}

/// "Your Files" at the very top of the results.
struct OwnHitsSection: View {
    let found: OwnSearch
    @Environment(AppModel.self) private var model

    var body: some View {
        if !found.own.isEmpty {
            VStack(alignment: .leading, spacing: 6) {
                HStack {
                    SectionHeader(title: String(localized: "Your Files", bundle: .app))
                    if found.hasMore {
                        Button("See All") {
                            model.ownSearch = model.submittedQuery
                            model.open(.own(.all))
                        }
                        .padding(.trailing, Metrics.gutter)
                    }
                }
                ForEach(found.own) { track in
                    SongRow(track: track, source: nil, subtitle: track.artistLine, showsDuration: true) {
                        model.play([track], from: PlaybackContext(kind: .search, title: model.submittedQuery))
                    }
                    .padding(.vertical, 5)
                    .padding(.horizontal, Metrics.gutter)
                }
            }
        }
    }
}

/// The same over the wait for the services, or over why they didn't answer.
struct OwnHitsPage<Rest: View>: View {
    let found: OwnSearch
    @ViewBuilder let rest: Rest

    var body: some View {
        ScrollView {
            OwnHitsSection(found: found).padding(.top, 16)
            rest.frame(maxWidth: .infinity).padding(.vertical, 40)
        }
        .scrollDismissesKeyboard(.immediately)
    }
}
