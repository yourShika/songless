import Foundation

/// Which YouTube Music copy stands in for a song from another service (`StandInRules`), and which ones the listener may
/// choose from: the stand-in when Spotify or SoundCloud can't play a song, and the copy a download or an imported list
/// takes. C#: `SongMatcher` in windows/src/OpenMusic.Providers.YouTube/CrossServiceMatch.cs; both run
/// Fixtures/stand-in-matches.json.
public enum StandInMatch {
    /// Versions that only tell the cut (a radio edit, an extended mix): the length decides whether it is the same
    /// recording, and a copy named the same way only ranks a little higher.
    static let cuts: Set<SongMatching.Version> = [.radioEdit, .extended]

    /// The same name, or one inside the other with at least half its letters ("Song" in "Song 2011", not in "Other Song").
    static func sameName(_ a: String, _ b: String) -> Bool {
        guard !a.isEmpty, !b.isEmpty else { return false }
        if a == b { return true }
        guard a.contains(b) || b.contains(a) else { return false }
        return Double(min(a.count, b.count)) / Double(max(a.count, b.count)) >= 0.5
    }

    /// Kinds of recording one of the two is and the other isn't.
    public static func versionDifference(_ candidate: Track, _ target: Track) -> Set<SongMatching.Version> {
        StandInRules.versions(candidate).symmetricDifference(StandInRules.versions(target))
    }

    /// The copy that is the same recording, or nil: another one (live, remix, 8D, …) never stands in by itself, the
    /// listener chooses one of those (`StandInChoices`).
    public static func best(_ candidates: [Track], for target: Track) -> Track? { StandInRules.best(candidates, for: target) }

    /// The copies the listener may choose from (Now Playing's version picker): every one with the song's name and an
    /// artist of it, whatever recording it is, of the same kind first, then by how close the length is.
    public static func choices(_ candidates: [Track], for target: Track) -> [Track] {
        var seen = Set<String>()
        let fitting = candidates.filter { $0.isPlayable && seen.insert($0.id).inserted && StandInRules.isSameSong($0, target) }
        func rank(_ t: Track) -> (Int, Double) {
            let kind = versionDifference(t, target).subtracting(cuts).count
            let length = both(t.duration, target.duration).map { abs($0.0 - $0.1) } ?? 60
            return (kind, length)
        }
        return fitting.enumerated().sorted { a, b in
            let x = rank(a.element), y = rank(b.element)
            return x != y ? x < y : a.offset < b.offset
        }.map(\.element)
    }
}

private func both(_ a: Double?, _ b: Double?) -> (Double, Double)? {
    guard let a, let b else { return nil }
    return (a, b)
}
