import Foundation
import OpenMusicCore

/// Smart playlists in words, and the examples to start from. Windows: SmartText.cs.
enum SmartText {
    struct Example: Identifiable {
        let id: String
        /// Also the playlist's name, until the listener writes one.
        let title: String
        let detail: String
        let symbol: String
        let rules: SmartRules
    }

    static var examples: [Example] {
        [
            Example(id: "month", title: String(localized: "Most Played This Month", bundle: .app), detail: String(localized: "What you played most in the last 30 days", bundle: .app),
                    symbol: "chart.bar.fill", rules: SmartRules(rules: [.init(.played, days: 30)], order: .mostPlayed, limit: 50)),
            Example(id: "forgotten", title: String(localized: "Forgotten Favorites", bundle: .app), detail: String(localized: "Songs you like and haven't heard for three months", bundle: .app),
                    symbol: "heart.fill", rules: SmartRules(rules: [.init(.liked), .init(.unheard, days: 90)], order: .random, limit: 50)),
            Example(id: "yearAgo", title: String(localized: "A Year Ago Today", bundle: .app), detail: String(localized: "What you played around this day last year", bundle: .app),
                    symbol: "calendar", rules: SmartRules(rules: [.init(.yearAgo, days: 3)], order: .mostPlayed, limit: 50)),
            Example(id: "new", title: String(localized: "Newly Added", bundle: .app), detail: String(localized: "Songs you added in the last 30 days", bundle: .app),
                    symbol: "plus.circle.fill", rules: SmartRules(rules: [.init(.added, days: 30)], order: .newest, limit: 100)),
            Example(id: "once", title: String(localized: "Heard Only Once", bundle: .app), detail: String(localized: "Songs you played once, and not in the last week", bundle: .app),
                    symbol: "1.circle.fill", rules: SmartRules(rules: [.init(.played), .init(.played, count: 2, not: true), .init(.unheard, days: 7)], order: .random, limit: 50)),
            Example(id: "running", title: String(localized: "For Running", bundle: .app), detail: String(localized: "An hour between 150 and 180 beats per minute", bundle: .app),
                    symbol: "figure.run", rules: SmartRules(rules: [.init(.tempo, from: 150, to: 180)], order: .random, limit: 60, inMinutes: true)),
            Example(id: "calm", title: String(localized: "Calm Songs", bundle: .app), detail: String(localized: "An hour of measured songs with little energy", bundle: .app),
                    symbol: "moon.fill", rules: SmartRules(rules: [.init(.energy, to: 35)], order: .random, limit: 60, inMinutes: true)),
            Example(id: "offline", title: String(localized: "Offline Mix", bundle: .app), detail: String(localized: "Two hours of downloaded songs, mixed up anew each day", bundle: .app),
                    symbol: "arrow.down.circle.fill", rules: SmartRules(rules: [.init(.downloaded)], order: .random, limit: 120, inMinutes: true)),
        ]
    }

    static func name(_ kind: SmartRules.Kind) -> String {
        switch kind {
        case .played: String(localized: "Played", bundle: .app)
        case .unheard: String(localized: "Not Heard For", bundle: .app)
        case .yearAgo: String(localized: "Played a Year Ago", bundle: .app)
        case .liked: String(localized: "Liked", bundle: .app)
        case .artist: String(localized: "Artist", bundle: .app)
        case .service: String(localized: "Service", bundle: .app)
        case .length: String(localized: "Length", bundle: .app)
        case .tempo: String(localized: "Tempo", bundle: .app)
        case .key: String(localized: "Key", bundle: .app)
        case .energy: String(localized: "Energy", bundle: .app)
        case .added: String(localized: "Date Added", bundle: .app)
        case .downloaded: String(localized: "Downloaded", bundle: .app)
        case .title: String(localized: "Title", bundle: .app)
        }
    }

    static func name(_ order: SmartRules.Order) -> String {
        switch order {
        case .mostPlayed: String(localized: "Most Played First", bundle: .app)
        case .newest: String(localized: "Newest First", bundle: .app)
        case .longestUnheard: String(localized: "Not Heard the Longest", bundle: .app)
        case .random: String(localized: "Random, New Each Day", bundle: .app)
        case .tempo: String(localized: "Tempo, Slow to Fast", bundle: .app)
        }
    }

    /// "liked · not heard for 90 days · Random, New Each Day · up to 50 songs".
    static func describe(_ rules: SmartRules) -> String {
        let said = rules.rules.filter(\.isComplete).map(describe).filter { !$0.isEmpty }
        var parts = [said.joined(separator: rules.all ? " · " : " " + String(localized: "or", bundle: .app) + " ")]
        if let order = SmartRules.Order(rawValue: rules.order) { parts.append(name(order)) }
        if let limit = rules.limit, limit > 0 {
            parts.append(rules.isInMinutes ? String(localized: "up to \(limit) minutes", bundle: .app) : String(localized: "up to \(limit) songs", bundle: .app))
        }
        return parts.filter { !$0.isEmpty }.joined(separator: " · ")
    }

