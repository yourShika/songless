import Foundation

/// Picks the YouTube video whose loop becomes a song's Canvas, from the video's title, channel, length and kind.
///
/// Official music videos (OMV) are the best source, but much music has none: Japanese, Vocaloid, anime and doujin
/// songs often have their video uploaded as an ordinary video by the producer, the label or a fan, and covers
/// ("歌ってみた") are their own videos. So any video counts when its title names the song (and the artist) clearly,
/// the kind of recording is the same (a cover stays a cover, a nightcore edit a nightcore edit), and it is no lyric
/// video, audio upload, hour-long loop or game play. Whether its picture moves is checked later, on the clip itself.
/// (Windows: `CanvasMatching.cs`, same rules; both read `Fixtures/canvas-matching.json`.)
public enum CanvasMatching {
    /// A video found for a song: how well it fits (higher is better), and why.
    public struct Pick: Sendable, Hashable {
        public var video: Track
        public var score: Int
        public var why: String

        public init(video: Track, score: Int, why: String) {
            self.video = video
            self.score = score
            self.why = why
        }
    }

    /// A video that was turned down, and why (for the diagnostics log).
    public struct Rejection: Error, Sendable, Hashable {
        public var video: Track
        public var why: String
    }

    // MARK: Words

    static func fold(_ text: String) -> String {
        text.precomposedStringWithCompatibilityMapping.folding(options: [.caseInsensitive, .diacriticInsensitive], locale: nil).lowercased()
            .replacingOccurrences(of: "ł", with: "l").replacingOccurrences(of: "ø", with: "o").replacingOccurrences(of: "ß", with: "s")
    }

    /// A title without who else is on it: "feat. X", "FIT. X, Y" (Polish), "(prod. by Z)". Videos name them in other
    /// ways or not at all. What follows after a dash or a bracket stays ("A ft. B - Song").
    static func withoutCredits(_ title: String) -> String {
        let credit = #"(?:feat\.|ft\.|fit\.|prod\.(?:\s*by\b)?|(?:feat|ft|featuring|prod(?:uced)?\s+by)\b)"#
        let bracketed = title.replacingOccurrences(of: #"[(\[]\s*"# + credit + #"[^)\]]*[)\]]"#, with: " ",
                                                   options: [.regularExpression, .caseInsensitive])
        let bare = bracketed.replacingOccurrences(of: #"\s"# + credit + #".*?(?=\s[-–—]\s|[(\[|/／【]|$)"#, with: " ",
                                                  options: [.regularExpression, .caseInsensitive])
        return bare.trimmingCharacters(in: .whitespaces).isEmpty ? title : bare
    }

    static func words(_ text: String) -> [String] { SongMatching.words(text) }

    /// Chinese, Japanese or Korean script: words run together without spaces there, so a word may hold more than one.
    static func isCJK(_ word: String) -> Bool { word.unicodeScalars.contains { $0.value >= 0x2E80 } }

    /// `want` is `have`, or (both in CJK script) part of it: "オレンジ" in "オレンジを".
    static func matches(_ want: String, _ have: String) -> Bool {
        want == have || (isCJK(want) && isCJK(have) && have.contains(want))
    }

    static func found(_ word: String, in pool: [String]) -> Bool { pool.contains { matches(word, $0) } }

    static func hasPhrase(_ words: [String], _ phrase: [String]) -> Bool {
        guard !phrase.isEmpty, words.count >= phrase.count else { return false }
        return (0...(words.count - phrase.count)).contains { Array(words[$0..<($0 + phrase.count)]) == phrase }
    }

    /// Words a title carries that don't name the song.
    static let junk: Set<String> = [
        "official", "music", "video", "mv", "pv", "videoclip", "clip", "hd", "hq", "4k", "1080p", "720p", "full", "ver",
        "version", "original", "song", "amv", "mad", "mmd", "op", "ed", "opening", "ending", "feat", "ft", "featuring", "x",
        "vs", "and", "with", "by", "the", "prod", "new", "channel", "ch", "topic",
        fold("オリジナル曲"), fold("オリジナル"), "公式", fold("ミュージックビデオ"), fold("手描き"), fold("チャンネル"),
    ]

