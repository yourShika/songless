import OpenMusicCore
import SwiftUI

/// Everything played lately, from every service, newest first and grouped by day.
struct HistoryTab: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        NavigationStack(path: model.path(.history)) {
            Group {
                if model.player.recentlyPlayed.isEmpty {
                    ContentUnavailableView("No History Yet", systemImage: "clock.arrow.circlepath",
                                           description: Text("Songs you play show up here, from every service."))
                } else {
                    List {
                        ForEach(days, id: \.title) { day in
                            Section(day.title) {
                                ForEach(day.entries) { entry in
                                    TrackRow(track: entry.track, service: entry.track.provider) { play(entry) }
                                        .listRowBackground(Color.clear)
                                }
                            }
                        }
                    }
                    .listStyle(.plain)
                    .scrollContentBackground(.hidden)
                }
            }
            .navigationTitle("History")
            .toolbarTitleDisplayMode(.inlineLarge)
            .toolbar { ToolbarItem(placement: .topBarTrailing) { AccountButton() } }
            .openMusicDestinations()
        }
    }

    private struct Day { let title: String; var entries: [PlayedTrack] }

    private var days: [Day] {
        let calendar = Calendar.current
        var result: [Day] = []
        for entry in model.player.recentlyPlayed {
            let title: String
            if calendar.isDateInToday(entry.playedAt) { title = "Today" }
            else if calendar.isDateInYesterday(entry.playedAt) { title = "Yesterday" }
            else { title = entry.playedAt.formatted(.dateTime.weekday(.wide).day().month(.wide)) }
            if result.last?.title == title { result[result.count - 1].entries.append(entry) }
            else { result.append(Day(title: title, entries: [entry])) }
        }
        return result
    }

    /// Plays from this song on, in the order they were heard (oldest of the rest first would be odd: keep the list's).
    private func play(_ entry: PlayedTrack) {
        let tracks = model.player.recentlyPlayed.map(\.track)
        let index = model.player.recentlyPlayed.firstIndex { $0.id == entry.id } ?? 0
        model.player.play(tracks, startAt: index)
    }
}

/// New releases and charts, reached from Home now that it has no tab of its own.
struct NewPage: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        Loader(key: "new") { try await loadShelves(model, .explore) } content: { shelves in
            ShelfStack(shelves: shelves)
        }
        .navigationTitle("New & Charts")
    }
}
