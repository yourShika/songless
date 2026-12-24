import Foundation

/// Tells whether a song on one service is the same recording as a song on another, from title, artists and length
/// alone (the services share no ids). Used by the YouTube Music stand-in (`SongMatcher`) and Convert Playlist.
public enum SongMatching {
    /// Lowercased, accents folded, without bracketed extras ("(Official Video)", "[Remastered]", "(feat. …)") and
    /// punctuation.
    public static func normalize(_ text: String) -> String {
        // Accents folded: "Krzyż" and "Krzyz" are the same song.
        var s = text.folding(options: [.caseInsensitive, .diacriticInsensitive], locale: nil).lowercased()
        for (letter, plain) in Upload.plainLetters where s.contains(letter) { s = s.replacingOccurrences(of: letter, with: plain) }
        return withoutExtras(s)
    }

    /// The same as names saved until now have it, with ł, ø, ß and ı as they are: a key that is on disk and on the hub stays
    /// what it was.
    static func savedName(_ text: String) -> String {
        withoutExtras(text.folding(options: [.caseInsensitive, .diacriticInsensitive], locale: nil).lowercased())
    }

    private static func withoutExtras(_ text: String) -> String {
        var s = text
        for (open, close) in [("(", ")"), ("[", "]")] {
            while let a = s.firstIndex(of: Character(open)), let b = s[a...].firstIndex(of: Character(close)) {
                s.removeSubrange(a...b)
            }
        }
        for marker in [" - official", " feat. ", " feat ", " ft. ", " ft ", " - remaster", " - live"] {
            if let r = s.range(of: marker) { s = String(s[..<r.lowerBound]) }
        }
        return words(s).joined(separator: " ")
    }

    /// Letters and digits only, split into words.
    static func words(_ text: String) -> [String] {
        let kept = text.unicodeScalars.map { CharacterSet.alphanumerics.contains($0) ? Character($0) : " " }
        return String(kept).split(separator: " ").map(String.init)
    }

    // MARK: Versions

    /// A kind of recording that is a different song for the listener: a live take is not the studio one.
    public enum Version: String, CaseIterable, Sendable, Hashable, Codable {
        case live, remix, acoustic, spedUp, slowed, instrumental, demo, cover, extended, radioEdit, eightD, bassBoosted, mashup, loop

        /// Word sequences (normalized) that mark it; a word that ends with "*" stands for every word that begins so.
        var marks: [[String]] { Self.foldedMarks[self] ?? [] }

        /// The marks as written: more words in one text are a sequence.
        private var written: [String] {
            switch self {
            case .live: ["live", "en vivo", "ao vivo", "en directo", "na zywo", "canlı", "концерт*", "вживую", "ライブ", "라이브"]
            case .remix: ["remix", "rmx", "bootleg", "vip mix", "club mix", "flip", "ремикс*", "リミックス", "리믹스"]
            case .acoustic: ["acoustic", "unplugged", "akustik", "akustisch", "akustyczn*", "акустик*", "акустическ*"]
            case .spedUp: ["sped up", "speed up", "spedup", "speedup", "sped", "speed version", "s p e d u p", "nightcore", "ускорен*", "przyspieszon*", "beschleunigt", "hızlandır*"]
            case .slowed: ["slowed", "s l o w e d", "reverb", "daycore", "замедл*", "медленная версия", "zwolnion*", "spowolnion*", "verlangsamt", "yavaşlat*"]
            case .instrumental: ["instrumental", "karaoke", "off vocal", "no vocals", "backing track", "drumless", "инструментал*", "караоке", "минус", "минусовка", "カラオケ", "노래방"]
            case .demo: ["demo", "демо"]
            case .cover: ["cover", "кавер*", "カバー", "커버"]
            case .extended: ["extended"]
            case .radioEdit: ["radio edit"]
            case .eightD: ["8d", "9d", "10d", "12d", "16d", "24d", "32d", "64d", "100d", "8 d audio", "8daudio", "3d audio", "3d sound", "360 audio", "8д", "16д"]
            case .bassBoosted: ["bass boosted", "bass boost", "bassboosted", "bassboost", "extra bass", "podbity bas", "басс буст*", "бас буст*", "бассбуст*"]
            case .mashup: ["mashup", "mash up", "мэшап*", "мешап*"]
            case .loop: ["loop", "looped", "1 hour", "one hour", "10 hours", "1 stunde", "1 godzina", "1 час"]
            }
        }

