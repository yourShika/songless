import Foundation
import Observation
import OpenMusicCore
import UIKit

/// Smart Downloads (off by default; Windows: SmartDownloader.cs): keeps what plays next, the songs played most, Your Mix,
/// the newest likes and chosen playlists offline, up to a limit (`SmartDownloads` decides). One song at a time with minutes
/// in between, only on Wi-Fi without Low Data Mode, only while charging or with enough battery, and after YouTube's bot
/// check only hours later. When space is needed, only songs it saved itself go. It works while the app runs, also in the
/// background with music; a song that has begun is fetched to the end by iOS.
@MainActor
@Observable
final class SmartDownloader {
    enum State: Equatable {
        case off, offline, cellular, battery, busy, upToDate, nothing, noSpace
        case botCheck(Date), resting(Date), waiting(Date?), loading(String)
    }

    enum Key {
        static let on = "downloads.smart", limit = "downloads.smartLimit", sources = "downloads.smartSources", playlists = "downloads.smartPlaylists"
    }

    private struct SongList: Codable {
        var at: Double
        var tracks: [Track]
    }

    private static let listAge: Double = 12 * 3600, listRetry: Double = 3600
    /// The newest songs of a playlist that are kept in mind.
    private static let listSongs = 1000

    private(set) var record = SmartDownloads.Record()
    private(set) var state = State.off

    var isOn = UserDefaults.standard.bool(forKey: Key.on) {
        didSet {
            guard isOn != oldValue else { return }
            UserDefaults.standard.set(isOn, forKey: Key.on)
            if !runs { center?.dropSmart() }
            watch()
        }
    }

    /// What the songs may take, in GB.
    var limit = SmartDownloads.limit(UserDefaults.standard.object(forKey: Key.limit) as? Int) {
        didSet {
            guard limit != oldValue else { return }
            UserDefaults.standard.set(limit, forKey: Key.limit)
            settingsChanged()
        }
    }

    private(set) var sources = SmartDownloads.Source.read(UserDefaults.standard.stringArray(forKey: Key.sources))

    private(set) var playlists = SmartDownloader.savedPlaylists()

    var limitBytes: Int64 { Int64(limit) * 1_000_000_000 }

    @ObservationIgnored private weak var center: DownloadCenter?
    @ObservationIgnored private weak var model: AppModel?
    @ObservationIgnored private var loop: Task<Void, Never>?
    @ObservationIgnored private var stepping = false
    /// Nothing changes before: which songs are wanted isn't worked out again, and this is what's the matter.
    @ObservationIgnored private var quiet: (until: Double, state: State) = (0, .upToDate)
    /// Songs went because they had to: the disk may take a moment to show it.
    @ObservationIgnored private var trimmedAt: Double = 0
    @ObservationIgnored private var lists: [String: SongList]?
    /// Lists that couldn't be loaded, and when they're asked for again.
    @ObservationIgnored private var listRetry: [String: Double] = [:]
    @ObservationIgnored private let file = DownloadStore.shared.fileURL("smart-downloads.json")
    @ObservationIgnored private let listsFile = DownloadStore.shared.fileURL("smart-downloads-lists.json")
    /// The record couldn't be opened (the iPhone still locked after a restart): it is left as it is until the next launch.
    @ObservationIgnored private var isBlocked = false

    private static var now: Double { Date().timeIntervalSince1970 }

    init() {
        let read = SafeJSONFile.read(file) { (try JSONDecoder().decode(SmartDownloads.Record.self, from: $0), 0) }
        if let saved = read.value { record = saved }
        isBlocked = read.problem?.savesBlocked == true
        if let problem = read.problem { diag("downloads", "smart: \(problem.file) couldn't be read: \(problem.error)") }
    }

    // MARK: Settings

    func set(_ source: SmartDownloads.Source, _ on: Bool) {
        sources = SmartDownloads.Source.allCases.filter { $0 == source ? on : sources.contains($0) }
        UserDefaults.standard.set(sources.map(\.rawValue), forKey: Key.sources)
        settingsChanged()
    }

    func set(_ playlists: [KeptReference]) {
        var seen: Set<String> = []
        self.playlists = playlists.filter { seen.insert($0.key).inserted }
        UserDefaults.standard.set(try? JSONEncoder().encode(self.playlists), forKey: Key.playlists)
        settingsChanged()
    }

