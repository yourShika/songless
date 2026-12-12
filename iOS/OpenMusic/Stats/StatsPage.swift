import OpenMusicCore
import SwiftUI

/// Library › Stats & Recap, and the button in History: what was played, from every service, for a week, a month, a year or all time, with the yearly
/// Recap on top.
struct StatsPage: View {
    enum Period: String, CaseIterable, Identifiable {
        case week, month, year, all
        var id: String { rawValue }
        var title: LocalizedStringKey {
            switch self {
            case .week: "Week"
            case .month: "Month"
            case .year: "Year"
            case .all: "All Time"
            }
        }
    }

    @Environment(AppModel.self) private var model
    @State private var period = Period.month
    @State private var recapYear: RecapYear?
    /// Top Songs shows all 25, not the first 10.
    @State private var showsAllSongs = false
    /// With imported plays (`PlayImports`): everything below is worked out from these, off the main thread.
    @State private var counted: CountedPlays?
    @State private var showsImport = false

    struct RecapYear: Identifiable { let year: Int; var id: Int { year } }

    private var range: (start: Date, end: Date) {
        let calendar = Calendar.current
        let now = Date()
        let end = calendar.date(byAdding: .day, value: 1, to: calendar.startOfDay(for: now)) ?? now
        let start: Date
        switch period {
        case .week: start = calendar.date(byAdding: .day, value: -7, to: end) ?? .distantPast
        case .month: start = calendar.date(byAdding: .day, value: -30, to: end) ?? .distantPast
        case .year: start = calendar.date(from: calendar.dateComponents([.year], from: now)) ?? .distantPast
        case .all: start = .distantPast
        }
        return (start, end)
    }

    private var stats: ListeningStats { ListeningStats(model.playLog.plays, from: range.start, to: range.end) }

    /// Years with enough listening for a Recap, newest first.
    private var recapYears: [Int] { counted?.recapYears ?? ListeningStats.recapYears(model.playLog.plays) }

    private struct CountKey: Hashable {
        let source: CountedPlays.Source
        let start: Date
        let end: Date
    }

    private var countKey: CountKey {
        let plays = model.playLog.plays
        return CountKey(source: .init(imports: model.playImports.version, plays: plays.count, last: plays.last?.at), start: range.start, end: range.end)
    }

    /// The numbers with the imports; nothing to do without any.
    private func count(_ key: CountKey) async {
        guard !model.playImports.isEmpty else {
            counted = nil
            return
        }
        let plays = if let counted, counted.source == key.source { counted.plays } else { await model.playImports.counted(with: model.playLog).plays }
        let (stats, years) = await CountedPlays.stats(plays, from: key.start, to: key.end)
        guard !Task.isCancelled else { return }
        counted = CountedPlays(source: key.source, start: key.start, end: key.end, plays: plays, stats: stats, recapYears: years)
    }

    var body: some View {
        let isWaiting = !model.playImports.isEmpty && counted == nil
        let stats = counted?.stats ?? self.stats
        List {
            if isWaiting {
                HStack {
                    Spacer()
                    ProgressView()
                    Spacer()
                }
                .listRowBackground(Color.clear)
            } else {
                numbers(stats)
            }
            Section {
                Button("Import Listening History…", systemImage: "square.and.arrow.down.on.square") { showsImport = true }
            } footer: {
                Text("Count what you played on Spotify and YouTube Music before Songless too.")
            }
        }
        .navigationTitle("Stats")
        .animation(.snappy, value: period)
        .task(id: countKey) { await count(countKey) }
        .sheet(isPresented: $showsImport) { HistoryImportSheet().sheetToasts().environment(\.locale, model.locale) }
        .fullScreenCover(item: $recapYear) { year in
            RecapView(year: year.year, stats: ListeningStats.year(year.year, counted?.plays ?? model.playLog.plays))
                .sheetToasts()
        }
    }

