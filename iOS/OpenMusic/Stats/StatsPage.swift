import OpenMusicCore
import SwiftUI

/// History › Stats: what was played, from every service, for a week, a month, a year or all time, with the yearly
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

    struct RecapYear: Identifiable { let year: Int; var id: Int { year } }

    private var stats: ListeningStats {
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
        return ListeningStats(model.playLog.plays, from: start, to: end, calendar: calendar)
    }

    /// Years with enough listening for a Recap, newest first.
    private var recapYears: [Int] {
        let calendar = Calendar.current
        var counts: [Int: Int] = [:]
        for play in model.playLog.plays { counts[calendar.component(.year, from: play.at), default: 0] += 1 }
        return counts.filter { $0.value >= 10 }.keys.sorted(by: >)
    }

    var body: some View {
        let stats = stats
        List {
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
                        HStack(spacing: 12) {
                            Text("\(index + 1)").font(.headline.monospacedDigit()).foregroundStyle(.secondary).frame(width: 22)
                            ArtworkView(artwork: artist.artwork, points: 44, placeholder: "music.mic")
                                .frame(width: 44, height: 44)
                                .clipShape(.circle)
                            VStack(alignment: .leading, spacing: 2) {
                                Text(artist.name).font(.body.weight(.semibold)).lineLimit(1)
                                Text("\(artist.plays) plays · \(artist.minutes) min").font(.subheadline).foregroundStyle(.secondary)
                            }
                        }
                        .accessibilityElement(children: .combine)
                    }
                }
                Section("Top Songs") {
                    let songs = Array(stats.topSongs.prefix(10))
                    ForEach(Array(songs.enumerated()), id: \.element.id) { index, song in
                        Button {
                            model.play(songs.map(\.track), startAt: index,
                                       from: PlaybackContext(kind: .other, id: "stats", title: String(localized: "Top Songs", bundle: .app)))
                        } label: {
                            HStack(spacing: 12) {
                                Text("\(index + 1)").font(.headline.monospacedDigit()).foregroundStyle(.secondary).frame(width: 22)
                                ArtworkView(artwork: song.track.artwork, points: 44)
                                    .frame(width: 44, height: 44)
                                    .clipShape(.rect(cornerRadius: 6))
                                VStack(alignment: .leading, spacing: 2) {
                                    Text(song.track.displayTitle).font(.body.weight(.semibold)).lineLimit(1)
                                    Text(song.track.artistLine).font(.subheadline).foregroundStyle(.secondary).lineLimit(1)
                                }
                                Spacer(minLength: 8)
                                Text("\(song.plays)×").font(.subheadline.monospacedDigit()).foregroundStyle(.secondary)
                            }
                        }
                        .buttonStyle(.plain)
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
        .navigationTitle("Stats")
        .animation(.snappy, value: period)
        .fullScreenCover(item: $recapYear) { year in
            RecapView(year: year.year, stats: ListeningStats.year(year.year, model.playLog.plays))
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

    var body: some View {
        Button(action: open) {
            ZStack(alignment: .bottomLeading) {
                RecapMesh(colors: RecapView.palettes[0], moving: true)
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
