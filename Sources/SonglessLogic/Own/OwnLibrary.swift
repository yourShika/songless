import Foundation

/// A file that was read: what it says, and what it is called.
public struct OwnFile: Sendable {
    public var place: OwnPlace
    public var facts: OwnFacts
    /// Nil when `facts.problem` says why the file can't be a song.
    public var print: String?
    public var names: OwnNames.Guess

    /// Reads a file, off the main thread. Nil: it can't be read (any more), and nothing is known about it.
    /// - Parameters:
    ///   - fileName: with its ending.
    ///   - folder: made once from the music files directly in its folder.
    public init?(_ bytes: OwnBytes, place: OwnPlace, fileName: String, folder: OwnNames.Folder) {
        guard let read = OwnFacts.read(bytes, fileExtension: (fileName as NSString).pathExtension) else { return nil }
        self.place = place
        facts = read
        names = folder.guess(fileName)
        guard read.problem == nil else { return }
        print = OwnPrint.of(bytes, read)
        if print == nil {
            guard !bytes.failed else { return nil }
            facts.problem = .damaged
        }
    }

    init(place: OwnPlace, facts: OwnFacts, print: String?, names: OwnNames.Guess) {
        self.place = place
        self.facts = facts
        self.print = print
        self.names = names
    }
}

/// Where a song's picture comes from.
public enum OwnPicture: Hashable, Sendable {
    /// A file in `own-covers`.
    case file(String)
    case web(URL)
}

/// The listener's own files on this device (`own-files.json`, docs/own-files.md): the folders, what is known about each
/// song, what was removed and refused. A value: the app keeps it on the main actor and writes a copy a moment after a change
/// (`encoded`, with `SafeJSONFile`). It never touches a file of the listener's; opening them is the app's part.
/// Port: windows/src/OpenMusic.Core/Library/Own/OwnLibrary.cs; both run Fixtures/own-files.json and own-search.json.
public struct OwnLibrary: Sendable {
    /// Beyond that nothing is pushed out: new files are `OwnOutcome.full`, and the app says so.
    public static let maxSongs = 20_000

    public private(set) var roots: [OwnRoot] = []
    public private(set) var songs = OwnSongs()
    private let texts = OwnSearchTexts()

    public init() {}

    // MARK: The file

    private struct File: Encodable { var hidden: [String], refused: [OwnRefused], roots: [OwnRoot], songs: [OwnSong], version = 1 }

    private struct Read: Decodable {
        var library = OwnLibrary()
        var skipped = 0
        private enum CodingKeys: String, CodingKey { case hidden, refused, roots, songs }

        init(from decoder: any Decoder) throws {
            let c = try decoder.container(keyedBy: CodingKeys.self)
            var left = 0
            /// Entry by entry: one that can't be read costs only itself.
            func list<Value: Decodable>(_ key: CodingKeys) -> [Value] {
                let all: [LenientEntry<Value>] = c.maybe(key) ?? []
                let read = all.compactMap(\.value)
                left += all.count - read.count
                return read
            }
            library.roots = list(.roots)
            let songs: [OwnSong.Entry] = list(.songs)
            for entry in songs {
                left += entry.skipped
                if library.songs.find(entry.song.id) == nil { library.songs.put(entry.song) } else { left += 1 }
            }
            for id: String in list(.hidden) { library.songs.hide(id) }
            for refused: OwnRefused in list(.refused) { library.songs.refuse(refused) }
            skipped = left
        }
    }

    /// Reads the file, as `SafeJSONFile.read` wants it: how many entries were left out, and an error when it isn't one.
    public static func decode(_ data: Data) throws -> (value: OwnLibrary, skipped: Int) {
        let read = try JSONDecoder().decode(Read.self, from: data)
        return (read.library, read.skipped)
    }

