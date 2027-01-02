import Foundation
import Observation
import OpenMusicCore
import SonglessHubKit

/// What Songless suggests, and what it shouldn't: Don't Suggest Again and the switches (here), Continue Listening, Your
/// Mix, Finds and Release Radar (the other files). The rules are in SonglessLogic, the records in `SharedRecordStore`.
/// Windows: SuggestionCenter.cs.
@MainActor
@Observable
final class SuggestionCenter {
    @ObservationIgnored weak var model: AppModel?
    @ObservationIgnored let blocked: SharedCollection<BlockRecord>
    @ObservationIgnored let found: SharedCollection<FindRecord>
    @ObservationIgnored let daily: SharedCollection<DailyMixRecord>
    /// What the records say, worked out once for each state of them.
    @ObservationIgnored private var knownBlocks: (version: Int, blocks: SuggestionBlocks)?
    @ObservationIgnored var knownFinds: (version: Int, songs: [Track], keys: Set<String>)?
    @ObservationIgnored var knownMix: (version: Int, mix: DayMix?)?

    // MARK: Switches (Settings › Suggestions)

    /// The names are also the backup's (docs/backup.md).
    enum Switch: String, CaseIterable {
        case continueListening, dailyMix, finds, releaseRadar, releaseNotices

        var key: String { "suggest." + rawValue }
        /// What Home shows is on until the listener turns it off; notifications are off.
        var isOn: Bool { UserDefaults.standard.object(forKey: key) as? Bool ?? (self != .releaseNotices) }
        func save(_ on: Bool) { UserDefaults.standard.set(on, forKey: key) }
    }

    var showsContinue = Switch.continueListening.isOn {
        didSet {
            Switch.continueListening.save(showsContinue)
            refreshPlaces()
        }
    }
    /// Off, no mix is made either.
    var makesMix = Switch.dailyMix.isOn {
        didSet {
            Switch.dailyMix.save(makesMix)
            if makesMix { newDay() }
        }
    }
    /// Off, nothing new is kept.
    var keepsFinds = Switch.finds.isOn { didSet { Switch.finds.save(keepsFinds) } }
    /// Off, no artist is looked up.
    var watchesReleases = Switch.releaseRadar.isOn {
        didSet {
            Switch.releaseRadar.save(watchesReleases)
            if watchesReleases { newDay() }
        }
    }
    /// A notification when Release Radar found something.
    var tellsReleases = Switch.releaseNotices.isOn { didSet { Switch.releaseNotices.save(tellsReleases) } }

    /// A backup was restored.
    func readSwitches() {
        if showsContinue != Switch.continueListening.isOn { showsContinue.toggle() }
        if makesMix != Switch.dailyMix.isOn { makesMix.toggle() }
        if keepsFinds != Switch.finds.isOn { keepsFinds.toggle() }
        if watchesReleases != Switch.releaseRadar.isOn { watchesReleases.toggle() }
        // iOS may not have been asked on this iPhone.
        if tellsReleases != Switch.releaseNotices.isOn { setTellsReleases(!tellsReleases) }
    }

    // MARK: State of the parts

    /// The places Home shows (`refreshPlaces`).
    var places: [ContinuePlace] = []
    @ObservationIgnored var placesDue = false

    var isMakingMix = false
    /// The last try found too little heard or liked to make a mix of.
    var foundTooLittle = false
    /// The day nothing new could be had, and how often that was.
    @ObservationIgnored var withoutNew = (day: "", times: 0)
    @ObservationIgnored var dayTask: Task<Void, Never>?
    /// Today's mix, made while a Private Session began: it is kept once that is over, without asking for it again.
    @ObservationIgnored var unkeptMix: (day: String, record: DailyMixRecord)?
    /// Today's mix is made once more after a change of the Main Service.
    @ObservationIgnored var mixAgain = DailyMixAgain()
    /// The mix of the year as it was made last (`ofYear`), and what it was made of.
    var madeOfYear: DayMix?
    @ObservationIgnored var ofYearSource: YearSource?
    @ObservationIgnored var isMakingOfYear = false

    var radar = ReleaseRadar()
    @ObservationIgnored var radarURL: URL?
    @ObservationIgnored var radarRead: Task<Void, Never>?
    @ObservationIgnored var radarSaving: Task<Void, Never>?
    @ObservationIgnored var isLooking = false
    /// The first look since the start: what an earlier one left untold is told then.
    @ObservationIgnored var isFirstLook = true
    @ObservationIgnored let notices = ReleaseNotices()

