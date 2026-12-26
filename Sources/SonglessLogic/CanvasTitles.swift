import Foundation

/// Which part of a title is the song's name and which its artist, and how a video's title compares to it.
/// (Windows: `CanvasTitles.cs` and `CanvasMatching.Pair`, same rules.)
extension CanvasMatching {
    /// A title taken apart at its dashes and bars.
    struct Reading {
        /// The song's name, without credits.
        var name: String
        /// What follows it and is neither an artist nor a note about the recording: its other name, or, when nobody in the
        /// title is known, the song's name after its performer's.
        var rest = ""
        /// The parts that name an artist.
        var people: [String] = []
        /// Everything but the people: what the title says about the song.
        var own: String

        /// "夜の港 - Yoru no Minato": one name in two scripts.
        var isTranslated: Bool { !rest.isEmpty && isCJK(withoutBrackets(name)) && !isCJK(rest) }

        /// "One - Two" and neither is known to be the artist: either may be the song's name.
        var isOpen: Bool { !rest.isEmpty && people.isEmpty && !isTranslated }
    }

    private static let brackets: [(open: Character, close: Character)] = [
        ("(", ")"), ("（", "）"), ("[", "]"), ("{", "}"), ("【", "】"), ("「", "」"), ("『", "』"),
    ]
    private static let roundAndSquare: [(open: Character, close: Character)] = [("(", ")"), ("[", "]")]

    private static func withoutBrackets(_ text: String, _ kinds: [(open: Character, close: Character)] = brackets) -> String {
        var text = text
        for (open, close) in kinds {
            while let a = text.firstIndex(of: open), let b = text[a...].firstIndex(of: close) { text.replaceSubrange(a...b, with: " ") }
        }
        return text
    }

    /// Which characters stand inside brackets: a dash or a bar there parts nothing.
    private static func bracketed(_ title: [Character]) -> [Bool] {
        var inside = [Bool](repeating: false, count: title.count)
        for (open, close) in brackets {
            var from = 0
            while let a = title[from...].firstIndex(of: open), let b = title[a...].firstIndex(of: close) {
                for i in a...b { inside[i] = true }
                from = b
            }
        }
        return inside
    }

    private static func split(_ title: String, at mark: ([Character], Int) -> Bool) -> [String] {
        let all = Array(title), inside = bracketed(all)
        var parts: [String] = [], from = 0
        for i in all.indices where !inside[i] && mark(all, i) {
            parts.append(String(all[from..<i]))
            from = i + 1
        }
        parts.append(String(all[from...]))
        let said = parts.map { $0.trimmingCharacters(in: .whitespaces) }.filter { !words($0).isEmpty }
        return said.isEmpty ? [title] : said
    }