    /// The smart playlists that are kept downloaded: their songs come and go, so they are saved this way, also while the
    /// listener has Smart Downloads off. Not a deleted one, which keeps its rules while it can come back.
    private var keptSmart: [UUID] {
        guard let center, let model else { return [] }
        return center.kept.compactMap(\.mix).filter { model.mixes.mix($0) != nil && !model.lists.takesSongs($0) && model.lists.canStayDownloaded($0) }
    }

    /// There is something to save: it's on, or a smart playlist is kept downloaded.
    var runs: Bool { isOn || !keptSmart.isEmpty }

    /// A collection is kept downloaded or no more, or a kept playlist has other songs.
    func keptChanged() {
        guard center != nil else { return }
        if !keptSmart.isEmpty { quiet.until = 0 }
        guard runs != (loop != nil) else { return }
        if !runs { center?.dropSmart() }
        watch()
    }

    /// The settings as a restored backup wrote them; its playlists join the ones here.
    func restore(_ defaults: UserDefaults) {
        limit = SmartDownloads.limit(defaults.object(forKey: Key.limit) as? Int)
        sources = SmartDownloads.Source.read(defaults.stringArray(forKey: Key.sources))
        isOn = defaults.bool(forKey: Key.on)
        settingsChanged()
    }

    private static func savedPlaylists() -> [KeptReference] {
        UserDefaults.standard.data(forKey: Key.playlists).flatMap { try? JSONDecoder().decode([KeptReference].self, from: $0) } ?? []
    }

    private func settingsChanged() {
        quiet.until = 0
        trimmedAt = 0
        look()
    }

    /// Looks at once what is to do now.
    func look() { Task { await step() } }

    // MARK: What is there

    func isSmart(_ track: Track) -> Bool { record.songs.contains(DownloadCenter.songID(track)) }

    /// The songs saved this way, oldest first.
    var songs: [DownloadedSong] { record.songs.compactMap { DownloadStore.shared.song($0) } }

    // MARK: What the listener does

    /// The listener (or Download Liked Songs, Keep Downloaded) wants these: they stay, whatever the limit.
    func claim(_ tracks: some Sequence<Track>) {
        guard !record.songs.isEmpty || !record.declined.isEmpty else { return }
        guard record.claim(tracks.map(DownloadCenter.songID)) else { return }
        quiet.until = 0
        save()
    }

    /// The listener removed these downloads or stopped this one: not again by themselves.
    func decline(_ ids: [String]) {
        let ids = runs ? ids : ids.filter(Set(record.songs).contains)
        guard !ids.isEmpty else { return }
        for id in ids { record.decline(id) }
        quiet.until = 0
        save()
    }

    /// Cancel All, Remove All: nothing starts by itself for an hour.
    func rest(removed: Bool = false) {
        guard runs || !record.songs.isEmpty else { return }
        if removed { record.songs = [] }
        record.rest(SmartDownloads.stopRest, now: Self.now)
        save()
    }

    /// Removes every song saved this way and turns it off; smart playlists aren't kept downloaded any more.
    func removeAll() {
        for id in keptSmart { center?.stopKeeping(.mix(id)) }
        isOn = false
        center?.evict(record.songs)
        record.songs = []
        save()
    }

    // MARK: What became of a song

    func finished(_ id: String) {
        record.saved(id)
        save()
    }

    enum Failure {
        case botCheck
        /// The song can't be saved: no copy, removed, age-restricted.
        case lasting
        /// The connection or the service: not the song's fault.
        case passing
    }

    func failed(_ id: String, _ why: Failure) {
        switch why {
        case .botCheck: record.rest(SmartDownloads.botRest, now: Self.now)
        case .lasting: record.fail(id, lasting: true, now: Self.now)
        case .passing: record.fail(id, lasting: false, now: Self.now)
        }
        save()
    }

    private func save() {
        guard !isBlocked, let data = try? JSONEncoder().encode(record) else { return }
        try? SafeJSONFile.write(data, to: file, options: [.completeFileProtectionUntilFirstUserAuthentication])
    }

    // MARK: Running