    private static func describe(_ rule: SmartRules.Rule) -> String {
        guard let kind = SmartRules.Kind(rawValue: rule.kind) else { return "" }
        let not = rule.not == true
        let time = rule.days.flatMap { $0 > 0 ? span($0) : nil }
        let words = (rule.text ?? "").trimmingCharacters(in: .whitespaces)
        switch kind {
        case .played: return played(max(1, rule.count ?? 1), not: not, in: time)
        case .unheard: return String(localized: "not heard for \(time ?? "")", bundle: .app)
        case .yearAgo:
            return not ? String(localized: "not played a year ago, give or take \(time ?? "")", bundle: .app)
                : String(localized: "played a year ago, give or take \(time ?? "")", bundle: .app)
        case .liked: return not ? String(localized: "not liked", bundle: .app) : String(localized: "liked", bundle: .app)
        case .downloaded: return not ? String(localized: "not downloaded", bundle: .app) : String(localized: "downloaded", bundle: .app)
        case .artist: return not ? String(localized: "not by \(words)", bundle: .app) : String(localized: "by \(words)", bundle: .app)
        case .service:
            let service = ProviderID(rawValue: words)?.displayName ?? words
            return not ? String(localized: "not on \(service)", bundle: .app) : String(localized: "on \(service)", bundle: .app)
        case .title: return not ? String(localized: "title without “\(words)”", bundle: .app) : String(localized: "title with “\(words)”", bundle: .app)
        case .added: return not ? String(localized: "added more than \(time ?? "") ago", bundle: .app) : String(localized: "added in the last \(time ?? "")", bundle: .app)
        case .length: return range(rule) { String(localized: "\(number($0 / 60)) min", bundle: .app) }
        case .tempo: return range(rule) { String(localized: "\(number($0)) BPM", bundle: .app) }
        case .energy: return range(rule) { String(localized: "energy \(number($0))", bundle: .app) }
        case .key:
            guard let key = SongTraits.key(camelot: words) else { return "" }
            let name = keyName(key)
            if not { return String(localized: "not in \(name)", bundle: .app) }
            return rule.count == 1 ? String(localized: "in \(name) or a key that goes with it", bundle: .app) : String(localized: "in \(name)", bundle: .app)
        }
    }

    private static func played(_ count: Int, not: Bool, in time: String?) -> String {
        let times = String(count)
        switch (not, count == 1, time) {
        case (false, true, nil): return String(localized: "already played", bundle: .app)
        case (false, true, let time?): return String(localized: "played in the last \(time)", bundle: .app)
        case (false, false, nil): return String(localized: "played at least \(times) times", bundle: .app)
        case (false, false, let time?): return String(localized: "played at least \(times) times in the last \(time)", bundle: .app)
        case (true, true, nil): return String(localized: "never played", bundle: .app)
        case (true, true, let time?): return String(localized: "not heard for \(time)", bundle: .app)
        case (true, false, nil): return String(localized: "played fewer than \(times) times", bundle: .app)
        case (true, false, let time?): return String(localized: "played fewer than \(times) times in the last \(time)", bundle: .app)
        }
    }

    private static func range(_ rule: SmartRules.Rule, _ text: (Double) -> String) -> String {
        switch (rule.from, rule.to) {
        case (let from?, let to?): String(localized: "\(text(from)) to \(text(to))", bundle: .app)
        case (let from?, nil): String(localized: "from \(text(from))", bundle: .app)
        case (nil, let to?): String(localized: "up to \(text(to))", bundle: .app)
        case (nil, nil): ""
        }
    }

    /// "8A · A minor".
    static func keyName(_ key: Int) -> String {
        let notes = String(localized: "C,D♭,D,E♭,E,F,F♯,G,A♭,A,B♭,B", bundle: .app).split(separator: ",").map(String.init)
        let (note, minor) = SongTraits.tonic(key)
        let tonic = notes.count == 12 ? notes[note] : ""
        let name = minor ? String(localized: "\(tonic) minor", bundle: .app) : String(localized: "\(tonic) major", bundle: .app)
        return SongTraits.camelot(key) + " · " + name
    }

    static func number(_ value: Double) -> String {
        value.formatted(FloatingPointFormatStyle<Double>(locale: AppLanguage.locale).precision(.fractionLength(0...2)).grouping(.never))
    }

    /// A stretch of time as it stands after "in the last" and "for" (German and Polish put it in another case than
    /// "30 days" alone).
    private static func span(_ days: Int) -> String {
        days == 1 ? String(localized: "24 hours", bundle: .app) : String(localized: "[span] \(String(days)) days", bundle: .app)
    }
}
