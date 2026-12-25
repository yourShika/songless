import OpenMusicCore
import SwiftUI

/// Everything played lately, from every service, newest first and grouped by day; a recording heard on several services is
/// one row a day (`HeardOnce`).
struct HistoryTab: View {
    @Environment(AppModel.self) private var model
    @Environment(\.locale) private var locale
    @State private var confirmClear = false
    /// Clear was tapped without a History: only the statistics can go.
    @State private var statisticsOnly = false

    var body: some View {
        NavigationStack(path: model.path(.history)) {
            Group {
                if model.player.recentlyPlayed.isEmpty {
                    TileUnavailableView(title: "No History Yet", symbol: "clock.arrow.circlepath", color: .teal,
                                        message: Text("Songs you play show up here, from every service."))
                    .background { ColorWash(color: .teal) }
                } else {
                    let days = days
                    List {
                        ForEach(days, id: \.title) { day in
                            Section {
                                ForEach(day.entries) { entry in
                                    TrackRow(track: entry.track, source: nil, service: entry.track.provider) { play(entry, in: days) }
                                        .listRowBackground(Color.clear)
                                        .swipeActions {
                                            Button("Remove", systemImage: "trash", role: .destructive) { remove(entry.heard) }
                                        }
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
            .toolbar {
                // Also without a History: plays can still count in Stats (cleared before, or from other devices).
                if !model.player.recentlyPlayed.isEmpty || !model.playLog.isEmpty || !model.playImports.isEmpty {
                    ToolbarItem(placement: .topBarLeading) {
                        Button("Clear", role: .destructive) {
                            statisticsOnly = model.player.recentlyPlayed.isEmpty
                            confirmClear = true
                        }
                    }
                }
                ToolbarItem(placement: .topBarTrailing) {
                    NavigationLink(value: Route.stats) { Image(systemName: "chart.bar.xaxis") }
                        .accessibilityLabel("Stats")
                }
                ToolbarItem(placement: .topBarTrailing) { AccountButton() }
            }
            .confirmationDialog(statisticsOnly ? Text("Clear your statistics?") : Text("Clear your listening history?"),
                                isPresented: $confirmClear, titleVisibility: .visible) {
                if statisticsOnly {
                    Button("Clear Statistics", role: .destructive) { clear(statistics: true) }
                } else {
                    Button("History Only", role: .destructive) { clear(statistics: false) }
                    Button("History and Statistics", role: .destructive) { clear(statistics: true) }
                }
            } message: {
                if statisticsOnly {
                    Text("Every play counted so far is removed, also on the devices that share a hub with this one. Your playlists, likes and downloads stay.")
                } else {
                    Text("History Only: Stats and Recap stay as they are. History and Statistics: every play counted so far is removed too, also on the devices that share a hub with this one. Your playlists, likes and downloads stay.")
                }
            }
            .openMusicDestinations()
        }
    }

    private struct Day {
        let title: String
        let symbol: String
        let color: Color
        var entries: [Entry]
    }

    /// A recording as it was heard on a day.
    private struct Entry: Identifiable {
        /// The Main Service's copy, else the one heard last.
        let track: Track
        /// Every copy heard, newest first.
        let heard: [PlayedTrack]
        var id: String { heard[0].id }
    }

    private var days: [Day] {
        let main = model.mainService.main
        return heardDays.map { day in
            let entries = HeardOnce.rows(day.heard.map(\.track), main: main).map { row in
                Entry(track: day.heard[row.shown].track, heard: row.places.map { day.heard[$0] })
            }
            return Day(title: day.title, symbol: day.symbol, color: day.color, entries: entries)
        }
    }

    private var heardDays: [(title: String, symbol: String, color: Color, heard: [PlayedTrack])] {
        let calendar = Calendar.current
        var result: [(title: String, symbol: String, color: Color, heard: [PlayedTrack])] = []
        for entry in model.player.recentlyPlayed {
            let title: String
            if calendar.isDateInToday(entry.playedAt) { title = String(localized: "Today", bundle: .app) }
            else if calendar.isDateInYesterday(entry.playedAt) { title = String(localized: "Yesterday", bundle: .app) }
            // In the language picked in Settings, not only the one Songless started in.
            else { title = entry.playedAt.formatted(.dateTime.weekday(.wide).day().month(.wide).locale(locale)) }
            if result.last?.title == title { result[result.count - 1].heard.append(entry) }
            else if calendar.isDateInToday(entry.playedAt) { result.append((title, "sun.max.fill", .orange, [entry])) }
            else if calendar.isDateInYesterday(entry.playedAt) { result.append((title, "moon.fill", .purple, [entry])) }
            else { result.append((title, "calendar", .indigo, [entry])) }
        }
        return result
    }

    private func clear(statistics: Bool) {
        HistoryForgetting.forgetAll()
        if statistics {
            model.playLog.forgetAll()
            model.playImports.clear()
        }
        // Neither queue.json.bak nor play-log.json.bak keeps what was taken out on purpose.
        model.playback.persistence.historyRemoved()
        model.player.removeFromHistory(Set(model.player.recentlyPlayed.map(\.id)))
        // The iPhone's search names the artists played most, and what was played here.
        if statistics { model.forgetPlaysInSearch() }
    }

    private func remove(_ entries: [PlayedTrack]) {
        HistoryForgetting.forget(entries)
        model.playLog.forget(entries)
        model.playback.persistence.historyRemoved()
        model.player.removeFromHistory(Set(entries.map(\.id)))
        model.systemSearch.refreshSoon(model)
    }

    /// Plays from this song on in the order they were heard: the list shows the newest first, so what follows a
    /// song is what was heard after it, above it in the list. Through `AppModel.play`, which also stops a playlist
    /// that is still loading its pages from adding them to this queue.
    private func play(_ entry: Entry, in days: [Day]) {
        let heard = Array(days.flatMap(\.entries).reversed())
        let index = heard.firstIndex { $0.id == entry.id } ?? 0
        model.play(heard.map(\.track), startAt: index,
                   from: PlaybackContext(kind: .other, id: "history", title: String(localized: "History", bundle: .app)))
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
