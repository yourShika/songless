import Foundation

/// The controls a songless:// link can carry, for the Shortcuts app ("Open URL"), the Action Button, a widget, the
/// Stream Deck or a desktop shortcut. Windows: `SonglessCommand.cs`; the cases of both are
/// Tests/SonglessLogicTests/Fixtures/songless-commands.json.
public enum SonglessCommand: Hashable, Sendable {
    public enum Transport: String, Sendable { case play, pause, toggle, next, previous }
    /// What a switch is set to: on, off, or the opposite of what it is.
    public enum Switch: String, Sendable { case on, off, toggle }
    public enum Shuffle: String, Sendable { case on, off, discover, toggle }
    public enum Repeat: String, Sendable { case off, all, one, toggle }
    public enum Sleep: Hashable, Sendable {
        case minutes(Double)
        case endOfSong
        case off
        /// The length chosen last in the app.
        case lastLength
    }

    case control(Transport)
    case like
    /// A Songless playlist by its name.
    case playlist(name: String, shuffle: Bool)
    /// A Spotify, YouTube or SoundCloud link.
    case open(url: String)
    case sleep(Sleep)
    case liked(shuffle: Bool)
    case downloads(shuffle: Bool)
    /// Today's Your Mix.
    case yourMix(shuffle: Bool)
    /// The song in the player, else the newest place of Continue Listening.
    case continueListening
    /// Songs like the one that's playing.
    case radio
    case shuffle(Shuffle)
    case repeating(Repeat)
    case flow(Switch)
    /// Private Session; `hours` ends it by itself.
    case privateSession(Switch, hours: Double?)
    /// A playlist by its name: one on `service`, or without one a Songless playlist first, then the services'.
    case mix(name: String, service: ProviderID?, shuffle: Bool)
    /// The search page with these words.
    case search(String)
    /// The best match for these words plays.
    case playSearch(String)
    /// Auto mode (iPhone only).
    case autoMode

    /// The command in `link`, or nil when it isn't one (pairing and sign-in links aren't) or a value makes no sense.
    public static func parse(_ link: URL) -> SonglessCommand? {
        guard let scheme = link.scheme?.lowercased(), scheme == "songless" || scheme == "openmusic",
              let command = link.host()?.lowercased() else { return nil }
        let components = URLComponents(url: link, resolvingAgainstBaseURL: false)
        let items = components?.queryItems ?? []
        func raw(_ name: String) -> String? { items.first { $0.name == name }?.value }
        // A plus is a space in the new commands, as in a web address (a real one is written %2B).
        var plain = URLComponents()
        plain.percentEncodedQuery = components?.percentEncodedQuery?.replacingOccurrences(of: "+", with: "%20")
        let spaced = plain.queryItems ?? []
        func value(_ name: String) -> String? {
            spaced.first { $0.name == name }?.value?.trimmingCharacters(in: .whitespacesAndNewlines)
        }
        let shuffled = raw("shuffle") == "1"
        switch command {
        case "play":
            if let q = value("q"), !q.isEmpty { return .playSearch(q) }
            return .control(.play)
        case "resume": return .control(.play)
        case "pause": return .control(.pause)
        case "toggle", "playpause": return .control(.toggle)
        case "next": return .control(.next)
        case "previous", "back": return .control(.previous)
        case "like": return .like
        case "playlist": return .playlist(name: raw("name") ?? "", shuffle: shuffled)
        case "open": return raw("url").flatMap { $0.isEmpty ? nil : .open(url: $0) }
        case "sleep": return sleep(minutes: value("minutes"), end: value("end")).map(SonglessCommand.sleep)
        case "liked": return .liked(shuffle: shuffled)
        case "downloads": return .downloads(shuffle: shuffled)
        case "yourmix": return .yourMix(shuffle: shuffled)
        case "continue": return .continueListening
        case "radio": return .radio
        case "shuffle":
            if value("on")?.lowercased() == "discover" { return .shuffle(.discover) }
            return onOff(value("on")).flatMap { Shuffle(rawValue: $0.rawValue) }.map(SonglessCommand.shuffle)
        case "repeat":
            guard let mode = value("mode")?.lowercased(), !mode.isEmpty else { return .repeating(.toggle) }
            return Repeat(rawValue: mode).map(SonglessCommand.repeating)
        case "flow": return onOff(value("on")).map(SonglessCommand.flow)
        case "private":
            guard let on = onOff(value("on")) else { return nil }
            guard let text = value("hours"), !text.isEmpty else { return .privateSession(on, hours: nil) }
            guard let hours = number(text), hours > 0 else { return nil }
            return .privateSession(on, hours: min(hours, 24 * 7))
        case "mix":
            guard let name = value("name"), !name.isEmpty else { return nil }
            guard let service = value("service"), !service.isEmpty else { return .mix(name: name, service: nil, shuffle: shuffled) }
            return Self.service(service).map { .mix(name: name, service: $0, shuffle: shuffled) }
        case "search": return value("q").flatMap { $0.isEmpty ? nil : .search($0) }
        case "auto": return .autoMode
        default: return nil
        }
    }