    public func encoded() throws -> Data {
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.sortedKeys, .withoutEscapingSlashes]
        return try encoder.encode(File(hidden: songs.hidden.sorted(), refused: songs.refused, roots: roots, songs: songs.all))
    }

    // MARK: Songs

    /// The songs Your Files shows: not the hidden ones, and none whose folder was taken out. Missing ones are among them.
    public var shown: [OwnSong] { songs.all.filter(isShown) }

    /// The songs under Hidden.
    public var hidden: [OwnSong] { songs.all.filter { songs.isHidden($0.id) } }

    private func isShown(_ song: OwnSong) -> Bool { !song.places.isEmpty && !songs.isHidden(song.id) }

    /// What is known about a song (its `Track.id`); nil: this device never had it.
    public func song(_ id: String) -> OwnSong? { songs.find(id) }

    /// The song as playlists and the queue hold it.
    public func track(_ id: String) -> Track? { song(id)?.track }

    /// Tests: an entry as it is.
    mutating func take(_ song: OwnSong) { songs.put(song) }

    // MARK: Folders

    public mutating func addRoot(_ root: OwnRoot) {
        if let i = roots.firstIndex(where: { $0.id == root.id }) { roots[i] = root } else { roots.append(root) }
    }

    /// Takes a folder out (`OwnScan.remove`). The files stay as they are.
    public mutating func removeRoot(_ id: String) {
        OwnScan.remove(&songs, root: id)
        roots.removeAll { $0.id == id }
    }

    /// At launch, when all folders are known: a file that was still being read while its folder was taken out left its song in
    /// no folder, where nothing would ever look for it.
    public mutating func dropLost() { OwnScan.keep(&songs, roots: Set(roots.map(\.id))) }

    // MARK: Checking

    /// What a check has to do (`OwnScan.plan`). Songs whose file is back are back at once, and files only in the cloud are on
    /// the list of refused ones. Each file in `OwnPlan.read` goes through `add` or `refuse`, then `settle`.
    public mutating func check(_ found: [OwnFound], again: Bool = false) -> OwnPlan {
        let plan = OwnScan.plan(songs, found, again: again)
        for id in plan.back { setState(id, .ok) }
        for place in plan.cloud { songs.refuse(OwnRefused(place, why: .cloud)) }
        for place in plan.left { songs.forget(place) }
        return plan
    }

    /// The end of a check: what is gone leaves its songs.
    public mutating func settle(_ plan: OwnPlan) { OwnScan.settle(&songs, gone: plan.gone) }

    /// Takes in a file that was read. One that can't be a song goes on the list of refused ones.
    /// - Parameters:
    ///   - byHand: the listener added exactly this file.
    ///   - now: Unix seconds.
    /// - Returns: what became of it and the song's id; nil: it was refused.
    @discardableResult
    public mutating func add(_ file: OwnFile, byHand: Bool = false, now: Int64) -> (outcome: OwnOutcome, id: String)? {
        guard file.facts.problem == nil, let print = file.print else {
            switch file.facts.problem {
            case .protected: refuse(file.place, .protected)
            case .unsupported: refuse(file.place, .unsupported)
            case .damaged, nil: refuse(file.place, .damaged)
            }
            return nil
        }
        // A copy's tags count only when nothing better is here.
        let had = songs.with(print: print) ?? songs.find(OwnSong.idPrefix + print)
        let isMain = had.map { !$0.isHere || $0.places[0].key == file.place.key } ?? true
        let (outcome, id) = OwnScan.join(&songs, file.place, print: print, format: file.facts.format, seconds: file.facts.seconds,
                                         title: file.facts.tags.title, byHand: byHand)
        if outcome != .full, isMain {
            change(id) {
                $0.take(file.facts, file.names)
                if outcome == .new { $0.added = now }
            }
        }
        return (outcome, id)
    }

    /// A file that can't be a song, or not now. A song that had only this file says so by its state.
    public mutating func refuse(_ place: OwnPlace, _ why: OwnRefused.Reason) {
        guard let song = songs.at(place) else { return songs.refuse(OwnRefused(place, why: why)) }
        let state: OwnSong.State
        switch why {
        // It may well be the same file still: nothing is known about it.
        case .noAccess, .cloud: return
        case .protected: state = .protected
        case .damaged: state = .damaged
        case .unsupported: state = .unsupported
        }
        if song.places.count > 1 {
            OwnScan.leave(&songs, song, place)
            songs.refuse(OwnRefused(place, why: why))
        } else {
            change(song.id) { ($0.places, $0.state) = ([place], state) }
        }
    }

    /// Folders whose files name no album: the folder is the album then (`OwnNames.album`).
    /// - Parameters:
    ///   - folder: the folder's name.
    ///   - isRoot: the folder the listener chose itself.
    ///   - ids: the songs directly in it.
    public mutating func nameAlbum(folder: String, isRoot: Bool, songs ids: some Sequence<String>) {
        let there = ids.compactMap(songs.find)
        guard let album = OwnNames.album(folder: folder, isRoot: isRoot, albums: []), there.allSatisfy({ $0.album == nil || $0.album == album }) else { return }
        for song in there where song.album == nil { change(song.id) { $0.album = album } }
    }

    // MARK: One song

    /// Remove from Songless: the song isn't shown any more. Its file stays as it is.
    public mutating func hide(_ ids: some Sequence<String>) { for id in ids { songs.hide(id) } }

    /// Shows hidden songs again.
    public mutating func show(_ ids: some Sequence<String>) { for id in ids { songs.show(id) } }

    public mutating func setState(_ id: String, _ state: OwnSong.State) { change(id) { $0.state = state } }
    public mutating func setLoudness(_ id: String, _ loudness: Double?) { change(id) { $0.loudness = loudness } }
    /// - Parameter cover: the picture's file in `own-covers`.
    public mutating func setCover(_ id: String, _ cover: String?) { change(id) { $0.cover = cover } }

    /// Where the lyrics are now; nil: nowhere.
    public mutating func setText(_ id: String, _ text: String?) {
        change(id) {
            $0.text = text
            if text != nil { $0.textLooked = nil }
        }
    }

    /// LRCLIB had nothing.
    public mutating func setTextLooked(_ id: String, now: Int64) { change(id) { $0.textLooked = now } }

    /// Title and artists as the match has them; nil: the file's again.
    public mutating func setNames(_ id: String, _ names: OwnSong.Names?) { change(id) { $0.names = names } }

    /// The match; nil: none, and it may be looked for again. What was only suggested goes.
    public mutating func setLink(_ id: String, _ link: OwnMatch?) { change(id) { ($0.link, $0.looked, $0.maybe) = (link, nil, []) } }

    /// What `OwnMatching.ask` found without a sure answer. When a service didn't answer (`isLooked` false) the suggestions are
    /// kept all the same, and it is asked again the next time.
    public mutating func setLooked(_ id: String, _ answer: OwnAnswer, now: Int64) {
        change(id) {
            if answer.isLooked { $0.looked = now }
            $0.maybe = answer.maybe.prefix(OwnMatching.maxMaybe).map(OwnSuggestion.init)
        }
    }

    private mutating func change(_ id: String, _ change: (inout OwnSong) -> Void) {
        guard var song = songs.find(id) else { return }
        change(&song)
        songs.put(song)
    }

    // MARK: Pictures

    /// The picture of a song: its file's own, else its match's, else that of another song of the album. Nil: a placeholder.
    public func picture(of id: String) -> OwnPicture? {
        guard let song = song(id) else { return nil }
        func own(_ song: OwnSong) -> OwnPicture? {
            song.cover.map(OwnPicture.file) ?? song.link?.song?.artwork?.webURL(minPixels: 600).map(OwnPicture.web)
        }
        return own(song) ?? OwnMatching.albumKey(song).flatMap { songs.album($0).lazy.compactMap(own).first }
    }

    // MARK: Search

    /// The songs with every word of the text in title, artists, album and album artist together (a guessed song's also in the
    /// file's name): first those with every word in their title, each the last added first.
    public func search(_ text: String) -> [OwnSong] {
        let words = OwnSearchTexts.fold(text).split(whereSeparator: \.isWhitespace)
        guard !words.isEmpty else { return [] }
        var inTitle: [(song: OwnSong, at: Int)] = [], others = inTitle
        for (at, song) in songs.all.enumerated() where isShown(song) {
            let (title, all) = texts.of(song) { place in roots.first { $0.id == place.root }?.name }
            guard words.allSatisfy(all.contains) else { continue }
            if words.allSatisfy(title.contains) { inTitle.append((song, at)) } else { others.append((song, at)) }
        }
        return [inTitle, others].flatMap { $0.sorted { ($0.song.added, $0.at) > ($1.song.added, $1.at) }.map(\.song) }
    }
}

/// What songs are found by, folded: that takes far longer than looking, and each letter typed asks again.
private final class OwnSearchTexts: @unchecked Sendable {
    private let lock = NSLock()
    private var known: [String: (song: OwnSong, title: String, all: String)] = [:]

    static func fold(_ text: String) -> String { text.folding(options: [.caseInsensitive, .diacriticInsensitive], locale: nil).lowercased() }

    /// - Parameter rootName: for a root that is a single file: its name.
    func of(_ song: OwnSong, rootName: (OwnPlace) -> String?) -> (title: String, all: String) {
        lock.lock()
        defer { lock.unlock() }
        if let known = known[song.id], known.song == song { return (known.title, known.all) }
        let files = song.isGuessed ? song.places.compactMap { $0.fileName ?? rootName($0) } : []
        let all = [song.shownTitle] + song.shownArtists + [song.album, song.albumArtist].compactMap(\.self) + files
        let texts = (Self.fold(song.shownTitle), Self.fold(all.joined(separator: "\n")))
        known[song.id] = (song, texts.0, texts.1)
        return texts
    }
}
