import Foundation

extension Track {
    /// `extra` key set on a song whose service has only DRM-protected audio of it (a SoundCloud label upload): it
    /// plays, previews and downloads from its YouTube Music copy instead.
    public static let protectedKey = "protected"

    public var isProtected: Bool { extra[Self.protectedKey] == "1" }
}

extension SongMatching {
    /// A song as uploaders on SoundCloud title it: "Artist - Title (sped up) [Free DL]", sometimes "Title - Artist" or
    /// "Artist_Title_phonk", the uploader often someone else than the artist. Finds the same song elsewhere by words
    /// rather than by fields: every word of a candidate's name must be in the upload's title, one of its artists must
    /// be named there (or be the upload's artist), and together they must account for most of the title.
    ///
    /// Version words ("sped up", "slowed") are kept: a sped-up upload takes a sped-up copy over the original, and the
    /// original only when there is no such copy. Style words ("hardstyle", "phonk", "edit") work the same, more mildly.
    public struct Upload: Sendable {
        /// The title's words (lowercased, accents folded) without junk like "free dl" or "official audio".
        let titleWords: [String]
        /// The words that name the song or its artist: no junk, version, style or joining words.
        let coreWords: Set<String>
        public let versions: Set<Version>
        let styles: Set<String>
        /// Names that may be the artist's (the listed artists, the uploader), each as words.
        let names: [[String]]
        let duration: TimeInterval?
        /// What to search for: the title's words in their own spelling, and the artist when the title lacks it.
        public let query: String

        public init(_ track: Track) {
            // "MAMA MA ||slowed||", "Song | Artist": bars separate like " - " does. Compatibility forms make "𝙈𝘼𝙈𝘼"
            // plain "MAMA".
            let title = track.title.precomposedStringWithCompatibilityMapping.replacingOccurrences(of: "|", with: " - ").replacingOccurrences(of: "_", with: " ")
            versions = Upload.versions(title)
            let raw = SongMatching.words(title.lowercased())
            let folded = raw.map(Upload.fold)
            let junk = Upload.junkPositions(folded)
            let kept = folded.enumerated().filter { !junk.contains($0.offset) }.map(\.element)
            titleWords = kept
            let said = versions
            coreWords = Set(kept).filter { word in !said.contains { $0.isMarked(by: word) } }.subtracting(Upload.styleWords).subtracting(Upload.joining)
            styles = Set(kept).intersection(Upload.styleWords)
            names = track.artists.flatMap { Upload.split($0.name) }.map { SongMatching.words(Upload.fold($0)) }.filter { !$0.isEmpty }
            duration = track.duration
            var seen = Set<String>()
            var query = raw.enumerated().filter { !junk.contains($0.offset) && !Upload.joining.contains(folded[$0.offset]) }
                .map(\.element).filter { seen.insert($0).inserted }
            // The listed artist (a label's upload names it; a fan's upload only has the uploader, often not the artist).
            if let artist = track.artists.first(where: { $0.id == nil }) ?? (track.provider == .soundcloud ? nil : track.artists.first),
               !SongMatching.words(Upload.fold(artist.name)).allSatisfy({ kept.contains($0) }) {
                query.append(artist.name)
            }
            self.query = query.joined(separator: " ")
        }

        /// How well `candidate` stands for the upload, higher is better; nil when it isn't the same song.
        public func score(_ candidate: Track) -> Int? {
            let candidateVersions = Upload.versions(candidate.title)
            let candidateWords = SongMatching.words(Upload.fold(candidate.title))
            let candidateJunk = Upload.junkPositions(candidateWords)
            let said = candidateVersions.union(versions)
            let words = Set(candidateWords.enumerated().filter { !candidateJunk.contains($0.offset) }.map(\.element))
                .filter { word in !said.contains { $0.isMarked(by: word) } }.subtracting(Upload.styleWords).subtracting(Upload.joining)
            let artists = candidate.artists.flatMap { Upload.split($0.name) }.map { SongMatching.words(Upload.fold($0)) }.filter { !$0.isEmpty }

            // An artist of the candidate named in the upload's title, or as its artist or uploader.
            let named = artists.filter { artist in
                Upload.find(artist, in: titleWords) || names.contains { Upload.find(artist, in: $0) }
                    || (Upload.glued(artist).count >= 4 && names.contains { Upload.glued($0) == Upload.glued(artist) })
            }
            guard !named.isEmpty else { return nil }
            let artistWords = Set(named.flatMap { $0 })
            // The candidate's name: all its words in the upload's title (its artist may be there too), at least one
            // that isn't the artist's. One stray word is fine in a long title.
            let nameWords = words.subtracting(Set(artists.flatMap { $0 }))
            guard !nameWords.isEmpty else { return nil }
            let known = Set(titleWords).union(names.flatMap { $0 })
            let strays = words.subtracting(known)
            guard strays.count <= (words.count >= 4 ? 1 : 0) else { return nil }
            // Most of the upload's own words are accounted for: "Цунами" by Нюша is "НЮША - Цунами (hardstyle edit)",
            // "Ma" by someone is not "MAMA MA FUNK".
            let accounted = words.union(artistWords)
            let coverage = coreWords.isEmpty ? 1 : Double(coreWords.intersection(accounted).count) / Double(coreWords.count)
            guard coverage >= 0.5 else { return nil }

            var value = 60 + Int(10 * coverage)
            let candidateStyles = Set(candidateWords).intersection(Upload.styleWords)
            value += 5 * styles.intersection(candidateStyles).count - 3 * candidateStyles.subtracting(styles).count
            let differs = versions.symmetricDifference(candidateVersions)
            if differs.isEmpty {
                value += 20
                // A sped-up or slowed copy runs another length than the original, so length only counts within a version.
                if let a = candidate.duration, let b = duration, a > 0, b > 0 {
                    switch abs(a - b) {
                    case ...3: value += 15
                    case ...10: value += 8
                    case ...30: break
                    default: value -= 10
                    }
                }
            } else {
                value -= 15 * differs.count
            }
            return value
        }