        /// Folded as the titles are: a "й" or a "ブ" becomes in both what it becomes on this system.
        private static let foldedMarks: [Version: [[String]]] = Dictionary(uniqueKeysWithValues: allCases.map { version in
            (version, version.written.map { mark in
                mark.split(separator: " ").map { word in
                    SongMatching.words(Upload.fold(String(word))).joined() + (word.hasSuffix("*") ? "*" : "")
                }
            })
        })

        /// `word` is one of the words that mark it.
        func isMarked(by word: String) -> Bool { marks.contains { $0.contains { SongMatching.fits(word, $0) } } }

        /// Marks that only count in a title's extras (brackets, after " - "): "Live Forever" is not a live take.
        var needsExtras: Bool {
            switch self {
            case .live, .demo, .cover, .extended, .radioEdit, .slowed, .loop: true
            case .remix, .acoustic, .spedUp, .instrumental, .eightD, .bassBoosted, .mashup: false
            }
        }

        /// The word shown on a hint ("Live", "Remix"), in English like the services print it.
        public var label: String {
            switch self {
            case .live: "Live"
            case .remix: "Remix"
            case .acoustic: "Acoustic"
            case .spedUp: "Sped Up"
            case .slowed: "Slowed"
            case .instrumental: "Instrumental"
            case .demo: "Demo"
            case .cover: "Cover"
            case .extended: "Extended"
            case .radioEdit: "Radio Edit"
            case .eightD: "8D"
            case .bassBoosted: "Bass Boosted"
            case .mashup: "Mashup"
            case .loop: "Loop"
            }
        }
    }

    /// A title split into the song's name and what kind of recording it is.
    public struct TitleParts: Hashable, Sendable {
        /// Normalized name without extras and version words.
        public var base: String
        public var versions: Set<Version>
        /// Whose remix, which part, whose version ("Avicii Remix", "Part 2", "Taylor's Version"), as words; empty when the
        /// title doesn't say. Two of one song that differ here are two recordings.
        public var which = ""
    }

    static let partWords: Set<String> = ["part", "parts", "pt", "pts", "teil", "vol", "volume", "chapter", "act"]

    /// What a remix, a part or a version is called by, not whose or which it is.
    private static let plainWords: Set<String> = [
        "remix", "rmx", "mix", "bootleg", "flip", "version", "edit", "official", "original", "audio", "video", "music", "lyric", "lyrics", "visualizer",
        "hd", "hq", "4k", "free", "download", "dl", "the", "by", "album", "single", "main", "full", "lp", "studio", "standard", "explicit", "clean",
        "radio", "remaster", "remastered", "stereo", "mono", "feat", "ft", "live", "acoustic", "unplugged", "extended", "instrumental", "karaoke", "demo",
        "cover", "sped", "speed", "up", "slowed", "reverb", "nightcore", "akustik", "akustisch",
        "8d", "16d", "bass", "boosted", "bassboosted", "mashup", "loop", "looped", "spedup", "daycore", "hour", "soundtrack", "inch",
    ]

    /// A word that alone marks a version ("ремикс"), so it names nobody.
    private static func isMark(_ word: String) -> Bool {
        Version.allCases.contains { $0.marks.contains { $0.count == 1 && fits(word, $0[0]) } }
    }