    /// Subtitle uploads name their languages: not words of the song.
    static let subtitleWords: Set<String> = [
        "eng", "english", "indo", "esp", "espanol", "sub", "subs", "subbed", "vietsub", "engsub", "romaji", "subtitulado",
        "legendado", "traduzione", "altyazili", "altyazılı", "rus",
    ]

    private struct Rule {
        var reason: String
        var words: Set<String> = []
        var phrases: [[String]] = []
        /// Matched anywhere in the folded title (CJK titles run words together).
        var parts: [String] = []

        func applies(folded: String, words titleWords: [String]) -> Bool {
            titleWords.contains { words.contains($0) } || phrases.contains { CanvasMatching.hasPhrase(titleWords, $0) }
                || parts.contains { folded.contains(CanvasMatching.fold($0)) }
        }
    }

    /// Videos that are not the song's video.
    private static let rejections: [Rule] = [
        Rule(reason: "lyric video", words: ["lyric", "lyrics", "letra", "paroles", "lirik", "songtext", "tekst", "текст", "lyricvideo"],
             parts: ["歌詞", "가사"]),
        Rule(reason: "audio upload", words: ["audio"], phrases: [["full", "album"]]),
        Rule(reason: "long upload", words: ["hour", "hours", "loop", "playlist", "megamix", "medley", "mashup"],
             parts: ["時間", "耐久", "作業用", "メドレー"]),
        Rule(reason: "game play", words: ["osu", "beatsaber", "pp", "fc", "taiko"], phrases: [["beat", "saber"], ["full", "combo"]],
             parts: ["譜面", "音ゲー", "太鼓"]),
        // One picture with a ring or a spectrum that jumps to the bass.
        Rule(reason: "visualizer", words: ["visualizer", "visualiser", "visualization", "visualisation", "spectrum"],
             phrases: [["audio", "visual"]]),
        Rule(reason: "tutorial or reaction", words: ["reaction", "tutorial", "react"],
             parts: ["弾き方", "練習", "解説", "歌い方", "楽譜", "耳コピ"]),
    ]

    /// Kinds of recording: a video must be the same kind as the song.
    private static let versionRules: [Rule] = [
        Rule(reason: "cover", words: ["cover", "covered", "acapella", fold("カバー")],
             parts: ["アカペラ", "a cappella", "歌ってみた", "弾いてみた", "踊ってみた", "叩いてみた", "カバー", "合唱", "커버"]),
        Rule(reason: "instrumental", words: ["instrumental", "inst", "karaoke", "piano", fold("オルゴール")],
             parts: ["off vocal", "カラオケ", "ピアノ", "オフボーカル"]),
        Rule(reason: "live", words: ["live"], parts: ["ライブ"]),
        Rule(reason: "sped up", words: ["nightcore"], parts: ["sped up", "speed up"]),
        Rule(reason: "slowed", words: ["slowed", "reverb"]),
        Rule(reason: "remix", words: ["remix", "rmx", "bootleg"]),
        Rule(reason: "acoustic", words: ["acoustic", "unplugged"]),
    ]

    private static let versionWords: Set<String> = Set(versionRules.flatMap(\.words)).union(["sped", "up", "speed", "off", "vocal"])
    private static let versionParts: [String] = versionRules.flatMap(\.parts).map(fold)
    /// "X version" that is the usual cut, not another arrangement.
    private static let plainVersions: Set<String> = ["full", "official", "original", "music", "album", "mv", "pv", "long", "new", "short", "tv", "this", "the"]

    /// The kinds of recording a title names: "cover", "live", … and "ballade version" for "(Ballade Version)".
    public static func versions(_ title: String) -> Set<String> {
        let folded = fold(title)
        let titleWords = words(folded)
        var found = Set(versionRules.filter { $0.applies(folded: folded, words: titleWords) }.map(\.reason))
        for i in titleWords.indices.dropFirst() where ["version", "ver"].contains(titleWords[i]) {
            let before = titleWords[i - 1]
            if !plainVersions.contains(before), Int(before) == nil { found.insert("\(before) version") }
        }
        return found
    }

