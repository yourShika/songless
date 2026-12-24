import Foundation

/// Which recording may stand in for a song that can't play: always the same one, never a remix, an 8D edit or somebody
/// else's cover. What a song's title, channel and album say it is, what to search for, and which hit is the song.
/// C#: windows/src/OpenMusic.Core/Support/StandInRules.cs; both run Fixtures/stand-in-rules.json and
/// Fixtures/stand-in-matches.json.
public enum StandInRules {
    /// Searches for one song at most, the ones for videos too.
    public static let maxSearches = 3
    /// Two lengths further apart than this are two cuts; a video has an intro.
    static let songSlack: TimeInterval = 10
    static let videoSlack: TimeInterval = 15
    /// Closer than this is the same length for the ranking, and for a title that only holds the other one.
    static let sameLength: TimeInterval = 3
    /// The same, when only the title says that it is the same song.
    static let titleOnlyLength: TimeInterval = 2

    // MARK: What a song says it is

    /// What kind of recording the song is, from its title (a stand-in's own), its channel and its album.
    public static func versions(_ track: Track) -> Set<SongMatching.Version> {
        said(by: heard(track))
    }

    /// What the text under an upload says it is: only its first two lines that aren't empty, and none with a link or a
    /// hashtag (those name other videos).
    public static func saidBy(description: String?) -> Set<SongMatching.Version> {
        guard let description else { return [] }
        let lines = description.split(whereSeparator: \.isNewline).map { $0.trimmingCharacters(in: .whitespaces) }.filter { !$0.isEmpty }
        return lines.prefix(2).filter { !$0.lowercased().contains("http") && !$0.contains("#") }.reduce(into: []) { found, line in
            let upload = Track(providerID: "", provider: .soundcloud, title: line)
            found.formUnion(titleVersions(readings(upload)[0], title: line))
        }
    }

    /// The text under the upload `copy` names a kind of recording that its title doesn't: it isn't the song after all.
    public static func isAnother(_ copy: Track, description: String?) -> Bool {
        guard isUserUpload(copy) else { return false }
        return !saidBy(description: description).subtracting(versions(copy)).subtracting(StandInMatch.cuts).isEmpty
    }

    /// Somebody's upload on YouTube: neither the artist's own song nor the official video.
    public static func isUserUpload(_ track: Track) -> Bool { track.provider == .youtubeMusic && kind(track) == "UGC" }

    // MARK: Searches

    /// What to search for, in order: the artist and the name (of an upload "Artist - Song", the artist in the title); then
    /// the name alone, when the listed artist may only be the uploader, or the other name in the title.
    public static func queries(_ song: Track) -> [String] {
        let title = cleaned(song.title)
        let names = song.artists.map { $0.name.trimmingCharacters(in: .whitespaces) }.filter { !$0.isEmpty }
        let own = SongMatching.ownName(title, artists: song.artists)
        var out: [String] = []
        func add(_ parts: [String]) {
            let query = parts.joined(separator: " ").split(separator: " ").joined(separator: " ")
            if !query.isEmpty, !out.contains(where: { SongMatching.words(Upload.fold($0)) == SongMatching.words(Upload.fold(query)) }) { out.append(query) }
        }
        let named = own == title ? halves(title) : nil
        if let named, isUploaderOnly(song) {
            add([searched(named.before), searched(named.after)])
        } else if let named {
            add([names.first ?? "", searched(named.before), searched(named.after)])
            add([searched(named.before), searched(named.after)])
        } else {
            add([names.first ?? "", searched(own)])
            if isUploaderOnly(song) { add([searched(own)]) }
        }
        return out
    }