    /// Once the services restored their sign-ins.
    func start(center: DownloadCenter, model: AppModel) {
        self.center = center
        self.model = model
        // Songs that went another way aren't remembered, unless the list of downloads couldn't be read in full: theirs may
        // be back at the next launch.
        let here = record.songs.filter { DownloadStore.shared.song($0) != nil }
        if here.count != record.songs.count, DownloadStore.shared.loadProblem == nil {
            record.songs = here
            save()
        }
        watch()
    }

    private func watch() {
        guard center != nil else { return }
        loop?.cancel()
        loop = nil
        UIDevice.current.isBatteryMonitoringEnabled = runs
        guard runs else {
            state = .off
            return
        }
        loop = Task { [weak self] in
            while !Task.isCancelled {
                await self?.step()
                try? await Task.sleep(for: .seconds(60))
            }
        }
    }

    private var isBotCheck: Bool { if case .botCheck = state { true } else { false } }

    private func say(_ new: State) {
        if state != new { state = new }
    }

    /// Why nothing may be loaded now, if so.
    private func hold(_ center: DownloadCenter) -> State? {
        if !center.isOnline { return .offline }
        if center.isMetered { return .cellular }
        let device = UIDevice.current
        if !SmartDownloads.batteryAllows(level: device.batteryLevel < 0 ? nil : Double(device.batteryLevel),
                                         charging: device.batteryState == .charging || device.batteryState == .full,
                                         saving: ProcessInfo.processInfo.isLowPowerModeEnabled) { return .battery }
        if let until = YouTubeBotCheck.pausedUntil { return .botCheck(until) }
        return nil
    }

    private func step() async {
        guard runs, !stepping, let center, let model else { return }
        stepping = true
        defer { stepping = false }
        await trim(center, model)
        guard runs else { return }
        if let held = hold(center) {
            // The song that is loading stops, too: its requests may not use this network, and would keep a place in the line.
            if held == .battery || held == .cellular { center.dropSmart() }
            if case .botCheck = held, !isBotCheck {
                // Whoever met it: a song that hasn't begun isn't asked for, and the next one only hours later.
                center.dropSmart(onlyWaiting: true)
                record.rest(SmartDownloads.botRest, now: Self.now)
                save()
            }
            return say(held)
        }
        if let first = center.waiting.first {
            return say(center.isLoadingSmart ? .loading(first.displayTitle) : .busy)
        }
        // A list a time: a few pages every minute at the most.
        if let due = duePlaylist() {
            if state == .off { say(.waiting(nil)) }
            await load(due, center)
            guard runs, hold(center) == nil, center.waiting.isEmpty else { return }
        }
        let now = Self.now, next = record.next(isFull: false)
        if next > now {
            let at = Date(timeIntervalSince1970: next)
            return say((record.restUntil ?? 0) > now ? .resting(at) : .waiting(at))
        }
        guard quiet.until <= now else { return say(quiet.state) }
        let wanted = await wanted(model), free = await Self.freeBytes()
        guard runs, hold(center) == nil, center.waiting.isEmpty else { return }
        guard !wanted.order.isEmpty else { return say(.nothing) }
        let plan = SmartDownloads.plan(order: wanted.order, smart: sizes, manual: Set(center.songs.map(\.id)).subtracting(record.songs),
                                       held: held(model), limit: limitBytes, free: free)
        let later = record.next(isFull: true)
        if plan.isFull, later > now {
            quiet = (later, .waiting(Date(timeIntervalSince1970: later)))
            return say(quiet.state)
        }
        remove(plan.remove, center, for: plan.isFull ? "another" : "the limit")
        guard let id = plan.load, let track = wanted.songs[id] else {
            quiet = (now + 600, plan.noSpace ? .noSpace : .upToDate)
            return say(quiet.state)
        }
        record.startedAt = now
        save()
        say(.loading(track.displayTitle))
        center.startSmart(track)
    }

    /// What has to go at once does, whatever saving waits for: the limit was lowered, or the disk is filling up.
    private func trim(_ center: DownloadCenter, _ model: AppModel) async {
        let now = Self.now
        guard !record.songs.isEmpty, trimmedAt > now || now - trimmedAt > 300 else { return }
        let free = await Self.freeBytes()
        guard SmartDownloads.isOver(smart: sizes, held: held(model), limit: limitBytes, free: free) else { return }
        let wanted = await wanted(model)
        guard runs else { return }
        trimmedAt = now
        remove(SmartDownloads.surplus(order: wanted.order, smart: sizes, held: held(model), limit: limitBytes, free: free), center, for: "the limit")
    }