    /// Why a video can't be a Canvas whatever song it is for (a lyric video, an audio upload, …), or nil.
    public static func unusable(title: String, duration: TimeInterval?) -> String? {
        let folded = fold(title)
        let titleWords = words(folded)
        if let rule = rejections.first(where: { $0.applies(folded: folded, words: titleWords) }) { return rule.reason }
        if let duration, duration > 900 { return "long upload" }
        return nil
    }

    /// The words of a title that name the song or its artist: no junk, version, subtitle words.
    static func coreWords(_ title: String) -> [String] {
        var out: [String] = []
        for var word in words(fold(title)) {
            if junk.contains(word) || versionWords.contains(word) || subtitleWords.contains(word) { continue }
            if isCJK(word) {
                for part in versionParts { word = word.replacingOccurrences(of: part, with: "") }
                if word.isEmpty { continue }
            }
            out.append(word)
        }
        return out
    }

    /// The song's name without extras, and its other names after " - " ("共鳴ソナタ - Kyoumei Sonata").
    static func names(_ title: String) -> (base: [String], others: [[String]]) {
        var folded = fold(title)
        for (open, close) in [("(", ")"), ("[", "]"), ("{", "}"), ("【", "】"), ("「", "」"), ("『", "』")] {
            while let a = folded.firstIndex(of: Character(open)), let b = folded[a...].firstIndex(of: Character(close)) {
                folded.replaceSubrange(a...b, with: " ")
            }
        }
        var parts = [folded]
        for dash in [" - ", " – ", " — "] { parts = parts.flatMap { $0.components(separatedBy: dash) } }
        parts = parts.map { part in
            var part = part
            for marker in [" feat. ", " feat ", " ft. ", " ft "] {
                if let r = part.range(of: marker) { part = String(part[..<r.lowerBound]) }
            }
            return part
        }
        return (words(parts.first ?? ""), parts.dropFirst().map(words))
    }

    /// Channel names glue words on: "AdoOfficial", "まふまふちゃんねる".
    static func glued(_ words: [String]) -> String {
        var name = words.joined()
        for suffix in ["vevo", "official", "music", "topic", "channel", "ch", fold("ちゃんねる"), fold("チャンネル")]
        where name.hasSuffix(suffix) && name.count > suffix.count + 2 {
            name.removeLast(suffix.count)
        }
        return name
    }

    /// A video's title holds the artist too ("Artist - Song", "Song／Artist【MV】"): its words, not its uploader,
    /// say whose song it is.
    public static func isUpload(_ song: Track) -> Bool {
        let kind = song.extra["musicVideoType"]
        let uploaded = song.provider == .soundcloud
            || (song.provider == .youtubeMusic && kind != nil && kind != "MUSIC_VIDEO_TYPE_ATV" && kind != "MUSIC_VIDEO_TYPE_OMV")
        guard uploaded else { return false }
        return [" - ", " – ", " — ", "/", "／", "|", "｜", "【", "「", "『"].contains { song.title.contains($0) }
    }

    // MARK: Search

    /// What to search for: an upload's title words; else the song's name, its version and the main artist.
    public static func query(for song: Track) -> String {
        query(for: song, versions: true)
    }

    /// The searches to try, one after the other until one finds a video: the song's own name; then, for a sped up or
    /// slowed song, the original (its picture fits just as well), else the title exactly as written.
    public static func queries(for song: Track) -> [String] {
        let first = query(for: song)
        let second = isOtherSpeed(song) ? query(for: song, versions: false)
            : ([song.artists.first?.name, song.title].compactMap { $0 }.filter { !$0.isEmpty }).joined(separator: " ")
        return [first, second].reduce(into: []) { all, q in if !q.isEmpty, !all.contains(q) { all.append(q) } }
    }