    /// The release it is on, not another recording ("Deluxe Version", "Bonus Track Version").
    private static let releaseWords: Set<String> = ["deluxe", "super", "expanded", "anniversary", "bonus", "track", "special", "edition", "reissue"]

    /// `alsoMixes`: whose edit or mix it is as well ("Somebody Edit"), and without its guests ("Somebody Remix feat. Guest").
    static func which(_ extras: [[String]], alsoMixes: Bool = false) -> String {
        var said: [String] = []
        for extra in extras {
            var words = extra
            if alsoMixes, let guest = words.firstIndex(where: { ["feat", "ft", "featuring"].contains($0) }) { words = Array(words[..<guest]) }
            if let part = words.firstIndex(where: partWords.contains), part + 1 < words.count {
                said.append(words[part + 1])
            } else if words.contains("version") || (alsoMixes && (words.contains("edit") || words.contains("mix"))) || Version.remix.marks.contains(where: { contains(words, $0) }) {
                // (A 7" or 12" version names the record; "Version 7" is the seventh.)
                let names = words.enumerated().filter { place, word in
                    !plainWords.contains(word) && !isMark(word) && !(word.count == 4 && word.utf8.allSatisfy { (48...57).contains($0) })
                        && !((word == "7" || word == "12") && place + 1 < words.count)
                }.map(\.element)
                // "25th Anniversary Version": which anniversary isn't which recording either.
                let isAnniversary = words.contains("anniversary")
                let own = names.filter { word in
                    !releaseWords.contains(word)
                        && !(isAnniversary && (word == "year" || word == "years" || word.utf8.first.map { (48...57).contains($0) } == true))
                }
                // But a "25th Anniversary Remix" isn't the remix, nor "Super Slowed" the slowed one: there they are its name.
                let isAnotherMix = own.isEmpty && (Version.remix.marks + Version.spedUp.marks + Version.slowed.marks).contains { contains(words, $0) }
                said += isAnotherMix ? names : own
            }
        }
        return said.joined(separator: " ")
    }

    public static func parts(_ title: String) -> TitleParts {
        let (mainWords, extraWords) = split(title)
        return parts(main: mainWords, extras: extraWords)
    }

    /// A title's name and its extras, as words: everything in brackets, and after " - " ("Song - Live at Wembley",
    /// "Song - Acoustic Version").
    static func split(_ title: String) -> (main: [String], extras: [[String]]) {
        var main = Upload.fold(title)
        var extras: [String] = []
        for (open, close) in [("(", ")"), ("[", "]"), ("{", "}")] {
            while let a = main.firstIndex(of: Character(open)), let b = main[a...].firstIndex(of: Character(close)) {
                extras.append(String(main[main.index(after: a)..<b]))
                main.removeSubrange(a...b)
            }
        }
        for dash in [" - ", " – ", " — "] {
            if let r = main.range(of: dash) {
                extras.append(String(main[r.upperBound...]))
                main = String(main[..<r.lowerBound])
            }
        }
        for marker in [" feat. ", " feat ", " ft. ", " ft ", " featuring "] {
            if let r = main.range(of: marker) { main = String(main[..<r.lowerBound]) }
        }
        return (words(main), extras.map(words))
    }

    private static func parts(main: [String], extras extraWords: [[String]]) -> TitleParts {
        var mainWords = main
        var versions = Set<Version>()
        for version in Version.allCases {
            for mark in version.marks {
                if extraWords.contains(where: { contains($0, mark) }) { versions.insert(version) }
                if !version.needsExtras, let at = find(mark, in: mainWords), at > 0 {
                    // "Song Remix", "Song sped up": a version word after the name.
                    versions.insert(version)
                    mainWords.removeSubrange(at..<(at + mark.count))
                }
            }
        }
        return TitleParts(base: mainWords.joined(separator: " "), versions: versions, which: which(extraWords))
    }

    static func contains(_ words: [String], _ mark: [String]) -> Bool { find(mark, in: words) != nil }