    /// The part of a title that is searched: its name, and those of its extras that tell which recording it is.
    private static func searched(_ title: String) -> String {
        var name = title
        var extras: [String] = []
        for (open, close) in brackets {
            while let a = name.firstIndex(of: open), let b = name[a...].firstIndex(of: close) {
                extras.append(String(name[name.index(after: a)..<b]))
                name.replaceSubrange(a...b, with: " ")
            }
        }
        if let cut = SongMatching.halves(name) {
            if SongMatching.isNote(cut.after) {
                name = cut.before
                extras.append(cut.after)
            } else {
                name = cut.before + " " + cut.after
            }
        }
        name = withoutGuests(name)
        let kept = extras.map(withoutGuests).filter { extra in
            let words = SongMatching.words(Upload.fold(extra))
            return SongMatching.Version.allCases.contains { version in version.marks.contains { SongMatching.contains(words, $0) } }
                || !styles(words).isEmpty || !SongMatching.which([words], alsoMixes: true).isEmpty
        }
        return ([name] + kept).map(withoutJunk).filter { !$0.isEmpty }.joined(separator: " ")
    }

    private static func withoutGuests(_ text: String) -> String {
        var text = " " + text
        for marker in [" feat. ", " feat ", " ft. ", " ft ", " featuring "] {
            if let r = text.range(of: marker, options: .caseInsensitive) { text = String(text[..<r.lowerBound]) }
        }
        return text.trimmingCharacters(in: .whitespaces)
    }

    /// Without "free dl" or "official audio", in its own spelling; a title that is nothing else stays.
    private static func withoutJunk(_ text: String) -> String {
        let written = text.split(separator: " ").map(String.init)
        // A word that is punctuation only ("&") has no folded form, so places are counted in written words.
        let folded = written.map { SongMatching.words(Upload.fold($0)).joined() }
        let junk = Upload.junkPositions(folded)
        let kept = written.enumerated().filter { !junk.contains($0.offset) }.map(\.element)
        return (kept.isEmpty ? written : kept).joined(separator: " ")
    }

    // MARK: The same recording

    /// Whether `copy` is the recording `song` is. Of a stand-in its own title counts, not the song's it was given.
    public static func isSameRecording(_ copy: Track, _ song: Track) -> Bool { match(copy, song) != nil }

    /// Whether `copy` says itself to be another kind of recording than `song` (a remix, 8D), for a song of which only the title is
    /// known. Less than `!isSameRecording`: what isn't known is no reason.
    public static func isAnotherKind(_ copy: Track, _ song: Track) -> Bool {
        let copy = heard(copy)
        return !readings(song).contains { want in readings(copy, for: want).contains { sameKind($0, copy, want, song) != nil } }
    }

    /// Kinds of recording one of the two is and the other isn't.
    static func versionDifference(_ copy: Track, _ song: Track) -> Set<SongMatching.Version> {
        let copy = heard(copy), song = heard(song), want = readings(song)[0]
        let (mine, theirs) = said(copy, readings(copy, for: want)[0], song, want)
        return mine.symmetricDifference(theirs)
    }

    /// Who made the song called `song`, as an upload says in its title ("Artist - Song", "Song - Artist"); nil when it doesn't.
    static func artist(in upload: Track, of song: String) -> String? {
        guard let cut = SongMatching.halves(cleaned(heard(upload).title)) else { return nil }
        let name = Reading(people: [], name: song).base
        let artist = isNamed(cut.after, name) ? cut.before : isNamed(cut.before, name) && !SongMatching.isNote(cut.after) ? cut.after : ""
        let plain = SongMatching.withoutBrackets(artist).trimmingCharacters(in: .whitespaces)
        return plain.isEmpty ? nil : plain
    }

    /// `text`, its brackets aside, is the whole of `name`.
    private static func isNamed(_ text: String, _ name: [String]) -> Bool {
        !name.isEmpty && SongMatching.words(Upload.fold(SongMatching.withoutBrackets(text))).joined() == name.joined()
    }