    /// Sped up or slowed, and nothing else: the same song at another speed.
    static func isOtherSpeed(_ song: Track) -> Bool {
        let kinds = versions(song.title)
        return !kinds.isEmpty && kinds.isSubset(of: ["sped up", "slowed"])
    }

    private static func query(for song: Track, versions named: Bool) -> String {
        let title = withoutCredits(song.title)
        if isUpload(song) {
            var seen = Set<String>()
            return words(title.precomposedStringWithCompatibilityMapping)
                .filter { let f = fold($0); return !junk.contains(f) && !subtitleWords.contains(f) && (named || !versionWords.contains(f)) && seen.insert(f).inserted }
                .joined(separator: " ")
        }
        var name = title
        for (open, close) in [("(", ")"), ("[", "]")] {
            while let a = name.firstIndex(of: Character(open)), let b = name[a...].firstIndex(of: Character(close)) {
                name.removeSubrange(a...b)
            }
        }
        if let r = name.range(of: " - ") { name = String(name[..<r.lowerBound]) }
        let parts = [name.trimmingCharacters(in: .whitespaces)] + (named ? versions(song.title).sorted() : []) + [song.artists.first?.name].compactMap { $0 }
        return parts.filter { !$0.isEmpty }.joined(separator: " ")
    }

    // MARK: Scoring

    /// How well `video` stands for `song` as its Canvas, or why it doesn't.
    /// Channels that put songs up over one picture with a ring or bars jumping to the bass (promotion channels and
    /// labels), not music videos. An artist's own upload there (the channel is the song's artist) still counts.
    static let visualizerChannels: Set<String> = [
        "trap nation", "bass nation", "chill nation", "rap nation", "house nation", "trap city", "chillnation",
        "mrsuicidesheep", "proximity", "selected", "nocopyrightsounds", "ncs", "monstercat", "monstercat uncaged",
        "monstercat instinct", "monstercat silk", "xkito music", "magic music", "cloudkid", "the vibe guide", "7clouds",
        "taz network", "fluidified", "eton messy", "majestic casual", "nightblue music", "lowly palace", "airwaves",
        "dubstep uk", "trap music now", "bass boosted", "wavemusic", "mrrevillz", "audio library", "gaming music",
        "future house music", "musiccollective", "pandoras box", "elite music", "sensual musique",
        "bass boost", "trapcity", "electro posé", "electro pose", "suicide sheep", "mr suicide sheep",
    ].reduce(into: Set<String>()) { $0.insert(fold($1)) }

    /// Whether the video comes from a visualizer channel that isn't the song's own artist.
    static func isVisualizerChannel(_ video: Track, for song: Track) -> Bool {
        video.artists.contains { isVisualizerChannel($0.name, for: song) }
    }

    public static func isVisualizerChannel(_ channel: String, for song: Track) -> Bool {
        let name = fold(channel)
        guard visualizerChannels.contains(name) else { return false }
        return !song.artists.contains { fold($0.name) == name }
    }