        /// The best candidate and its score, or nil when none is the same song.
        public func best(_ candidates: [Track]) -> (track: Track, score: Int)? {
            candidates.compactMap { c in score(c).map { (track: c, score: $0) } }.max { $0.score < $1.score }
        }

        /// A score at or above this is the same kind of recording at about the same length: no need to look further.
        public static let sureScore = 90

        // MARK: Words

        /// `SongMatching.parts`' versions, and "slowed", "sped up", "8D" or "bass boosted" anywhere: uploads put them in the
        /// title as it is.
        static func versions(_ title: String) -> Set<Version> {
            var found = SongMatching.parts(title).versions
            let words = SongMatching.words(fold(title))
            for version in [Version.slowed, .spedUp, .eightD, .bassBoosted] where version.marks.contains(where: { SongMatching.contains(words, $0) }) {
                found.insert(version)
            }
            return found
        }

        /// Letters that aren't one with an accent, as C# folds them.
        static let plainLetters = [("ł", "l"), ("ø", "o"), ("ß", "ss"), ("ı", "i")]

        static func fold(_ text: String) -> String {
            var folded = text.precomposedStringWithCompatibilityMapping.folding(options: [.caseInsensitive, .diacriticInsensitive], locale: nil).lowercased()
            for (letter, plain) in plainLetters where folded.contains(letter) {
                folded = folded.replacingOccurrences(of: letter, with: plain)
            }
            return folded
        }

        /// "A, B & C feat. D" → ["A", "B", "C", "D"].
        static func split(_ names: String) -> [String] {
            var parts = [names]
            for separator in [",", "&", "/", " x ", " X ", " feat. ", " feat ", " ft. ", " ft ", " featuring ", " and ", " und ", " i ", " y ", " et ", " ve ", " и ",
                              " vs. ", " vs "] {
                parts = parts.flatMap { $0.components(separatedBy: separator) }
            }
            return parts.map { $0.trimmingCharacters(in: .whitespaces) }.filter { !$0.isEmpty }
        }

        static func glued(_ words: [String]) -> String {
            var name = words.joined()
            for suffix in ["vevo", "official", "music", "topic"] where name.hasSuffix(suffix) && name.count > suffix.count + 2 {
                name.removeLast(suffix.count)
            }
            return name
        }

        static func find(_ mark: [String], in words: [String]) -> Bool {
            guard !mark.isEmpty, words.count >= mark.count else { return false }
            return (0...(words.count - mark.count)).contains { Array(words[$0..<($0 + mark.count)]) == mark }
        }

        /// Positions of junk phrases in `words`.
        static func junkPositions(_ words: [String]) -> Set<Int> {
            var out = Set<Int>()
            for phrase in junk where words.count >= phrase.count {
                for i in 0...(words.count - phrase.count) where Array(words[i..<(i + phrase.count)]) == phrase {
                    out.formUnion(i..<(i + phrase.count))
                }
            }
            return out
        }

        static let junk: [[String]] = [
            ["free", "dl"], ["free", "download"], ["out", "now"], ["official", "music", "video"], ["official", "video"],
            ["official", "audio"], ["music", "video"], ["lyric", "video"], ["lyrics"], ["visualizer"], ["premiere"],
            ["audio"], ["hq"], ["hd"], ["4k"], ["prod"], ["prod", "by"], ["clip"], ["tiktok"], ["version"], ["ver"],
        ]

        /// Words that make another cut of the same song, not another song.
        static let styleWords: Set<String> = [
            "hardstyle", "phonk", "funk", "brazil", "brazilian", "edit", "mashup", "mix", "bass", "boosted", "8d",
            "jersey", "club", "house", "techno", "drill", "trap", "lofi", "super", "ultra", "rework", "remake", "vip",
        ]

        static let joining: Set<String> = ["feat", "ft", "featuring", "x", "vs", "and", "with", "by", "the"]
    }

    /// Protected candidates (`Track.isProtected`) rank this much lower: they play only through a stand-in.
    static let protectedPenalty = 15
}