    /// The hit that plays for `song`, or nil when none is the same recording.
    public static func best(_ hits: [Track], for song: Track) -> Track? {
        let found = hits.enumerated().compactMap { place, hit in
            hit.isPlayable && !StandInMemory.isBroken(hit.id) ? match(hit, song).map { (hit: hit, match: $0, place: place) } : nil
        }
        // Only the title is known: every song that could be it has to be by the same artist.
        let named = found.filter { !$0.match.knownArtist }
        let artists = Set(named.map { $0.hit.artists.first.map { Upload.glued(SongMatching.words(Upload.fold($0.name))) } ?? "" })
        let sure = artists.count > 1 ? found.filter(\.match.knownArtist) : found
        return sure.min { a, b in
            let x = a.match, y = b.match
            if x.knownArtist != y.knownArtist { return x.knownArtist }
            if x.sameTitle != y.sameTitle { return x.sameTitle }
            if x.sameCut != y.sameCut { return x.sameCut }
            if x.isClose != y.isClose { return x.isClose }
            if x.isOfficial != y.isOfficial { return x.isOfficial }
            if x.gap != y.gap { return x.gap < y.gap }
            return a.place < b.place
        }?.hit
    }

    private struct Match {
        /// The song's artist is named there; else only the title says that it is the same.
        var knownArtist: Bool
        /// The whole title is the same, not only a part of it.
        var sameTitle: Bool
        var sameCut: Bool
        var isOfficial: Bool
        /// Infinite when a length isn't known.
        var gap: TimeInterval
        var isClose: Bool { gap <= sameLength }

        /// How good it is, without the length and the place, for the choice between two ways to read a title.
        var rank: Int { (knownArtist ? 4 : 0) + (sameTitle ? 2 : 0) + (sameCut ? 1 : 0) }
    }

    private static func match(_ copy: Track, _ song: Track) -> Match? {
        let copy = heard(copy), song = heard(song)
        var gap = TimeInterval.infinity
        if let a = copy.duration, let b = song.duration, a > 0, b > 0 {
            gap = abs(a - b)
            guard gap <= (["OMV", "UGC", "OFFICIAL_SOURCE_MUSIC"].contains(kind(copy)) ? videoSlack : songSlack) else { return nil }
        }
        var best: Match?
        for want in readings(song) {
            for have in readings(copy, for: want) {
                guard let match = compare(have, copy, want, song, gap: gap), match.rank > (best?.rank ?? -1) else { continue }
                best = match
            }
        }
        return best
    }

    /// The kind of recording, its style, and whose version or which part it is. The cuts they differ in, or nil.
    private static func sameKind(_ have: Reading, _ copy: Track, _ want: Reading, _ song: Track) -> Set<SongMatching.Version>? {
        let (mine, theirs) = said(copy, have, song, want)
        let difference = mine.symmetricDifference(theirs)
        guard difference.isSubset(of: StandInMatch.cuts), want.styles == have.styles else { return nil }
        let bothTurned = want.isTurned && have.isTurned
        guard !saysMore(have.credit, than: want, asTitle: bothTurned), !saysMore(want.credit, than: have, asTitle: bothTurned) else { return nil }
        if want.which != have.which {
            guard mine.contains(.remix), theirs.contains(.remix), want.which.isEmpty || have.which.isEmpty else { return nil }
        }
        return difference
    }