    /// With `otherSpeed`, the original's official video stands for a sped up or slowed song: the Canvas is silent.
    public static func score(_ video: Track, for song: Track, otherSpeed: Bool = false) -> Result<Pick, Rejection> {
        func no(_ why: String) -> Result<Pick, Rejection> { .failure(Rejection(video: video, why: why)) }
        let kind = video.extra["musicVideoType"]
        if kind == "MUSIC_VIDEO_TYPE_PODCAST_EPISODE" { return no("podcast") }
        if let why = unusable(title: video.title, duration: video.duration) { return no(why) }
        if isVisualizerChannel(video, for: song) { return no("visualizer") }
        let channelLine = video.artists.map(\.name).joined(separator: " ")
        if unusable(title: channelLine, duration: nil) == "game play" { return no("game play") }
        let wanted = otherSpeed ? [] : versions(song.title), have = versions(video.title)
        if otherSpeed, kind != "MUSIC_VIDEO_TYPE_OMV" { return no("other version, not official") }
        if wanted != have { return no("other version (\(wanted.symmetricDifference(have).sorted().joined(separator: ", ")))") }
        var difference: TimeInterval?
        if !otherSpeed, let a = video.duration, let b = song.duration, a > 0, b > 0 {
            difference = a - b
            // Videos run longer than the song (intros, outros, a story before the music); a shorter one is another cut.
            if a - b < -20 || a - b > 150 { return no("length \(a - b > 0 ? "+" : "")\(Int(a - b)) s") }
        }
        let title = coreWords(video.title)
        let channel = words(fold(channelLine))
        let pool = title + channel
        var value = 0
        var accounted = Set<String>()
        var artists: [[String]] = []
        if isUpload(song) {
            var seen = Set<String>()
            let want = coreWords(withoutCredits(song.title)).filter { seen.insert($0).inserted }
            guard !want.isEmpty else { return no("no words to match") }
            let misses = want.filter { !found($0, in: pool) }.count
            // A Japanese name and its romaji often stand side by side; a video may have only one of them.
            if misses > (want.count >= 3 ? 1 : 0) { return no("title differs (\(want.count - misses) of \(want.count) words)") }
            value += 60 - 10 * misses
            accounted = Set(want)
        } else {
            let (base, others) = names(withoutCredits(song.title))
            let cleanBase = base.filter { !junk.contains($0) }
            var names = [cleanBase.isEmpty ? base : cleanBase]
            // "踊 - Odo": a video may give the romaji name only.
            if isCJK(base.joined()) {
                names += others.filter { !isCJK($0.joined()) }.map { $0.filter { !junk.contains($0) } }
            }
            names = names.filter { !$0.isEmpty }
            guard names.contains(where: { $0.allSatisfy { found($0, in: title) } }) else { return no("title differs") }
            artists = song.artists.map { words(fold($0.name)) }.filter { !$0.isEmpty }
            let gluedChannel = glued(channel)
            let joinedTitle = title.joined()
            func named(_ artist: [String]) -> Bool {
                if artist.allSatisfy({ found($0, in: pool) }) { return true }
                let name = glued(artist)
                return name.count >= 3 && (gluedChannel.hasPrefix(name) || (name.count >= 5 && joinedTitle.contains(name)))
            }
            if !artists.isEmpty, !artists.contains(where: named) { return no("artist missing") }
            value += 60
            accounted = Set(names.flatMap { $0 }).union(artists.flatMap { $0 }).union(others.flatMap { $0 })
        }
        // Words of the video's title the song doesn't account for: another song, or a lot of extras.
        accounted.formUnion(coreWords(song.title))
        let strays = coreWords(withoutCredits(video.title)).filter { word in !accounted.contains { matches($0, word) || matches(word, $0) } && !channel.contains(word) }
        value -= 4 * min(strays.count, 5)
        if let difference {
            switch abs(difference) {
            case ...3: value += 20
            case ...10: value += 15
            case ...30: value += 8
            case ...60: value += 3
            default: break
            }
        } else {
            value += 5
        }
        if kind == "MUSIC_VIDEO_TYPE_OMV" { value += 15 } else if kind == "MUSIC_VIDEO_TYPE_OFFICIAL_SOURCE_MUSIC" { value += 5 }
        let titleWords = words(fold(video.title))
        if titleWords.contains(where: { ["mv", "pv", "videoclip"].contains($0) })
            || hasPhrase(titleWords, ["music", "video"]) || hasPhrase(titleWords, ["official", "video"]) { value += 5 }
        // The artist's own channel (the producer's, the label's) uploads the real video.
        let gluedChannel = glued(channel)
        if artists.contains(where: { glued($0).count >= 3 && gluedChannel.hasPrefix(glued($0)) }) { value += 10 }
        let folded = fold(video.title)
        if titleWords.contains(where: { subtitleWords.contains($0) && !["eng", "english", "indo", "esp", "espanol", "rus"].contains($0) })
            || ["字幕", "자막"].contains(where: { folded.contains($0) }) { value -= 20 }
        // Fan edits move, but the artist's own video is better.
        if titleWords.contains(where: { ["mad", "amv", "mmd"].contains($0) }) { value -= 5 }
        let why = "score \(value)" + (strays.isEmpty ? "" : ", extra words \(strays.prefix(5).joined(separator: " "))")
        let needed = kind == "MUSIC_VIDEO_TYPE_OMV" ? 60 : 70
        guard value >= needed else { return no("weak match (\(why))") }
        return .success(Pick(video: video, score: value, why: why))
    }