    init(_ records: SharedRecordStore) {
        blocked = records[.block]
        found = records[.find]
        daily = records[.daily]
    }

    /// Once, when the app's model is there.
    func attach(to model: AppModel) {
        self.model = model
        let player = model.player
        player.isBlocked = { [weak self] in self?.blocks.blocks($0) == true }
        player.onHeardMost = { [weak self] in self?.heard($0) }
        blocked.onChange { [weak self, weak model] change in
            // Blocked on another device: what waits in Up Next goes here too.
            if change.isRemote { player.removeBlockedSuggestions() }
            model?.syncBlockCommand()
            Task { await self?.lookAtYearMix() }
        }
        _ = player.addChangeHandler { [weak self] _ in self?.refreshPlaces() }
        watch()
        readRadar(model.options.mock || model.options.demo ? nil : Self.radarFile)
    }

    /// The connection, Low Power Mode, the Private Session and the playlists change what there is to go on with, and whether
    /// the day's work can be done.
    private func watch() {
        guard let model else { return }
        let before = withObservationTracking {
            _ = model.mixes.mixes
            return model.ownLoads
        } onChange: { [weak self] in
            Task { @MainActor in self?.watchedChanged() }
        }
        if let watched, watched != before {
            newDay()
            // The linked playlists waited for the same.
            model.lists.lookAtLinks()
        }
        watched = before
    }

    private func watchedChanged() {
        watch()
        refreshPlaces()
    }

    @ObservationIgnored private var watched: OwnLoads?

    var player: PlayerController? { model?.player }

    static var now: Int64 { Int64(Date().timeIntervalSince1970 * 1000) }

    // MARK: Don't Suggest Again

    var blocks: SuggestionBlocks {
        // Reads the file at the first use, and lets a view follow the changes.
        _ = blocked.count
        if let knownBlocks, knownBlocks.version == blocked.version { return knownBlocks.blocks }
        let blocks = SuggestionBlocks(blocked.all.map { (id: $0.key, track: $0.value.track.flatMap(Track.init(hub:))) })
        knownBlocks = (blocked.version, blocks)
        return blocks
    }

    func isBlocked(_ song: Track) -> Bool { blocked.contains(SuggestionBlocks.id(song: song)) }

    func isBlocked(artist name: String) -> Bool { SuggestionBlocks.id(artist: name).map(blocked.contains) ?? false }

    /// Something on the list of what isn't suggested.
    struct Blocked: Identifiable {
        let id: String
        var song: Track?
        var name: String?
        let at: Int64
    }

    /// The list, newest first. A record this version can't show (its song belongs to a later version's service) is left
    /// out; it blocks all the same.
    var blockedList: (artists: [Blocked], songs: [Blocked]) {
        let all = blocked.all.compactMap { id, record -> Blocked? in
            if let song = record.track.flatMap(Track.init(hub:)) { return Blocked(id: id, song: song, at: record.at) }
            guard record.track == nil, let name = record.name, !name.isEmpty else { return nil }
            return Blocked(id: id, name: name, at: record.at)
        }.sorted { $0.at != $1.at ? $0.at > $1.at : $0.id < $1.id }
        return (all.filter { $0.song == nil }, all.filter { $0.song != nil })
    }

    /// What was blocked, for Undo.
    struct Block {
        let id: String
        /// The suggestions taken out of Up Next with it.
        let cleared: PlayerController.ClearedUpNext?
    }

    /// Nil when it couldn't be kept (the list is full).
    func block(_ song: Track) -> Block? {
        block(SuggestionBlocks.id(song: song), BlockRecord(track: HubTrack(song.chosen), at: Self.now))
    }

    func block(artist name: String) -> Block? {
        SuggestionBlocks.id(artist: name).flatMap { block($0, BlockRecord(name: name, at: Self.now)) }
    }

    private func block(_ id: String, _ record: BlockRecord) -> Block? {
        guard blocked.set(record, for: id, byHand: true).isDone else { return nil }
        return Block(id: id, cleared: player?.removeBlockedSuggestions())
    }

    /// It may be suggested again.
    func unblock(_ block: Block) {
        blocked.remove(block.id)
        if let cleared = block.cleared { player?.restoreUpNext(cleared) }
    }

    func unblock(_ id: String) { blocked.remove(id) }

    func unblock(_ song: Track) { blocked.remove(SuggestionBlocks.id(song: song)) }

    func unblock(artist name: String) {
        if let id = SuggestionBlocks.id(artist: name) { blocked.remove(id) }
    }

    func unblockAll() { blocked.remove(Array(blocked.all.keys)) }
}