    private static func compare(_ have: Reading, _ copy: Track, _ want: Reading, _ song: Track, gap: TimeInterval) -> Match? {
        guard let difference = sameKind(have, copy, want, song), !want.base.isEmpty, !have.base.isEmpty else { return nil }
        let isOfficial = kind(copy) == "ATV" || kind(copy) == "OMV"
        func found(knownArtist: Bool, sameTitle: Bool) -> Match {
            Match(knownArtist: knownArtist, sameTitle: sameTitle, sameCut: difference.isEmpty, isOfficial: isOfficial, gap: gap)
        }
        let isNamed = isSomebodyOf(want.people, have.people)
        // "Artist Song", without a dash: the other one's artist and name are the whole of it.
        if want.base.joined() == have.base.joined() {
            if isNamed { return found(knownArtist: true, sameTitle: true) }
        } else if isWhole(want.base, name: have.base, people: have.people) || isWhole(have.base, name: want.base, people: want.people) {
            return found(knownArtist: true, sameTitle: true)
        } else if isNamed, want.whole == have.whole {
            return found(knownArtist: true, sameTitle: true)
        } else {
            let (long, short) = want.base.count >= have.base.count ? (want.base, have.base) : (have.base, want.base)
            guard isNamed, gap <= sameLength, let at = SongMatching.find(short, in: long), short.joined().count * 2 >= long.joined().count else { return nil }
            var rest = long
            rest.removeSubrange(at..<(at + short.count))
            guard !rest.contains(where: { $0.contains(where: \.isNumber) || otherSong.contains($0) }), !namesAKind(rest, people: want.people) else { return nil }
            return found(knownArtist: true, sameTitle: false)
        }
        // The artist isn't known, only an uploader who isn't it.
        guard song.artists.isEmpty || isUploaderOnly(song), halves(cleaned(song.title)) == nil,
              want.base.count >= 2, want.base.joined().count >= 8, gap <= titleOnlyLength, kind(copy) == "ATV" else { return nil }
        return found(knownArtist: false, sameTitle: true)
    }

    /// "Some Song LIVE", "Some Song cover by Somebody": what is there beside the name says which recording it is. (The artist's own
    /// name there doesn't.)
    private static func namesAKind(_ rest: [String], people: [[String]]) -> Bool {
        var rest = rest
        for name in people where !name.isEmpty {
            while let at = SongMatching.find(name, in: rest) { rest.removeSubrange(at..<(at + name.count)) }
        }
        return SongMatching.Version.allCases.contains { version in version.marks.contains { SongMatching.contains(rest, $0) } }
    }

    /// "Some Song - Artist cover", "Artist live - Some Song": the half of a title that names who made it says which recording it is.
    /// - Parameter asTitle: That half may be the song's name on both sides: then "Some Song 2" isn't "Some Song" either.
    private static func saysMore(_ credit: [String], than other: Reading, asTitle: Bool) -> Bool {
        let rest = beyond(credit, other.people)
        if asTitle, rest.contains(where: { $0.contains(where: \.isNumber) || otherSong.contains($0) }) { return true }
        return namesAKind(rest, people: []) || !styles(rest).isSubset(of: genres)
    }

    /// What a title's half says besides the names in `people`.
    private static func beyond(_ credit: [String], _ people: [[String]]) -> [String] {
        func plain(_ name: [String]) -> String { Upload.glued(name.count > 1 && name[0] == "the" ? Array(name.dropFirst()) : name) }
        if credit.isEmpty || people.contains(where: { plain($0) == plain(credit) }) { return [] }
        var rest = credit
        for name in people where !name.isEmpty {
            while let at = SongMatching.find(name, in: rest) { rest.removeSubrange(at..<(at + name.count)) }
        }
        return rest
    }

    /// What kind of recording `copy` is, in the words of Now Playing's version mark; empty for the song as it is. The name of
    /// the song or its band says nothing about that ("Loop Garden").
    static func labels(_ copy: Track, for song: Track) -> [String] {
        let copy = heard(copy), song = heard(song), want = readings(song)[0], all = readings(copy, for: want)
        let have = all.first { !$0.credit.isEmpty && isSomebodyOf(want.people, [$0.credit]) } ?? all[0]
        let rest = beyond(have.credit, want.people)
        let versions = said(copy, have, song, want).copy.union(SongMatching.Version.allCases.filter { $0.marks.contains { SongMatching.contains(rest, $0) } })
        let styles = have.styles.union(styles(rest).subtracting(genres)).subtracting(want.styles)
        return versions.sorted { $0.rawValue < $1.rawValue }.map(\.label) + styles.sorted().map { styleLabels[$0] ?? $0.prefix(1).uppercased() + $0.dropFirst() }
    }

