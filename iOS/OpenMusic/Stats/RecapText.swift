import OpenMusicCore
import SwiftUI

/// What the Recap calls its stretch: the year, "November 2026" or the week's days. Windows: RecapText.cs.
extension RecapSpan {
    private func format(_ date: Date, _ style: Date.FormatStyle) -> String {
        Self.capitalized(date.formatted(style.locale(AppLanguage.locale)))
    }

    private static func capitalized(_ text: String) -> String {
        text.prefix(1).uppercased(with: AppLanguage.locale) + text.dropFirst()
    }

    /// The months of the year in the app's language, also when it isn't the iPhone's.
    private static var calendar: Calendar {
        var calendar = Calendar.current
        calendar.locale = AppLanguage.locale
        return calendar
    }

    /// "November"; `index` from 0.
    static func monthName(_ index: Int) -> String { capitalized(calendar.standaloneMonthSymbols[index]) }
    /// Under the months' bars.
    static var monthLetters: [String] { calendar.veryShortStandaloneMonthSymbols }

    /// "2026", "November 2026", "Nov 30 – Dec 6".
    var title: String {
        switch self {
        case .year(let year): String(year)
        case .month: format(start(), .dateTime.month(.wide).year())
        case .week: "\(format(start(), .dateTime.day().month(.abbreviated))) – \(format(day(6), .dateTime.day().month(.abbreviated)))"
        }
    }

    /// Large on the intro and the cards: "2026", "November", "Your week".
    var bigTitle: String {
        switch self {
        case .year(let year): String(year)
        case .month: format(start(), .dateTime.month(.wide))
        case .week: String(localized: "Your week", bundle: .app)
        }
    }

    /// Midnight of its first day and `index` days on.
    private func day(_ index: Int) -> Date { Calendar.current.date(byAdding: .day, value: index, to: start()) ?? start() }

    /// The day of a week or a month with the most minutes: "Friday", or "November 14".
    func bestDayName(_ index: Int) -> String {
        format(day(index), kind == .week ? .dateTime.weekday(.wide) : .dateTime.day().month(.wide))
    }

    /// Under a day's bar: the weekday's letters, or every fifth day of a month.
    func dayLabel(_ index: Int) -> String {
        if kind == .week { return format(day(index), .dateTime.weekday(.narrow)) }
        return index == 0 || (index + 1) % 5 == 0 ? String(index + 1) : ""
    }

    /// The Recap's colors on its card: each kind has its own.
    var palette: [Color] {
        switch kind {
        case .year: RecapView.palettes[0]
        case .month: RecapView.palettes[3]
        case .week: RecapView.palettes[1]
        }
    }
}

/// How a week or a month compares with the one before.
extension RecapNumbers {
    /// "42 minutes more than the week before"; nil when there is nothing to compare with.
    var compared: String? {
        guard span.kind != .year, let before = minutesBefore, abs(stats.minutes - before) >= 2 else { return nil }
        let minutes = abs(stats.minutes - before), more = stats.minutes > before
        return switch (span.kind, more) {
        case (.week, true): String(localized: "\(minutes) minutes more than the week before", bundle: .app)
        case (.week, false): String(localized: "\(minutes) minutes less than the week before", bundle: .app)
        case (_, true): String(localized: "\(minutes) minutes more than the month before", bundle: .app)
        case (_, false): String(localized: "\(minutes) minutes less than the month before", bundle: .app)
        }
    }
}

/// The Recap of `span`, worked out off the main thread while its colors already show.
struct RecapScreen: View {
    let span: RecapSpan
    /// The plays to count when they are at hand (Stats has joined the imports already).
    var plays: [PlayRecord]?
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @State private var numbers: RecapNumbers?

    var body: some View {
        if let numbers {
            RecapView(numbers: numbers)
        } else {
            ZStack(alignment: .topTrailing) {
                RecapMesh(colors: RecapView.palettes[0], moving: false)
                ProgressView().tint(.white).frame(maxWidth: .infinity, maxHeight: .infinity)
                Button { dismiss() } label: { Image(systemName: "xmark").font(.headline).frame(width: 44, height: 44).contentShape(.circle) }
                    .foregroundStyle(.white)
                    .padding(.horizontal, 16)
                    .accessibilityLabel("Close")
            }
            .task {
                let all: [PlayRecord] = if let plays { plays } else if model.playImports.isEmpty { model.playLog.plays }
                    else { await model.playImports.counted(with: model.playLog).plays }
                numbers = await Self.count(span, all)
            }
        }
    }

    @concurrent private nonisolated static func count(_ span: RecapSpan, _ plays: [PlayRecord]) async -> RecapNumbers { RecapNumbers(span, plays) }
}