    /// The videos that may become the song's Canvas, best first, and the ones turned down.
    public static func rank(_ videos: [Track], for song: Track) -> (picks: [Pick], rejected: [Rejection]) {
        var seen: Set<String> = [song.providerID]
        var picks: [Pick] = []
        var rejected: [Rejection] = []
        for video in videos where seen.insert(video.providerID).inserted {
            switch score(video, for: song) {
            case .success(let pick): picks.append(pick)
            case .failure(let rejection): rejected.append(rejection)
            }
        }
        if picks.isEmpty, isOtherSpeed(song) {
            for video in videos where video.providerID != song.providerID && !picks.contains(where: { $0.video.providerID == video.providerID }) {
                if case .success(let pick) = score(video, for: song, otherSpeed: true) { picks.append(pick) }
            }
        }
        if picks.isEmpty, let pick = officialFallback(videos, for: song) { picks.append(pick) }
        return (picks.sorted { $0.score > $1.score }, rejected)
    }

    /// When none fits well enough: the first official video by the song's artist that YouTube gives, which is mostly the
    /// right one (the chooser shows it on top, marked Official). Its length may differ more (a story before the music, a
    /// radio edit) and its name may lack the song's own extras ("Remastered", a translation); it still has to name the song
    /// with some of its words, and a live or remixed video for a studio song is still another version.
    public static func officialFallback(_ videos: [Track], for song: Track) -> Pick? {
        guard !isUpload(song), let main = song.artists.first.map({ words(fold($0.name)) }), !main.isEmpty else { return nil }
        let (base, _) = names(withoutCredits(song.title))
        let titleWords = base.filter { !junk.contains($0) }
        guard !titleWords.isEmpty else { return nil }
        let wanted = versions(song.title)
        for video in videos where video.providerID != song.providerID && video.extra["musicVideoType"] == "MUSIC_VIDEO_TYPE_OMV" {
            guard unusable(title: video.title, duration: video.duration) == nil, !isVisualizerChannel(video, for: song) else { continue }
            if !versions(video.title).subtracting(wanted).isEmpty { continue }
            if let a = video.duration, let b = song.duration, a > 0, b > 0, a - b < -45 || a - b > 300 { continue }
            let title = coreWords(video.title)
            let channel = words(fold(video.artists.map(\.name).joined(separator: " ")))
            let named = main.allSatisfy { found($0, in: title + channel) }
                || (glued(main).count >= 3 && glued(channel).hasPrefix(glued(main)))
            guard named else { continue }
            let hits = titleWords.count(where: { found($0, in: title) })
            guard hits * 2 >= titleWords.count, hits > 0 else { continue }
            return Pick(video: video, score: 59, why: "first official video (\(hits) of \(titleWords.count) words)")
        }
        return nil
    }

    /// The chooser's list: the videos that fit the song first, best first, then the rest as YouTube gave them.
    public static func sorted(_ videos: [Track], for song: Track) -> [Track] {
        let best = rank(videos, for: song).picks.map(\.video)
        let ids = Set(best.map(\.providerID))
        return best + videos.filter { !ids.contains($0.providerID) }
    }

    /// Whether the playing song is itself a video worth trying first (an official video, or an upload that isn't a
    /// lyric video or an hour-long loop); nil when it is, else why not.
    public static func ownVideoProblem(_ song: Track) -> String? {
        guard song.provider == .youtubeMusic, let kind = song.extra["musicVideoType"] else { return "not a video" }
        guard kind != "MUSIC_VIDEO_TYPE_ATV", kind != "MUSIC_VIDEO_TYPE_PODCAST_EPISODE" else { return "song without video" }
        return unusable(title: song.title, duration: song.duration)
    }
}