    private static let styleLabels = ["lofi": "Lo-Fi", "vip": "VIP", "8bit": "8-Bit", "musicbox": "Music Box", "typebeat": "Type Beat", "hz": "Other Tuning", "speed": "Other Speed"]

    /// Whether `copy` is the song at all, whatever recording and however long: what the listener may choose from.
    static func isSameSong(_ copy: Track, _ song: Track) -> Bool {
        let isUnnamed = song.artists.isEmpty || (isUploaderOnly(song) && halves(cleaned(song.title)) == nil)
        return readings(song).contains { want in
            readings(copy, for: want).contains { have in
                if isWhole(want.base, name: have.base, people: have.people) || isWhole(have.base, name: want.base, people: want.people) { return true }
                return StandInMatch.sameName(want.base.joined(separator: " "), have.base.joined(separator: " "))
                    && (isUnnamed || isSomebodyOf(want.people, have.people))
            }
        }
    }

    // MARK: Reading a title

    /// One way to read a title: who it is by, and the song's name.
    private struct Reading {
        /// Names it may be by, each as words.
        var people: [[String]]
        /// The name's words without extras, versions and junk.
        var base: [String]
        /// Every word of the name, those in brackets too, in one: "Tonight (I'm Leaving)" is "Tonight I'm Leaving".
        var whole: String
        /// What the title says the recording is.
        var parts: Set<SongMatching.Version>
        var styles: Set<String>
        var which: String
        /// The words of the half of the title that is taken for who made it; empty when the title names nobody.
        var credit: [String]
        /// The title read the other way round: "Song - Artist".
        var isTurned: Bool

        init(people: [String], name: String, credit: String = "", isTurned: Bool = false) {
            (self.credit, self.isTurned) = (SongMatching.words(Upload.fold(credit)), isTurned)
            // "Some Song, Pt. 1" is "Some Song (Part 1)".
            let name = name.replacingOccurrences(of: StandInRules.partAtEnd, with: " ($1)", options: [.regularExpression, .caseInsensitive])
            self.people = (people + StandInRules.guests(name)).flatMap { Upload.split($0) + [$0] }.map { SongMatching.words(Upload.fold($0)) }.filter { !$0.isEmpty }
            let all = SongMatching.words(Upload.fold(name)), noise = Upload.junkPositions(all)
            whole = all.enumerated().filter { !noise.contains($0.offset) }.map(\.element).joined()
            let parts = SongMatching.parts(name)
            let (main, extras) = SongMatching.split(name)
            var words = parts.base.split(separator: " ").map(String.init)
            // "Song slowed": the words that count everywhere leave the name as well.
            for mark in StandInRules.everywhere.flatMap(\.marks) {
                while words.count > mark.count, let at = SongMatching.find(mark, in: words) { words.removeSubrange(at..<(at + mark.count)) }
            }
            let junk = Upload.junkPositions(words)
            let kept = words.enumerated().filter { !junk.contains($0.offset) }.map(\.element)
            base = kept.isEmpty ? words : kept
            self.parts = parts.versions
            styles = StandInRules.styles(main).union(extras.reduce(into: Set<String>()) { $0.formUnion(StandInRules.styles($1)) })
            which = SongMatching.which(extras, alsoMixes: true)
        }
    }

    private static let partAtEnd = #"(?<=[^\s\-–—,]),?\s+((?:parts?|pts?|teil|vol|volume)\.?\s+(?:[0-9]+|[ivx]+))(?=\s*(?:$|[(\[{]))"#