    static func find(_ mark: [String], in words: [String]) -> Int? {
        guard words.count >= mark.count, !mark.isEmpty else { return nil }
        return (0...(words.count - mark.count)).first { i in mark.indices.allSatisfy { fits(words[i + $0], mark[$0]) } }
    }

    private static func fits(_ word: String, _ mark: String) -> Bool {
        mark.hasSuffix("*") ? word.hasPrefix(mark.dropLast()) : word == mark
    }

    // MARK: "Artist - Title"

    /// The song's own name when its title starts with one of `artists`, as uploads are titled: "Daft Punk - Get Lucky"
    /// by "Daft Punk" or "DaftPunkVEVO" is "Get Lucky". Else the title as it is, also for a song named like its artist
    /// with a note behind it ("Iron Maiden - Live", "Bad Company - 2015 Remaster").
    public static func ownName(_ title: String, artists: [ArtistRef]) -> String {
        guard let cut = halves(title), !isNote(cut.after) else { return title }
        func names(_ text: String) -> [String] {
            (Upload.split(text) + [text]).map { Upload.glued(words(Upload.fold($0))) }.filter { !$0.isEmpty }
        }
        let named = Set(names(withoutBrackets(cut.before)))
        return artists.contains { names($0.name).contains(where: named.contains) } ? cut.after : title
    }

    /// What follows a title's " - " is a song's name, not only which recording it is ("Sped Up", "Live at Wembley").
    public static func namesASong(_ after: String) -> Bool { !isNote(after) }

    /// What stands before and after a title's first " - ", or nil.
    static func halves(_ title: String) -> (before: String, after: String)? {
        guard let r = [" - ", " – ", " — "].compactMap({ title.range(of: $0) }).min(by: { $0.lowerBound < $1.lowerBound }) else { return nil }
        return (String(title[..<r.lowerBound]), title[r.upperBound...].trimmingCharacters(in: .whitespaces))
    }

    static func withoutBrackets(_ title: String) -> String {
        var name = title
        for (open, close) in [("(", ")"), ("[", "]")] {
            while let a = name.firstIndex(of: Character(open)), let b = name[a...].firstIndex(of: Character(close)) {
                name.removeSubrange(a...b)
            }
        }
        return name
    }

    private static let noteWords: Set<String> = [
        "version", "mix", "edit", "single", "album", "original", "mono", "stereo", "studio", "bonus", "track",
        "session", "sessions", "take", "recording", "soundtrack", "inch",
    ]

    /// The part after a " - " tells which recording it is ("Live at Wembley", "2011 Remaster", "Single Version"), not
    /// what the song is called ("Live Forever", "1999").
    static func isNote(_ after: String) -> Bool {
        let all = words(Upload.fold(withoutBrackets(after)))
        if all.isEmpty || all.contains("remaster") || all.contains("remastered") { return true }
        if all.count > 1, all[0] == "live", ["at", "in", "from", "on"].contains(all[1]) { return true }
        // 'From "Some Film"'
        if all[0] == "from", after.contains(where: { "\"“”„«".contains($0) }) { return true }
        var left = all
        for mark in Version.allCases.flatMap(\.marks) {
            while let at = find(mark, in: left) { left.removeSubrange(at..<(at + mark.count)) }
        }
        left.removeAll(where: noteWords.contains)
        return left.count < all.count && left.allSatisfy { $0.allSatisfy(\.isNumber) }
    }

    // MARK: Scoring

    /// How well a candidate stands for a song, 0 to 100, and why.
    public struct Score: Hashable, Sendable {
        public var value: Int
        public var titleMatches: Bool
        public var artistMatches: Bool
        /// Candidate's length minus the song's, when both are known.
        public var lengthDifference: TimeInterval?
        /// Versions one of the two has and the other doesn't ("Live" on the candidate only).
        public var versionDifference: Set<Version>
        /// The candidate's own versions, for the hint.
        public var candidateVersions: Set<Version>
    }

