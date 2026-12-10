import OpenMusicCore
import SwiftUI

/// Everything played lately, from every service, newest first and grouped by day.
struct HistoryTab: View {
    @Environment(AppModel.self) private var model
    @Environment(\.locale) private var locale

    var body: some View {
        NavigationStack(path: model.path(.history)) {
            Group {
                if model.player.recentlyPlayed.isEmpty {
                    ContentUnavailableView {
                        ColorTile(symbol: "clock.arrow.circlepath", color: .teal, size: 64)
                        Text("No History Yet")
                    } description: {
                        Text("Songs you play show up here, from every service.")
                    }
                    .background { SonglessBackdrop(artwork: nil) }
                } else {
                    List {
                        ForEach(days, id: \.title) { day in
                            Section {
                                ForEach(day.entries) { entry in
                                    TrackRow(track: entry.track, service: entry.track.provider) { play(entry) }
                                        .listRowBackground(Color.clear)
                                }
                            } header: {
                                HStack(spacing: 8) {
                                    ColorTile(symbol: day.symbol, color: day.color, size: 24)
                                    Text(day.title).font(.headline).foregroundStyle(.primary)
                                }
                                .padding(.vertical, 4)
                            }
                        }
                    }
                    .listStyle(.plain)
                    .songlessBackdrop(model.player.current?.artwork)
                }
            }
            .navigationTitle("History")
            .toolbarTitleDisplayMode(.inlineLarge)
            .toolbar { ToolbarItem(placement: .topBarTrailing) { AccountButton() } }
            .openMusicDestinations()
        }
    }

    private struct Day {
        let title: String
        var symbol = "calendar"
        var color: Color = .indigo
        var entries: [PlayedTrack]
    }

    private var days: [Day] {
        let calendar = Calendar.current
        var result: [Day] = []
        for entry in model.player.recentlyPlayed {
            let title: String
            if calendar.isDateInToday(entry.playedAt) { title = String(localized: "Today", bundle: .app) }
            else if calendar.isDateInYesterday(entry.playedAt) { title = String(localized: "Yesterday", bundle: .app) }
            // In the language picked in Settings, not only the one Songless started in.
            else { title = entry.playedAt.formatted(.dateTime.weekday(.wide).day().month(.wide).locale(locale)) }
            if result.last?.title == title { result[result.count - 1].entries.append(entry) }
            else if calendar.isDateInToday(entry.playedAt) { result.append(Day(title: title, symbol: "sun.max.fill", color: .orange, entries: [entry])) }
            else if calendar.isDateInYesterday(entry.playedAt) { result.append(Day(title: title, symbol: "moon.fill", color: .purple, entries: [entry])) }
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