    /// The same for a copy of the song read as `want`. "Artist - Loop": behind the dash may be the whole name of the song, not a
    /// note on the recording.
    private static func readings(_ copy: Track, for want: Reading) -> [Reading] {
        if let cut = SongMatching.halves(cleaned(copy.title)), SongMatching.isNote(cut.after), isNamed(cut.after, want.base) {
            let before = SongMatching.withoutBrackets(cut.before), made = Reading(people: [before], name: "").people
            if isSomebodyOf(made, want.people) { return [Reading(people: copy.artists.map(\.name) + [before], name: cut.after, credit: cut.before)] }
        }
        return readings(copy)
    }

    /// Every way to read the song's title. "Artist - Song" by a channel is that artist's song, or the other way round; by
    /// the artist it is the song's own name.
    private static func readings(_ track: Track) -> [Reading] {
        let title = cleaned(track.title), people = track.artists.map(\.name)
        let own = SongMatching.ownName(title, artists: track.artists)
        guard own == title, isUpload(track), let cut = halves(title) else { return [Reading(people: people, name: own)] }
        // The artist a label names counts too, the uploader doesn't: "Some Song - Something else" by the artist would lose
        // what it says about itself.
        let listed = track.provider == .soundcloud ? people.dropLast() : []
        // The brackets belong to the song, wherever they are: "Song - Artist (sped up)".
        let extras = bracketed(cut.after), other = SongMatching.withoutBrackets(cut.after)
        var readings = [Reading(people: listed + [cut.before], name: cut.after, credit: cut.before), Reading(people: people, name: title)]
        // "Song - Somebody Remix" names no artist: read as one, what it says about the recording would be lost.
        if SongMatching.parts(other).versions.isEmpty {
            readings.insert(Reading(people: [other], name: ([cut.before] + extras).joined(separator: " "), credit: other, isTurned: true), at: 1)
        }
        return readings
    }

    /// A stand-in as the copy it plays: with its own title.
    private static func heard(_ track: Track) -> Track {
        guard let own = track.extra["substituteTitle"] else { return track }
        var copy = track
        copy.title = own
        return copy
    }

    /// The title with every bar as a dash ("Song | Artist") and compatibility forms made plain ("𝙎𝙤𝙣𝙜").
    private static func cleaned(_ title: String) -> String {
        title.precomposedStringWithCompatibilityMapping.replacingOccurrences(of: "|", with: " - ").replacingOccurrences(of: "_", with: " ")
            .split(separator: " ").joined(separator: " ").trimmingCharacters(in: CharacterSet(charactersIn: " -"))
    }

    /// Before and after the first " - ", unless what follows only says which recording it is ("Song - Sped Up").
    private static func halves(_ title: String) -> (before: String, after: String)? {
        guard let cut = SongMatching.halves(title), !cut.before.isEmpty, !cut.after.isEmpty, !SongMatching.isNote(cut.after) else { return nil }
        return cut
    }

    private static let brackets: [(Character, Character)] = [("(", ")"), ("[", "]"), ("{", "}")]

    private static func bracketed(_ title: String) -> [String] {
        var left = title, out: [String] = []
        for (open, close) in brackets {
            while let a = left.firstIndex(of: open), let b = left[a...].firstIndex(of: close) {
                out.append(String(left[a...b]))
                left.removeSubrange(a...b)
            }
        }
        return out
    }

    /// Who made it isn't said for sure: a SoundCloud upload or a video, whose title may hold the artist.
    static func isUpload(_ track: Track) -> Bool {
        track.provider == .soundcloud || (track.provider == .youtubeMusic && kind(track) != "ATV")
    }

    /// A SoundCloud song names its artist only beside the uploader: one name is the uploader's.
    private static func isUploaderOnly(_ track: Track) -> Bool { track.provider == .soundcloud && track.artists.count <= 1 }

    /// YouTube Music's kind of song: ATV (the artist's own), OMV (official video), UGC (somebody's upload); empty when it isn't known.
    private static func kind(_ track: Track) -> String {
        (track.extra["musicVideoType"] ?? "").replacingOccurrences(of: "MUSIC_VIDEO_TYPE_", with: "")
    }

