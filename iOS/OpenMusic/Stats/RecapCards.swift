import OpenMusicCore
import SwiftUI

/// The card that opens the Recap of a week or a month: in Stats, and on Home at the start of the next one.
struct RecapTile: View {
    let span: RecapSpan
    /// Home's card has a cross in its corner.
    var close: (() -> Void)?
    let open: () -> Void

    var body: some View {
        Button(action: open) {
            VStack(alignment: .leading, spacing: 2) {
                Text("YOUR RECAP").font(.caption2.weight(.heavy)).tracking(1.5).opacity(0.85)
                Text(verbatim: span.bigTitle).font(.system(.title, design: .rounded, weight: .black)).lineLimit(1).minimumScaleFactor(0.6)
                // The year is its big title already: below it, what it is.
                Group { if case .year = span { Text("Your year in music, from every service") } else { Text(verbatim: span.title) } }
                    .font(.footnote.weight(.semibold)).opacity(0.9).lineLimit(2).multilineTextAlignment(.leading)
            }
            .foregroundStyle(.white)
            .padding(16)
            .padding(.trailing, close == nil ? 0 : 44)
            .frame(maxWidth: .infinity, minHeight: 104, alignment: .leading)
            .background {
                LinearGradient(colors: [span.palette[0], span.palette[4], span.palette[5]], startPoint: .topLeading, endPoint: .bottomTrailing)
                    // White text on the light greens and blues needs a shade.
                    .overlay(Color.black.opacity(0.28))
            }
            .clipShape(.rect(cornerRadius: 18))
        }
        .buttonStyle(PressScale())
        .accessibilityLabel(Text("Recap \(span.title)"))
        .overlay(alignment: .topTrailing) {
            if let close {
                Button(action: close) {
                    Image(systemName: "xmark").font(.footnote.weight(.bold)).foregroundStyle(.white)
                        .frame(width: 28, height: 28)
                        .background(.white.opacity(0.22), in: .circle)
                        .frame(width: 44, height: 44)
                        .contentShape(.rect)
                }
                .padding(4)
                .accessibilityLabel("Close")
                .accessibilityValue(Text("Recap \(span.title)"))
            }
        }
    }
}

/// The Recaps closed on Home, the last few.
enum ClosedRecaps {
    static let key = "recap.closed"

    static func ids(_ stored: String) -> Set<String> { Set(stored.split(separator: " ").map(String.init)) }

    static func adding(_ span: RecapSpan, to stored: String) -> String {
        (stored.split(separator: " ").map(String.init).filter { $0 != span.id } + [span.id]).suffix(10).joined(separator: " ")
    }
}

/// On top of Home: the year's Recap in December and January until it is closed, else a row with this week's minutes
/// that opens Stats. From the play log only (a moment's work); off in Stats.
struct HomeStats: View {
    static let key = "home.stats"
    @Environment(AppModel.self) private var model
    @AppStorage(Self.key) private var isOn = true
    @AppStorage(ClosedRecaps.key) private var closed = ""

    var body: some View {
        if isOn, !model.playLog.plays.isEmpty {
            Group {
                if let span = RecapSpan.dueYear(model.playLog.plays, closed: ClosedRecaps.ids(closed)) {
                    RecapTile(span: span, close: { withAnimation(.snappy) { closed = ClosedRecaps.adding(span, to: closed) } }) { model.homeRecap = span }
                } else {
                    NavigationLink(value: Route.stats) { row }
                        .buttonStyle(.plain)
                        .contextMenu { Button("Hide from Home", systemImage: "eye.slash") { withAnimation(.snappy) { isOn = false } } }
                }
            }
            .padding(.horizontal, Metrics.gutter)
        }
    }

    private var row: some View {
        let week = RecapSpan.current(.week, at: Date())
        let minutes = Int(model.playLog.plays.between(week.start(), week.end()).reduce(0) { $0 + $1.seconds } / 60)
        return HStack(spacing: 12) {
            Image(systemName: "chart.bar.fill").font(.headline).foregroundStyle(Color.songless).frame(width: 28)
            VStack(alignment: .leading, spacing: 1) {
                Text("Stats & Recap").font(.headline)
                (minutes > 0 ? Text("\(minutes) minutes this week") : Text("Nothing played this week yet"))
                    .font(.subheadline).foregroundStyle(.secondaryText)
            }
            Spacer(minLength: 8)
            Image(systemName: "chevron.right").font(.footnote.weight(.semibold)).foregroundStyle(.tertiary)
        }
        .padding(.horizontal, 14)
        .padding(.vertical, 10)
        .frame(minHeight: 44)
        .background(.quaternary.opacity(0.6), in: .rect(cornerRadius: 14))
        .contentShape(.rect)
        .accessibilityElement(children: .combine)
    }
}

/// On top of Stats: the year's banner, then the older years. (Recaps are a year's only.)
struct RecapRows: View {
    let recaps: Recaps
    let open: (RecapSpan) -> Void

    /// Which Recaps there are.
    nonisolated struct Recaps: Equatable, Sendable {
        var years: [Int] = []

        var isEmpty: Bool { years.isEmpty }

        init() {}

        init(_ plays: [PlayRecord]) {
            years = ListeningStats.recapYears(plays)
        }
    }

    var body: some View {
        if let year = recaps.years.first {
            RecapBanner(year: year) { open(.year(year)) }
                .listRowInsets(EdgeInsets())
                .listRowBackground(Color.clear)
        }
        ForEach(recaps.years.dropFirst(), id: \.self) { year in
            Button { open(.year(year)) } label: {
                Label { Text("Recap \(String(year))") } icon: { Image(systemName: "sparkles") }
            }
        }
    }
}