    /// minutes=30, minutes=0 or minutes=off turns it off, end=song waits for the song's end; nothing is the length
    /// chosen last.
    private static func sleep(minutes: String?, end: String?) -> Sleep? {
        if end?.lowercased() == "song" { return .endOfSong }
        guard let minutes, !minutes.isEmpty else { return .lastLength }
        if onOff(minutes) == .off { return .off }
        guard let length = number(minutes), length > 0 else { return nil }
        return .minutes(min(max(length, 1), 24 * 60))
    }

    /// 1, on, true, yes; 0, off, false, no; toggle or nothing. Nil for anything else.
    private static func onOff(_ text: String?) -> Switch? {
        switch text?.lowercased() ?? "" {
        case "1", "on", "true", "yes": .on
        case "0", "off", "false", "no": .off
        case "", "toggle": .toggle
        default: nil
        }
    }

    private static func number(_ text: String) -> Double? {
        // Digits with one point or comma: nothing a Double would read differently elsewhere ("1e3", "inf").
        guard text.allSatisfy({ ("0"..."9").contains($0) || $0 == "." || $0 == "," }) else { return nil }
        return Double(text.replacingOccurrences(of: ",", with: "."))
    }

    /// spotify, youtube (also youtubemusic, ytmusic, yt) or soundcloud (sc).
    public static func service(_ name: String) -> ProviderID? {
        switch name.lowercased().filter({ $0.isLetter }) {
        case "spotify": .spotify
        case "youtube", "youtubemusic", "ytmusic", "yt": .youtubeMusic
        case "soundcloud", "sc": .soundcloud
        default: nil
        }
    }

    /// A title named `name` among `titles`: the same name (any case) first, else the first that contains it.
    public static func match(_ name: String, in titles: [String]) -> Int? {
        if let same = titles.firstIndex(where: { $0.compare(name, options: .caseInsensitive) == .orderedSame }) { return same }
        guard !name.isEmpty else { return nil }
        return titles.firstIndex { $0.range(of: name, options: .caseInsensitive) != nil }
    }

    // MARK: Help

    /// A link and what it does (an English text, also its key in the translations).
    public struct Help: Hashable, Sendable {
        public let link: String
        public let what: String
    }

    /// The links the help page lists, in its sections: controls, what to play, switches.
    public static let help: [[Help]] = [
        [
            Help(link: "songless://toggle", what: "Play or pause"),
            Help(link: "songless://play", what: "Play"),
            Help(link: "songless://pause", what: "Pause"),
            Help(link: "songless://next", what: "Next song"),
            Help(link: "songless://previous", what: "Previous song"),
            Help(link: "songless://like", what: "Like the song that's playing"),
        ],
        [
            Help(link: "songless://playlist?name=Road%20Trip", what: "Play a Songless playlist by name (add &shuffle=1 to shuffle)"),
            Help(link: "songless://mix?name=Road%20Trip&service=spotify", what: "Play a playlist from your library by name (service: spotify, youtube or soundcloud)"),
            Help(link: "songless://liked?shuffle=1", what: "Play your liked songs shuffled"),
            Help(link: "songless://downloads?shuffle=1", what: "Play your downloads shuffled"),
            Help(link: "songless://yourmix", what: "Play Your Mix"),
            Help(link: "songless://continue", what: "Go on with the last song, album or playlist"),
            Help(link: "songless://play?q=Bohemian%20Rhapsody", what: "Search and play the best match"),
            Help(link: "songless://radio", what: "Start a radio from the song that's playing"),
            Help(link: "songless://resume", what: "Go on where you stopped"),
            Help(link: "songless://open?url=", what: "Open a Spotify, YouTube or SoundCloud link (put the link after url=)"),
            Help(link: "songless://search?q=Queen", what: "Search"),
        ],
        [
            Help(link: "songless://sleep?minutes=30", what: "Sleep timer (minutes=off turns it off, end=song waits for the end of the song)"),
            Help(link: "songless://shuffle?on=1", what: "Shuffle on (0: off, discover: Shuffle & Discover)"),
            Help(link: "songless://repeat?mode=all", what: "Repeat (off, all or one)"),
            Help(link: "songless://flow?on=1", what: "Flow on (0: off)"),
            Help(link: "songless://private?on=1", what: "Private Session on (0: off, &hours=2: for two hours)"),
        ],
    ]
}

extension SonglessCommand {
    /// Whether it ends with music playing. An action that runs it in the background (the iPhone's widget and Control
    /// Center buttons) then waits until a song sounds: iOS puts the app to sleep again soon after the action returns, and a
    /// song still loading then never starts. `wasPlaying`: whether music played before, since Play/Pause then pauses.
    public func startsMusic(wasPlaying: Bool) -> Bool {
        switch self {
        case .control(let transport): transport == .toggle ? !wasPlaying : transport != .pause
        case .playlist, .open, .liked, .downloads, .yourMix, .continueListening, .radio, .mix, .playSearch: true
        case .like, .sleep, .shuffle, .repeating, .flow, .privateSession, .search, .autoMode: false
        }
    }
}