    @ViewBuilder private func numbers(_ stats: ListeningStats) -> some View {
        if let year = recapYears.first {
            Section {
                RecapBanner(year: year) { recapYear = RecapYear(year: year) }
                    .listRowInsets(EdgeInsets())
                    .listRowBackground(Color.clear)
                ForEach(recapYears.dropFirst(), id: \.self) { older in
                    Button {
                        recapYear = RecapYear(year: older)
                    } label: {
                        Label { Text("Recap \(String(older))") } icon: { Image(systemName: "sparkles") }
                    }
                }
            }
        }
        Section {
            Picker("Period", selection: $period) {
                ForEach(Period.allCases) { Text($0.title).tag($0) }
            }
            .pickerStyle(.segmented)
            .listRowBackground(Color.clear)
            .listRowInsets(EdgeInsets(top: 4, leading: 0, bottom: 4, trailing: 0))
        }
        if stats.isEmpty {
            ContentUnavailableView("Nothing Played Yet", systemImage: "chart.bar",
                                   description: Text("Songs you play from now on are counted here, from every service."))
                .listRowBackground(Color.clear)
        } else {
            Section {
                LazyVGrid(columns: [GridItem(.flexible(), spacing: 10), GridItem(.flexible(), spacing: 10)], spacing: 10) {
                    StatTile(value: stats.minutes, label: "Minutes", symbol: "clock.fill", color: .songless)
                    StatTile(value: stats.songs, label: "Songs", symbol: "music.note", color: .pink)
                    StatTile(value: stats.artists, label: "Artists", symbol: "music.mic", color: .orange)
                    StatTile(value: stats.streak, label: "Days in a Row", symbol: "flame.fill", color: .red)
                }
                .listRowInsets(EdgeInsets())
                .listRowBackground(Color.clear)
            }
            if stats.services.count > 0 {
                Section("Services") {
                    ServiceBars(services: stats.services)
                }
            }
            Section("Top Artists") {
                ForEach(Array(stats.topArtists.prefix(5).enumerated()), id: \.element.id) { index, artist in
                    StatsArtistRow(rank: index + 1, artist: artist)
                }
            }
            Section("Top Songs") {
                let songs = Array(stats.topSongs.prefix(showsAllSongs ? 25 : 10))
                ForEach(Array(songs.enumerated()), id: \.element.id) { index, song in
                    if song.track.isImportedName {
                        ImportedSongRow(rank: index + 1, song: song)
                    } else {
                        SongRow(track: song.track, leading: .rankedArtwork(index + 1),
                                subtitle: [String(localized: "\(song.plays) plays", bundle: .app), song.track.artistLine]
                                    .filter { !$0.isEmpty }.joined(separator: " · ")) {
                            model.play(songs.map(\.track), startAt: index,
                                       from: PlaybackContext(kind: .other, id: "stats", title: String(localized: "Top Songs", bundle: .app)))
                        }
                    }
                }
                if stats.topSongs.count > 10 {
                    Button {
                        withAnimation { showsAllSongs.toggle() }
                    } label: {
                        if showsAllSongs { Text("Show Less") } else { Text("Show All \(stats.topSongs.count)") }
                    }
                }
                Button("Save as Playlist", systemImage: "text.badge.plus") {
                    model.saveTopSongsLookingUp(stats, title: playlistName)
                }
            }
            Section {
                HourChart(hours: stats.hours, color: .songless)
                    .frame(height: 120)
                    .padding(.vertical, 6)
            } header: {
                Text("When You Listen")
            } footer: {
                Text(listenerKind(stats.hours))
            }
        }
    }

    /// "Top Songs 2026", or the stretch and the day it ended: "Top Songs · Week · Dec 12, 2026".
    private var playlistName: String {
        let songs = String(localized: "Top Songs", bundle: .app)
        if period == .year { return "\(songs) \(String(Calendar.current.component(.year, from: Date())))" }
        let stretch = switch period {
        case .week: String(localized: "Week", bundle: .app)
        case .month: String(localized: "Month", bundle: .app)
        default: String(localized: "All Time", bundle: .app)
        }
        return [songs, stretch, Date().formatted(Date.FormatStyle(date: .abbreviated, time: .omitted, locale: model.locale))].joined(separator: " · ")
    }
}

extension AppModel {
    /// A Songless playlist of the most played songs (up to 25), without those an import only names.
    func saveTopSongs(_ stats: ListeningStats, title: String) {
        let mix = mixes.create(title: title, tracks: stats.topSongs.map(\.track).filter { !$0.isImportedName })
        show(Toast(text: String(localized: "Saved as \(mix.title)", bundle: .app), symbol: "text.badge.plus"))
    }

    /// The artist's page as the log knows it, while its service can show it (Spotify can't when signed out).
    func knownArtist(_ artist: ListeningStats.ArtistCount) -> Artist? {
        guard let id = artist.artistID, browseProviders(.search).contains(where: { $0.id == artist.provider }) else { return nil }
        return Artist(providerID: id, provider: artist.provider, name: artist.name)
    }

