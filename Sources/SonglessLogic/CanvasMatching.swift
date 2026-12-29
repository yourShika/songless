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

    /// A regular expression, compiled once.
    struct Pattern: @unchecked Sendable {
        private let regex: NSRegularExpression

        init(_ pattern: String) { regex = try! NSRegularExpression(pattern: pattern, options: .caseInsensitive) }

        func ranges(in text: String) -> [Range<String.Index>] {
            regex.matches(in: text, range: NSRange(text.startIndex..., in: text)).compactMap { Range($0.range, in: text) }
        }

        func replace(in text: String, with new: String) -> String {
            regex.stringByReplacingMatches(in: text, range: NSRange(text.startIndex..., in: text), withTemplate: new)
        }
    }

    private static let credit = #"(?:feat\.|ft\.|fit\.|prod\.(?:\s*by\b)?|(?:feat|ft|featuring|prod(?:uced)?\s+by)\b)"#
    private static let creditInBrackets = Pattern(#"[(\[]\s*"# + credit + #"[^)\]]*[)\]]"#)
    static let creditMark = Pattern(#"\s"# + credit)
    static let creditInTitle = Pattern(#"\s"# + credit + #".*?(?=\s[-–—]\s|[(\[|/／【]|$)"#)

    /// A title without who else is on it: "feat. X", "FIT. X, Y" (Polish), "(prod. by Z)". Videos name them in other
    /// ways or not at all. What follows after a dash or a bracket stays ("A ft. B - Song").
    static func withoutCredits(_ title: String) -> String {
        let bare = creditInTitle.replace(in: creditInBrackets.replace(in: title, with: " "), with: " ")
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
        let reason: String
        let words: Set<String>
        let phrases: [[String]]
        /// Matched anywhere in the folded title (CJK titles run words together); folded themselves.
        let parts: [String]

        init(reason: String, words: Set<String> = [], phrases: [[String]] = [], parts: [String] = []) {
            (self.reason, self.words, self.phrases, self.parts) = (reason, words, phrases, parts.map(CanvasMatching.fold))
        }

        func applies(folded: String, words titleWords: [String]) -> Bool {
            titleWords.contains { words.contains($0) } || phrases.contains { CanvasMatching.hasPhrase(titleWords, $0) }
                || parts.contains { folded.contains($0) }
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

    static let versionWords: Set<String> = Set(versionRules.flatMap(\.words)).union(["sped", "up", "speed", "off", "vocal"])
    static let versionParts: [String] = versionRules.flatMap(\.parts)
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

    /// Channel names glue words on: "AdoOfficial", "まふまふちゃんねる".
    static func glued(_ words: [String]) -> String {
        var name = words.joined()
        for suffix in ["vevo", "official", "music", "topic", "channel", "ch", fold("ちゃんねる"), fold("チャンネル")]
        where name.hasSuffix(suffix) && name.count > suffix.count + 2 {
            name.removeLast(suffix.count)
        }
        return name
    }

    static let uploadMarks = [" - ", " – ", " — ", "/", "／", "|", "｜", "【", "「", "『"]

    /// A video's title holds the artist too ("Artist - Song", "Song／Artist【MV】"): its words, not its uploader,
    /// say whose song it is.
    public static func isUpload(_ song: Track) -> Bool {
        let kind = song.extra["musicVideoType"]
        let uploaded = song.provider == .soundcloud
            || (song.provider == .youtubeMusic && kind != nil && kind != "MUSIC_VIDEO_TYPE_ATV" && kind != "MUSIC_VIDEO_TYPE_OMV")
        guard uploaded else { return false }
        return uploadMarks.contains { song.title.contains($0) }
    }

    // MARK: Search

    /// What to search for: an upload's title words; else the song's name, its version and the main artist.
    public static func query(for song: Track) -> String {
        query(for: song, versions: true)
    }

    /// The searches to try, one after the other until one finds a video: the song's own name; then, for a sped up or
    /// slowed song, the original (its picture fits just as well), else the title exactly as written, or its other reading when
    /// "One - Two" names nobody that is known.
    public static func queries(for song: Track) -> [String] {
        var seen = Set<String>()
        return [query(for: song), secondQuery(for: song)].filter { !$0.isEmpty && seen.insert(words(fold($0)).joined(separator: " ")).inserted }
    }

    /// Sped up or slowed, and nothing else: the same song at another speed.
    static func isOtherSpeed(_ song: Track) -> Bool {
        let kinds = versions(song.title)
        return !kinds.isEmpty && kinds.isSubset(of: ["sped up", "slowed"])
    }

    // MARK: Scoring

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

    /// Seconds within which a video whose name goes on ("Stay teledysk 2020") is still taken for the song.
    private static let sameLength: TimeInterval = 5

    /// How well `video` stands for `song` as its Canvas, or why it doesn't. With `otherSpeed`, the original's official video
    /// stands for a sped up or slowed song: the Canvas is silent.
    public static func score(_ video: Track, for song: Track, otherSpeed: Bool = false) -> Result<Pick, Rejection> {
        score(video, otherSpeed: otherSpeed, in: Pairs(song))
    }

    /// The videos taken apart for one song, each only once: the chooser asks about every one several times.
    private final class Pairs {
        let song: Track
        private var made: [Track: Pair] = [:]

        init(_ song: Track) { self.song = song }

        func of(_ video: Track) -> Pair {
            if let pair = made[video] { return pair }
            let pair = Pair(video, song)
            made[video] = pair
            return pair
        }
    }

    private static func score(_ video: Track, otherSpeed: Bool = false, in pairs: Pairs) -> Result<Pick, Rejection> {
        let song = pairs.song
        func no(_ why: String) -> Result<Pick, Rejection> { .failure(Rejection(video: video, why: why)) }
        let kind = video.extra["musicVideoType"]
        if kind == "MUSIC_VIDEO_TYPE_PODCAST_EPISODE" { return no("podcast") }
        if let why = unusable(title: video.title, duration: video.duration) { return no(why) }
        if isVisualizerChannel(video, for: song) { return no("visualizer") }
        if unusable(title: video.artists.map(\.name).joined(separator: " "), duration: nil) == "game play" { return no("game play") }
        let pair = pairs.of(video)
        let wanted = otherSpeed ? [] : pair.wanted, have = pair.have
        if otherSpeed, kind != "MUSIC_VIDEO_TYPE_OMV" { return no("other version, not official") }
        if wanted != have { return no("other version (\(wanted.symmetricDifference(have).sorted().joined(separator: ", ")))") }
        var difference: TimeInterval?
        if !otherSpeed, let a = video.duration, let b = song.duration, a > 0, b > 0 {
            difference = a - b
            // Videos run longer than the song (intros, outros, a story before the music); a shorter one is another cut.
            if a - b < -20 || a - b > 150 { return no("length \(a - b > 0 ? "+" : "")\(Int(a - b)) s") }
        }
        let fit = pair.fit()
        if let why = fit.why { return no(why) }
        // Nor is it when the name goes on and the length says nothing for it.
        if !pair.extras.isEmpty, otherSpeed || difference.map({ abs($0) > sameLength }) == true {
            return no("longer name (\(pair.extras.prefix(5).joined(separator: " ")))")
        }
        let strays = pair.strays
        var value = fit.value - 4 * min(strays.count, 5)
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
        let folded = fold(spelled(video.title))
        let titleWords = words(folded)
        if titleWords.contains(where: { ["mv", "pv", "videoclip"].contains($0) })
            || hasPhrase(titleWords, ["music", "video"]) || hasPhrase(titleWords, ["official", "video"]) { value += 5 }
        if pair.isChannel(of: fit.artists) { value += 10 }
        if titleWords.contains(where: { subtitleWords.contains($0) && !["eng", "english", "indo", "esp", "espanol", "rus"].contains($0) })
            || ["字幕", "자막"].contains(where: { folded.contains(fold($0)) }) { value -= 20 }
        // Fan edits move, but the artist's own video is better.
        if titleWords.contains(where: { ["mad", "amv", "mmd"].contains($0) }) { value -= 5 }
        let why = "score \(value)" + (strays.isEmpty ? "" : ", extra words \(strays.prefix(5).joined(separator: " "))")
        let needed = kind == "MUSIC_VIDEO_TYPE_OMV" ? 60 : 70
        guard value >= needed else { return no("weak match (\(why))") }
        return .success(Pick(video: video, score: value, why: why))
    }

    /// The videos that may become the song's Canvas, best first, and the ones turned down.
    public static func rank(_ videos: [Track], for song: Track) -> (picks: [Pick], rejected: [Rejection]) {
        rank(videos, in: Pairs(song))
    }

    private static func rank(_ videos: [Track], in pairs: Pairs) -> (picks: [Pick], rejected: [Rejection]) {
        let song = pairs.song
        var seen: Set<String> = [song.providerID]
        var picks: [Pick] = []
        var rejected: [Rejection] = []
        // The song plays from this very video and didn't say so (its kind was missing): nothing fits better. One that did say
        // so was tried before anything was searched.
        if ownVideoProblem(song) != nil, let own = videos.first(where: { $0.providerID == song.providerID && ownVideoProblem($0) == nil }) {
            picks.append(Pick(video: own, score: 1000, why: "the song's own video"))
        }
        for video in videos where seen.insert(video.providerID).inserted {
            switch score(video, in: pairs) {
            case .success(let pick): picks.append(pick)
            case .failure(let rejection): rejected.append(rejection)
            }
        }
        if picks.isEmpty, isOtherSpeed(song) {
            for video in videos where video.providerID != song.providerID && !picks.contains(where: { $0.video.providerID == video.providerID }) {
                if case .success(let pick) = score(video, otherSpeed: true, in: pairs) { picks.append(pick) }
            }
        }
        if picks.isEmpty, let pick = officialFallback(videos, in: pairs) { picks.append(pick) }
        return (picks.sorted { $0.score > $1.score }, rejected)
    }

    /// When none fits well enough: the first official video by the song's artist that YouTube gives, which is mostly the
    /// right one (the chooser shows it on top, marked Official). Its length may differ more (a story before the music, a
    /// radio edit) and its name may lack the song's own extras ("Remastered", a translation); it still has to name the song
    /// with most of its words and nothing else, and a live or remixed video for a studio song is still another version.
    public static func officialFallback(_ videos: [Track], for song: Track) -> Pick? { officialFallback(videos, in: Pairs(song)) }

    private static func officialFallback(_ videos: [Track], in pairs: Pairs) -> Pick? {
        let song = pairs.song
        guard !isUpload(song), !song.artists.isEmpty else { return nil }
        for video in videos where video.providerID != song.providerID && video.extra["musicVideoType"] == "MUSIC_VIDEO_TYPE_OMV" {
            guard unusable(title: video.title, duration: video.duration) == nil, !isVisualizerChannel(video, for: song) else { continue }
            let pair = pairs.of(video)
            if !pair.have.subtracting(pair.wanted).isEmpty { continue }
            if let a = video.duration, let b = song.duration, a > 0, b > 0, a - b < -45 || a - b > 300 { continue }
            if let half = pair.half() {
                return Pick(video: video, score: 59, why: "first official video (\(half.hits) of \(half.of) words)")
            }
        }
        return nil
    }

    // MARK: The chooser

    /// Where a video that is no pick stands in the chooser: the song at another length (1), as another recording or with its
    /// lyrics (2), somebody else's song of that name (3), everything else (4).
    private static func place(_ video: Track, in pairs: Pairs) -> Int {
        let pair = pairs.of(video), song = pairs.song
        let isSameKind = pair.wanted == pair.have && unusable(title: video.title, duration: nil) == nil
        if isSameKind, !pair.extras.isEmpty, abs((video.duration ?? 0) - (song.duration ?? 0)) > sameLength { return 4 }
        let fit = pair.fit()
        if fit.why == nil { return isSameKind ? 1 : 2 }
        return fit.isOthers ? 3 : 4
    }

    /// The chooser's list: the videos that fit the song first, best first; then its other videos, and the artist's other songs
    /// last, each as YouTube gave them.
    public static func sorted(_ videos: [Track], for song: Track) -> [Track] { sorted(videos, in: Pairs(song)) }

    private static func sorted(_ videos: [Track], in pairs: Pairs) -> [Track] {
        let best = rank(videos, in: pairs).picks.map(\.video)
        let ids = Set(best.map(\.providerID))
        let rest = videos.filter { !ids.contains($0.providerID) }.map { (place: place($0, in: pairs), video: $0) }
        return best + (1...4).flatMap { place in rest.filter { $0.place == place }.map(\.video) }
    }

    /// The chooser's search, sorted. Its own first words (`query(for:)`) that give no video of the song are followed by the
    /// second ones (`queries(for:)`), when the budget for extras has room and `isWanted` still says so; what the listener
    /// typed is searched for as it is.
    public static func search(_ wanted: String, for song: Track, isolation: isolated (any Actor)? = #isolation, isWanted: () -> Bool = { true },
                              with search: (String) async throws -> [Track]) async throws -> [Track] {
        var found = try await search(wanted)
        let all = queries(for: song), pairs = Pairs(song)
        if all.count > 1, wanted == all[0], rank(found, in: pairs).picks.isEmpty, !found.contains(where: { place($0, in: pairs) <= 2 }),
           isWanted(), YouTubeRequests.tryExtra(.canvas), let more = try? await search(all[1]) {
            // (When the second fails, the first answer still shows.)
            var seen = Set<String>()
            found = (found + more).filter { seen.insert($0.providerID).inserted }
        }
        return sorted(found, in: pairs)
    }

    /// Whether the playing song is itself a video worth trying first (an official video, or an upload that isn't a
    /// lyric video or an hour-long loop); nil when it is, else why not.
    public static func ownVideoProblem(_ song: Track) -> String? {
        guard song.provider == .youtubeMusic, let kind = song.extra["musicVideoType"] else { return "not a video" }
        guard kind != "MUSIC_VIDEO_TYPE_ATV", kind != "MUSIC_VIDEO_TYPE_PODCAST_EPISODE" else { return "song without video" }
        return unusable(title: song.title, duration: song.duration)
    }
}