    private var sizes: [SmartDownloads.Song] { songs.map { SmartDownloads.Song(id: $0.id, bytes: $0.bytes) } }

    private func remove(_ ids: [String], _ center: DownloadCenter, for what: String) {
        guard !ids.isEmpty else { return }
        for id in ids { record.dropped(id) }
        save()
        center.evict(ids)
        diag("downloads", "smart: \(ids.count) song(s) removed for \(what)")
    }

    /// The songs that play now or next: their files stay.
    private func held(_ model: AppModel) -> Set<String> {
        Set(([model.player.current, model.player.nextEntry?.track].compactMap(\.self) + model.player.upNext.prefix(2).map(\.track)).map(DownloadCenter.songID))
    }

    /// Off the main thread: iOS may take a moment to say it.
    @concurrent private nonisolated static func freeBytes() async -> Int64 {
        let values = try? DownloadStore.shared.folder.resourceValues(forKeys: [.volumeAvailableCapacityForImportantUsageKey])
        // Can't tell: the limit counts.
        return values?.volumeAvailableCapacityForImportantUsage.flatMap { $0 > 0 ? $0 : nil } ?? Int64.max / 4
    }

    // MARK: Which songs

    private struct Wanted: Sendable {
        var order: [SmartDownloads.Song] = []
        var songs: [String: Track] = [:]
    }

    /// The sources that count now: none while only smart playlists are saved.
    private var inUse: [SmartDownloads.Source] { isOn ? sources : [] }

    private func wanted(_ model: AppModel) async -> Wanted {
        let sources = inUse
        // A private session leaves no trace, also not in the downloads.
        let next = sources.contains(.next) && !model.player.isPrivate
            ? [model.player.current].compactMap(\.self) + model.player.upNext.prefix(SmartDownloads.nextSongs).map(\.track) : []
        let plays = await model.playImports.counted(with: model.playLog).plays
        // The last one while today's isn't made yet; none while the listener has it off.
        let mix = sources.contains(.dailyMix) && model.suggestions.makesMix ? model.suggestions.mix?.tracks ?? [] : []
        let liked = model.libraryProviders.map { model.likedSongs.tracks($0.id) }
        let chosen = sources.contains(.playlists) ? playlists.compactMap { songs(of: $0, model) } : []
        let kept = keptSmart.compactMap { model.mixes.mix($0)?.tracks }
        return await Self.order(next: next, plays: plays, mix: mix, liked: liked, kept: kept, playlists: chosen, sources: sources, record: record,
                                resting: model.downloads.restingIDs, services: Set(model.providers.map(\.id)), saved: model.downloads.downloadedIDs, main: model.mainService,
                                elsewhere: model.playingElsewhere(liked.flatMap { $0.prefix(1000) }), now: Self.now)
    }