    /// The page of an artist from the stats. Without a page it can open, the artist of exactly that name is looked up,
    /// on the service the songs came from first.
    func openArtist(_ artist: ListeningStats.ArtistCount) {
        if let known = knownArtist(artist) { return open(.artist(known)) }
        Task {
            let services = browseProviders(.search).sorted { ($0.id == artist.provider ? 0 : 1) < ($1.id == artist.provider ? 0 : 1) }
            for service in services {
                let found = (try? await service.search(artist.name, scope: .artists).artists) ?? []
                if let match = found.first(where: { $0.name.localizedCaseInsensitiveCompare(artist.name) == .orderedSame }) {
                    return open(.artist(match))
                }
            }
            show(Toast(text: String(localized: "No page found for \(artist.name)", bundle: .app), symbol: "music.mic"))
        }
    }
}

/// The row that opens Stats in the Library.
struct StatsRowLabel: View {
    var body: some View {
        HStack(spacing: 14) {
            ColorTile(symbol: "chart.bar.fill", color: .blue)
            Text("Stats & Recap").font(.title3.weight(.medium))
        }
        .padding(.vertical, 3)
    }
}

/// One of the top artists: opens the artist's page; the menu is the artist's, as elsewhere.
private struct StatsArtistRow: View {
    let rank: Int
    let artist: ListeningStats.ArtistCount
    @Environment(AppModel.self) private var model

    var body: some View {
        Button { model.openArtist(artist) } label: {
            HStack(spacing: 12) {
                Text("\(rank)").font(.headline.monospacedDigit()).foregroundStyle(.secondary).frame(width: 22)
                ArtworkView(artwork: artist.artwork, points: 44, placeholder: "music.mic")
                    .frame(width: 44, height: 44)
                    .clipShape(.circle)
                VStack(alignment: .leading, spacing: 2) {
                    Text(artist.name).font(.body.weight(.semibold)).lineLimit(1)
                    Text("\(artist.plays) plays · \(artist.minutes) min").font(.subheadline).foregroundStyle(.secondary)
                }
                Spacer(minLength: 4)
                Menu { menu } label: {
                    Image(systemName: "ellipsis")
                        .font(.body.weight(.semibold))
                        .foregroundStyle(.secondaryText)
                        .frame(width: 30, height: 44)
                        .contentShape(.rect)
                }
                .accessibilityLabel(Text("More for \(artist.name)"))
            }
            .contentShape(.rect)
        }
        .buttonStyle(.plain)
        .contextMenu { menu }
    }

    @ViewBuilder private var menu: some View {
        Button("Go to Artist", systemImage: "music.mic") { model.openArtist(artist) }
        if let known = model.knownArtist(artist) {
            Divider()
            ItemMenu(item: .artist(known))
        }
    }
}

/// "Night Owl" and friends, from the hour most played.
func listenerKind(_ hours: [Int]) -> LocalizedStringKey {
    guard let peak = hours.indices.max(by: { hours[$0] < hours[$1] }), hours[peak] > 0 else { return "" }
    switch peak {
    case 5..<10: return "Early Bird: most of your music plays in the morning."
    case 10..<17: return "Daytime Listener: your music keeps you company through the day."
    case 17..<22: return "Evening Listener: your music comes on after the day is done."
    default: return "Night Owl: most of your music plays late at night."
    }
}

struct StatTile: View {
    let value: Int
    let label: LocalizedStringKey
    let symbol: String
    let color: Color

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            Image(systemName: symbol).font(.headline).foregroundStyle(color)
            CountUp(target: value).font(.title.weight(.bold))
            Text(label).font(.subheadline).foregroundStyle(.secondary)
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .padding(14)
        .background(.fill.quaternary, in: .rect(cornerRadius: 16))
        .accessibilityElement(children: .combine)
    }
}

/// Minutes per service as bars in the service's own color.
struct ServiceBars: View {
    let services: [(ProviderID, Int)]
    var onDark = false
    var delay: Double = 0
    @State private var grown = false

