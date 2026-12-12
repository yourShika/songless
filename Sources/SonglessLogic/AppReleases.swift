import Foundation

/// A version of the iPhone app in the SideStore source (sidestore/source.json): its number and what it changed.
public struct AppRelease: Codable, Equatable, Sendable, Identifiable {
    /// A version and its build, compared number by number, then by build.
    public struct Number: Codable, Equatable, Sendable, Comparable, CustomStringConvertible {
        public var version: String
        public var build: Int

        public init(version: String, build: Int) {
            self.version = version
            self.build = build
        }

        public static func < (a: Number, b: Number) -> Bool {
            let x = a.parts, y = b.parts
            for i in 0..<max(x.count, y.count) {
                let m = i < x.count ? x[i] : 0, n = i < y.count ? y[i] : 0
                if m != n { return m < n }
            }
            return a.build < b.build
        }

        public static func == (a: Number, b: Number) -> Bool { !(a < b) && !(b < a) }

        private var parts: [Int] { version.split(separator: ".").map { Int($0) ?? 0 } }

        /// "1.73.01 (16)".
        public var description: String { "\(version) (\(build))" }
    }

    public var number: Number
    /// What changed, in English (SideStore shows the same text).
    public var notes: String
    /// The same in other languages, by language code ("de", "pl"): the source's `songlessNotes`.
    public var translatedNotes: [String: String]
    public var download: URL?

    public var id: String { number.description }
    public var version: String { number.version }

    public init(number: Number, notes: String = "", translatedNotes: [String: String] = [:], download: URL? = nil) {
        self.number = number
        self.notes = notes
        self.translatedNotes = translatedNotes
        self.download = download
    }

    /// The notes in `language` ("de", "de_AT"), else in English.
    public func notes(in language: String) -> String {
        let code = String(language.prefix { $0 != "-" && $0 != "_" }).lowercased()
        return translatedNotes[code].flatMap { $0.isEmpty ? nil : $0 } ?? notes
    }
}

public enum AppReleases {
    /// Every version in a SideStore source, newest first; nil when `data` isn't one. Entries without a version are
    /// left out, unknown fields ignored.
    public static func parse(_ data: Data) -> [AppRelease]? {
        guard let root = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any],
              let app = (root["apps"] as? [[String: Any]])?.first,
              let versions = app["versions"] as? [[String: Any]] else { return nil }
        return versions.compactMap { entry -> AppRelease? in
            guard let version = entry["version"] as? String, !version.isEmpty else { return nil }
            let build = (entry["buildVersion"] as? String).flatMap { Int($0) } ?? entry["buildVersion"] as? Int ?? 0
            let translated = (entry["songlessNotes"] as? [String: Any] ?? [:]).compactMapValues { $0 as? String }
            return AppRelease(number: .init(version: version, build: build),
                              notes: entry["localizedDescription"] as? String ?? "",
                              translatedNotes: Dictionary(translated.map { ($0.key.lowercased(), $0.value) }, uniquingKeysWith: { a, _ in a }),
                              download: (entry["downloadURL"] as? String).flatMap { URL(string: $0) })
        }
        .sorted { $0.number > $1.number }
    }

    /// The versions after `old` (all of them when nil) up to and including `new` (no limit when nil), newest first.
    public static func between(_ old: AppRelease.Number?, and new: AppRelease.Number?, in releases: [AppRelease]) -> [AppRelease] {
        releases
            .filter { release in old.map { release.number > $0 } ?? true && new.map { release.number <= $0 } ?? true }
            .sorted { $0.number > $1.number }
    }
}

/// What's New, shown once after an update: which versions' notes, from the version seen last.
public enum WhatsNew: Equatable, Sendable {
    /// Nothing new: a fresh install, the same version as last time, or an older one. Remember the running version.
    case nothing
    /// Updated from this version; nil when the earlier version kept no note of itself (show the running one's notes).
    case updated(from: AppRelease.Number?)

    /// `seen`: the version whose notes were shown last (or that was installed first). `usedBefore`: Songless ran on
    /// this iPhone before this launch.
    public static func decide(seen: AppRelease.Number?, running: AppRelease.Number, usedBefore: Bool) -> WhatsNew {
        guard let seen else { return usedBefore ? .updated(from: nil) : .nothing }
        return seen < running ? .updated(from: seen) : .nothing
    }

    /// The notes to show, newest first; empty when the source doesn't know the running version.
    public func releases(running: AppRelease.Number, in all: [AppRelease]) -> [AppRelease] {
        guard case .updated(let from) = self, all.contains(where: { $0.number == running }) else { return [] }
        return from == nil ? all.filter { $0.number == running } : AppReleases.between(from, and: running, in: all)
    }
}