    @concurrent private nonisolated static func order(next: [Track], plays: [PlayRecord], mix: [Track], liked: [[Track]], kept: [[Track]], playlists: [[Track]],
                                                      sources: [SmartDownloads.Source], record: SmartDownloads.Record,
                                                      resting: Set<String>, services: Set<ProviderID>, saved: Set<String>, main: MainService,
                                                      elsewhere: Set<String>, now: Double) async -> Wanted {
        var wanted = Wanted()
        let leftOut = resting.union(record.declined + record.failed.filter { $0.value > now }.keys)
        func ids(_ tracks: some Sequence<Track>) -> [String] {
            tracks.compactMap { track in
                guard track.isPlayable, (track.duration ?? 0) <= SmartDownloads.longest, services.contains(track.provider),
                      !leftOut.contains(track.id) else { return nil }
                if wanted.songs[track.id] == nil { wanted.songs[track.id] = track }
                return track.id
            }
        }
        let first = ids(next.map(\.chosen))
        let loved = liked.map { ids($0.prefix(1000)) }
        let recent = plays.filter { now - $0.at.timeIntervalSince1970 < 181 * 86_400 && !$0.track.isImportedName }
            .map { (song: $0.track.chosen, at: $0.at.timeIntervalSince1970) }
        let allowed = Set(ids(recent.map(\.song)))
        let heard = SmartDownloads.heard(recent.filter { allowed.contains($0.song.id) }.map { (id: $0.song.id, at: $0.at) }, now: now)
        let lovedIDs = Set(loved.joined())
        // A song liked on several services is saved once. A copy that can't be saved now doesn't stand for the others.
        let declined = Set(record.declined)
        let copies = !sources.contains(.liked) ? [] : SameSongs.leftOut(liked.flatMap { $0.prefix(1000) }.filter { wanted.songs[$0.id] != nil || $0.isPlayable && declined.contains($0.id) }) {
            main.worth($0, playsElsewhere: elsewhere.contains($0.id), isDownloaded: saved.contains($0.id), isDeclined: declined.contains($0.id))
        }
        let chosen = SmartDownloads.turns(playlists.map { SmartDownloads.playlist(ids($0), heard: heard, liked: lovedIDs) })
        let rest = SmartDownloads.turns([sources.contains(.played) ? heard : [],
                                         ids(mix.map(\.chosen)),
                                         sources.contains(.liked) ? Array(SmartDownloads.turns(loved.map { $0.filter { !copies.contains($0) } }).prefix(200)) : [],
                                         chosen])
        // What is kept downloaded goes first, after what plays next.
        wanted.order = SmartDownloads.turns([first + SmartDownloads.turns(kept.map { ids($0) }) + rest]).map {
            SmartDownloads.Song(id: $0, bytes: SmartDownloads.estimate(seconds: wanted.songs[$0]?.duration))
        }
        return wanted
    }

    private func songs(of playlist: KeptReference, _ model: AppModel) -> [Track]? {
        if playlist.kind == .mix {
            guard let id = UUID(uuidString: playlist.providerID), model.lists.canStayDownloaded(id) else { return nil }
            return model.mixes.mix(id)?.tracks
        }
        return loadedLists()[playlist.key]?.tracks
    }

    // MARK: The services' playlists

    /// The playlists as last loaded, kept on the iPhone so a relaunch doesn't ask for them again.
    private func loadedLists() -> [String: SongList] {
        if let lists { return lists }
        let saved = (try? Data(contentsOf: listsFile)).flatMap { try? JSONDecoder().decode([String: SongList].self, from: $0) } ?? [:]
        lists = saved
        return saved
    }

    /// The next playlist that is missing or too old.
    private func duePlaylist() -> KeptReference? {
        guard inUse.contains(.playlists) else { return nil }
        let wanted = playlists.filter { $0.kind != .mix }, now = Self.now
        guard !wanted.isEmpty else { return nil }
        let known = loadedLists()
        return wanted.first { (listRetry[$0.key] ?? 0) < now && now - (known[$0.key]?.at ?? 0) > Self.listAge }
    }

    private func load(_ playlist: KeptReference, _ center: DownloadCenter) async {
        listRetry[playlist.key] = Self.now + Self.listRetry
        guard let collection = KeptCollection(playlist), let tracks = await center.hooks?.keptTracks(collection) else { return }
        var all = loadedLists()
        all[playlist.key] = SongList(at: Self.now, tracks: Array(tracks.suffix(Self.listSongs)))
        let keys = Set(playlists.map(\.key))
        all = all.filter { keys.contains($0.key) }
        lists = all
        listRetry[playlist.key] = nil
        quiet.until = 0
        let (url, saved) = (listsFile, all)
        Task.detached(priority: .utility) {
            if let data = try? JSONEncoder().encode(saved) { try? data.write(to: url, options: [.atomic, .completeFileProtectionUntilFirstUserAuthentication]) }
        }
    }
}

extension KeptReference {
    /// Tells two apart: "playlist:spotify:37i…", "mix:6A1F…".
    var key: String { kind == .mix ? "mix:" + providerID.uppercased() : "\(kind.rawValue):\(provider?.rawValue ?? ""):\(providerID)" }
}

// MARK: In the line of downloads

/// Smart Downloads use the same line as every download, one song at a time behind all others.
extension DownloadCenter {
    var isLoadingSmart: Bool { smartJob != nil }
}