    public static func score(_ candidate: Track, for song: Track) -> Score {
        compare(candidate, parts(candidate.title), with: song, parts(song.title))
    }

    /// `score` for Convert Playlist: a title that starts with the artist ("Daft Punk - Get Lucky") is read as the song's
    /// own name, on either side.
    public static func scoreByName(_ candidate: Track, for song: Track) -> Score {
        compare(candidate, nameParts(candidate, song), with: song, nameParts(song, candidate))
    }

    private static func nameParts(_ track: Track, _ other: Track) -> TitleParts {
        parts(ownName(track.title, artists: track.artists + other.artists))
    }

    private static func compare(_ candidate: Track, _ have: TitleParts, with song: Track, _ want: TitleParts) -> Score {
        var value = 0

        // Title: up to 45.
        var titleMatches = false
        if !want.base.isEmpty, !have.base.isEmpty {
            if want.base == have.base {
                value += 45
                titleMatches = true
            } else if (want.base.contains(have.base) || have.base.contains(want.base)),
                      Double(min(want.base.count, have.base.count)) / Double(max(want.base.count, have.base.count)) >= 0.5 {
                value += 32
                titleMatches = true
            } else {
                let a = Set(want.base.split(separator: " ")), b = Set(have.base.split(separator: " "))
                let jaccard = Double(a.intersection(b).count) / Double(max(1, a.union(b).count))
                if jaccard >= 0.5 { value += Int(30 * jaccard) }
            }
        }

        // Artists: up to 30. Uploads on YouTube and SoundCloud often name the artist in the title or the channel
        // ("ArtistVEVO", "Artist Official"), so the candidate's whole line counts.
        let artists = song.artists.map { normalize($0.name) }.filter { !$0.isEmpty }
        let line = " " + normalize(candidate.artists.map(\.name).joined(separator: " ") + " " + candidate.title) + " "
        let squashed = line.replacingOccurrences(of: " ", with: "")
        // Channel names glue words on: "KultVEVO", "TaylorSwiftOfficial".
        let channels = candidate.artists.map { normalize($0.name).replacingOccurrences(of: " ", with: "") }
        func appears(_ name: String) -> Bool {
            let glued = name.replacingOccurrences(of: " ", with: "")
            return line.contains(" \(name) ") || (glued.count >= 5 && squashed.contains(glued))
                || (glued.count >= 3 && channels.contains { $0.hasPrefix(glued) })
        }
        var artistMatches = false
        if let main = artists.first, appears(main) {
            value += 30
            artistMatches = true
        } else if artists.dropFirst().contains(where: appears) {
            value += 18
            artistMatches = true
        } else if artists.isEmpty {
            value += 10
        }

        // Length: up to 25, and a penalty for a clearly different cut.
        var difference: TimeInterval?
        if let a = candidate.duration, let b = song.duration, a > 0, b > 0 {
            let d = a - b
            difference = d
            switch abs(d) {
            case ...2: value += 25
            case ...5: value += 20
            case ...10: value += 12
            case ...20: value += 4
            case ...45: value -= 10
            default: value -= 25
            }
        } else {
            value += 10
        }

        // Another song by the same artist, or the same name by someone else (a cover), is at best a guess.
        if !titleMatches { value = min(value, 30) }
        if !artistMatches, !artists.isEmpty { value = min(value, 60) }

        // A different kind of recording is a different song.
        let versionDifference = want.versions.symmetricDifference(have.versions)
        value -= 35 * min(2, versionDifference.count)

        return Score(value: max(0, min(100, value)), titleMatches: titleMatches, artistMatches: artistMatches,
                     lengthDifference: difference, versionDifference: versionDifference, candidateVersions: have.versions)
    }