    private static let slashedVideo = Pattern(#"(?<![\p{L}\p{N}])([MPＭＰ])[/／.]([VＶ])(?!\.?[\p{L}\p{N}])"#)
    private static let slashedWith = Pattern(#"(?<![\p{L}\p{N}])w/(?!o(?:ut)?\b)\s*"#)

    private static let pronouns: Set<String> = ["me", "you", "u", "ya", "us", "him", "her", "them", "it", "my", "your"]

    /// "M/V" is one word and "w/ Mira" a credit, "w/ Me" none: their slashes part nothing. In a song's own title only one of
    /// `guests` is a credit, or what stands in brackets: "Dancing w/ Strangers" is its name.
    static func spelled(_ title: String, guests: (() -> [String])? = nil) -> String {
        guard title.contains(where: { "/／.".contains($0) }) else { return title }
        var out = slashedVideo.replace(in: title, with: "$1$2")
        for range in slashedWith.ranges(in: out).reversed() {
            let behind = words(fold(String(out[range.upperBound...])))
            let isInBrackets = range.lowerBound > out.startIndex && "([".contains(out[out.index(before: range.lowerBound)])
            let isCredit = if let guests, !isInBrackets {
                guests().contains { let name = words(fold($0)); return !name.isEmpty && behind.starts(with: name) }
            } else {
                !pronouns.contains(behind.first ?? "")
            }
            out.replaceSubrange(range, with: isCredit ? "feat. " : "with ")
        }
        return out
    }

    private static func isBar(_ c: Character) -> Bool { "|｜/／".contains(c) }

    private static func isDash(_ c: Character) -> Bool { "-–—―".contains(c) }

    private static func isSpace(_ title: [Character], _ i: Int) -> Bool { title.indices.contains(i) && title[i].isWhitespace }

    private static func oneName(_ folded: String) -> String {
        let all = words(folded)
        return glued(all.count > 1 && all[0] == "the" ? Array(all.dropFirst()) : all)
    }

    private static func plainName(_ name: String, without kinds: [(open: Character, close: Character)] = brackets) -> String {
        withoutBrackets(fold(withoutCredits(name)), kinds).replacingOccurrences(of: "×", with: " x ")
    }

    /// Everybody a text names, glued: "Nova Hale x Mira - Topic" is "novahale" and "mira".
    private static func everybody(_ name: String) -> [String] {
        SongMatching.Upload.split(plainName(name)).map(oneName).filter { !$0.isEmpty }
    }

    /// `everybody`, and all of it as one name ("Salt & Smoke").
    private static func called(_ name: String) -> Set<String> {
        Set(everybody(name) + [oneName(plainName(name))].filter { !$0.isEmpty })
    }

    private static let videoMarks: Set<String> = ["official", "video", "mv", "pv", "videoclip", "clip", "公式", fold("ミュージックビデオ")]

    /// "Official Video", "MV": says nothing about the song.
    private static func isNothing(_ part: String) -> Bool { words(withoutBrackets(fold(part))).allSatisfy(junk.contains) }

    /// What stands before and behind the bar right before the first artist, or nil when nothing else stands before that one.
    private static func atBar(_ part: String, before isArtist: (String) -> Bool) -> (String, String)? {
        let all = Array(part), inside = bracketed(all)
        let bars = [-1] + all.indices.filter { !inside[$0] && isBar(all[$0]) } + [all.count]
        guard let k = bars.indices.dropLast().first(where: { isArtist(String(all[(bars[$0] + 1)..<bars[$0 + 1]])) }), k > 0 else { return nil }
        return (String(all[..<bars[k]]).trimmingCharacters(in: .whitespaces), String(all[(bars[k] + 1)...]).trimmingCharacters(in: .whitespaces))
    }

    private static func spelledTitle(of song: Track) -> String { spelled(song.title, guests: { song.artists.map(\.name) }) }

    private static func read(_ song: Track) -> Reading { read(spelledTitle(of: song), artists: song.artists.map(\.name)) }

    /// `title` is as `spelled` gives it. `atEnds`: whether an artist also counts at an end of a title that nothing parts
    /// ("Nova Hale 'Midnight Train'"): for comparing only, the search keeps such a title whole.
    private static func read(_ title: String, artists: [String], atEnds: Bool = false) -> Reading {
        let plain = artists.map { plainName($0) }
        let pieces = Set(plain.flatMap(SongMatching.Upload.split).map(oneName).filter { !$0.isEmpty })
        // One word of a name isn't the artist: "Wind - Reprise" by Earth, Wind & Water is the song "Wind". (An "x" joins people.)
        let known = Set(plain.flatMap { name in
            SongMatching.Upload.split(name).filter { words($0).count > 1 } + name.components(separatedBy: " x ") + [name]
        }.map(oneName).filter { !$0.isEmpty })
        // Before the song one of them is enough ("Nova Hale x Mira - Song"); behind it "Salt & Smoke: The Film" is no artist.
        func who(_ part: String) -> (one: Bool, only: Bool) {
            let name = plainName(part)
            let all = SongMatching.Upload.split(name).map(oneName).filter { !$0.isEmpty }
            let isWhole = known.contains(oneName(name)), isPieces = all.allSatisfy(pieces.contains)
            let isOne = isWhole || all.contains(where: known.contains) || (all.count > 1 && isPieces)
            return (isOne, isOne && (isWhole || isPieces))
        }
        func isArtist(_ part: String) -> Bool { who(part).one }
        func isOnlyArtists(_ part: String) -> Bool { who(part).only }
        var parts = split(title) { isDash($0[$1]) && isSpace($0, $1 - 1) && isSpace($0, $1 + 1) }
        if parts.count == 1 {
            // A bar or a slash belongs to many names ("AC/DC", "24/7"): it counts beside an artist or an "Official Video".
            // One inside a word ("Love/Hate") only beside nothing but an artist.
            func isMark(_ part: String) -> Bool { isNothing(part) && words(fold(part)).contains(where: videoMarks.contains) }
            let bars = title.contains(where: isBar) ? split(title) { isBar($0[$1]) } : parts
            let apart = bars.count == 1 ? bars : split(title) { isBar($0[$1]) && ($0[$1] != "/" || isSpace($0, $1 - 1) || isSpace($0, $1 + 1)) }
            if bars.contains(where: isOnlyArtists) {
                parts = bars
            } else if apart.contains(where: { isArtist($0) || isMark($0) }) {
                parts = apart
            } else if bars.contains(where: isMark) {
                parts = bars
            }
        } else if let (song, artist) = atBar(parts[0], before: isArtist) {
            // "Song / Artist - From the Album": the song stands before the bar. ("Artist / Guest - Song" stays the
            // artists', and "MV" is no song.)
            parts.replaceSubrange(0..<1, with: isNothing(song) ? [artist] : [song, artist])
        }
        if parts.count == 1 {
            // "ARTIST- SONG", "ARTIST: SONG": only when what stands before is the artist.
            let all = Array(title), inside = bracketed(all)
            for i in all.indices.dropFirst().dropLast() where !inside[i] {
                guard ":：".contains(all[i]) || (isDash(all[i]) && (isSpace(all, i - 1) || isSpace(all, i + 1))) else { continue }
                let before = String(all[..<i]).trimmingCharacters(in: .whitespaces), after = String(all[(i + 1)...]).trimmingCharacters(in: .whitespaces)
                guard isArtist(before), !words(after).isEmpty else { continue }
                parts = [before, after]
                break
            }
        }
        // (What an artist's part has in brackets is about the song: "Nova Hale (Live) - Song".)
        func inBrackets(_ part: String) -> String {
            let all = Array(part)
            return String(zip(all, bracketed(all)).filter(\.1).map(\.0))
        }
        // The longest end that is only artists, when what is left still names something: "Nova Hale (Live)" stays whole, and so
        // do "Nova Hale (Interlude)", "Nova Hale 2011 Remaster" and "Nova Hale feat. Mira", songs called like their artist.
        func withoutEnds(_ text: String) -> Reading? {
            guard atEnds else { return nil }
            let glued = words(fold(text)).joined()
            guard known.contains(where: { glued.contains($0) }) else { return nil }
            let all = Array(text), inside = bracketed(all)
            // (Where a guest's name ends behind "feat." nobody can tell.)
            let credit = creditMark.ranges(in: text).first.map { text.distance(from: text.startIndex, to: $0.lowerBound) } ?? all.count
            func isOfWord(_ c: Character) -> Bool { c.isLetter || c.isNumber }
            func isName(_ song: String) -> Bool {
                let said = coreWords(withoutBrackets(fold(creditInTitle.replace(in: " " + song, with: " ")), roundAndSquare))
                return !said.isEmpty && !isOnlyArtists(said.joined(separator: " ")) && !words(fold(song)).contains { ["remaster", "remastered"].contains($0) }
            }
            func cut(_ artist: String, _ song: String) -> Reading? {
                guard !words(fold(artist)).isEmpty, isOnlyArtists(artist), isName(song) else { return nil }
                return Reading(name: withoutCredits(song).trimmingCharacters(in: .whitespaces), people: [artist], own: song + inBrackets(artist))
            }
            let cuts = all.indices.dropFirst().filter { $0 <= credit && !(inside[$0] && inside[$0 - 1]) && isOfWord(all[$0]) != isOfWord(all[$0 - 1]) }
            for i in cuts.reversed() { if let found = cut(String(all[..<i]), String(all[i...])) { return found } }
            for i in cuts { if let found = cut(String(all[i...]), String(all[..<i])) { return found } }
            return nil
        }
        if parts.count == 1 { return withoutEnds(title) ?? Reading(name: withoutCredits(title).trimmingCharacters(in: .whitespaces), own: title) }

        // (By their places, not their words: "Nova Hale - Nova Hale" is the song called like its artist.)
        var names = parts.indices.filter { !isNothing(parts[$0]) && ($0 == 0 || !SongMatching.isNote(parts[$0])) }
        if names.isEmpty { names = [0] }
        var people: [Int] = []
        for i in names where names.count > 1 && (i == 0 ? isArtist(parts[i]) : isOnlyArtists(parts[i])) {
            people.append(i)
            names.removeAll { $0 == i }
        }
        // "Nova Hale「Midnight Train」 | Official Video"
        if people.isEmpty, names.count == 1, var cut = withoutEnds(parts[names[0]]) {
            cut.own = parts.indices.map { $0 == names[0] ? cut.own : parts[$0] }.joined(separator: " ")
            return cut
        }
        let own = parts.indices.map { people.contains($0) ? inBrackets(parts[$0]) : parts[$0] }.filter { !$0.isEmpty }
        let bare = names.map { withoutCredits(parts[$0]).trimmingCharacters(in: .whitespaces) }
        return Reading(name: bare[0], rest: bare.dropFirst().joined(separator: " "), people: people.map { parts[$0] }, own: own.joined(separator: " "))
    }

    /// The words of a name: without brackets, unless there is nothing else ("(Intro)"), without junk, and without what only
    /// says which recording it is. "Turn It Off" keeps its "off".
    static func nameWords(_ name: String) -> [String] {
        let folded = fold(name)
        var all = words(withoutBrackets(folded))
        if all.allSatisfy(junk.contains) {
            // "「Midnight Train」MV": corner brackets hold the name.
            let quoted = words(withoutBrackets(folded, roundAndSquare))
            if !quoted.allSatisfy(junk.contains) { all = quoted }
        }
        if all.isEmpty { all = words(folded) }
        let isVersion = !versions(name).isEmpty
        let kept = all.compactMap { word -> String? in
            if junk.contains(word) || (isVersion && versionWords.contains(word)) { return nil }
            guard isVersion, isCJK(word) else { return word }
            let said = versionParts.reduce(word) { $0.replacingOccurrences(of: $1, with: "") }
            return said.isEmpty ? nil : said
        }
        return kept.isEmpty ? all : kept
    }

    // MARK: Censored words

    private static let anyWord = Pattern(#"[\p{L}\p{N}*]+"#), censoredWord = Pattern(#"[\p{L}\p{N}]+\*[\p{L}\p{N}*]*"#)

    /// `title` with its "F*ck" as `other` writes the word.
    private static func uncensored(_ title: String, as other: String) -> String {
        guard title.contains("*") else { return title }
        let all = anyWord.ranges(in: other).map { String(other[$0]) }
        var out = title
        for range in censoredWord.ranges(in: title).reversed() {
            if let word = all.first(where: { isSameCensored(fold(String(title[range])), fold($0)) }) { out.replaceSubrange(range, with: word) }
        }
        return out
    }

    private static func isSameCensored(_ a: String, _ b: String) -> Bool {
        a.count == b.count && b.contains { $0 != "*" } && zip(a, b).allSatisfy { $0 == $1 || $0 == "*" || $1 == "*" }
    }

    // MARK: Search words

    /// A word as it is searched for: "don't" and "f*ck" stay one.
    private static func searchWords(_ text: String) -> [String] { searchWord.ranges(in: text).map { String(text[$0]) } }
    private static let searchWord = Pattern(#"[\p{L}\p{M}\p{N}]+(?:['’*]+[\p{L}\p{M}\p{N}]+)*(?:\*{2,})?"#)

    /// Small words an upload's name keeps in the search ("By the Harbor"), though they say nothing when titles are compared.
    private static let smallWords: Set<String> = ["by", "the", "with", "and", "new", "song"]

    /// A search with these finds the uploads that make no Canvas.
    private static let stillWords: Set<String> = ["audio", "lyric", "lyrics", "visualizer", "visualiser"]

    private static func isSearched(_ folded: String) -> Bool {
        smallWords.contains(folded) || !(junk.contains(folded) || subtitleWords.contains(folded) || stillWords.contains(folded))
    }

    /// A name to search for, with what its brackets say about the song, not about the upload ("(Lyrics)").
    private static func searched(_ name: String) -> String {
        var out = name
        for range in bracketPart.ranges(in: name).reversed() {
            let part = String(name[range])
            if isNothing(String(part.dropFirst().dropLast())) || unusable(title: part, duration: nil) != nil { out.replaceSubrange(range, with: " ") }
        }
        return out
    }

    private static let bracketPart = Pattern(#"\([^()]*\)|\[[^\[\]]*\]"#)

    /// The artist to search with: the one the title names, else the first; without what only channels are called ("- Topic",
    /// "VEVO").
    private static func performer(_ song: Track, _ title: Reading) -> String {
        let named = title.people.reduce(into: Set<String>()) { $0.formUnion(called($1)) }
        guard let artist = song.artists.first(where: { !called($0.name).isDisjoint(with: named) }) ?? song.artists.first else { return "" }
        let name = artist.name.trimmingCharacters(in: .whitespaces)
        let bare = artist.name.replacingOccurrences(of: #"\s+[-–—]\s+Topic$|\s*VEVO$"#, with: "", options: [.regularExpression, .caseInsensitive])
            .trimmingCharacters(in: .whitespaces)
        if bare.isEmpty || bare == name { return name }
        // "NovaHaleVEVO": the title spells it better.
        return title.people.flatMap { SongMatching.Upload.split(withoutBrackets(withoutCredits($0))) }.first { !called($0).isDisjoint(with: called(bare)) } ?? bare
    }

    /// An upload whose marks set off nothing but "MV" or the version ("【MV】Night Sky"): its title may name only the song.
    private static func namesOnlyOneThing(_ title: String) -> Bool {
        let text = (uploadMarks + ["】", "」", "』"]).reduce(spelled(title)) { $0.replacingOccurrences(of: $1, with: "\n") }
        return text.components(separatedBy: "\n").count { !coreWords(withoutCredits($0)).isEmpty } < 2
    }

    private static func spaced(_ parts: [String]) -> String {
        parts.flatMap { $0.split(whereSeparator: \.isWhitespace) }.joined(separator: " ")
    }

    static func query(for song: Track, versions named: Bool) -> String {
        let title = read(song)
        let artist = performer(song, title)
        if isUpload(song) {
            var seen = Set<String>()
            let all = searchWords(withoutCredits(spelledTitle(of: song)).precomposedStringWithCompatibilityMapping)
                .filter { let f = fold($0); return isSearched(f) && (named || !versionWords.contains(f)) && seen.insert(f).inserted }
            let isNamed = words(fold(artist)).allSatisfy(seen.contains)
            return spaced(all + (namesOnlyOneThing(song.title) && !isNamed ? [artist] : []))
        }
        func bare(_ text: String) -> String {
            let bare = withoutBrackets(text, roundAndSquare)
            return words(bare).isEmpty ? spaced(searchWords(text)) : bare
        }
        // Whichever of the two is the song's name: both are searched for.
        let name = title.rest.isEmpty || title.isTranslated ? bare(title.name) : bare(title.name) + " " + bare(title.rest)
        let said = words(fold(name))
        let kinds = named ? versions(title.own).sorted().filter { !words($0).allSatisfy(said.contains) } : []
        return spaced([name] + kinds + [artist])
    }

    private static func isOfficial(_ song: Track) -> Bool { song.extra["musicVideoType"] == "MUSIC_VIDEO_TYPE_OMV" }

    /// The search after `query(for:)`, when that found nothing.
    static func secondQuery(for song: Track) -> String {
        if isOtherSpeed(song) { return query(for: song, versions: false) }
        let title = read(song)
        if !isUpload(song), title.isOpen {
            // An official video's "artist" is its channel, mostly a label here: its title says who it is. A song's artists are
            // the artists, so what follows the dash was no part of the name.
            return isOfficial(song) ? spaced([searched(title.name), searched(title.rest)])
                : spaced([searched(title.name), performer(song, title)])
        }
        let isNamed = !title.people.isEmpty || (isUpload(song) && namesOnlyOneThing(song.title))
        return spaced([isNamed ? "" : performer(song, title), song.title])
    }

    // MARK: A video's title against a song's

    /// Words of a video's title that say what kind of upload it is, beyond `junk`: no other song's name.
    private static let uploadWords: Set<String> = Set([
        "remaster", "remastered", "restored", "uhd", "8k", "2160p", "1440p", "60fps", "single", "album", "radio", "edit", "extended", "explicit", "clean",
        "censored", "uncensored", "visual", "vertical", "performance", "dance", "short", "film", "upgrade", "upgraded", "upscaled", "teaser", "premiere", "exclusive", "vevo", "deluxe", "bonus", "track",
        "oficial", "ufficiale", "officiel", "officielle", "clipe", "klip", "videoklip", "teledysk", "oficjalny", "oficjalne", "premiera", "offiziell",
        "offizielles", "musikvideo", "resmi", "премьера", "клип", "официальный", "뮤직비디오",
    ].map(fold))

    /// What a video's name says about the upload in more than a word: "Official Harbor Video", "*OFFICIAL ANTHEM*",
    /// "Dir. by Ida Brook", "from the album Boats".
    private static let uploadNote = Pattern(
        #"(?<![\p{L}\p{N}*])\*[^*]+\*(?![\p{L}\p{N}*])|\bofficial(?:\s+[\p{L}\p{N}]+){1,3}?\s+(?:video|clip|film|mv)\b|\bout\s+now\b"#
            + #"|\b(?:dir\.|dir(?:ected)?\s+by\b|shot\s+by\b|from\s+the\s+(?:album|ep|movie|film)\b).*$"#)

    private static func isNumber(_ word: String) -> Bool { word.allSatisfy(\.isNumber) }

    /// Whether a video's title is of a song, and what that is worth.
    struct Fit {
        /// Why it isn't, or nil.
        var why: String?
        var value = 0
        /// Only the artist is missing.
        var isOthers = false
        /// Whose channel the real video would be on, as words.
        var artists: [[String]] = []
    }

    /// A video's title and channel held against a song's title and artists.
    struct Pair {
        /// The song's title and the video's, each other's censored words read.
        let song: Reading, video: Reading
        /// Words of the video's title the song doesn't account for: another song, or a lot of extras.
        let strays: [String]
        /// Those that stand in the video's name for the song: "Stay With Me" for "Stay".
        let extras: [String]
        /// Which kinds of recording the song's title and the video's name.
        let wanted: Set<String>, have: Set<String>
        /// For a song called "One - Two": the video has "One" and, instead of "Two", something else.
        private let isOther: Bool
        private let track: Track, videoTrack: Track
        private let songTitle: String
        /// The video's title words that count, all of them, and its channel's.
        private let title: [String], all: [String], channel: [String]
        private let artists: [[String]]

        init(_ videoTrack: Track, _ track: Track) {
            self.track = track
            self.videoTrack = videoTrack
            let names = track.artists.map(\.name), channels = videoTrack.artists.map(\.name)
            // (A guest the video names too: "Paper Love w/ Mira" and "Nova Hale, Mira - Paper Love".)
            songTitle = spelled(uncensored(track.title, as: videoTrack.title), guests: {
                let named = [" - ", "(", ")", "[", "]"].reduce(videoTrack.title) { $0.replacingOccurrences(of: $1, with: " & ") }
                return names + channels + SongMatching.Upload.split(named.replacingOccurrences(of: "feat.", with: "&", options: .caseInsensitive))
            })
            let videoTitle = spelled(uncensored(videoTrack.title, as: songTitle))
            var song = read(songTitle, artists: names, atEnds: !isUpload(track))
            let video = read(videoTitle, artists: names + song.people + channels)
            // Somebody else's upload: the video says who in the song's title is the artist ("Nova Hale // Midnight Train").
            if song.people.isEmpty, isUpload(track) { song = read(songTitle, artists: names + channels + video.people, atEnds: true) }
            let channel = words(fold(channels.joined(separator: " ")))
            let artists = names.map { words(fold($0)) }.filter { !$0.isEmpty }
            var accounted = Set(coreWords(songTitle))
            if !isUpload(track) { accounted.formUnion(nameWords(song.name) + artists.flatMap { $0 } + words(fold(song.rest))) }
            let strays = coreWords(withoutCredits(videoTitle)).filter { word in
                !accounted.contains { matches($0, word) || matches(word, $0) } && !channel.contains(word)
            }
            title = coreWords(videoTitle)
            all = words(fold(videoTitle))
            (self.song, self.video, self.channel, self.artists, self.strays) = (song, video, channel, artists, strays)
            let name = nameWords(song.name)
            let said = [video.name, video.rest].flatMap { withoutBrackets(fold($0)).split { "|/".contains($0) }.map(String.init) }
            // (Held against all words: "Turn It Off" has its "off".)
            func hasName(_ part: String) -> Bool {
                let all = words(part)
                return name.allSatisfy { found($0, in: all) }
            }
            let own = coreWords(said.map { uploadNote.replace(in: $0, with: " ") }.first(where: hasName) ?? said.first(where: hasName) ?? said.joined(separator: " "))
            extras = own.contains(where: isCJK) || said.contains { Self.isAfterGuests($0, name, by: names) } ? [] : strays.filter { own.contains($0) && !uploadWords.contains($0) && !isNumber($0) }
            isOther = song.isOpen && Self.isOther(videoTitle, video, of: song, strays, by: names, isOfficial: isOfficial(track))
            (wanted, have) = Self.kinds(song, songTitle, video, videoTitle, by: names, on: channels)
        }

        /// The kinds of recording both titles name, apart from the names in them: an artist called "Live", also where nothing
        /// parts them from the song ("Live 'Harbor Song'"), and a song called "Live Forever".
        private static func kinds(_ song: Reading, _ songTitle: String, _ video: Reading, _ videoTitle: String, by names: [String], on channels: [String]) -> (Set<String>, Set<String>) {
            let allWanted = versions(song.own), allHave = versions(video.own)
            if allWanted.isEmpty, allHave.isEmpty { return (allWanted, allHave) }
            let whole = read(songTitle, artists: names + song.people)
            let parted = read(videoTitle, artists: names + song.people, atEnds: true).own
            for title in [whole, song] {
                let name = words(withoutBrackets(fold(title.name), roundAndSquare)), isTheirs = isArtists(title.name, names + channels)
                guard !name.isEmpty, let own = without(name, title.own), let said = without(name, parted) ?? without(name, video.own) ?? (isTheirs ? parted : nil)
                else { continue }
                let wanted = versions(own), have = versions(said)
                // ("Harbor Song Live" may be the live recording, and its video says so twice.)
                let isKind = isTheirs ? SongMatching.isNote(title.name) : versions(name.joined(separator: " ")) != versions(name.dropLast().joined(separator: " "))
                if !isKind || wanted == have { return (wanted, have) }
            }
            let isInParted = nameWords(song.name).allSatisfy { found($0, in: words(fold(parted))) }
            return (allWanted, allWanted != allHave && isInParted ? versions(parted) : allHave)
        }

        /// A song called like its artist. (Not "Nova Hale「Midnight Train」".)
        private static func isArtists(_ name: String, _ artists: [String]) -> Bool {
            let one = oneName(plainName(name, without: roundAndSquare))
            return artists.contains { called($0).contains(one) }
        }

        /// A text's words without the name, or nil when it hasn't got it.
        private static func without(_ name: [String], _ text: String) -> String? {
            let all = words(fold(text))
            guard all.count >= name.count, let at = (0...(all.count - name.count)).first(where: { all[$0...].starts(with: name) }) else { return nil }
            return (all[..<at] + all[(at + name.count)...]).joined(separator: " ")
        }

        private static func isOther(_ videoTitle: String, _ video: Reading, of song: Reading, _ strays: [String], by names: [String], isOfficial: Bool) -> Bool {
            let all = words(fold(videoTitle)), name = nameWords(song.name)
            if nameWords(song.rest).allSatisfy({ found($0, in: all) }) { return false }
            let said = [video.name, video.rest].flatMap { withoutBrackets(uploadNote.replace(in: fold($0), with: " "), roundAndSquare).split { "|/".contains($0) }.map(String.init) }
            if said.contains(where: { isAfterGuests($0, name, by: names) }) { return false }
            var parts = said.map { part in
                let own = words(part)
                return (words: own, hasName: name.allSatisfy { found($0, in: own) })
            }
            // Beside its artist and the name, a part of its own is a note: "Nova Hale - Midnight Train - Harbor Sessions". But
            // "Nova Hale - Paper Boats" isn't "Nova Hale - Midnight Train", also with the label behind it.
            if let last = video.people.last, !isOfficial || !videoTitle.trimmingCharacters(in: .whitespaces).hasSuffix(last), parts.contains(where: \.hasName) {
                parts.removeAll { !$0.hasName }
            }
            return parts.contains { part in
                strays.contains { part.words.contains($0) && !(part.hasName && (uploadWords.contains($0) || isNumber($0))) }
            }
        }

        /// "Performer - Song": what an official video is called whose "artist" is a label. The video names nobody else.
        private var isPerformers: Bool { isOfficial(track) && video.people.allSatisfy { !called($0).isDisjoint(with: called(song.name)) } }

        /// "Nova Hale x Mira Stone Paper Love": no dash, but the artist first, the song last, and only guests between. (Not for
        /// a name of one word: "Nova Hale & Mira Paper Love" isn't "Love".)
        private static func isAfterGuests(_ folded: String, _ name: [String], by artists: [String]) -> Bool {
            let pieces = SongMatching.Upload.split(uploadNote.replace(in: folded, with: " "))
            guard name.count > 1, pieces.count > 1, artists.contains(where: { called($0).contains(oneName(pieces[0])) }) else { return false }
            return nameWords(pieces[pieces.count - 1]).filter { !uploadWords.contains($0) && !isNumber($0) }.suffix(name.count) == name[...]
        }

        /// The artist is named in the video's title or is its channel ("NovaHaleOfficial").
        private func names(_ artist: [String]) -> Bool {
            let artist = artist.count > 1 && artist[0] == "the" ? Array(artist.dropFirst()) : artist
            guard !artist.isEmpty else { return false }
            let pool = all + channel
            if artist.allSatisfy({ found($0, in: pool) }) { return true }
            let name = glued(artist)
            return name.count >= 3 && (glued(channel).hasPrefix(name) || (name.count >= 5 && all.joined().contains(name)))
        }

        private var namesAnArtist: Bool { artists.isEmpty || artists.contains(where: names) || song.people.contains { names(words(fold($0))) } }

        /// The artist's own channel (the producer's, the label's) uploads the real video.
        func isChannel(of artists: [[String]]) -> Bool {
            let own = glued(channel)
            return artists.contains { glued($0).count >= 3 && own.hasPrefix(glued($0)) }
        }

        func fit() -> Fit { isUpload(track) ? fitUpload() : fitSong() }

        private func fitUpload() -> Fit {
            var seen = Set<String>()
            let want = coreWords(withoutCredits(songTitle)).filter { seen.insert($0).inserted }
            guard !want.isEmpty else { return Fit(why: "no words to match") }
            let counted = title + channel
            let misses = want.count { !found($0, in: counted) }
            // A Japanese name and its romaji often stand side by side; a video may have only one of them.
            if misses > (want.count >= 3 ? 1 : 0) { return Fit(why: "title differs (\(want.count - misses) of \(want.count) words)") }
            // The word it lacks isn't the song's whole name.
            let differs: Bool
            if song.isTranslated {
                differs = false
            } else if song.isOpen {
                let isPair = isCJK(withoutBrackets(song.name)) != isCJK(withoutBrackets(song.rest))
                differs = !isPair && !(keeps(song.name, all + channel, mayBePeople: true) && keeps(song.rest, all + channel, mayBePeople: true))
            } else {
                differs = !keeps(song.name, words(fold(video.own)), mayBePeople: false) && !hasBoth && !isInTitle
            }
            if differs { return Fit(why: "title differs (another song's name)") }
            // Nobody but the uploader says whose song it is: another singer's "Night Sky" is another song.
            if namesOnlyOneThing(track.title), !namesAnArtist {
                let said = words(fold(songTitle)), together = said.joined()
                // (Or both titles name the same two: "Night Sky Ida Brook" and "Ida Brook - Night Sky".)
                let isSame = video.isOpen && nameWords(video.name + " " + video.rest).allSatisfy { found($0, in: said) }
                let isNamed = isSame || (videoTrack.artists.map(\.name) + video.people).contains { person in
                    let name = words(fold(person))
                    return (!name.isEmpty && name.allSatisfy(said.contains)) || called(person).contains { $0.count >= 5 && together.contains($0) }
                }
                if !isNamed { return Fit(why: "artist missing", isOthers: true) }
            }
            return Fit(value: 60 - 10 * misses)
        }

        /// "Mira / Nova Hale - Paper Love" may name a guest first: a video that has both is of this song.
        private var hasBoth: Bool {
            let rest = nameWords(song.rest), said = words(fold(video.own))
            return !rest.isEmpty && rest.allSatisfy { found($0, in: said) } && nameWords(song.name).allSatisfy { found($0, in: all + channel) }
        }

        /// "Nova Hale (Midnight Train)", "Nova Hale ft. Mira Paper Love": when a title's name is only the artist, the video's
        /// name may be what else it says.
        private var isInTitle: Bool {
            let said = words(fold(songTitle))
            return song.people.isEmpty && Self.isArtists(song.name, (track.artists + videoTrack.artists).map(\.name))
                && nameWords(video.name + " " + video.rest).allSatisfy { found($0, in: said) }
        }

        private func keeps(_ text: String, _ pool: [String], mayBePeople: Bool) -> Bool {
            let name = nameWords(text)
            let misses = name.count { !found($0, in: pool) }
            if misses == 0 || (mayBePeople && SongMatching.Upload.split(fold(text)).contains { names(words($0)) }) { return true }
            if name.contains(where: isCJK) != name.allSatisfy(isCJK) { return misses < name.count }
            // "Lost in the Light" isn't "Lost in the Night": one word less, and another one more.
            let said = words(fold(songTitle))
            return name.count >= 3 && misses == 1
                && nameWords(video.name).allSatisfy { found($0, in: said) || channel.contains($0) || uploadWords.contains($0) || isNumber($0) }
        }

        private func fitSong() -> Fit {
            var readings = [nameWords(song.name)]
            // "夜 - Yoru": a video may give the romaji name only.
            if song.isTranslated { readings.append(nameWords(song.rest)) }
            // In an open title either part may be a person, also the video's.
            let said = song.isOpen ? all : words(fold(video.own))
            let isNamed = readings.contains { name in !name.isEmpty && name.allSatisfy { found($0, in: said) } } || (!song.isOpen && (hasBoth || isInTitle))
            if !song.isOpen {
                if !isNamed { return Fit(why: "title differs") }
                return namesAnArtist ? Fit(value: 60, artists: artists) : Fit(why: "artist missing", isOthers: true)
            }
            let hasRest = nameWords(song.rest).allSatisfy { found($0, in: said) }
            // "Song - Theme" by its artist: with both, or the song's name alone. More than that is the performer's other song.
            if isNamed, namesAnArtist, !isOther { return Fit(value: 60, artists: artists) }
            // "Performer - Song" on somebody else's channel.
            let performer = words(fold(song.name))
            if isPerformers, hasRest, names(performer) { return Fit(value: 50, artists: artists + [performer]) }
            return isNamed && hasRest ? Fit(why: "artist missing", isOthers: true) : Fit(why: "title differs")
        }

        /// For `officialFallback`: how many words of the song's name the video has, when it has more than half of them, no
        /// other name's, and is by the main artist (or the performer an open title names).
        func half() -> (hits: Int, of: Int)? {
            guard extras.isEmpty, !isOther else { return nil }
            var readings = [(name: song.name, by: words(fold(performer(track, song))))]
            if song.isOpen, isPerformers { readings.append((name: song.rest, by: words(fold(song.name)))) }
            let said = song.isOpen ? all : words(fold(video.own))
            for (name, by) in readings {
                var own = nameWords(name)
                if own.contains(where: { !uploadWords.contains($0) }) { own.removeAll(where: uploadWords.contains) }
                let hits = own.count { found($0, in: said) }
                if hits * 2 > own.count, names(by) { return (hits, own.count) }
            }
            return nil
        }
    }
}
