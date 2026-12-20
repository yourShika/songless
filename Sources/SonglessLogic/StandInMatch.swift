import Foundation

/// Which YouTube Music copy stands in for a song from another service, from title, artists and length alone: the
/// stand-in when Spotify or SoundCloud can't play a song, and the copy a download or an imported list takes.
/// C#: `SongMatcher` in windows/src/OpenMusic.Providers.YouTube/CrossServiceMatch.cs; both run
/// Fixtures/stand-in-matches.json.
public enum StandInMatch {
    /// Versions that only tell the cut (a radio edit, an extended mix): the length decides whether it is the same
    /// recording, and a copy named the same way only ranks a little higher.
    static let cuts: Set<SongMatching.Version> = [.radioEdit, .extended]

    /// How well `candidate` stands for `target`; 0 when it can't. Title and an artist must agree, length breaks ties,
    /// and another recording (live, remix, acoustic, instrumental, …) never stands in: the listener chooses one of
    /// those themselves (`StandInChoices`).
    public static func score(_ candidate: Track, for target: Track, lengthSlack: TimeInterval) -> Int {
        let want = SongMatching.normalize(target.title)
        let have = SongMatching.normalize(candidate.title)
        guard !want.isEmpty, !have.isEmpty else { return 0 }
        var score = 0
        if have == want { score += 4 } else if have.contains(want) || want.contains(have) { score += 2 } else { return 0 }
        let artists = target.artists.map { SongMatching.normalize($0.name) }.filter { !$0.isEmpty }
        let line = SongMatching.normalize(candidate.artistLine + " " + candidate.title)
        if artists.contains(where: { line.contains($0) }) { score += 3 } else if !artists.isEmpty { return 0 }
        if let a = candidate.duration, let b = target.duration {
            let diff = abs(a - b)
            if diff <= 3 { score += 2 } else if diff <= lengthSlack { score += 1 } else { score -= 3 }
        }
        let difference = versionDifference(candidate, target)
        if !difference.isSubset(of: cuts) { return 0 }
        if !difference.isEmpty { score -= 1 }
        return score
    }

    /// The same name, or one inside the other with at least half its letters ("Song" in "Song 2011", not in "Other Song").
    static func sameName(_ a: String, _ b: String) -> Bool {
        guard !a.isEmpty, !b.isEmpty else { return false }
        if a == b { return true }
        guard a.contains(b) || b.contains(a) else { return false }
        return Double(min(a.count, b.count)) / Double(max(a.count, b.count)) >= 0.5
    }

    /// Versions one of the two titles has and the other doesn't.
    public static func versionDifference(_ candidate: Track, _ target: Track) -> Set<SongMatching.Version> {
        SongMatching.parts(candidate.title).versions.symmetricDifference(SongMatching.parts(target.title).versions)
    }

    /// The best copy scoring at least `minimum`; the first of equal ones.
    public static func best(_ candidates: [Track], for target: Track, lengthSlack: TimeInterval, minimum: Int = 6) -> Track? {
        var best: (track: Track, score: Int)?
        for candidate in candidates {
            let s = score(candidate, for: target, lengthSlack: lengthSlack)
            if s >= minimum, s > (best?.score ?? Int.min) { best = (candidate, s) }
        }
        return best?.track
    }

    /// The copies the listener may choose from (Now Playing's version picker): every one with the song's name and an
    /// artist of it, whatever recording it is, of the same kind first, then by how close the length is.
    public static func choices(_ candidates: [Track], for target: Track) -> [Track] {
        let want = SongMatching.parts(target.title)
        let artists = target.artists.map { SongMatching.normalize($0.name) }.filter { !$0.isEmpty }
        var seen = Set<String>()
        let fitting = candidates.filter { candidate in
            guard candidate.isPlayable, seen.insert(candidate.id).inserted else { return false }
            let have = SongMatching.parts(candidate.title)
            guard sameName(have.base, want.base) else { return false }
            let line = SongMatching.normalize(candidate.artistLine + " " + candidate.title)
            return artists.isEmpty || artists.contains(where: { line.contains($0) })
        }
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