    /// Whether two titles name one song beyond doubt, more strictly than `rank`: the same numbers ("Étude 2" isn't "Étude 21"),
    /// the same remix or part, and one name isn't only how the other begins ("Home", "Homesick").
    static func isSameName(_ candidate: Track, _ song: Track) -> Bool {
        let have = nameParts(candidate, song), want = nameParts(song, candidate)
        guard have.which == want.which else { return false }
        if have.base == want.base { return true }
        // More words are all right when they say nothing ("Song Official Audio").
        let a = have.base.split(separator: " ").map(String.init), b = want.base.split(separator: " ").map(String.init)
        let (long, short) = a.count >= b.count ? (a, b) : (b, a)
        guard let at = find(short, in: long) else { return false }
        return (long[..<at] + long[(at + short.count)...]).allSatisfy(plainWords.contains)
    }

    // MARK: Verdict

    public enum Confidence: String, Sendable, Hashable, Codable {
        case confident, unsure, notFound
    }

    /// Scores at or above this are taken without asking, unless a different recording scores close behind.
    public static let confidentScore = 80
    /// Below this nothing is offered as a match.
    public static let candidateScore = 40

    /// Sorts candidates best first and says how sure the best one is. Protected copies (`Track.isProtected`) rank a
    /// little lower: they play only through a stand-in.
    public static func rank(_ candidates: [Track], for song: Track) -> (ranked: [(track: Track, score: Score)], confidence: Confidence) {
        var seen = Set<String>()
        func order(_ c: (track: Track, score: Score)) -> Int { c.score.value - (c.track.isProtected ? protectedPenalty : 0) }
        let ranked = candidates
            .filter { seen.insert($0.id).inserted && $0.isPlayable }
            .map { (track: $0, score: scoreByName($0, for: song)) }
            .sorted { order($0) > order($1) }
        guard let best = ranked.first, best.score.value >= candidateScore else { return (ranked, .notFound) }
        guard best.score.value >= confidentScore, best.score.titleMatches, best.score.artistMatches,
              best.score.versionDifference.isEmpty else { return (ranked, .unsure) }
        // A close runner-up only matters when it is another recording (other length, other version, other name):
        // the same song twice (single and album) is no doubt.
        if let runner = ranked.dropFirst().first, runner.score.value >= best.score.value - 8 {
            let sameCut = abs((runner.track.duration ?? 0) - (best.track.duration ?? 0)) <= 3
            let sameKind = runner.score.candidateVersions == best.score.candidateVersions
                && nameParts(runner.track, song).base == nameParts(best.track, song).base
            if !(sameCut && sameKind) { return (ranked, .unsure) }
        }
        return (ranked, .confident)
    }

    /// What to search for: the song's name with its version words, then the main artist.
    public static func query(for song: Track) -> String {
        // The original title minus brackets keeps the spelling the services index ("Don't", not "don t").
        let title = ownName(song.title, artists: song.artists)
        let versionWords = parts(title).versions.map(\.label.localizedLowercase).sorted()
        var name = withoutBrackets(title)
        if let r = name.range(of: " - ") { name = String(name[..<r.lowerBound]) }
        let parts = [name.trimmingCharacters(in: .whitespaces)] + versionWords + [song.artists.first?.name].compactMap { $0 }
        return parts.filter { !$0.isEmpty }.joined(separator: " ")
    }

    /// The search after `query` when that gave no sure match: the name alone with the main artist (no version words, no
    /// extras). When nothing was found and the title goes on after a " - ", its whole text: the part left out may be the
    /// song's name (a channel that re-uploads "Artist - Title").
    public static func secondQuery(for song: Track, nothingFound: Bool) -> String {
        let title = ownName(song.title, artists: song.artists)
        let artist = song.artists.first?.name ?? ""
        let terms: [String]
        if nothingFound, let cut = halves(title), !isNote(cut.after) {
            terms = [artist, withoutBrackets(title).trimmingCharacters(in: .whitespaces)]
        } else {
            terms = [parts(title).base, normalize(artist)]
        }
        return terms.filter { !$0.isEmpty }.joined(separator: " ")
    }
}