    // MARK: Versions

    /// Count anywhere in a title: nobody names a song so, and uploads put them where they like.
    private static let everywhere: [SongMatching.Version] = [.eightD, .bassBoosted, .spedUp, .slowed]
    /// Count in the name of a channel or an artist ("8D Tunes", "Karaoke Club").
    private static let inChannels: [SongMatching.Version] = everywhere + [.instrumental, .mashup, .loop, .cover]
    private static let inAlbums: [SongMatching.Version] = everywhere + [.instrumental, .mashup, .loop]

    /// Marks in a channel's name that is written in one word ("8DSounds", "NightcoreZone").
    private static let gluedMarks: [(mark: String, version: SongMatching.Version)] = [
        ("8daudio", .eightD), ("8dsound", .eightD), ("8dmusic", .eightD), ("8dtune", .eightD), ("8dsong", .eightD), ("nightcore", .spedUp),
        ("spedup", .spedUp), ("slowed", .slowed), ("bassboosted", .bassBoosted), ("karaoke", .instrumental),
    ]

    private static func said(by track: Track) -> Set<SongMatching.Version> { said(by: track, readings(track)[0], makers: []) }

    /// What a copy and its song say they are, each with the names the other one knows as the song's makers.
    private static func said(_ copy: Track, _ have: Reading, _ song: Track, _ want: Reading) -> (copy: Set<SongMatching.Version>, song: Set<SongMatching.Version>) {
        func names(_ track: Track) -> [[String]] { track.artists.map { SongMatching.words(Upload.fold($0.name)) } }
        return (said(by: copy, have, makers: want.people + names(song)), said(by: song, want, makers: names(isUploaderOnly(song) ? copy : song)))
    }

    /// `makers`: who made the song. A band may be called "Loop Garden" or "Cover Street Club"; any other channel says with such a
    /// name what it uploads.
    private static func said(by track: Track, _ reading: Reading, makers: [[String]]) -> Set<SongMatching.Version> {
        let known = Set(makers.map(Upload.glued))
        var found = titleVersions(reading, title: track.title)
        for artist in track.artists {
            let words = SongMatching.words(Upload.fold(artist.name)), glued = words.joined()
            let versions = known.contains(Upload.glued(words)) ? everywhere : inChannels
            for (mark, version) in gluedMarks where glued.contains(mark) && versions.contains(version) { found.insert(version) }
            for version in versions where version.marks.contains(where: { mark in
                SongMatching.contains(words, mark) || SongMatching.contains(words, Array(mark.dropLast()) + [(mark.last ?? "") + "s"])
            }) { found.insert(version) }
        }
        if let album = track.album?.title {
            let (main, extras) = SongMatching.split(album)
            let words = SongMatching.words(Upload.fold(album))
            for version in inAlbums where version.marks.contains(where: { SongMatching.contains(words, $0) }) { found.insert(version) }
            if main.count > 1, main[0] == "live", ["at", "in", "from", "on"].contains(main[1]) { found.insert(.live) }
            if extras.contains(where: { extra in SongMatching.Version.live.marks.contains { SongMatching.contains(extra, $0) } }) { found.insert(.live) }
            if words.contains("unplugged") { found.insert(.acoustic) }
        }
        return found
    }

    private static func titleVersions(_ reading: Reading, title: String) -> Set<SongMatching.Version> {
        let words = SongMatching.words(Upload.fold(title))
        return reading.parts.union(everywhere.filter { version in version.marks.contains { SongMatching.contains(words, $0) } })
    }