    var body: some View {
        let most = max(1, services.map(\.1).max() ?? 1)
        let total = max(1, services.map(\.1).reduce(0, +))
        VStack(alignment: .leading, spacing: 12) {
            ForEach(Array(services.enumerated()), id: \.element.0) { index, entry in
                VStack(alignment: .leading, spacing: 5) {
                    HStack {
                        Text(entry.0.displayName).font(.subheadline.weight(.semibold))
                        Spacer()
                        Text(verbatim: "\(entry.1) min · \(Int((Double(entry.1) / Double(total) * 100).rounded())) %")
                            .font(.subheadline.monospacedDigit())
                            .foregroundStyle(onDark ? .white.opacity(0.75) : .secondary)
                    }
                    GeometryReader { geo in
                        Capsule().fill(entry.0.brandColor.gradient)
                            .frame(width: max(8, geo.size.width * (grown ? Double(entry.1) / Double(most) : 0)))
                            .animation(.spring(duration: 1.1, bounce: 0.25).delay(delay + Double(index) * 0.15), value: grown)
                    }
                    .frame(height: 12)
                }
                .accessibilityElement(children: .combine)
            }
        }
        .onAppear { grown = true }
    }
}

/// Plays per hour of the day, the bars rising one after another.
struct HourChart: View {
    let hours: [Int]
    let color: Color
    var delay: Double = 0
    @State private var grown = false

    var body: some View {
        let most = max(1, hours.max() ?? 1)
        VStack(spacing: 4) {
            HStack(alignment: .bottom, spacing: 3) {
                ForEach(0..<24, id: \.self) { hour in
                    GeometryReader { geo in
                        VStack {
                            Spacer(minLength: 0)
                            RoundedRectangle(cornerRadius: 2)
                                .fill(color.opacity(hours[hour] == most ? 1 : 0.55))
                                .frame(height: max(2, geo.size.height * (grown ? Double(hours[hour]) / Double(most) : 0)))
                        }
                    }
                    .animation(.spring(duration: 0.8, bounce: 0.3).delay(delay + Double(hour) * 0.03), value: grown)
                }
            }
            HStack {
                ForEach(["0", "6", "12", "18", "24"], id: \.self) { label in
                    Text(label).font(.caption2.monospacedDigit()).foregroundStyle(.secondary)
                    if label != "24" { Spacer() }
                }
            }
        }
        .accessibilityHidden(true)
        .onAppear { grown = true }
    }
}

/// A number that counts up to its value when it appears.
struct CountUp: View {
    let target: Int
    var duration: Double = 1.4
    var delay: Double = 0
    @State private var shown = 0

    var body: some View {
        Text(shown, format: .number)
            .monospacedDigit()
            .contentTransition(.numericText(value: Double(shown)))
            .task(id: target) {
                shown = 0
                try? await Task.sleep(for: .seconds(delay))
                let steps = 40
                for step in 1...steps {
                    try? await Task.sleep(for: .seconds(duration / Double(steps)))
                    guard !Task.isCancelled else { return }
                    // Ease out: fast at first, settling on the number.
                    let t = Double(step) / Double(steps)
                    shown = Int((Double(target) * (1 - pow(1 - t, 3))).rounded())
                }
                shown = target
            }
            .accessibilityLabel(Text(target, format: .number))
    }
}

/// The Recap's card on top of Stats.
struct RecapBanner: View {
    let year: Int
    let open: () -> Void
    @State private var phase = false
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        Button(action: open) {
            ZStack(alignment: .bottomLeading) {
                RecapMesh(colors: RecapView.palettes[0], moving: !reduceMotion)
                VStack(alignment: .leading, spacing: 4) {
                    Text("YOUR RECAP").font(.caption.weight(.heavy)).tracking(2).opacity(0.8)
                    Text(verbatim: String(year)).font(.system(size: 54, weight: .black, design: .rounded))
                    Text("Your year in music, from every service").font(.subheadline.weight(.semibold)).opacity(0.85)
                }
                .foregroundStyle(.white)
                .padding(20)
                Image(systemName: "play.circle.fill")
                    .font(.system(size: 40))
                    .foregroundStyle(.white)
                    .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .bottomTrailing)
                    .padding(20)
            }
            .frame(height: 190)
            .clipShape(.rect(cornerRadius: 22))
            .scaleEffect(phase ? 1 : 0.97)
            .onAppear { withAnimation(.spring(duration: 0.6, bounce: 0.4)) { phase = true } }
        }
        .buttonStyle(PressScale())
        .accessibilityLabel(Text("Recap \(String(year))"))
    }
}