    /// Words that make another recording of a song, not another song.
    private static func styles(_ words: [String]) -> Set<String> {
        var found = Set(words).intersection(styleWords)
        for (said, style) in stylePhrases where SongMatching.contains(words, said) { found.insert(style) }
        func isNumber(_ text: Substring) -> Bool { text.utf8.allSatisfy { (48...57).contains($0) } }
        if words.contains(where: { $0.hasSuffix("hz") && isNumber($0.dropLast(2)) }) { found.insert("hz") }
        if words.contains(where: { $0.count > 1 && $0.hasSuffix("x") && isNumber($0.dropLast()) }) { found.insert("speed") }
        return found
    }

    /// What a title says of the recording that no `SongMatching.Version` names: its style, only the voice, at another speed
    /// ("1.25x") or tuning ("432 Hz").
    private static let styleWords: Set<String> = [
        "hardstyle", "phonk", "techno", "drill", "lofi", "jersey", "rework", "remake", "house", "trap", "funk", "brazil",
        "acapella", "vip", "stripped", "muffled", "reversed", "reimagined", "rerecorded", "pitched", "session", "sessions",
        "piano", "faster", "slower", "tutorial", "reaction", "ringtone",
    ]
    /// Those that are in many an artist's name, too ("Some House Band").
    private static let genres: Set<String> = ["techno", "drill", "jersey", "house", "trap", "funk", "brazil", "vip", "session", "sessions"]
    /// The same in other words.
    private static let stylePhrases: [(said: [String], style: String)] = [
        (["brazilian"], "brazil"), (["lo", "fi"], "lofi"), (["acappella"], "acapella"), (["a", "cappella"], "acapella"), (["a", "capella"], "acapella"),
        (["another", "room"], "muffled"), (["next", "room"], "muffled"), (["re", "recorded"], "rerecorded"), (["re", "imagined"], "reimagined"),
        (["bathroom"], "muffled"), (["empty", "arena"], "hall"), (["concert", "hall"], "hall"), (["surround", "sound"], "hall"), (["vocals", "only"], "acapella"),
        (["isolated", "vocals"], "acapella"), (["8", "bit"], "8bit"), (["8bit"], "8bit"), (["music", "box"], "musicbox"), (["type", "beat"], "typebeat"),
    ]
    /// What makes another song of a name that is longer by it: a second part, or a second song.
    private static let otherSong: Set<String> = ["x", "vs", "ii", "iii", "iv", "vi", "vii", "viii", "ix"]

    // MARK: Names

    private static func isSomebodyOf(_ names: [[String]], _ others: [[String]]) -> Bool {
        names.contains { name in others.contains { isSame(name, $0) } }
    }

    /// The same name, also with the words a channel adds ("ArtistVEVO", "DJ Artist") or without "The"; not a tribute to it.
    private static func isSame(_ a: [String], _ b: [String]) -> Bool {
        func plain(_ name: [String]) -> [String] { name.count > 1 && name[0] == "the" ? Array(name.dropFirst()) : name }
        let x = plain(a), y = plain(b)
        if !x.isEmpty, Upload.glued(x) == Upload.glued(y) || Upload.glued(a) == Upload.glued(b) { return true }
        let (long, short) = x.count >= y.count ? (x, y) : (y, x)
        return short.joined().count >= 3 && Upload.find(short, in: long) && !long.contains("tribute")
    }

    /// Who is named as a guest in the title: "Song (feat. Artist)".
    private static func guests(_ title: String) -> [String] {
        for marker in ["feat. ", "feat ", "ft. ", "ft ", "featuring "] {
            guard let r = title.range(of: marker, options: .caseInsensitive),
                  r.lowerBound == title.startIndex || " ([{".contains(title[title.index(before: r.lowerBound)]) else { continue }
            return [String(title[r.upperBound...].prefix { !")]}([{".contains($0) })]
        }
        return []
    }

    /// `title` is `name` with one of `people` in front or behind.
    private static func isWhole(_ title: [String], name song: [String], people: [[String]]) -> Bool {
        people.contains { name in title.joined() == (name + song).joined() || title.joined() == (song + name).joined() }
    }
}

private typealias Upload = SongMatching.Upload
