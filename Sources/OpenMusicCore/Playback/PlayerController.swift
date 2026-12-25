import Foundation
import Observation

/// The one place playback is controlled from. Owns the queue and routes each track to its provider's engine.
///
/// Queue model: `queue` holds the entries before `currentIndex` (`previousEntries`), the current entry, and
/// Up Next (after it). Entries come from the played context (album/playlist), from the user (Play Next, Add
/// to Queue, insert), or from autoplay radio. Shuffle reorders only context entries in Up Next; user-queued
/// entries stay in front and autoplay entries stay at the end. Only entries that were reached stand before the
/// current one: what a start further down a list or a jump skips waits behind the list's end (`QueueOrder`).
/// Earlier entries are never reordered, so Previous walks back through the queue in order. What the listener
/// actually heard is a separate list, `listeningHistory`.
@MainActor
@Observable
public final class PlayerController {
    // MARK: Published state

    public private(set) var queue: [QueueEntry] = []
    /// Index into `queue` of the current entry, nil when nothing is loaded.
    public private(set) var currentIndex: Int?
    public private(set) var state: PlaybackState = .idle
    public private(set) var currentTime: TimeInterval = 0 { didSet { timeSetAt = scheduler.now } }
    /// When `currentTime` was set last: `exactTime` goes on from there.
    @ObservationIgnored private var timeSetAt: Date?
    /// Where the song is at this moment, for what has to fit to a tenth of a second: `currentTime` moves with the
    /// engine's ticks, and the clock carries it on between them (at most a second).
    public var exactTime: TimeInterval {
        guard state == .playing, let timeSetAt else { return currentTime }
        let since = min(1, max(0, scheduler.now.timeIntervalSince(timeSetAt)))
        return min(currentTime + since * heardRate, max(currentTime, duration ?? .infinity))
    }
    /// How fast the position moves while it plays, as it is heard: `rate`, or the tempo a Flow transition plays the song
    /// at for now (`PlaybackEngine.heardRate`). Everything that carries the position on by the clock (the hub's state, the
    /// lyrics) goes by this one. A change is told as `.timing`.
    public private(set) var heardRate: Double = 1
    public private(set) var duration: TimeInterval?
    public private(set) var lastError: String?
    /// The current song can't be reached without a connection and nothing after it is on the device: it stays where it
    /// is and goes on by itself once the network is back. Also while the queue ran out and Autoplay's songs can't be
    /// fetched. Never set while paused.
    public private(set) var isWaitingForConnection = false
    /// The last song is over and the player goes on as soon as Autoplay's songs are there. `state` may still be the
    /// song's, but nothing is heard.
    public var isWaitingForAutoplay: Bool { currentFinished && pendingRadioAdvance == true }
    /// It plays, or will by itself: Next was pressed in the last song, paused or not, and Autoplay's songs aren't there yet.
    var isAboutToPlay: Bool { isPlaying || pendingRadioAdvance == true }
    /// Counts the songs and lists chosen to play (`play`, `playNow`, `jump`, `load`), so an answer that comes later can
    /// tell whether something else was picked meanwhile.
    @ObservationIgnored public private(set) var pickCount = 0
    /// Counts every time the listener moved to another song: the picks, Next, Previous, removing the current one.
    @ObservationIgnored public private(set) var moveCount = 0
    /// Tracks the listener heard for 30 s (or half their length), newest first, one entry per track.
    /// Includes the current song once it counts; `listeningHistory` is the list to show.
    public private(set) var recentlyPlayed: [PlayedTrack] = []
    public private(set) var sleepTimer: SleepTimer = .off

    public var shuffle: Bool {
        get { shuffleEnabled }
        set { setShuffle(newValue) }
    }

    /// Shuffle, and whether it also brings songs that aren't in the queue but fit it (`ShuffleDiscovery`).
    public var shuffleMode: ShuffleMode {
        get { !shuffleEnabled ? .off : discovers ? .discover : .on }
        set {
            setShuffle(newValue != .off)
            setDiscovers(newValue == .discover)
        }
    }

    /// Asked when a track fails to load: another service's copy to play in its place, or nil to skip as usual.
    /// The stand-in carries `extra["substituteFor"]`. Asked as soon as the next song turns out not to play, while the one
    /// before it is still heard, and once more when the copy can't play either (`StandInMemory.isBroken` leaves that one
    /// out). Says nothing to the listener itself: `onStandInHeard` and `onSkipped` do. Throws when the other service
    /// couldn't be asked: that isn't "no copy".
    @ObservationIgnored public var substitute: (@MainActor (Track, any Error) async throws -> Track?)?
    /// Told once when the copy of a song that can't play is heard: the entry, and why its own service can't.
    @ObservationIgnored public var onStandInHeard: (@MainActor (QueueEntry, any Error) -> Void)?
    /// Asked before a song loads: true when its service only shows songs here, or another one is the Main Service
    /// (Settings › Playback), so the song plays from `substitute`'s copy at once, without asking its own service. Without a
    /// copy it is skipped as any song that can't play, unless `playsItself`.
    @ObservationIgnored public var playsElsewhere: (@MainActor (Track) -> Bool)?
    /// Asked when a song that `playsElsewhere` has no copy there: true, it plays from its own service.
    @ObservationIgnored public var playsItself: (@MainActor (Track) -> Bool)?
    /// The service's song one of the listener's own files is matched to, or nil (`OwnShare.shared`): the radio and Autoplay
    /// start from it. Nothing is looked for.
    @ObservationIgnored public var matchOf: (@MainActor (Track) -> Track?)?
    /// The entries that had no copy and play from their own service: not looked for again.
    @ObservationIgnored private var playingItself: Set<UUID> = []
    /// Counts `sourcesChanged()`.
    @ObservationIgnored private var sources = 0

    /// Another service was chosen to play from: entries that hold a copy because of `playsElsewhere` are their own songs
    /// again, and all are looked for again, the next one now. What plays goes on as it is.
    public func sourcesChanged() {
        sources += 1
        StandInMemory.forgetAll()
        forgetFailures()
        let back = queue.indices.filter { $0 != currentIndex && queue[$0].playsFor != nil }
        for i in back {
            if let own = queue[i].playsFor { setTrack(i, own, playsFor: nil) }
        }
        if !back.isEmpty { notify(.queue) }
        playingItself.removeAll()
        standInAsked.removeAll()
        standInRetried.removeAll()
        updatePrepareNext()
    }

    /// Puts another copy of the song into the entry at `index`, in one step (views follow the queue).
    private func setTrack(_ index: Int, _ track: Track, playsFor own: Track?) {
        var entry = queue[index]
        entry.track = track
        entry.playsFor = own
        queue[index] = entry
    }

    private func isFromElsewhere(_ entry: QueueEntry) -> Bool {
        substitute != nil && entry.track.extra["substituteFor"] == nil && !playingItself.contains(entry.uid) && playsElsewhere?(entry.track) == true
    }

    /// A song's tempo as far as it is known (Flow's measurement), so Shuffle can let tempos follow each other
    /// (`SmartShuffle`).
    @ObservationIgnored public var shuffleTempo: (@MainActor (Track) -> Double?)?
    /// Told about every track that failed for good, just before it's skipped (the app shows why); not about one that
    /// `onSkipped` was told of.
    @ObservationIgnored public var onLoadFailure: (@MainActor (Track, String) -> Void)?
    /// Told once about every song that is skipped because it can't play: when that is found out while the one before it
    /// plays, else at its turn. In its place `onLoadFailure` is, when nobody listens here.
    @ObservationIgnored public var onSkipped: (@MainActor (SkippedSong) -> Void)?
    /// An entry will be skipped (its uid and song), each time that is found out: `onSkipped` tells the listener only once.
    @ObservationIgnored public var onPassedOver: (@MainActor (UUID, Track) -> Void)?
    /// Told when the queue ran out and Autoplay's songs couldn't be fetched, a few seconds later neither: playback
    /// stopped there. `retryAutoplay()` asks again.
    @ObservationIgnored public var onAutoplayFailure: (@MainActor () -> Void)?
    /// The queue ran out, and Autoplay has nothing to start from: it holds only files of the listener's that no service's song
    /// is known for. Told once, with the last of them.
    @ObservationIgnored public var onAutoplayWithoutMatch: (@MainActor (Track) -> Void)?
    /// Asked before a track loads. `.play` with another track plays that one in its place (a downloaded copy of a
    /// Spotify song while offline); `.unavailable` doesn't ask the service (offline, not downloaded): the next song
    /// that plays comes instead, and when none does the player waits for the connection. Nil, or `.play` with the same
    /// track: loads as usual.
    @ObservationIgnored public var beforeLoad: (@MainActor (Track) -> LoadDecision)?
    /// Asked for the next song when it belongs to another engine than the one playing, or `playsElsewhere`: the copy it will
    /// play from (a Spotify song played from YouTube Music, as the current one is), or nil. Given the next song and the current one.
    /// The copy goes into its queue entry ahead of time, so the playing engine can prepare it and blend into it (Flow,
    /// crossfade) and hand it over as the song the controller then loads. Asked once per entry (once more a minute
    /// after an answer of none). Throws when the other service couldn't be asked: that isn't "no copy".
    @ObservationIgnored public var standInAhead: (@MainActor (_ next: Track, _ current: Track) async throws -> Track?)?
    /// The entries `standInAhead` was asked about (in flight or answered).
    @ObservationIgnored private var standInAsked: Set<UUID> = []
    /// The entries whose answer was none once: asked once more after a while (a moment offline, a match that failed,
    /// YouTube's bot-check pause), not again after that.
    @ObservationIgnored private var standInRetried: Set<UUID> = []

    /// The entries that will be skipped, by uid. Ask `passedOver(_:)`, which knows when one doesn't count.
    private var skips: [UUID: PassedOver] = [:]
    /// Why each entry's own service can't play it: its copy never goes back to it.
    @ObservationIgnored private var ownFailures: [UUID: any Error] = [:]
    /// Copies of each entry that couldn't play.
    @ObservationIgnored private var brokenCopies: [UUID: Int] = [:]
    static let maxCopies = 2
    /// The copies being looked for, one search for an entry at a time.
    @ObservationIgnored private var copySearches: [UUID: CopySearch] = [:]
    /// Entries whose copy couldn't be asked for: once more after a while, then at their turn.
    @ObservationIgnored private var askedLater: Set<UUID> = []
    private static let asksAgainAfter: TimeInterval = 60
    /// How often `next` was opened again during `song` (`openLater`).
    @ObservationIgnored private var reopens: (song: UUID, next: UUID, tries: Int)?
    private static let opensAgainAfter: TimeInterval = 30, maxReopens = 3
    /// Entries whose skipping (or copy) the listener knows of.
    @ObservationIgnored private var toldSkipped: Set<UUID> = []
    @ObservationIgnored private var toldStandIn: Set<UUID> = []
    /// What was found out ahead of time during the song with this uid: the entries that can't play as they are, and the one
    /// that is left as it is because there were too many before it.
    @ObservationIgnored private var ahead: (song: UUID, entries: Set<UUID>, heldBack: UUID?)?
    public static let maxAhead = 3

    private struct CopySearch {
        let id = UUID()
        let sources: Int
        let task: Task<CopyAnswer, Never>
    }

    private enum CopyAnswer: Sendable {
        case found(Track), none, notAsked
    }

    public enum LoadDecision: Sendable {
        case play(Track)
        case unavailable(String)
    }

    public var repeatMode: RepeatMode = .off {
        didSet {
            guard repeatMode != oldValue, !setsRepeatQuietly else { return }
            queueDidChange()
            // The playlist doesn't repeat any more: Autoplay and Shuffle & Discover go on.
            if oldValue == .all, playlistPlays {
                extendWithRadioIfNeeded()
                addDiscoveries()
            }
        }
    }

    @ObservationIgnored private var setsRepeatQuietly = false

    /// Repeat that comes with another queue: that one is told about once it is all there.
    private func setRepeatQuietly(_ mode: RepeatMode) {
        setsRepeatQuietly = true
        repeatMode = mode
        setsRepeatQuietly = false
    }

    /// Continue with radio tracks when the queue runs out.
    public var autoplay = true {
        didSet {
            if autoplay && !oldValue { extendWithRadioIfNeeded() }
            if !autoplay && oldValue { autoplayTurnedOff() }
        }
    }

    /// Autoplay's entries the listener moved: they count as the listener's own and stay when Autoplay is turned off.
    @ObservationIgnored private var movedAutoplay: Set<UUID> = []

    /// Autoplay was turned off: "Autoplay picks similar songs when the queue ends" no longer holds. Its songs that haven't
    /// played leave Up Next (not those the listener moved), a fetch still running is dropped, and a queue that waited for
    /// it ends (audit 2026-12-20, BUG-31).
    private func autoplayTurnedOff() {
        let waited = pendingRadioAdvance
        radioTask?.cancel()
        radioTask = nil
        let doomed = Set(upNext.filter { $0.isAutoplay && !movedAutoplay.contains($0.uid) }.map(\.uid))
        if !doomed.isEmpty { _ = clearUpNext { doomed.contains($0.uid) } }
        guard let plays = waited else { return }
        clearRadioAdvance()
        if let next = nextIndex(wrapping: false) { startEntry(at: next, autoplay: plays) } else { endQueue() }
    }

    /// 0...1
    public var volume: Float {
        get { volumeLevel }
        set {
            volumeLevel = max(0, min(1, newValue))
            activeEngine?.volume = engineVolume
        }
    }

    /// Loudness normalization for engines that support it (`ConfigurableAudioEngine`).
    public var normalizationEnabled = true { didSet { applyAudioSettingsToAllEngines() } }
    /// Crossfade in seconds, 0...12. 0 (the default) means gapless-style handoff with no overlap.
    public var crossfadeDuration: TimeInterval {
        get { crossfadeSeconds }
        set {
            crossfadeSeconds = max(0, min(Self.maxCrossfade, newValue))
            applyAudioSettingsToAllEngines()
        }
    }
    /// CoreAudio output device UID, nil for the system default.
    public var outputDeviceUID: String? { didSet { applyAudioSettingsToAllEngines() } }

    /// Called once each time a track counts as played (see `recentlyPlayed`). Providers can report history here.
    @ObservationIgnored public var onTrackPlayed: (@MainActor (PlayedTrack) -> Void)?
    /// What plays was heard for half a minute (or half of it), outside a Private Session.
    @ObservationIgnored public var onListened: (@MainActor (Track) -> Void)?
    /// Private Session: plays aren't added to History (nor passed to `onTrackPlayed`). While it plays in sync, another
    /// device's counts too.
    public var isPrivate: Bool {
        get { ownPrivateSession || syncGate?.isPrivate == true }
        set { ownPrivateSession = newValue }
    }
    @ObservationIgnored private var ownPrivateSession = false

    /// What the listener doesn't want suggested (`SuggestionBlocks`): left out of radio, Autoplay and Shuffle & Discover.
    @ObservationIgnored public var isBlocked: (@MainActor (Track) -> Bool)?
    /// The listener heard most of a song (`Finds.heardMost`), once each time it plays. Not in a Private Session.
    @ObservationIgnored public var onHeardMost: (@MainActor (QueueEntry) -> Void)?

    /// The queues something new replaced, newest first (EarlierQueues.swift). One song alone, Autoplay's songs alone and
    /// what was started in a Private Session aren't kept, and no list twice.
    public internal(set) var earlierQueues: [EarlierQueue] = []
    /// The queue was started in a Private Session, or the listener added songs to it in one: it isn't kept, also when the
    /// session is over by the time something replaces it.
    @ObservationIgnored var queueIsPrivate = false
    /// A queue the listener may want back at once was just replaced (`QueueOutline.isMissed`): the app offers to go back.
    @ObservationIgnored public var onQueueReplaced: (@MainActor (EarlierQueue) -> Void)?
    /// `earlierQueues` changed: save it.
    @ObservationIgnored public var onEarlierQueuesChanged: (@MainActor ([EarlierQueue]) -> Void)?

    // MARK: Derived state

    public var current: Track? { currentEntry?.track }
    public var currentEntry: QueueEntry? { currentIndex.flatMap { queue.indices.contains($0) ? queue[$0] : nil } }
    /// Where the current entry came from.
    public var currentContext: PlaybackContext? { currentEntry?.context }
    /// "Playing from <album/playlist>", or nil when the current entry has no context.
    public var sourceLabel: String? { currentContext?.label }
    /// Index in `queue` where Up Next begins. Use it to convert Up Next list offsets to queue indices.
    public var upNextStartIndex: Int { currentIndex.map { min($0 + 1, queue.count) } ?? 0 }
    public var upNext: ArraySlice<QueueEntry> { queue[upNextStartIndex...] }
    /// Queue entries before the current one, in queue order. Previous walks back through these. Only what was reached:
    /// each was the current one, or was passed over because it can't play. The front of a list started further down and
    /// songs skipped by a jump wait behind the list's end (`QueueOrder`). (A queue from an older version or device may
    /// still hold others.)
    public var previousEntries: ArraySlice<QueueEntry> { currentIndex.map { queue.prefix(upTo: min($0, queue.count)) } ?? [] }
    /// What plays after the current entry: the next one that isn't passed over, from the front again with Repeat All. Nil at
    /// the end. (Repeat One's own next time round isn't it.)
    public var nextEntry: QueueEntry? {
        guard currentIndex != nil, let n = nextIndex(wrapping: repeatMode == .all), n != currentIndex else { return nil }
        return queue[n]
    }
    /// The same for a row of Up Next, in the queue as it stands.
    public func entryAfter(_ uid: UUID) -> QueueEntry? {
        guard let at = queue.firstIndex(where: { $0.uid == uid }) else { return nil }
        if let next = queue[(at + 1)...].first(where: { passedOver($0.uid) == nil }) { return next }
        return repeatMode == .all ? queue[..<at].first { passedOver($0.uid) == nil } : nil
    }
    /// What Previous goes back to: the last one before the current entry that isn't passed over.
    public var entryBefore: QueueEntry? { currentIndex.flatMap(indexBefore).map { queue[$0] } }

    /// Why this entry will be skipped, or nil when it is tried as ever. In sync the group decides, so nothing is.
    public func passedOver(_ uid: UUID) -> PassedOver? {
        // (A mark that ran out goes when the next song is made ready, `updatePrepareNext`, not here: at a song's end the one
        // plays that stands ready, and Flow may be in it already.)
        syncGate == nil ? skips[uid] : nil
    }

    /// Whether a copy of this entry's song is being looked for now.
    public func isFindingStandIn(_ uid: UUID) -> Bool { copySearches[uid]?.sources == sources }

    /// Songs the listener actually heard, newest first: the queue panel's History.
    ///
    /// The rule follows Spotify's stream count: a song is listed once it has played for 30 seconds of
    /// listening time, or half its length if that's shorter. Seeking ahead doesn't add listening time, so a
    /// song skipped or scrubbed through sooner never appears, and neither do earlier queue entries that
    /// never played. One entry per song (playing it again moves it to the top). It outlives the queue: a new
    /// album or playlist doesn't clear it. Capped at `maxRecentlyPlayed` and saved with the queue. The song
    /// playing now isn't listed while it plays, even if it was heard before; it's Now Playing.
    public var listeningHistory: [PlayedTrack] {
        guard let id = current?.id else { return recentlyPlayed }
        return recentlyPlayed.filter { $0.track.id != id }
    }
    public var isPlaying: Bool { state == .playing || state == .buffering || (state == .loading && loadAutoplays) }
    /// It loads the current song to play it as soon as it can: what the hub hears as `loading`. Not a song it loads to stand
    /// paused at, also not the next one after the sleep timer's "after this song". The C# core's `LoadsToPlay` is the same.
    public var loadsToPlay: Bool { state == .loading && loadAutoplays }
    /// Seconds until the sleep timer pauses playback, nil when it isn't a timed one.
    public var sleepTimerRemaining: TimeInterval? {
        guard case .at(let date) = sleepTimer else { return nil }
        return max(0, date.timeIntervalSince(scheduler.now))
    }

    // MARK: Wiring

    @ObservationIgnored private var providers: [ProviderID: any MusicProvider] = [:]
    @ObservationIgnored private(set) var activeEngine: (any PlaybackEngine)?
    @ObservationIgnored private let scheduler: any PlaybackScheduler
    @ObservationIgnored private var changeHandlers: [UUID: @MainActor (PlayerChange) -> Void] = [:]

    private var shuffleEnabled = false
    private var discovers = false
    @ObservationIgnored private var discovery = ShuffleDiscovery()
    @ObservationIgnored private var discoveryTask: Task<Void, Never>?
    /// Radios asked since the current song started; after a few it waits for the next song.
    @ObservationIgnored private var discoveryTries = 0
    private var volumeLevel: Float = 0.8
    private var crossfadeSeconds: TimeInterval = 0
    /// Rank of each entry before shuffle was turned on. One removed from Up Next keeps its own, for Undo: later pages shift it
    /// with the others.
    @ObservationIgnored private var originalRank: [UUID: Int]?
    /// The list's songs that were put behind its end (`QueueOrder`): its later pages go before them. Once one of
    /// them plays, the ones after it are the list going on and leave them (`movedReached`). Not saved; when shuffle goes on, a
    /// removed one stays here, for Undo.
    @ObservationIgnored private var movedBehind: Set<UUID> = []
    /// What another device sent on (`addSent`). The queue shows those as queued by the listener, but a jump and shuffle treat
    /// them like the list's own, until the listener moves one by hand. Not saved; a removed one stays here, for Undo.
    @ObservationIgnored private var sentHere: Set<UUID> = []
    /// The front of the list started last on another device, until its later pages are there (`listEnded`).
    @ObservationIgnored private var frontElsewhere: [Track] = []

    @ObservationIgnored private var loadTask: Task<Void, Never>?
    @ObservationIgnored private var loadToken = 0
    /// The position and play/pause the engine will be asked for, until it is asked: a seek or pause right after a song
    /// was chosen still counts. Nil once the engine has the song.
    @ObservationIgnored private var pendingLoad: (position: TimeInterval, autoplay: Bool)?
    /// The load (`loadToken`) a stand-in is being looked for. The engine has nothing to play meanwhile, so pause, play
    /// and seek only change how the stand-in starts.
    @ObservationIgnored private var standInSearch: Int?
    private var loadAutoplays = true
    /// True after `restore` (or `stop`) until the current entry is loaded into an engine.
    @ObservationIgnored private var needsLoad = false
    @ObservationIgnored private var consecutiveFailures = 0

    /// Whether there is a network at all (`connectionChanged`).
    @ObservationIgnored private var online = true
    /// The next try, or the end of the wait, while waiting for the connection.
    @ObservationIgnored private var connectionAction: ScheduledAction?
    /// How often the song was tried again because the connection failed, since one last played.
    @ObservationIgnored private var connectionTries = 0
    /// The first of the songs that failed in a row because of the connection, and where it stood: the player returns
    /// there when it gives up. Nil when there was another reason among them.
    @ObservationIgnored private var connectionFailedAt: (uid: UUID, position: TimeInterval)?
    /// Songs on the device that failed all the same while offline: not tried again until one plays.
    @ObservationIgnored private var offlineFailed: Set<UUID> = []
    /// Where the current song failed because of the connection (or starts, after such a song was skipped). Until one
    /// plays clearly past it (`ConnectionWait.proof`) the tries above count on, also when a moment of it is heard.
    @ObservationIgnored private var connectionTrouble: TimeInterval?

    @ObservationIgnored private var radioTask: Task<Void, Never>?
    /// Set while the queue ran out and the player waits on a radio fetch to move on: whether the next
    /// track should play (true) or be cued paused (false). nil when no advance is pending.
    @ObservationIgnored private var pendingRadioAdvance: Bool?
    /// The current song played to its end (and the player may be waiting on that radio).
    @ObservationIgnored private var currentFinished = false
    /// How often the radio was asked again since it failed, and the next try.
    @ObservationIgnored private var radioTries = 0
    @ObservationIgnored private var radioRetry: ScheduledAction?
    /// Bumped whenever the queue is replaced, so a radio fetch for an old queue is discarded.
    @ObservationIgnored public private(set) var queueGeneration = 0
    @ObservationIgnored private var exhaustedRadioSeed: String?

    @ObservationIgnored private var sleepAction: ScheduledAction?
    /// Long sets' spots, oldest first, and the long one playing now (`LongSets.swift`).
    @ObservationIgnored var longSpotOrder: [(key: String, at: TimeInterval)] = []
    @ObservationIgnored var longNow: (key: String, at: TimeInterval, length: TimeInterval)?
    /// Whether a transition from the one song goes into the other at a place the listener chose. Set by `PlaybackSystem`.
    @ObservationIgnored public var entersAtPlace: (@MainActor (Track, Track) -> Bool)?
    /// What was handed to the engine as the next song left out one that starts where it was left.
    @ObservationIgnored private var leftForSpot = false
    /// The sleep timer's last minute: the music fades out instead of stopping at once.
    @ObservationIgnored private var sleepFadeStep: ScheduledAction?
    @ObservationIgnored private var sleepFade: Float = 1

    @ObservationIgnored private var listenedSeconds: TimeInterval = 0
    @ObservationIgnored private var lastTickTime: TimeInterval = 0
    /// When the last tick arrived, by the clock: a long gap between ticks counts as listening only if the song moved
    /// on by about as much (see `listenedDelta`).
    @ObservationIgnored private var lastTickWall: Date?
    @ObservationIgnored private var playRecorded = false
    @ObservationIgnored private var heardMost = false

    /// Each song's own tempo, start and end, and the soft Next (SongAdjustments.swift).
    var songSettings = SongSettings()
    /// An engine that can't keep to a song's own end (Spotify): the song plays on past it this time.
    @ObservationIgnored var pastOwnEnd = false
    /// Where such an engine was last sent, and when: it may go on telling the old place for a moment.
    @ObservationIgnored var sentTo: (position: TimeInterval, at: Date)?
    /// Told after the tempos, or the starts and ends, remembered per song changed: the app saves them.
    @ObservationIgnored public var onTemposChanged: (@MainActor (SongRecords<SongTempo>) -> Void)?
    @ObservationIgnored public var onTrimsChanged: (@MainActor (SongRecords<SongTrim>) -> Void)?
    var settingsClock: Date { scheduler.now }
    /// Each once: the listener's own files play on a service's.
    var adjustingEngines: [any SongAdjustingEngine] {
        var seen: Set<ObjectIdentifier> = []
        return providers.values.compactMap { $0.playbackEngine as? any SongAdjustingEngine }.filter { seen.insert(ObjectIdentifier($0)).inserted }
    }
    func songSettingsChanged() {
        followHeardRate()
        notify(.timing)
    }

    /// Takes the rate the engine plays at now. True: it changed.
    @discardableResult func followHeardRate() -> Bool {
        let now = activeEngine?.heardRate ?? rate
        guard now != heardRate else { return false }
        heardRate = now
        return true
    }

    /// The music while the transition editor is open (PlayerEditing.swift).
    @ObservationIgnored var editorPause = EditorPause()
    /// What starts in this turn was chosen before the editor opened (`picksWaitForEditor`).
    @ObservationIgnored public internal(set) var waitsForEditor = false
    /// Told when the editor's preview has to end: the listener plays or pauses the music.
    @ObservationIgnored public var endsPreview: (@MainActor () -> Void)?
    /// Asked before the music goes on after the editor: true when a call has the sound, and it plays after that instead.
    @ObservationIgnored var playsAfterInterruption: (@MainActor () -> Bool)?
    /// Whether another of the listener's devices plays now (the hub). Nil: there is none.
    @ObservationIgnored public var anotherDevicePlays: (@MainActor () -> Bool)?

    // Playing in sync (PlayerSync.swift, and the extension at the end of this file).
    private var syncGate: (any SyncGate)?
    /// The player moves by the group's order: nobody is told.
    @ObservationIgnored private var syncOrdered = false
    @ObservationIgnored private var syncAtEnd = false
    /// The song is to play, but waits, silent, for the moment it starts everywhere.
    @ObservationIgnored private var syncWaits = false
    /// Stopped on this device alone (`pauseHere`): silent through the group's next songs too, until Play.
    @ObservationIgnored private var syncHeld = false
    /// The song is loading or being put in place, and where it was asked for meanwhile.
    @ObservationIgnored private var syncLoads = false
    @ObservationIgnored private var syncPlace: TimeInterval?
    @ObservationIgnored private var syncError: (any Error)?

    public static let maxRecentlyPlayed = 100
    public static let maxRadioBatch = 25
    private static let maxNamesCompared = 500
    public static let maxCrossfade: TimeInterval = 12
    static let maxConsecutiveFailures = 5
    /// Seconds the position may be off from what the others were told before they are told again.
    static let toldDrift: TimeInterval = 1.5

    public init(scheduler: (any PlaybackScheduler)? = nil) {
        self.scheduler = scheduler ?? SystemScheduler()
    }

    public func register(_ provider: any MusicProvider) {
        providers[provider.id] = provider
        let engine = provider.playbackEngine
        applyAudioSettings(to: engine)
        wireAdjustments(engine)
        engine.onEvent = { [weak self, weak engine] event in
            guard let self, let engine, engine === self.activeEngine else { return }
            self.handle(event)
        }
        if let reporting = engine as? any DurationReportingEngine {
            // Not limited to the active engine: the length of a prepared next track is worth keeping too.
            reporting.onDurationResolved = { [weak self] trackID, seconds in
                self?.learnStreamDuration(seconds, for: trackID)
            }
        }
        if let reporting = engine as? any PrepareReportingEngine {
            reporting.onPrepareFailed = { [weak self, weak engine] trackID, error in
                guard let self, let engine, engine === self.activeEngine else { return }
                self.prepareFailed(trackID, error)
            }
        }
    }

    public func provider(for id: ProviderID) -> (any MusicProvider)? { providers[id] }

    /// Subscribe to coarse player changes. Keep the returned id to unsubscribe.
    @discardableResult
    public func addChangeHandler(_ handler: @escaping @MainActor (PlayerChange) -> Void) -> UUID {
        let id = UUID()
        changeHandlers[id] = handler
        return id
    }

    public func removeChangeHandler(_ id: UUID) {
        changeHandlers[id] = nil
    }

    // MARK: Another device plays

    /// Asked before the listener's own list starts: true when another device plays it instead. Told the songs in the order
    /// they would play in, the place to start at and whether they are shuffled; whoever takes them calls
    /// `listTakenElsewhere`. Nil (the Mac app): everything plays here.
    @ObservationIgnored public var startsElsewhere: (@MainActor ([QueueEntry], Int, Bool) -> Bool)?
    /// Whether shuffle is on at the device that would play it; nil when that is this one.
    @ObservationIgnored public var shufflesElsewhere: (@MainActor () -> Bool?)?
    /// More songs of the list another device took.
    @ObservationIgnored public var moreElsewhere: (@MainActor ([Track]) -> Void)?
    @ObservationIgnored private var listsElsewhere = 0
    @ObservationIgnored private var lastListIsElsewhere = false

    /// Another device plays what was picked here: whatever still loads to be played, or to follow the last list, is out of
    /// date. This queue stays as it is.
    public func listTakenElsewhere() {
        pickCount += 1
        listsElsewhere += 1
        frontElsewhere = []
        lastListIsElsewhere = true
    }

    /// The list started last, here or on another device: for the pages of it that load later (`append(_:to:from:)`).
    public struct StartedList: Equatable, Sendable {
        let queue: Int
        let elsewhere: Int?
    }

    public var startedList: StartedList { StartedList(queue: queueGeneration, elsewhere: lastListIsElsewhere ? listsElsewhere : nil) }

    /// Whether that list is still the one that plays.
    public func isStarted(_ list: StartedList) -> Bool {
        list == startedList && (list.elsewhere != nil || currentIndex != nil)
    }

    /// The next songs of a started list, where it plays. False once something else took its place.
    @discardableResult
    public func append(_ tracks: [Track], to list: StartedList, from context: PlaybackContext? = nil) -> Bool {
        guard isStarted(list) else { return false }
        if list.elsewhere == nil {
            appendToContext(tracks, from: context)
        } else {
            let playable = tracks.filter(\.isPlayable)
            if !playable.isEmpty { moreElsewhere?(playable) }
        }
        return true
    }

    /// No more pages of a list come (`play` with `pagesFollow`): all are there, or the rest couldn't be loaded. The songs
    /// before the one it started with follow now on the other device; here they wait in the queue already.
    public func listEnded(_ list: StartedList) {
        guard isStarted(list), list.elsewhere != nil, !frontElsewhere.isEmpty else { return }
        let front = frontElsewhere
        frontElsewhere = []
        moreElsewhere?(front)
    }

    // MARK: Queue commands

    /// Replace the queue with `tracks` and start playing, on the device that plays now (`startsElsewhere`). Started
    /// further down, the songs before that one follow after the last.
    /// - Parameters:
    ///   - index: the track to start with. nil starts at the first track, or a random one when shuffling.
    ///   - shuffled: true/false turns shuffle on/off; nil keeps the current shuffle setting.
    ///   - context: shown as "Playing from <title>".
    ///   - pagesFollow: later pages of the list are still to come (`append(_:to:from:)`), and then `listEnded`.
    public func play(_ tracks: [Track], startAt index: Int? = nil, shuffled: Bool? = nil, from context: PlaybackContext? = nil,
                     pagesFollow: Bool = false) {
        play(tracks, startAt: index, shuffled: shuffled, from: context, here: false, pagesFollow: pagesFollow)
    }

    /// The same on this device, whatever another one plays: what the app itself starts here (a party's wishes).
    public func playHere(_ tracks: [Track], from context: PlaybackContext? = nil) {
        play(tracks, startAt: nil, shuffled: nil, from: context, here: true, pagesFollow: false)
    }

    private func play(_ tracks: [Track], startAt index: Int?, shuffled: Bool?, from context: PlaybackContext?, here: Bool,
                      pagesFollow: Bool) {
        let playable = tracks.indices.filter { tracks[$0].isPlayable }
        guard !playable.isEmpty else { return }
        let useShuffle = shuffled ?? (here ? nil : shufflesElsewhere?()) ?? shuffleEnabled

        // The first playable track at or after the requested index.
        let startSource: Int
        if let index {
            startSource = playable.first { $0 >= index } ?? playable[0]
        } else if useShuffle {
            startSource = playable.randomElement() ?? playable[0]
        } else {
            startSource = playable[0]
        }
        // The one the listener starts is tried whatever is remembered about it.
        tryAfresh(tracks[startSource])

        learnCatalogDurations(tracks)
        var entries: [QueueEntry] = []
        var start = 0
        for i in playable {
            if i == startSource { start = entries.count }
            entries.append(QueueEntry(track: withKnownDuration(tracks[i]), context: context))
        }
        let listed = entries
        var front: [UUID] = []
        if useShuffle {
            let first = entries.remove(at: start)
            entries = [first] + smartShuffled(entries)
        } else {
            let order = QueueOrder.started(entries.map(\.uid), at: start)
            entries = Self.entries(entries, in: order.order)
            front = order.moved
        }
        if !here, let startsElsewhere {
            // That queue goes on with what is sent later, so the front waits for the last page.
            let later = pagesFollow ? front.count : 0
            if startsElsewhere(Array(entries.dropLast(later)), 0, useShuffle) {
                frontElsewhere = entries.suffix(later).map(\.track)
                return
            }
        }

        keepEarlierQueue(replacedBy: listed)
        queueIsPrivate = isPrivate
        resetQueueState()
        countPick()
        shuffleEnabled = useShuffle
        if !useShuffle { discovers = false }
        if useShuffle { originalRank = Self.rankMap(listed) }
        movedBehind = Set(front)
        queue = entries
        currentIndex = nil
        notify(.queue)
        startEntry(at: 0)
    }

    public func play(_ track: Track, from context: PlaybackContext? = nil) { play([track], from: context) }

    /// Replace the queue with `entries` exactly as given (uids, flags and contexts kept, nothing reshuffled), make
    /// `index` current and load it at `position`. With `autoplay: false` the track is cued paused once the engine is
    /// ready, so a caller can seek to a fresher position and then `resume()`. Used by cross-device handoff.
    public func load(_ entries: [QueueEntry], at index: Int, position: TimeInterval, shuffle: Bool, repeatMode: RepeatMode, autoplay: Bool) {
        guard entries.indices.contains(index) else { return }
        if !autoplay { musicUnwanted() }
        // Asked for paused while a call holds the sound: it stays paused after it. (The load alone doesn't say who wants that.)
        if !autoplay, !isPlaying { (activeEngine as? any TimedPlaybackEngine)?.pause() }
        learnCatalogDurations(entries.map(\.track))
        keepEarlierQueue(replacedBy: entries)
        queueIsPrivate = isPrivate
        resetQueueState()
        countPick()
        shuffleEnabled = shuffle
        if !shuffle { discovers = false }
        queue = entries.map { entry in
            var e = entry
            e.track = withKnownDuration(entry.track)
            return e
        }
        currentIndex = nil
        setRepeatQuietly(repeatMode)
        notify(.queue)
        startEntry(at: index, startAt: max(0, position), autoplay: autoplay)
    }

    /// What was heard last on another device goes on here: `entries` take the queue's place (which is kept as an earlier
    /// one), paused at `position`. Nothing is loaded until Play, as after `restore`. With `entries` nil only the place in
    /// this queue changes. Not while something plays here, or is only paused for the transition editor.
    @discardableResult
    public func cue(_ entries: [QueueEntry]?, at index: Int, position: TimeInterval, repeatMode: RepeatMode) -> Bool {
        guard !isPlaying, !editorPause.givesBack, syncGate == nil, (entries ?? queue).indices.contains(index) else { return false }
        if let entries {
            learnCatalogDurations(entries.map(\.track))
            keepEarlierQueue(replacedBy: entries, offers: false)
        }
        var next = snapshot()
        if let entries {
            next.queue = entries.map { entry in
                var e = entry
                e.track = withKnownDuration(entry.track)
                return e
            }
            (next.shuffle, next.discover, next.originalOrder, next.isPrivate) = (false, nil, nil, nil)
        }
        next.currentIndex = index
        next.position = max(0, position)
        next.repeatMode = repeatMode
        restore(next)
        return true
    }

    /// Puts an earlier queue back and plays on where it was left: the songs, the place, the position and shuffle. Repeat
    /// stays as it is. The queue it replaces is kept in its place. In a Private Session it stays in the list as it was,
    /// since nothing of the session is kept. False when it isn't there any more. `fromStart` (Continue Listening): the song
    /// plays from its beginning instead.
    @discardableResult
    public func restoreEarlierQueue(_ id: UUID, fromStart: Bool = false) -> Bool {
        guard let kept = earlierQueues.first(where: { $0.id == id }), kept.current != nil else { return false }
        if !isPrivate { earlierQueues.removeAll { $0.id == id } }
        keepEarlierQueue(replacedBy: kept.queue, tell: false)
        queueIsPrivate = isPrivate
        onEarlierQueuesChanged?(earlierQueues)
        learnCatalogDurations(kept.queue.map(\.track))
        resetQueueState()
        countPick()
        shuffleEnabled = kept.shuffle
        discovers = kept.shuffle && kept.discover == true
        if kept.shuffle, let order = kept.originalOrder {
            originalRank = Dictionary(order.enumerated().map { ($1, $0) }, uniquingKeysWith: { a, _ in a })
        }
        queue = kept.queue.map { entry in
            var e = Self.withoutWrongCopy(entry)
            e.track = withKnownDuration(e.track)
            return e
        }
        currentIndex = nil
        notify(.queue)
        if fromStart, let song = kept.current?.track { forgetWhereLeft(song) }
        startEntry(at: kept.currentIndex, startAt: fromStart ? 0 : max(0, kept.position))
        return true
    }

    /// The songs of `seed`'s radio, from the service it plays from here: with `playsElsewhere` its copy's, without the copy
    /// itself, which the seed stands for in the queue. Its own service's when there is no copy (C#: `StationAsync`).
    public func station(for seed: Track) async throws -> [Track] {
        if seed.provider == .local {
            guard let match = stationMatch(seed) else { throw ProviderError.notSupported("A radio from a file without a match") }
            return try await station(for: match).filter { $0.id != match.id }
        }
        var copy: Track?
        if let ask = standInAhead, playsFromACopy(seed) {
            do {
                copy = try await copyAhead(ask, seed, current ?? seed)
            } catch where !ConnectionErrors.isConnection(error) {
                // No connection is no answer, for its own service neither. Anything else: its own service is asked.
            }
            try Task.checkCancellation()
        }
        if let copy, let other = providers[copy.provider], other.capabilities.contains(.radio) {
            return try await other.radio(seed: copy).filter { $0.id != copy.id }
        }
        guard let provider = providers[seed.provider] else { throw ProviderError.notSupported("radio") }
        return try await provider.radio(seed: seed)
    }

    private func hasStation(_ song: Track) -> Bool {
        song.provider == .local ? stationMatch(song) != nil : providers[song.provider]?.capabilities.contains(.radio) == true
    }

    /// The match of one of the listener's files, when its service has radios here.
    private func stationMatch(_ song: Track) -> Track? {
        guard let match = matchOf?(song), match.provider != .local, hasStation(match) else { return nil }
        return match
    }

    /// Not a song that plays from its own service after all: its copy can't be found or played now.
    private func playsFromACopy(_ track: Track) -> Bool {
        track.extra["substituteFor"] == nil && playsElsewhere?(track) == true
            && !queue.contains { $0.track.id == track.id && playingItself.contains($0.uid) }
    }

    /// Start a radio station seeded by `seed`. The seed plays first.
    public func playRadio(seed: Track) async {
        guard providers[seed.provider] != nil else { return fail(String(localized: "\(seed.provider.displayName) isn't available.", bundle: .app)) }
        // Another device can't do anything with a file's id.
        let from = seed.provider == .local ? stationMatch(seed) : seed
        let context = from.map { PlaybackContext.radio(title: seed.title, seedID: $0.providerID, provider: $0.provider) }
        let editor = editorPause.editor
        do {
            let tracks = try await station(for: seed)
            if editor != editorPause.editor { picksWaitForEditor() }
            learnCatalogDurations(tracks)
            var seen: Set<String> = [seed.id]
            play([seed] + tracks.filter { seen.insert($0.id).inserted && !blocks($0) }, startAt: 0, shuffled: false, from: context)
        } catch {
            if editor != editorPause.editor { picksWaitForEditor() }
            play([seed], from: context)
        }
    }

    /// Start a radio from an artist/playlist seed (`ArtistDetail.radioSeed`, a playlist id).
    public func playRadio(seedID: String, provider id: ProviderID, title: String) async {
        guard let provider = providers[id] else { return fail(String(localized: "\(id.displayName) isn't available.", bundle: .app)) }
        let editor = editorPause.editor
        do {
            let tracks = try await provider.radio(seedID: seedID)
            if editor != editorPause.editor { picksWaitForEditor() }
            let station = Self.dedupe(tracks), wanted = station.filter { !blocks($0) }
            play(wanted.isEmpty ? station : wanted, startAt: 0, shuffled: false, from: .radio(title: title, seedID: seedID, provider: id))
        } catch {
            fail(error.localizedDescription)
        }
    }

    /// Play `track` now, keeping the rest of the queue: it goes in right after the current entry and starts,
    /// and Up Next carries on after it. Used for songs picked from History.
    public func playNow(_ track: Track, from context: PlaybackContext? = nil) {
        guard track.isPlayable else { return }
        guard currentIndex != nil else { return playHere([track], from: context) }
        countPick()
        let at = upNextStartIndex
        insertUserEntries([track], at: at, context: context)
        tryAfresh(track)
        startEntry(at: at)
    }

    /// Insert right after the current entry ("Play Next"). Returns the new entries' ids (for Undo); none when
    /// nothing was playing and the songs simply started.
    @discardableResult
    public func playNext(_ tracks: [Track], from context: PlaybackContext? = nil) -> [UUID] {
        guard currentIndex != nil else { playHere(tracks, from: context); return [] }
        return insertUserEntries(tracks, at: upNextStartIndex, context: context)
    }

    /// Add after everything the user and the context queued, before autoplay entries ("Play Later").
    @discardableResult
    public func addToQueue(_ tracks: [Track], from context: PlaybackContext? = nil) -> [UUID] {
        guard currentIndex != nil else { playHere(tracks, from: context); return [] }
        let firstAuto = queue.indices.dropFirst(upNextStartIndex).first { queue[$0].isAutoplay } ?? queue.count
        return insertUserEntries(tracks, at: firstAuto, context: context)
    }

    /// Songs another device sends on: the later songs of a list it started here, or ones added there by hand (they come
    /// alike). As `addToQueue`, but before the list's songs that wait behind its end, so the list goes on after a song picked
    /// further down.
    public func addSent(_ tracks: [Track]) {
        // (While shuffling those stand anywhere.)
        let added = currentIndex == nil || shuffleEnabled ? addToQueue(tracks)
            : insertUserEntries(tracks, at: upNextStartIndex + QueueOrder.placeOfSent(in: upNext.map(Self.orderItem), moved: movedBehind), context: nil)
        sentHere.formUnion(added)
        rankAsTheListsNext(added)
    }

    /// Later songs of the list, added while shuffling: in the order from before the shuffle too they go behind the list, before
    /// what waits behind its end.
    private func rankAsTheListsNext(_ added: [UUID]) {
        guard !added.isEmpty, let ranks = originalRank else { return }
        let first = movedBehind.compactMap { ranks[$0] }.min() ?? (ranks.values.max() ?? -1) + 1
        var shifted = ranks.mapValues { $0 < first ? $0 : $0 + added.count }
        for (i, uid) in added.enumerated() { shifted[uid] = first + i }
        originalRank = shifted
    }

    /// The next page of the album or playlist that plays, loaded after its first songs started: they join the list's own,
    /// as if they had been there from the start (not as added by the listener). While shuffling they are mixed in among
    /// the songs still waiting. The song that comes next stays next. Songs that wait behind the list's end stay behind it.
    public func appendToContext(_ tracks: [Track], from context: PlaybackContext? = nil) {
        guard currentIndex != nil else { return }
        learnCatalogDurations(tracks)
        let entries = tracks.filter(\.isPlayable).map { QueueEntry(track: withKnownDuration($0), context: context) }
        guard !entries.isEmpty else { return }
        rankAsTheListsNext(entries.map(\.uid))
        var random = SystemRandomNumberGenerator()
        let order = QueueOrder.adding(entries.map(\.uid), to: upNext.map(Self.orderItem), moved: movedBehind, sent: sentHere,
                                      shuffled: shuffleEnabled, using: &random)
        queue = Array(queue[..<upNextStartIndex]) + Self.entries(Array(upNext) + entries, in: order)
        queueDidChange()
        addDiscoveries()
    }

    /// Undo for Play Next / Add to Queue: takes those entries out again if they are still waiting (one that
    /// already started stays).
    public func unqueue(_ uids: [UUID]) {
        let waiting = Set(uids).intersection(upNext.map(\.uid))
        guard !waiting.isEmpty else { return }
        _ = clearUpNext(where: { waiting.contains($0.uid) })
    }

    /// Insert at an absolute `queue` index. Indices at or before the current entry go to the start of Up Next.
    public func insert(_ tracks: [Track], at index: Int, from context: PlaybackContext? = nil) {
        guard currentIndex != nil else { return playHere(tracks, from: context) }
        insertUserEntries(tracks, at: max(upNextStartIndex, min(index, queue.count)), context: context)
    }

    /// Insert at an offset within `upNext` (0 = play next). Convenience for drag and drop into the Up Next list.
    public func insert(_ tracks: [Track], atUpNextOffset offset: Int, from context: PlaybackContext? = nil) {
        insert(tracks, at: upNextStartIndex + max(0, offset), from: context)
    }

    /// Remove an entry. Removing the current entry moves on to the next one (keeping play/pause state).
    public func remove(_ uid: UUID) {
        remove([uid])
    }

    public func remove(_ uids: some Collection<UUID>) {
        let doomed = Set(uids)
        guard !doomed.isEmpty, queue.contains(where: { doomed.contains($0.uid) }) else { return }
        let currentUID = currentEntry?.uid
        let removingCurrent = currentUID.map(doomed.contains) ?? false

        if removingCurrent, let c = currentIndex {
            // The new current is the first surviving entry after the old one that plays.
            let autoplay = shouldAutoplayOnSkip
            moveCount += 1
            let left = queue[(c + 1)...].filter { !doomed.contains($0.uid) }
            let nextUID = left.first { passedOver($0.uid) == nil }?.uid ?? afterPick(removing: doomed) ?? left.first?.uid
            queue.removeAll { doomed.contains($0.uid) }
            originalRank = originalRank?.filter { !doomed.contains($0.key) }
            currentIndex = nil
            if let nextUID, let n = queue.firstIndex(where: { $0.uid == nextUID }) {
                notify(.queue)
                go(to: n, autoplay: autoplay)
            } else if queue.isEmpty {
                clearQueue()
            } else {
                // The song before it is shown now, with its own length (audit 2026-12-20, BUG-31).
                currentIndex = queue.count - 1
                duration = queue[queue.count - 1].track.duration
                endQueue()
                notify(.queue)
                notify(.track)
            }
            return
        }

        queue.removeAll { doomed.contains($0.uid) }
        originalRank = originalRank?.filter { !doomed.contains($0.key) }
        currentIndex = currentUID.flatMap { uid in queue.firstIndex { $0.uid == uid } }
        queueDidChange()
    }

    /// Remove Up Next entries by their offsets within `upNext`.
    public func removeUpNext(atOffsets offsets: IndexSet) {
        let base = upNextStartIndex
        remove(offsets.compactMap { queue.indices.contains(base + $0) ? queue[base + $0].uid : nil })
    }

    /// SwiftUI `onMove` semantics on absolute `queue` indices.
    public func move(fromOffsets source: IndexSet, toOffset destination: Int) {
        let valid = source.filter { queue.indices.contains($0) }
        guard !valid.isEmpty else { return }
        let destination = max(0, min(destination, queue.count))
        let currentUID = currentEntry?.uid
        let moving = valid.map { index in
            var entry = queue[index]
            if entry.part == .pick { entry.origin = PlaylistRepeat.listeners }
            return entry
        }
        var remaining = queue.enumerated().filter { !valid.contains($0.offset) }.map(\.element)
        let removedBefore = valid.filter { $0 < destination }.count
        remaining.insert(contentsOf: moving, at: min(destination - removedBefore, remaining.count))
        guard remaining.map(\.uid) != queue.map(\.uid) else { return }
        movedAutoplay.formUnion(moving.filter(\.isAutoplay).map(\.uid))
        movedBehind.subtract(moving.map(\.uid))
        sentHere.subtract(moving.map(\.uid))
        queue = remaining
        currentIndex = currentUID.flatMap { uid in queue.firstIndex { $0.uid == uid } }
        queueDidChange()
    }

    /// SwiftUI `onMove` semantics on offsets within `upNext`.
    public func moveUpNext(fromOffsets source: IndexSet, toOffset destination: Int) {
        let base = upNextStartIndex
        move(fromOffsets: IndexSet(source.map { $0 + base }), toOffset: destination + base)
    }

    /// Moves the Up Next entry `uid` by `delta` places (negative: earlier), clamped to Up Next, found where it is
    /// now: a drag or menu that started before playback advanced or the queue changed still moves the song it
    /// started on. Returns false, changing nothing, when the entry is no longer in Up Next.
    @discardableResult
    public func moveUpNext(uid: UUID, by delta: Int) -> Bool {
        let next = Array(upNext)
        guard let from = next.firstIndex(where: { $0.uid == uid }) else { return false }
        let target = max(0, min(next.count - 1, from + delta))
        guard target != from else { return true }
        moveUpNext(fromOffsets: IndexSet(integer: from), toOffset: target > from ? target + 1 : target)
        return true
    }

    /// What "Clear Up Next" removed, so it can be put back (`restoreUpNext`).
    public struct ClearedUpNext: Sendable {
        /// The removed entries, in queue order, flags and context unchanged.
        public let entries: [QueueEntry]
        /// The current entry and every one after it before the clear, removed or kept, in order: where to put them back.
        let order: [UUID]
        /// The removed entries' places in the order from before shuffle was turned on, if it was on.
        let ranks: [UUID: Int]
        /// The ones of `order` that waited behind the list's end (none while shuffling).
        let moved: Set<UUID>
        /// The queue they came from (`queueGeneration`): once another album or playlist replaced it, they don't
        /// come back into the new one.
        let generation: Int
    }

    /// Empty the Up Next group: everything after the current song that autoplay didn't add (the rest of the album or
    /// playlist and what the listener queued). Autoplay's entries stay, and the current song plays on. Returns what
    /// was removed, for undo; nil when there was nothing to remove.
    ///
    /// `includingAutoplay` empties everything after the current song and stops a radio fetch, for a list that shows
    /// one group (the iOS app's Playing Next).
    @discardableResult
    public func clearUpNext(includingAutoplay: Bool = false) -> ClearedUpNext? {
        if includingAutoplay {
            // As before for that list: with nothing current, the whole queue goes.
            guard currentIndex != nil else { clearQueue(); return nil }
            cancelRadio()
        }
        return clearUpNext { includingAutoplay || !$0.isAutoplay }
    }

    /// Removes the Up Next entries `include` picks (never the current one), keeping what's needed to put them back.
    private func clearUpNext(where include: (QueueEntry) -> Bool) -> ClearedUpNext? {
        let before = queue[max(0, currentIndex ?? 0)...].map(\.uid)
        let removed = upNext.filter(include)
        guard !removed.isEmpty else { return nil }
        let doomed = Set(removed.map(\.uid))
        let ranks = originalRank?.filter { doomed.contains($0.key) } ?? [:]
        let currentUID = currentEntry?.uid
        queue.removeAll { doomed.contains($0.uid) }
        currentIndex = currentUID.flatMap { uid in queue.firstIndex { $0.uid == uid } }
        // No radio fetch here: Autoplay carries on as it was (and fills up as usual when the song ends), and Undo
        // gets back exactly the queue from before.
        queueDidChange()
        return ClearedUpNext(entries: removed, order: before, ranks: ranks, moved: shuffleEnabled ? [] : movedBehind.intersection(before),
                             generation: queueGeneration)
    }

    private func blocks(_ track: Track) -> Bool { isBlocked?(track) == true }

    /// Takes the waiting songs Songless had picked itself (radio, Autoplay, Shuffle & Discover) and that aren't to be
    /// suggested any more out of Up Next. What the listener chose stays, and so does the current song.
    @discardableResult
    public func removeBlockedSuggestions() -> ClearedUpNext? {
        discovery.forget { blocks($0) }
        return clearUpNext { !$0.isUserQueued && ($0.isAutoplay || $0.isDiscovery || $0.context?.kind == .radio) && blocks($0.track) }
    }

    /// Undo `clearUpNext`: the removed entries go back after the current song, each next to the ones it stood with
    /// (`QueueOrder.restored`); what still waits and what was queued since keeps its order. The current song isn't
    /// touched. Entries already back in the queue (by `uid`) are skipped, so restoring twice adds nothing, and
    /// nothing comes back once a new album or playlist replaced the queue.
    public func restoreUpNext(_ cleared: ClearedUpNext) {
        guard cleared.generation == queueGeneration else { return }
        let present = Set(queue.map(\.uid))
        let missing = cleared.entries.filter { !present.contains($0.uid) }
        guard !missing.isEmpty else { return }
        let restored = QueueOrder.restored(missing.map(Self.orderItem), to: upNext.map(Self.orderItem), before: cleared.order,
                                           current: currentEntry?.uid, moved: shuffleEnabled ? [] : movedBehind, sent: sentHere,
                                           movedThen: shuffleEnabled ? [] : cleared.moved)
        queue = Array(queue[..<upNextStartIndex]) + Self.entries(Array(upNext) + missing, in: restored.order)
        if !shuffleEnabled { movedBehind = restored.moved }
        if originalRank != nil {
            // (Only when shuffle was off in between: else they kept theirs, which later pages may have shifted.)
            for entry in missing where originalRank?[entry.uid] == nil { originalRank?[entry.uid] = cleared.ranks[entry.uid] }
        }
        queueDidChange()
    }

    /// `clearUpNext`, registered with `undoManager` as "Clear Up Next": Undo puts the songs back and Redo removes
    /// those same songs again (not ones queued since).
    public func clearUpNext(undoManager: UndoManager?) {
        guard let cleared = clearUpNext() else { return }
        registerUndo(of: cleared, with: undoManager)
    }

    /// Removes queued entries after the current song ("Remove from Queue", Delete in the queue), registered with
    /// `undoManager` as "Remove “<song>”" (or "Remove 3 Songs"): Undo puts the same entries (identity, flags,
    /// context) back in their places the way Clear Up Next's Undo does, without touching the current song, and Redo
    /// removes them again. The current song and history aren't removed here (`remove(_:)` covers those).
    @discardableResult
    public func removeUpNext(_ uids: some Collection<UUID>, undoManager: UndoManager?) -> ClearedUpNext? {
        let doomed = Set(uids)
        // The current song or one before it: removed the plain way (no undo).
        let elsewhere = doomed.subtracting(upNext.map(\.uid))
        if !elsewhere.isEmpty { remove(elsewhere) }
        guard let removed = clearUpNext(where: { doomed.contains($0.uid) }) else { return nil }
        registerUndo(of: removed, with: undoManager, actionName: Self.removeActionName(for: removed.entries))
        return removed
    }

    /// "Remove “Espresso”", "Remove 3 Songs": the Edit menu's Undo and Redo titles for a queue removal.
    public static func removeActionName(for entries: [QueueEntry]) -> String {
        entries.count == 1 ? "Remove “\(entries[0].track.title)”" : "Remove \(entries.count) Songs"
    }

    private func registerUndo(of cleared: ClearedUpNext, with undoManager: UndoManager?, actionName: String = clearUpNextActionName) {
        guard let undoManager else { return }
        undoManager.registerUndo(withTarget: self) { player in
            MainActor.assumeIsolated {
                player.restoreUpNext(cleared)
                undoManager.registerUndo(withTarget: player) { player in
                    MainActor.assumeIsolated {
                        let uids = Set(cleared.entries.map(\.uid))
                        guard let again = player.clearUpNext(where: { uids.contains($0.uid) }) else { return }
                        player.registerUndo(of: again, with: undoManager, actionName: actionName)
                    }
                }
                undoManager.setActionName(actionName)
            }
        }
        undoManager.setActionName(actionName)
    }

    public static let clearUpNextActionName = "Clear Up Next"

    /// Stop and empty the queue.
    public func clearQueue() {
        musicUnwanted()
        syncGate?.stopped()
        activeEngine?.stop()
        resetQueueState()
        queue = []
        currentIndex = nil
        currentTime = 0
        duration = nil
        state = .idle
        needsLoad = false
        queueDidChange()
        notify(.track)
        notify(.state)
    }

    /// The queue once `uid` is picked in it, and where that song stands then: picked further down it comes next, and the
    /// songs skipped follow behind what comes after it (`QueueOrder.jumped`). Changes nothing here; for a jump on another device.
    public func jumped(to uid: UUID) -> (queue: [QueueEntry], index: Int)? {
        orderAfterJump(to: uid).map { (Self.entries(queue, in: $0.order), $0.current) }
    }

    private func orderAfterJump(to uid: UUID) -> (order: [UUID], current: Int, moved: [UUID])? {
        guard let i = queue.firstIndex(where: { $0.uid == uid }) else { return nil }
        // Songs passed over stay where they are, and keep saying why.
        return QueueOrder.jumped(queue.map(Self.orderItem), current: currentIndex, to: i, stay: Set(skips.keys.filter { passedOver($0) != nil }),
                                 sent: sentHere)
    }

    /// Plays an entry of the queue. Songs skipped on the way down aren't left behind: they follow behind what comes after it.
    public func jump(to uid: UUID) {
        guard let i = queue.firstIndex(where: { $0.uid == uid }) else { return }
        countPick()
        toldSkipped.remove(uid)
        // Tried as if nothing was known about it. A search that runs is as fresh as another one, and a copy that stands
        // ready keeps the reason that is told once it is heard.
        if queue[i].playsFor == nil, !isFindingStandIn(uid) { forgetFailures(of: uid) }
        tryAfresh(queue[i].playsFor ?? queue[i].track)
        guard let after = orderAfterJump(to: uid) else { return }
        movedReached(after.order, at: after.current, skipped: after.moved)
        let reorders = after.order != queue.map(\.uid)
        if reorders { queue = Self.entries(queue, in: after.order) }
        startEntry(at: after.current)
        // Told once the picked song is the current one: a party puts its wishes right after that.
        if reorders { notify(.queue) }
    }

    /// The song at `current` is the current one now: which songs still wait behind the list's end (`QueueOrder.reached`).
    private func movedReached(_ order: @autoclosure () -> [UUID], at current: Int, skipped: [UUID] = []) {
        // (While shuffling, the list's own order is kept in `originalRank`.)
        guard !shuffleEnabled, !movedBehind.isEmpty || !skipped.isEmpty else { return }
        movedBehind = QueueOrder.reached(order(), at: current, moved: movedBehind, skipped: skipped)
    }

    // MARK: Transport

    public func togglePlayPause() {
        if isPlaying { pause() } else { resume() }
    }

    public func pause() {
        musicUnwanted()
        pauseNow()
    }

    /// Pauses for whoever asks, the listener or the transition editor.
    func pauseNow() {
        if let syncGate { return syncPause(syncGate) }
        if isWaitingForConnection {
            // Paused: the song stays where it is, also once the network is back.
            endConnectionWait()
            loadAutoplays = false
            if pendingRadioAdvance != nil { pendingRadioAdvance = false }
            if !needsLoad { activeEngine?.pause() }
            setState(.paused)
            return
        }
        guard !needsLoad else { return }
        if state == .loading, loadAutoplays {
            loadAutoplays = false
            // It no longer plays: told at once, as from the C# core (the others hear `loading` end).
            notify(.state)
        }
        // Waiting on radio after the last track: cue the next one paused when it arrives.
        if pendingRadioAdvance != nil { pendingRadioAdvance = false }
        activeEngine?.pause()
        // The engine has nothing to say yet about the song that is being prepared (or looked for), nor about one that is over.
        if pendingLoad != nil || searchesStandIn || (pendingRadioAdvance != nil && (state == .loading || currentFinished)) {
            pendingLoad?.autoplay = false
            loadAutoplays = false
            setState(.paused)
        }
    }

    /// Play from the current position. Loads the current entry first if needed (after restore, stop, end or failure).
    public func resume() {
        musicWanted()
        resumeNow()
    }

    func resumeNow() {
        guard let i = currentIndex, queue.indices.contains(i) else {
            if !queue.isEmpty { startEntry(at: firstIndex) }
            return
        }
        if let syncGate {
            syncHeld = false
            return syncGate.resumes()
        }
        if pendingRadioAdvance != nil {
            // The listener already moved past this track; play the next one once radio delivers it.
            pendingRadioAdvance = true
            if currentFinished { waitForRadio() }
            // Nobody asks any more (it was paused while there was no connection): ask now.
            if radioTask == nil, radioRetry == nil { requestRadio() }
            return
        }
        if pendingLoad != nil || searchesStandIn {
            // The engine has nothing to play yet: it starts once the song is there.
            pendingLoad?.autoplay = true
            let pausedWhileLoading = state == .loading && !loadAutoplays
            loadAutoplays = true
            setState(.loading)
            // Already loading, paused meanwhile: it plays again, told at once like the pause (the others hear `loading`).
            if pausedWhileLoading { notify(.state) }
            return
        }
        switch state {
        case _ where needsLoad || activeEngine == nil:
            toldSkipped.remove(queue[i].uid)
            startEntry(at: i, startAt: currentTime)
        case .ended:
            startEntry(at: firstIndex)
        case .failed:
            startEntry(at: i, startAt: currentTime)
        case .loading:
            let was = loadAutoplays
            loadAutoplays = true
            // Paused while it loaded and now asked to play: told at once, as from the C# core (`loading` again).
            if !was { notify(.state) }
            activeEngine?.play()
        default:
            activeEngine?.play()
        }
    }

    /// Stop playback but keep the queue. Play resumes the current entry from the start.
    public func stop() {
        musicUnwanted()
        syncGate?.stopped()
        activeEngine?.stop()
        cancelLoad()
        endConnectionWait()
        clearRadioAdvance()
        needsLoad = true
        currentTime = 0
        state = .paused
        notify(.state)
        notify(.timing)
    }

    /// Another song plays, also after a pause: the listener moved on. Repeat One ends with that song.
    public func next() {
        moveCount += 1
        leaveRepeatOne()
        blendIntoNext()
        advance(autoplay: true)
    }

    /// The soft Next: asks the engine to blend into the next song, which `startEntry` then adopts. Nothing happens (and
    /// Next is instant, as ever) when it isn't on, nothing plays, or the next song isn't ready.
    private func blendIntoNext() {
        guard syncGate == nil, songSettings.softNext, state == .playing, pendingLoad == nil, !needsLoad, let engine = activeEngine as? any SongAdjustingEngine,
              let next = nextIndex(wrapping: repeatMode == .all) else { return }
        let track = queue[next].track
        // (A long set left in the middle starts there, also when it was made ready for the place chosen in it.)
        guard providers[track.provider]?.playbackEngine === engine, !hasSpot(track) else { return }
        _ = engine.blend(into: track, over: Self.softNextSeconds)
    }

    /// Restarts the track if more than 3 seconds in (or at the start of the queue), else goes back one.
    public func previous() {
        guard let i = currentIndex else { return }
        if currentTime > ownStart + 3 || indexBefore(i) == nil {
            seek(to: ownStart)
        } else {
            goBack(from: i)
        }
    }

    /// Goes back one entry whatever the position, and plays it as Next does. Now Playing's card swipe shows the
    /// previous song as a card, so it goes there instead of restarting this one like `previous()`.
    public func backOneEntry() {
        guard let i = currentIndex else { return }
        goBack(from: i)
    }

    /// The last entry before `i` that isn't passed over.
    private func indexBefore(_ i: Int) -> Int? { queue[..<min(i, queue.count)].lastIndex { passedOver($0.uid) == nil } }

    private func goBack(from i: Int) {
        guard let before = indexBefore(i) else { return }
        // Pressed again before the song it went to plays: still from where the listener set out.
        let from = goingBack.flatMap { $0.to == queue[i].uid ? $0.from : nil } ?? queue[i].uid
        moveCount += 1
        leaveRepeatOne()
        goingBack = (to: queue[before].uid, from: from)
        go(to: before, autoplay: true)
    }

    /// The listener goes back to `to`, from `from`, and it hasn't played for `playsAfterBack` yet: if it can't play, the
    /// song before it is next. The one after it would only take the listener back to where they came from.
    @ObservationIgnored private var goingBack: (to: UUID, from: UUID)?
    private static let playsAfterBack: TimeInterval = 3

    /// What plays when the current song can't. When none of the songs before can play either, it is the one the listener
    /// came from.
    private func indexAfterFailure() -> Int? {
        let following = nextIndex(wrapping: repeatMode == .all)
        guard let i = currentIndex, let back = goingBack, back.to == queue[i].uid else { return following }
        if let before = indexBefore(i) {
            goingBack = (to: queue[before].uid, from: back.from)
            return before
        }
        goingBack = nil
        return queue.firstIndex { $0.uid == back.from } ?? following
    }

    /// The listener chose another song: repeating one is about the song that was playing.
    private func leaveRepeatOne() {
        if repeatMode == .one { repeatMode = .off }
    }

    public func seek(to seconds: TimeInterval) {
        let target = max(0, min(seconds, duration ?? .greatestFiniteMagnitude))
        if let syncGate { return syncSeek(syncGate, to: target) }
        // Back into the song after Next at the end of the queue (or after its end): it plays on, and the radio still
        // being fetched only fills Up Next.
        let playsOn = pendingRadioAdvance == true
        clearRadioAdvance()
        // Before the engine: it may answer at once.
        noteOwnEnd(at: target)
        sentTo = (target, scheduler.now)
        if pendingLoad != nil {
            pendingLoad?.position = target
        } else if !needsLoad, !searchesStandIn {
            activeEngine?.seek(to: target)
            if playsOn { activeEngine?.play() }
        }
        currentTime = target
        lastTickTime = target
        notify(.timing)
    }

    public func skip(by seconds: TimeInterval) {
        seek(to: currentTime + seconds)
    }

    // MARK: Sleep timer

    /// Pause after `minutes` of wall-clock time.
    public func setSleepTimer(minutes: Double) {
        sleepAction?.cancel()
        let seconds = max(0, minutes * 60)
        sleepTimer = .at(scheduler.now.addingTimeInterval(seconds))
        sleepAction = scheduler.schedule(after: seconds) { [weak self] in self?.sleepTimerFired() }
        stopSleepFade()
        sleepFadeStep = scheduler.schedule(after: max(0, seconds - Self.sleepFadeSeconds)) { [weak self] in self?.sleepFadeTick() }
        updatePrepareNext()
    }

    /// Pause when the last song of the playlist or album ends (the last one Autoplay didn't add). Like
    /// `setSleepTimerEndOfTrack()` from that song on; until then everything plays as usual.
    public func setSleepTimerEndOfList() {
        guard currentEntry != nil else { return }
        sleepAction?.cancel()
        sleepAction = nil
        stopSleepFade()
        sleepTimer = .endOfList
        updatePrepareNext()
    }

    /// The sleep timer stops the music when this song ends: End of Song, or End of List on its last song.
    private var stopsAfterThisSong: Bool {
        switch sleepTimer {
        case .endOfTrack: return true
        case .endOfList:
            guard let at = currentIndex else { return false }
            return !queue.dropFirst(at + 1).contains { !$0.isAutoplay && passedOver($0.uid) == nil }
        default: return false
        }
    }

    private static let sleepFadeSeconds: TimeInterval = 60
    private var engineVolume: Float { volumeLevel * sleepFade }

    /// One step of the last minute, about each second: the volume follows the time left, quieter faster towards the end.
    /// Only for a sound this device makes itself; Spotify's app or a Connect speaker keeps its own volume.
    private func sleepFadeTick() {
        sleepFadeStep = nil
        guard let left = sleepTimerRemaining else { return }
        let share = Float(max(0, min(1, left / Self.sleepFadeSeconds)))
        setSleepFade(activeEngine is ConfigurableAudioEngine && isPlaying ? share * share : 1)
        if left > 0.25 {
            sleepFadeStep = scheduler.schedule(after: min(1, left)) { [weak self] in self?.sleepFadeTick() }
        }
    }

    private func setSleepFade(_ fade: Float) {
        guard abs(sleepFade - fade) >= 0.001 else { return }
        sleepFade = fade
        activeEngine?.volume = engineVolume
    }

    /// Back to the full volume, set while paused after the timer stopped the music, so Play is as loud as before.
    private func stopSleepFade() {
        sleepFadeStep?.cancel()
        sleepFadeStep = nil
        setSleepFade(1)
    }

    /// Pause when the current track ends. The next entry is loaded paused, so Play continues from there (with Repeat One, the
    /// same song from its start). Without a song there is no end to wait for: nothing changes (Siri, a link).
    public func setSleepTimerEndOfTrack() {
        guard currentEntry != nil else { return }
        sleepAction?.cancel()
        sleepAction = nil
        stopSleepFade()
        sleepTimer = .endOfTrack
        updatePrepareNext()
    }

    public func cancelSleepTimer() {
        sleepAction?.cancel()
        sleepAction = nil
        stopSleepFade()
        sleepTimer = .off
        updatePrepareNext()
    }

    private func sleepTimerFired() {
        sleepAction = nil
        sleepTimer = .off
        pause()
        stopSleepFade()
        updatePrepareNext()
    }

    // MARK: Persistence

    public func snapshot() -> PlayerSnapshot {
        let order = originalRank.map { rank in queue.map(\.uid).filter { rank[$0] != nil }.sorted { rank[$0]! < rank[$1]! } }
        return PlayerSnapshot(
            queue: queue,
            currentIndex: currentIndex,
            position: currentTime,
            shuffle: shuffleEnabled,
            discover: shuffleEnabled && discovers ? true : nil,
            repeatMode: repeatMode,
            originalOrder: order,
            recentlyPlayed: recentlyPlayed,
            savedAt: scheduler.now,
            isPrivate: queueIsPrivate ? true : nil,
            longSpots: longSpotOrder.isEmpty ? nil : longSpots
        )
    }

    /// Put back a saved queue, paused at the saved position. Nothing is resolved or loaded until Play,
    /// so launch stays instant and offline-safe.
    public func restore(_ snapshot: PlayerSnapshot) {
        syncGate?.stopped()
        activeEngine?.stop()
        activeEngine = nil
        followHeardRate()
        resetQueueState()
        queueIsPrivate = snapshot.isPrivate == true
        restoreLongSpots(snapshot.longSpots)
        queue = snapshot.queue.map(Self.withoutWrongCopy)
        recentlyPlayed = Array(snapshot.recentlyPlayed.prefix(Self.maxRecentlyPlayed))
        shuffleEnabled = snapshot.shuffle
        discovers = snapshot.shuffle && snapshot.discover == true
        if snapshot.shuffle, let order = snapshot.originalOrder {
            originalRank = Dictionary(order.enumerated().map { ($1, $0) }, uniquingKeysWith: { a, _ in a })
        }
        setRepeatQuietly(snapshot.repeatMode)
        if let i = snapshot.currentIndex, queue.indices.contains(i) {
            currentIndex = i
            duration = queue[i].track.duration
            currentTime = max(0, min(snapshot.position, duration ?? snapshot.position))
            state = .paused
            needsLoad = true
        } else {
            currentIndex = nil
            currentTime = 0
            duration = nil
            state = .idle
            needsLoad = false
        }
        lastTickTime = currentTime
        followLongSet(currentTime)
        keepToPlaylist()
        notify(.queue)
        notify(.track)
        notify(.state)
        notify(.timing)
    }

    // MARK: Internals: loading

    /// Why a song loads, which decides what is kept from before.
    private enum LoadReason {
        /// Chosen, or its turn.
        case turn
        /// The one before it couldn't play.
        case skip
        /// The same song again where it stood: still the same play.
        case again
    }

    private func startEntry(at index: Int, startAt: TimeInterval = 0, autoplay: Bool = true, reason: LoadReason = .turn) {
        guard queue.indices.contains(index) else { return }
        // Another song chosen while the transition editor is open plays; one chosen before, and here only now, waits for its
        // end. (One whose turn came by itself says nothing.)
        var autoplay = autoplay
        if autoplay, reason == .turn, !syncAtEnd {
            if waitsForEditor, editorPause.wouldGoOn() { autoplay = false } else { musicWanted() }
        }
        // The same song again where it stood isn't a new start (`LongSets.swift`).
        let startAt = reason == .again ? startAt : longSetStart(queue[index].track, startAt)
        endConnectionWait()
        clearRadioAdvance()
        switch reason {
        case .turn: forgetConnectionFailures()
        case .skip: if connectionTrouble != nil { connectionTrouble = startAt }
        case .again: break
        }
        var track = queue[index].track
        // The engine went into it by itself already, with Flow or gapless: it goes on, also without a connection.
        let isIn = startAt <= 0 && activeEngine?.handedOffTrackID == track.id && providers[track.provider]?.playbackEngine === activeEngine
        switch beforeLoad?(track) {
        case .play(let other)? where other != track:
            diag("player", "playing \(other.provider.displayName) copy of \(track.title)")
            queue[index].track = other
            track = other
            notify(.queue)
        case .unavailable(let message)? where syncGate == nil && !isIn:
            return playOffline(from: index, position: startAt, autoplay: autoplay, message: message, reason: reason)
        default:
            break
        }
        diag("player", "load \(track.provider.displayName): \(track.title) – \(track.artistLine)")
        // The engine went into it by itself already, with Flow maybe somewhere in its middle: shown where it is, not at 0 first
        // (the lyrics would open at their top and jump).
        var position = startAt
        if startAt <= 0, let engine = activeEngine, engine.handedOffTrackID == track.id, providers[track.provider]?.playbackEngine === engine {
            position = engine.currentTime
        }
        makeCurrent(index, position: position, reason: reason)
        needsLoad = false
        discoveryTries = 0
        loadAutoplays = autoplay
        cancelLoad()
        let token = loadToken
        if keepToPlaylist() { notify(.queue) }
        let place = currentIndex ?? index
        // It plays, or is found out again.
        if skips[queue[place].uid] != nil { skips[queue[place].uid] = nil }
        syncStarts(at: place, position: startAt, plays: autoplay)

        if isFromElsewhere(queue[place]) {
            // Not asked of its own service: the song before goes quiet, and the copy is looked for at once.
            if let playing = activeEngine {
                playing.prepareNext(nil)
                playing.stop()
                activeEngine = nil
                followHeardRate()
            }
            state = .loading
            notify(.track)
            let why = Self.noCopy(of: track)
            return substituteOrSkip(why, error: ProviderError.unplayable(why), token: token, elsewhere: true)
        }
        if syncGate == nil, let error = ownFailures[queue[place].uid], track.extra["substituteFor"] == nil, isFindingStandIn(queue[place].uid) {
            // Its service has said no already, and its copy is still being looked for: that answer is waited for.
            activeEngine?.prepareNext(nil)
            activeEngine?.stop()
            state = .loading
            notify(.track)
            return substituteOrSkip(error.localizedDescription, error: error, token: token)
        }

        guard let provider = providers[track.provider] else {
            notify(.track)
            handleLoadFailure(String(localized: "\(track.provider.displayName) isn't available.", bundle: .app), token: token)
            return
        }
        let engine = provider.playbackEngine
        let previousEngine = activeEngine
        activeEngine = engine
        if let previousEngine, previousEngine !== engine {
            // Switching providers: the old engine must go quiet before the new one starts.
            previousEngine.prepareNext(nil)
            previousEngine.stop()
        }
        followHeardRate()
        engine.volume = engineVolume
        applyAudioSettings(to: engine)
        state = .loading
        pendingLoad = (startAt, autoplay)
        notify(.track)
        notify(.state)

        loadTask = Task { [weak self] in
            // A newer command may have replaced this load before the task got to run (and already stopped
            // this engine if it switched providers). Starting it now would play over the new track.
            guard !Task.isCancelled, let start = self?.takePendingLoad(token) else { return }
            do {
                let position = self?.startPosition(engine, track, asked: start.position) ?? start.position
                try self?.checkSync(engine, track)
                try await engine.load(track, startAt: position, autoplay: start.autoplay && self?.syncGate == nil)
                guard let self, token == self.loadToken else { return }
                if self.syncGate != nil { guard try await self.syncReady(engine, token: token) else { return } }
                self.updatePrepareNext()
                self.extendWithRadioIfNeeded()
                self.addDiscoveries()
            } catch {
                guard let self, token == self.loadToken, !(error is CancellationError) else { return }
                self.substituteOrSkip(error.localizedDescription, error: error, token: token)
            }
        }
    }

    /// How load `token` starts, now that the engine is asked for it. Nil when another load replaced it.
    private func takePendingLoad(_ token: Int) -> (position: TimeInterval, autoplay: Bool)? {
        guard token == loadToken, let start = pendingLoad else { return nil }
        pendingLoad = nil
        return start
    }

    private func makeCurrent(_ index: Int, position: TimeInterval, reason: LoadReason) {
        currentIndex = index
        movedReached(queue.map(\.uid), at: index)
        currentTime = position
        lastTickTime = position
        lastTickWall = nil
        duration = queue[index].track.duration
        noteOwnEnd(at: position)
        sentTo = nil
        lastError = nil
        if reason != .again {
            listenedSeconds = 0
            playRecorded = false
            heardMost = false
        }
    }

    /// Whatever is loading or being looked for doesn't count any more.
    private func cancelLoad() {
        loadTask?.cancel()
        loadToken += 1
        pendingLoad = nil
        standInSearch = nil
    }

    private var searchesStandIn: Bool { standInSearch == loadToken }

    private func countPick() {
        pickCount += 1
        moveCount += 1
        leaveRepeatOne()
    }

    /// For the states the engine doesn't report.
    private func setState(_ new: PlaybackState) {
        guard new != state else { return }
        state = new
        notify(.state)
    }

    /// Skips forward after a failed track (backward when the listener goes back: `goingBack`), giving up after a few in a row (or once every entry failed),
    /// so a dead network or a queue of unplayable tracks can't loop forever. A song that only failed because of the
    /// connection (`lost`) is tried again a few times first.
    private func handleLoadFailure(_ message: String, error: (any Error)? = nil, token: Int, lost: Bool = false, hasNoCopy: Bool = false) {
        guard token == loadToken else { return }
        if let syncGate { return syncFailed(syncGate, message) }
        if lost, let i = currentIndex {
            connectionTrouble = currentTime
            if connectionTries < ConnectionWait.retries.count {
                let delay = ConnectionWait.retries[connectionTries]
                connectionTries += 1
                diag("player", "no connection for \(queue[i].track.title): \(message); again in \(Int(delay)) s")
                return waitForConnection(at: i, position: currentTime, autoplay: loadAutoplays, message: message, reason: .again, retryAfter: delay)
            }
            if consecutiveFailures == 0 { connectionFailedAt = (queue[i].uid, currentTime) }
        } else {
            connectionFailedAt = nil
        }
        lastError = message
        diag("player", "skipped \(currentEntry?.track.title ?? "?"): \(message)")
        if let entry = currentEntry { tellSkipped(entry, message: message, error: error, hasNoCopy: hasNoCopy && !lost, isAhead: false) }
        consecutiveFailures += 1
        // "Confirm you're not a bot": YouTube refuses this network for a while, every song would fail the same way
        // and each try makes it worse. Stop after the second one instead of walking through the queue. While stand-ins
        // play in YouTube's place (`skipsPlayer`), YouTube isn't asked at all, so the usual limit applies; a stand-in
        // that plays counts as a success like any song.
        let botCheck = message.localizedCaseInsensitiveContains("not a bot") && !YouTubeBotCheck.skipsPlayer
        // A song that got no further after its tries, and the next ones neither: it is the connection.
        let limit = botCheck ? 2 : min(lost ? ConnectionWait.maxSongs : Self.maxConsecutiveFailures, queue.count)
        // (Itself again is what Repeat All has left when every other one is passed over.)
        if consecutiveFailures < limit, let next = indexAfterFailure(), next != currentIndex {
            startEntry(at: next, autoplay: loadAutoplays, reason: .skip)
            return
        }
        activeEngine?.stop()
        consecutiveFailures = 0
        needsLoad = true
        // It was the connection all along: back to the song it first failed at, so Play goes on there.
        if let failed = connectionFailedAt, let i = queue.firstIndex(where: { $0.uid == failed.uid }) {
            connectionFailedAt = nil
            makeCurrent(i, position: failed.position, reason: .again)
            lastError = message
            notify(.track)
            notify(.timing)
        }
        state = .failed
        notify(.state)
    }

    // MARK: Internals: no connection

    /// Tells the player whether there is a network at all. When it is back after a wait, the song goes on where it
    /// stopped.
    public func connectionChanged(online now: Bool) {
        guard now != online else { return }
        online = now
        if now {
            // What couldn't play may do so on this network. And what couldn't be opened or looked for in the dropout is now, not
            // only at its turn: else nothing goes into it.
            askedLater.removeAll()
            standInAsked.removeAll()
            standInRetried.removeAll()
            for uid in skips.keys { forgetFailures(of: uid) }
            updatePrepareNext()
        }
        guard isWaitingForConnection else { return }
        if now {
            connectionTries = 0
            scheduleConnection(after: ConnectionWait.settle) { $0.tryAgain() }
        } else if pendingRadioAdvance != nil {
            waitForRadioConnection()
        } else if let i = currentIndex {
            // It looked like a weak network; now there is none. A song on the device can play meanwhile.
            playOffline(from: i, position: currentTime, autoplay: true, message: lastError ?? "", reason: .again)
        }
    }

    private func tryAgain() {
        guard isWaitingForConnection else { return }
        if pendingRadioAdvance != nil {
            endConnectionWait()
            radioTries = 0
            requestRadio()
        } else if let i = currentIndex {
            startEntry(at: i, startAt: currentTime, reason: .again)
        }
    }

    /// Offline, and the song at `index` isn't on the device (or stopped): the next one that is plays, else the player
    /// stays on this song until the network is back.
    private func playOffline(from index: Int, position: TimeInterval, autoplay: Bool, message: String, reason: LoadReason) {
        // A playlist that repeats doesn't go back to what Autoplay picked; that leaves the queue with the next song.
        let leavesPicks = repeatsPlaylist
        let plays = { [self] (i: Int) in
            if offlineFailed.contains(queue[i].uid) || (leavesPicks && queue[i].part == .pick) { return false }
            if case .unavailable? = beforeLoad?(queue[i].track) { return false }
            return true
        }
        let before = goingBack?.to == queue[index].uid ? queue[..<index].indices.last(where: plays) : nil
        if let before, let from = goingBack?.from { goingBack = (to: queue[before].uid, from: from) }
        let next = before ?? ConnectionWait.next(after: index, count: queue.count, wrapping: repeatMode == .all, plays: plays)
        if reason != .again || next != nil { onLoadFailure?(queue[index].track, message) }
        if let next {
            diag("player", "offline: \(queue[index].track.title) can't play, \(queue[next].track.title) can")
            startEntry(at: next, autoplay: autoplay, reason: .skip)
        } else {
            waitForConnection(at: index, position: position, autoplay: autoplay, message: message, reason: reason)
        }
    }

    /// The song is current at `position` and nothing plays. Unless paused, it is tried again after `retryAfter` seconds,
    /// or (without a network) when that is back.
    private func waitForConnection(at index: Int, position: TimeInterval, autoplay: Bool, message: String, reason: LoadReason,
                                   retryAfter: TimeInterval? = nil) {
        cancelLoad()
        clearRadioAdvance()
        // False until the engine stopped: its "idle" isn't the player's.
        needsLoad = false
        activeEngine?.prepareNext(nil)
        activeEngine?.stop()
        makeCurrent(index, position: position, reason: reason)
        if keepToPlaylist() { notify(.queue) }
        lastError = message
        needsLoad = true
        loadAutoplays = autoplay
        isWaitingForConnection = autoplay
        state = autoplay ? .loading : .paused
        if autoplay {
            if let retryAfter {
                scheduleConnection(after: retryAfter) { $0.tryAgain() }
            } else {
                diag("player", "waiting for the network: \(current?.title ?? "") at \(Int(position)) s")
                scheduleConnection(after: ConnectionWait.limit) { $0.pause() }
            }
        }
        if reason != .again { notify(.track) }
        notify(.state)
        notify(.timing)
    }

    private func scheduleConnection(after delay: TimeInterval, _ action: @escaping @MainActor @Sendable (PlayerController) -> Void) {
        connectionAction?.cancel()
        connectionAction = scheduler.schedule(after: delay) { [weak self] in
            guard let self else { return }
            self.connectionAction = nil
            action(self)
        }
    }

    private func endConnectionWait() {
        connectionAction?.cancel()
        connectionAction = nil
        if isWaitingForConnection { isWaitingForConnection = false }
    }

    private func forgetConnectionFailures() {
        connectionTries = 0
        connectionFailedAt = nil
        offlineFailed.removeAll()
        connectionTrouble = nil
    }

    /// The music goes on: failures from before don't count any more.
    private func songPlays() {
        consecutiveFailures = 0
        forgetConnectionFailures()
    }

    private func handle(_ event: PlaybackEvent) {
        // Until the engine is asked for the new song its events are about the old one, and while a stand-in is looked
        // for or the player waits for the connection there is nothing it could tell.
        if pendingLoad != nil || searchesStandIn || (isWaitingForConnection && needsLoad) { return }
        // Every event can come with another rate: a transition began or ended, a pause ended a bend.
        if followHeardRate() { notify(.timing) }
        switch event {
        case .state(let s):
            // `.ended` is decided by the controller (repeat, autoplay, sleep timer), not the engine.
            guard s != .ended, s != state else { return }
            if s == .idle && currentEntry != nil && !needsLoad { return }
            // Cued for the moment it starts everywhere.
            if syncWaits, s == .paused { return }
            state = s
            if s == .playing {
                syncWaits = false
                loadAutoplays = true
                // After a connection failure a moment of sound proves nothing yet (`.time` below).
                if connectionTrouble == nil { songPlays() }
                tellStandInHeard()
            }
            if s == .paused { loadAutoplays = false }
            notify(.state)
        case .time(let told, let total):
            // Until it starts everywhere it is where the group goes: fading out for a seek, the engine still tells the old
            // place.
            let current = syncWaits ? currentTime : told
            let wall = lastTickWall.map { scheduler.now.timeIntervalSince($0) }
            // In seconds of listening, whatever the song's tempo.
            listenedSeconds += Self.listenedDelta(position: (current - lastTickTime) / heardRate, wall: wall, playing: state == .playing)
            if listenedSeconds >= Self.playsAfterBack { goingBack = nil }
            // The engine is elsewhere than was told: it started the song at its own start, or where its sound begins. The
            // lock screen counts on from the place it heard last.
            var retime = state == .playing && abs(current - lastTickTime - (wall ?? 0) * heardRate) > Self.toldDrift
            lastTickTime = current
            lastTickWall = scheduler.now
            currentTime = current
            if let trouble = connectionTrouble, state == .playing, current >= trouble + ConnectionWait.proof { songPlays() }
            if let total, let entry = currentEntry {
                // A no-op once known (one lookup), so rows learn it even when the entry already agrees.
                knownLengths.learn(total, for: entry.track.id)
                // The stream's length wins when it's a different cut, and the queue entry follows it.
                // Checked against the entry first, so a steady tick doesn't walk the queue.
                if Self.reconciledDuration(catalog: entry.track.duration, stream: total) != entry.track.duration {
                    learnStreamDuration(total, for: entry.track.id)
                }
                let shown = Self.reconciledDuration(catalog: currentEntry?.track.duration, stream: total)
                if shown != duration {
                    duration = shown
                    retime = true
                }
            }
            if retime { notify(.timing) }
            recordPlayIfNeeded()
            noteHeardMost()
            followLongSet(current)
            if reachedOwnEnd(current) { trackFinished() }
        case .finished:
            trackFinished()
        case .failed(let message):
            substituteOrSkip(message, error: nil, token: loadToken)
        }
    }

    /// Plays `track` in place of the current song (another copy of a stand-in, chosen in Now Playing, or one chosen for a song the
    /// player stopped at) from `position`, on when it was playing (C#: `ReplaceCurrent`).
    public func replaceCurrent(with track: Track, at position: TimeInterval) {
        guard let i = currentIndex, queue.indices.contains(i), providers[track.provider] != nil else { return }
        let plays = state == .playing || state == .loading || state == .buffering
        brokenCopies[queue[i].uid] = nil
        let isCopy = track.extra["substituteFor"] != nil
        let own = queue[i].playsFor ?? (queue[i].track.extra["substituteFor"] == nil ? queue[i].track : nil)
        setTrack(i, track, playsFor: isCopy ? own : nil)
        notify(.queue)
        ordered { startEntry(at: i, startAt: max(0, position), autoplay: plays) }
    }

    /// A track that can't play: first another service's copy of it (a Spotify song from YouTube Music when Spotify
    /// can't play), and another one when that can't play either; else skip as usual.
    /// - Parameter elsewhere: its own service wasn't asked (`playsElsewhere`).
    private func substituteOrSkip(_ message: String, error: (any Error)?, token: Int, elsewhere: Bool = false) {
        guard token == loadToken else { return }
        syncError = error
        if !online, syncGate == nil, let i = currentIndex {
            connectionTrouble = currentTime
            // The song's copy on the device plays on from here (tried once), else the next one there is.
            if offlineFailed.insert(queue[i].uid).inserted, case .play? = beforeLoad?(queue[i].track) {
                return startEntry(at: i, startAt: currentTime, autoplay: loadAutoplays, reason: .again)
            }
            return playOffline(from: i, position: currentTime, autoplay: loadAutoplays, message: message, reason: .again)
        }
        let lost = error.map(ConnectionErrors.isConnection) == true || ConnectionErrors.explains(message)
            || (error == nil && activeEngine?.failedForConnection == true)
        guard let i = currentIndex, queue.indices.contains(i) else { return handleLoadFailure(message, error: error, token: token, lost: lost) }
        let uid = queue[i].uid
        if !lost, queue[i].track.extra["substituteFor"] != nil {
            // The copy can't play either: the song itself, from its own service.
            if goesBackToOwn(i) { return ordered { startEntry(at: i, startAt: currentTime, autoplay: loadAutoplays) } }
            // Or another copy, once.
            let own = ownFailures[uid]
            guard substitute != nil, syncGate == nil, let error, LoadFailures.isFinal(error), queue[i].playsFor != nil else {
                return handleLoadFailure(own?.localizedDescription ?? message, error: own ?? error, token: token, hasNoCopy: true)
            }
            let mayAskAgain = leavesCopy(i), elsewhere = own == nil && isFromElsewhere(queue[i])
            notify(.queue)
            let why = elsewhere ? Self.noCopy(of: queue[i].track) : own?.localizedDescription ?? message
            if mayAskAgain { return findCopy(why, error: own ?? error, token: token, elsewhere: elsewhere) }
            return handleLoadFailure(why, error: elsewhere ? PlaysElsewhereError(message: why) : own ?? error, token: token, hasNoCopy: true)
        }
        guard substitute != nil, queue[i].track.extra["substituteFor"] == nil, !lost || connectionTries == 0 else {
            return handleLoadFailure(message, error: error, token: token, lost: lost)
        }
        findCopy(message, error: error, token: token, elsewhere: elsewhere, lost: lost)
    }

    /// Asks for a copy of the current song, or waits for the search that already runs, and plays it.
    private func findCopy(_ message: String, error: (any Error)?, token: Int, elsewhere: Bool, lost: Bool = false) {
        guard let i = currentIndex else { return }
        let entry = queue[i]
        diag("player", "\(entry.track.provider.displayName) failed for \(entry.track.title): \(message); asking for a stand-in")
        let reason = elsewhere ? PlaysElsewhereError(message: message) : error ?? ProviderError.unplayable(message)
        standInSearch = token
        state = loadAutoplays ? .loading : .paused
        notify(.state)
        let search = searchCopy(of: entry, reason)
        Task { [weak self] in
            let answer = await search.value
            guard let self, token == self.loadToken else { return }
            self.standInSearch = nil
            // Read now: the listener may have paused, gone on or moved in the song meanwhile.
            let position = self.currentTime
            let autoplay = self.loadAutoplays
            if case .found(let stand) = answer, let at = self.queue.firstIndex(where: { $0.uid == entry.uid }), self.providers[stand.provider] != nil {
                if !elsewhere { self.ownFailures[entry.uid] = reason }
                if self.queue[at].track.id != stand.id { self.setTrack(at, stand, playsFor: entry.track) }
                self.notify(.queue)
                self.ordered { self.startEntry(at: at, startAt: position, autoplay: autoplay) }
            } else {
                // Without a network by now: as any song offline.
                if !self.online, self.syncGate == nil { return self.substituteOrSkip(message, error: error, token: token, elsewhere: elsewhere) }
                if elsewhere, self.playsItself?(entry.track) == true, let at = self.queue.firstIndex(where: { $0.uid == entry.uid }) {
                    self.playingItself.insert(entry.uid)
                    return self.ordered { self.startEntry(at: at, startAt: position, autoplay: autoplay) }
                }
                var isAnswered = true
                if case .notAsked = answer { isAnswered = false }
                self.handleLoadFailure(message, error: reason, token: token, lost: lost, hasNoCopy: isAnswered)
            }
        }
    }

    /// The one search for the entry's copy: the one that runs, or a new one. A copy that is known not to play is none.
    private func searchCopy(of entry: QueueEntry, _ error: any Error) -> Task<CopyAnswer, Never> {
        if let running = copySearches[entry.uid], running.sources == sources { return running.task }
        // The next song's copy, looked for ahead of time because it plays elsewhere.
        let asked = askedAhead.flatMap { $0.id == entry.track.id && $0.sources == sources ? $0.copy : nil }
        let ask = substitute, song = entry.track
        let search = CopySearch(sources: sources, task: Task {
            do {
                let copy = if let asked { try await asked.value } else { try await ask?(song, error) }
                guard let copy, !StandInMemory.isBroken(copy.id) else { return .none }
                return .found(copy)
            } catch {
                diag("player", "no answer about a copy of \(song.title): \(error.localizedDescription)")
                return .notAsked
            }
        })
        copySearches[entry.uid] = search
        Task { [weak self] in
            _ = await search.task.value
            if self?.copySearches[entry.uid]?.id == search.id { self?.copySearches[entry.uid] = nil }
        }
        return search.task
    }

    /// The copy in the entry at `i` can't play: the song itself comes back when its own service may still play it.
    private func goesBackToOwn(_ i: Int) -> Bool {
        let uid = queue[i].uid
        guard let own = queue[i].playsFor, ownFailures[uid] == nil, playsItself?(own) == true else { return false }
        playingItself.insert(uid)
        setTrack(i, own, playsFor: nil)
        notify(.queue)
        return true
    }

    /// Takes a copy that can't play out of the entry at `i`. True: another one may be looked for.
    private func leavesCopy(_ i: Int) -> Bool {
        let uid = queue[i].uid, copy = queue[i].track
        guard let own = queue[i].playsFor else { return false }
        StandInMemory.noteBroken(copy.id, for: own.id)
        brokenCopies[uid, default: 0] += 1
        setTrack(i, own, playsFor: nil)
        return brokenCopies[uid, default: 0] < Self.maxCopies
    }

    // MARK: Internals: the next song can't play

    /// The engine couldn't open the next song. When it never will, its copy is looked for now, and without one the entry is
    /// passed over: what is made ready, and what Flow goes into, is always a song that plays.
    private func prepareFailed(_ trackID: String, _ error: any Error) {
        guard let n = passableNext, queue[n].track.id == trackID else { return }
        guard LoadFailures.isFinal(error) else { return openLater(queue[n].uid, error) }
        let entry = queue[n], uid = entry.uid
        if case .unavailable? = beforeLoad?(entry.track) { return }
        guard mayLookAhead(uid) else {
            // It stays as it is until its turn: neither made ready again nor passed over.
            ahead?.heldBack = uid
            return updatePrepareNext()
        }
        diag("player", "\(entry.track.title) can't play next: \(error.localizedDescription)")
        guard entry.track.extra["substituteFor"] != nil else {
            ownFailures[uid] = error
            return findCopyAhead(uid)
        }
        if goesBackToOwn(n) { return updatePrepareNext() }
        let mayAskAgain = leavesCopy(n)
        notify(.queue)
        if ownFailures[uid] == nil, isFromElsewhere(queue[n]) {
            // It was never asked of its own service: looked for where it is to play from.
            if mayAskAgain {
                standInAsked.remove(uid)
                updatePrepareNext()
            } else {
                passOver(uid, PlaysElsewhereError(message: Self.noCopy(of: queue[n].track)))
            }
        } else if mayAskAgain {
            if ownFailures[uid] == nil { ownFailures[uid] = error }
            findCopyAhead(uid)
        } else {
            passOver(uid, ownFailures[uid] ?? error)
        }
    }

    /// The next song didn't open because of the connection or a service that has trouble: it is opened again in a while, else it
    /// isn't there for a transition when that is long over. (The engines on Windows and Android do that themselves.) Not for
    /// YouTube's bot check, a missing sign-in or too many requests: asking sooner doesn't help there.
    private func openLater(_ uid: UUID, _ error: any Error) {
        switch error as? ProviderError {
        case .network?, .server?, .decoding?: break
        default: guard ConnectionErrors.isConnection(error) else { return }
        }
        guard let song = currentEntry?.uid, !YouTubeBotCheck.isBotCheck(error.localizedDescription) else { return }
        if reopens?.song != song || reopens?.next != uid { reopens = (song, uid, 0) }
        guard let tries = reopens?.tries, tries < Self.maxReopens else { return }
        reopens?.tries += 1
        scheduler.schedule(after: Self.opensAgainAfter) { [weak self] in
            guard let self, self.currentEntry?.uid == song, let n = self.passableNext, self.queue[n].uid == uid else { return }
            self.updatePrepareNext()
        }
    }

    /// The next entry, when it may be passed over: not in sync, with Repeat One, before the sleep timer stops, or offline.
    private var passableNext: Int? {
        guard syncGate == nil, repeatMode != .one, online, !needsLoad, !stopsAfterThisSong,
              let n = nextIndex(wrapping: repeatMode == .all), n != currentIndex else { return nil }
        return n
    }

    /// Counts the entry among those found not to play during the current song; false once there are enough.
    private func mayLookAhead(_ uid: UUID) -> Bool {
        guard let song = currentEntry?.uid else { return false }
        if ahead?.song != song { ahead = (song, [], nil) }
        if ahead?.entries.contains(uid) == true { return true }
        guard (ahead?.entries.count ?? 0) < Self.maxAhead else { return false }
        ahead?.entries.insert(uid)
        return true
    }

    /// No more entries are looked at during this song.
    private var sawEnoughAhead: Bool { ahead.map { $0.song == currentEntry?.uid && $0.entries.count >= Self.maxAhead } ?? false }

    /// Looks for a copy of an entry whose own service can't play it, while the song before it plays.
    private func findCopyAhead(_ uid: UUID) {
        guard let entry = queue.first(where: { $0.uid == uid }), let error = ownFailures[uid], !isFindingStandIn(uid) else { return }
        guard substitute != nil else { return passOver(uid, error) }
        let search = searchCopy(of: entry, error)
        let sources = sources
        Task { [weak self] in
            let answer = await search.value
            // Another service was chosen since, the entry is gone, or its turn came and it is loading.
            guard let self, sources == self.sources, let at = self.queue.firstIndex(where: { $0.uid == uid }), at != self.currentIndex,
                  self.queue[at].track.id == entry.track.id, self.ownFailures[uid] != nil else { return }
            switch answer {
            case .found(let copy) where self.providers[copy.provider] != nil:
                diag("player", "\(entry.track.title) will play from \(copy.provider.displayName): prepared ahead")
                self.setTrack(at, copy, playsFor: entry.track)
                self.notify(.queue)
                self.updatePrepareNext()
            case .found, .none:
                if self.passableNext == at { self.passOver(uid, error) }
            case .notAsked:
                guard self.askedLater.insert(uid).inserted else { return }
                self.scheduler.schedule(after: Self.asksAgainAfter) { [weak self] in
                    // (Not when it was looked for since, the connection came back, or the listener chose a copy.)
                    guard let self, self.askedLater.contains(uid), let n = self.passableNext, self.queue[n].uid == uid,
                          self.queue[n].track.id == entry.track.id else { return }
                    self.findCopyAhead(uid)
                }
            }
        }
    }

    /// The entry will be skipped: the listener is told, and the next one that plays is made ready.
    private func passOver(_ uid: UUID, _ error: any Error) {
        guard let i = queue.firstIndex(where: { $0.uid == uid }) else { return }
        if let own = queue[i].playsFor { setTrack(i, own, playsFor: nil) }
        skips[uid] = PassedOver(error: error, at: scheduler.now)
        diag("player", "\(queue[i].track.title) is passed over: \(error.localizedDescription)")
        onPassedOver?(uid, queue[i].track)
        tellSkipped(queue[i], message: error.localizedDescription, error: error, hasNoCopy: substitute != nil, isAhead: true)
        queueDidChange()
        extendWithRadioIfNeeded()
    }

    /// One notice for an entry, either now or at its turn.
    private func tellSkipped(_ entry: QueueEntry, message: String, error: (any Error)?, hasNoCopy: Bool, isAhead: Bool) {
        guard toldSkipped.insert(entry.uid).inserted else { return }
        let song = entry.playsFor ?? entry.track
        if let onSkipped {
            onSkipped(SkippedSong(uid: entry.uid, track: song, error: error ?? ProviderError.unplayable(message), message: message,
                                  hasNoCopy: hasNoCopy, isAhead: isAhead))
        } else {
            onLoadFailure?(song, message)
        }
    }

    private func tellStandInHeard() {
        guard let entry = currentEntry, entry.playsFor != nil, let error = ownFailures[entry.uid], toldStandIn.insert(entry.uid).inserted else { return }
        onStandInHeard?(entry, error)
    }

    /// The song is asked for again as if for the first time, also of its own service.
    private func tryAfresh(_ song: Track) {
        StandInMemory.forget(song.chosenID)
        for provider in providers.values { (provider as? any RemembersFailures)?.forgetFailures(of: song) }
    }

    /// Nothing is known any more about this entry.
    private func forgetFailures(of uid: UUID) {
        if skips[uid] != nil { skips[uid] = nil }
        ownFailures[uid] = nil
        brokenCopies[uid] = nil
        askedLater.remove(uid)
        toldSkipped.remove(uid)
        toldStandIn.remove(uid)
        standInAsked.remove(uid)
        standInRetried.remove(uid)
        playingItself.remove(uid)
        ahead?.entries.remove(uid)
        if ahead?.heldBack == uid { ahead?.heldBack = nil }
    }

    private func forgetFailures() {
        if !skips.isEmpty { skips.removeAll() }
        ownFailures.removeAll()
        brokenCopies.removeAll()
        askedLater.removeAll()
        toldSkipped.removeAll()
        toldStandIn.removeAll()
        copySearches.removeAll()
        ahead = nil
    }

    /// The listener chose which copy plays for a song (Choose Another Version), also for one that is passed over. Every entry
    /// of the song but the one that plays takes it; what plays isn't interrupted (`replaceCurrent` is for that one). `copy` is
    /// marked as standing in for the song (`StandInMatch.standIn`). Nil: found by itself again.
    public func chooseCopy(_ copy: Track?, for song: Track) {
        let id = song.chosenID
        tryAfresh(song)
        for i in queue.indices where i != currentIndex && queue[i].track.chosenID == id {
            let uid = queue[i].uid
            let own = queue[i].playsFor ?? (queue[i].track.extra["substituteFor"] == nil ? queue[i].track : nil)
            let failure = ownFailures[uid]
            forgetFailures(of: uid)
            if let copy {
                // Its own service isn't asked again when it said no: the copy was chosen for that.
                ownFailures[uid] = failure
                setTrack(i, copy, playsFor: own)
            } else if let own {
                setTrack(i, own, playsFor: nil)
            }
        }
        queueDidChange()
    }

    /// The song that `track`, a copy in the queue, plays for, with its own artists and length as far as they are known; any other
    /// song is itself. What another version is looked for with: the copy may be somebody's 8D edit.
    public func song(for track: Track) -> Track {
        guard track.extra["substituteFor"] != nil else { return track }
        let entry = currentEntry?.track.id == track.id ? currentEntry : queue.first { $0.track.id == track.id && $0.track.chosenID == track.chosenID }
        return entry?.playsFor ?? StandInMatch.original(of: track) ?? track
    }

    /// Why a song that was to play from another service doesn't. Nobody is asked for a file: its match plays or nothing.
    private static func noCopy(of song: Track) -> String {
        song.provider == .local ? OwnFileError.missing.localizedDescription : String(localized: "No YouTube Music copy of this song was found.", bundle: .app)
    }

    /// A saved entry whose copy is another recording than its song (a version before took 8D edits and the like): the song
    /// itself again, for which the right one is looked for. A copy the listener chose stays, and one that can't be told.
    static func withoutWrongCopy(_ entry: QueueEntry) -> QueueEntry {
        let copy = entry.track
        guard let id = copy.extra["substituteFor"], copy.extra["substituteTitle"] != nil, StandInChoices.choice(for: id)?.id != copy.id else { return entry }
        var entry = entry
        if let own = entry.playsFor {
            guard !StandInRules.isSameRecording(copy, own) else { return entry }
            entry.track = own
            entry.playsFor = nil
        } else if let own = StandInMatch.original(of: copy), StandInRules.isAnotherKind(copy, own) {
            entry.track = own
        }
        return entry
    }

    private func trackFinished() {
        longSetFinished()
        syncAtEnd = true
        defer { syncAtEnd = false }
        songPlays()
        if stopsAfterThisSong {
            sleepTimer = .off
            musicUnwanted()
            if repeatMode == .one, let again = currentIndex {
                // Repeat One: Play goes on with this song, not the next one.
                startEntry(at: again, autoplay: false)
            } else if let next = nextIndex(wrapping: repeatMode == .all) {
                startEntry(at: next, autoplay: false)
            } else {
                endQueue(sleeps: true)
            }
            return
        }
        if repeatMode == .one, syncGate != nil, let again = currentIndex { return startEntry(at: again) }
        // A song that ended again right after Repeat One started it over can't be played (Windows 1.158.01 froze in that
        // loop with a song the player jumped to the end of): the next one plays instead.
        let endedAtOnce = RepeatTransition.endedAtOnce(repeatedAt: repeatedAt, now: scheduler.now)
        repeatedAt = nil
        // It ended while the transition editor's pause still faded it out: what follows waits, paused.
        let plays = !editorPause.isQuiet
        if repeatMode == .one, !endedAtOnce, !plays, let again = currentIndex { return startEntry(at: again, autoplay: false) }
        if repeatMode == .one, !endedAtOnce {
            repeatedAt = scheduler.now
            listenedSeconds = 0
            playRecorded = false
            heardMost = false
            lastTickWall = nil
            if let engine = activeEngine as? any RestartingEngine {
                // With a crossfade or Flow the engine already went into the song's own start by itself (it was prepared
                // as the next song): the copy that plays is kept, and is prepared once more for the next time round.
                currentTime = engine.restart()
                if engine.preparesItself { updatePrepareNext() }
            } else {
                sentTo = (ownStart, scheduler.now)
                activeEngine?.seek(to: ownStart)
                activeEngine?.play()
                currentTime = ownStart
            }
            pastOwnEnd = false
            lastTickTime = currentTime
            notify(.timing)
            return
        }
        // Gone into its own start by itself (a crossfade or Flow): that copy stops before the next song.
        if endedAtOnce { (activeEngine as? any RestartingEngine)?.dropRepeat() }
        currentFinished = true
        advance(autoplay: plays)
    }

    /// When Repeat One last started the song over (how soon after that its end means it can't be played:
    /// `RepeatTransition.gap`).
    private var repeatedAt: Date?

    /// Skips keep the current play/pause intent: paused (or restored) stays paused, everything else plays.
    /// After the player gave up on failures, a skip tries the next track.
    private var shouldAutoplayOnSkip: Bool {
        if state == .loading { return loadAutoplays }
        return state != .paused && !(needsLoad && state != .failed)
    }

    /// Make `index` current. When nothing is loaded (after restore/stop) and it shouldn't play, only the
    /// cursor moves and Play loads it later.
    private func go(to index: Int, autoplay: Bool) {
        guard queue.indices.contains(index) else { return }
        if needsLoad && !autoplay && syncGate == nil {
            clearRadioAdvance()
            currentIndex = index
            movedReached(queue.map(\.uid), at: index)
            currentTime = 0
            lastTickTime = 0
            lastTickWall = nil
            duration = queue[index].track.duration
            if keepToPlaylist() { notify(.queue) }
            notify(.track)
            notify(.timing)
        } else {
            startEntry(at: index, autoplay: autoplay)
        }
    }

    private func advance(autoplay shouldPlay: Bool) {
        guard currentIndex != nil else { return }
        if let next = nextIndex(wrapping: repeatMode == .all) {
            go(to: next, autoplay: shouldPlay)
        } else if needsLoad || leavesQueueToOthers {
            return
        } else if autoplay {
            pendingRadioAdvance = shouldPlay
            // Nothing is heard from here on (`isWaitingForAutoplay`).
            if currentFinished { notify(.state) }
            // Already waiting to ask again: nothing more to do than to show it, once the song is over.
            if radioRetry == nil { requestRadio() } else if currentFinished { waitForRadio() }
        } else {
            endQueue()
        }
    }

    /// Where the queue begins: its first song that isn't passed over.
    private var firstIndex: Int { queue.firstIndex { passedOver($0.uid) == nil } ?? 0 }

    /// What plays after the current entry, for whoever asks: what is made ready, the change at a song's end, Next, Flow. An
    /// entry that is passed over isn't it; with Repeat All that may leave only the current one, which starts again.
    private func nextIndex(wrapping: Bool) -> Int? {
        func plays(_ i: Int) -> Bool { passedOver(queue[i].uid) == nil }
        guard let i = currentIndex else { return queue.isEmpty ? nil : firstIndex }
        if i + 1 < queue.count, let next = (i + 1..<queue.count).first(where: plays) { return next }
        guard wrapping, !queue.isEmpty else { return nil }
        return queue.indices.prefix(i).first(where: plays) ?? min(i, queue.count - 1)
    }

    /// `sleeps`: the sleep timer stops here, whatever could follow.
    private func endQueue(sleeps: Bool = false) {
        activeEngine?.prepareNext(nil)
        activeEngine?.stop()
        cancelLoad()
        endConnectionWait()
        state = .ended
        currentTime = 0
        notify(.state)
        syncWaits = false
        syncGate?.queueEnded(sleeps: sleeps)
    }

    /// What Flow plans a transition with was changed (`AVPlaybackEngine.flowChanged`). Only the engine that plays shows one.
    func flowChanged() {
        transitionsChanged()
        (activeEngine as? AVPlaybackEngine)?.flowChanged()
    }

    /// A transition was changed: a long set left in the middle may be one to go into now, or not any more.
    func transitionsChanged() {
        guard !longSpotOrder.isEmpty, repeatMode != .one, !stopsAfterThisSong,
              let n = nextIndex(wrapping: repeatMode == .all), n != currentIndex, startsWhereLeft(queue[n].track) != leftForSpot else { return }
        updatePrepareNext()
    }

    /// Tell the engine what will play after the current entry so it can resolve and buffer it early.
    private func updatePrepareNext() {
        guard let engine = activeEngine, !needsLoad else { return }
        // Half an hour is over: tried as if for the first time.
        for (uid, mark) in skips where scheduler.now.timeIntervalSince(mark.at) >= PassedOver.lasts { forgetFailures(of: uid) }
        leftForSpot = false
        var next: Track?
        var elsewhere = false
        if repeatMode == .one {
            // Repeat One: the song itself, for an engine that can go into its own start with a crossfade or Flow
            // (`RepeatTransition`); it says itself whether one applies, else it starts the song over at its end.
            // Told it is a repeat, so the engine doesn't take it for the same song queued twice in a row.
            if RepeatTransition.preparesItself(repeatOne: true, inSync: syncGate != nil, stopsAfterThisSong: stopsAfterThisSong),
               let restarting = engine as? any RestartingEngine, restarting.preparesItself, let current = currentEntry?.track,
               providers[current.provider]?.playbackEngine === engine {
                restarting.prepareNext(current, repeating: true)
            } else {
                engine.prepareNext(nil)
            }
            return
        } else if !stopsAfterThisSong, let n = nextIndex(wrapping: repeatMode == .all), n != currentIndex {
            next = queue[n].track
            elsewhere = isFromElsewhere(queue[n])
            let uid = queue[n].uid
            if syncGate == nil, ahead?.song == currentEntry?.uid, ahead?.heldBack == uid { return engine.prepareNext(nil) }
            if syncGate == nil, !elsewhere, ownFailures[uid] != nil, queue[n].track.extra["substituteFor"] == nil {
                // Its own service said no: only a copy is made ready.
                engine.prepareNext(nil)
                if !askedLater.contains(uid), passableNext == n, mayLookAhead(uid) { findCopyAhead(uid) }
                return
            }
        }
        // A long set left in the middle loads at its spot: prepared, the engine would go into its beginning first.
        if let n = next, startsWhereLeft(n) {
            leftForSpot = true
            engine.prepareNext(nil)
            return
        }
        if let n = next, elsewhere || providers[n.provider]?.playbackEngine !== engine {
            engine.prepareNext(nil)
            // After it: a stand-in already known prepares at once (updatePrepareNext again).
            askStandInAhead(n, engine: engine)
            return
        }
        engine.prepareNext(next)
    }

    @ObservationIgnored private var askedAhead: (id: String, sources: Int, copy: Task<Track?, any Error>)?

    /// Asks `standInAhead`, once while the answer isn't there yet: Autoplay wants the copy of the last song when that is
    /// prepared.
    private func copyAhead(_ ask: @escaping @MainActor (Track, Track) async throws -> Track?, _ next: Track, _ current: Track) async throws -> Track? {
        if let asked = askedAhead, asked.id == next.id, asked.sources == sources { return try await asked.copy.value }
        let copy = Task { try await ask(next, current) }
        askedAhead = (next.id, sources, copy)
        defer { if askedAhead?.copy == copy { askedAhead = nil } }
        return try await copy.value
    }

    /// The next entry plays on another engine, or not from its own service: its stand-in, when there will be one, goes into
    /// the entry now (see `standInAhead`), and the playing engine prepares it.
    private func askStandInAhead(_ next: Track, engine: any PlaybackEngine) {
        guard let ask = standInAhead, next.extra["substituteFor"] == nil, let current = currentEntry?.track,
              let n = nextIndex(wrapping: repeatMode == .all), queue.indices.contains(n) else { return }
        let uid = queue[n].uid
        guard !sawEnoughAhead || ahead?.entries.contains(uid) == true else { return }
        guard standInAsked.insert(uid).inserted else { return }
        let sources = sources
        Task { [weak self] in
            var stand: Track?
            var isAnswered = false
            do {
                stand = try await self?.copyAhead(ask, next, current)
                isAnswered = true
            } catch {
                diag("player", "no answer about a copy of \(next.title): \(error.localizedDescription)")
            }
            // Asked again since, for another service.
            guard sources == self?.sources else { return }
            if let copy = stand, StandInMemory.isBroken(copy.id) { stand = nil }
            guard let stand else {
                if isAnswered, let self, let at = self.queue.firstIndex(where: { $0.uid == uid }), self.isFromElsewhere(self.queue[at]) {
                    // There is no copy: it plays from its own service, which can prepare it now.
                    if self.playsItself?(self.queue[at].track) == true {
                        self.playingItself.insert(uid)
                        return self.updatePrepareNext()
                    }
                    // Or nowhere.
                    if self.playsItself != nil, self.passableNext == at, self.mayLookAhead(uid) {
                        return self.passOver(uid, PlaysElsewhereError(message: Self.noCopy(of: self.queue[at].track)))
                    }
                }
                // None for now: asked once more in a minute (if it is still the next entry then, see updatePrepareNext).
                guard self?.standInRetried.insert(uid).inserted == true else { return }
                try? await Task.sleep(for: .seconds(60))
                guard let self, self.standInAsked.remove(uid) != nil else { return }
                self.updatePrepareNext()
                return
            }
            guard let self else { return }
            // Only into the entry it was asked for, still holding that song and not loading now, and only a copy the
            // playing engine plays.
            guard let at = self.queue.firstIndex(where: { $0.uid == uid }), at != self.currentIndex, self.queue[at].track.id == next.id,
                  self.providers[stand.provider]?.playbackEngine === engine, self.activeEngine === engine else { return }
            diag("player", "\(next.title) will play from \(stand.provider.displayName): prepared ahead")
            self.setTrack(at, stand, playsFor: self.queue[at].track)
            self.notify(.queue)
            self.updatePrepareNext()
        }
    }

    private func queueDidChange() {
        keepToPlaylist()
        updatePrepareNext()
        notify(.queue)
    }

    private func resetQueueState() {
        playingItself.removeAll()
        standInAsked.removeAll()
        standInRetried.removeAll()
        forgetFailures()
        cancelLoad()
        endConnectionWait()
        forgetConnectionFailures()
        queueGeneration += 1
        lastListIsElsewhere = false
        cancelRadio()
        resetDiscovery()
        originalRank = nil
        movedBehind = []
        sentHere = []
        frontElsewhere = []
        consecutiveFailures = 0
        exhaustedRadioSeed = nil
    }

    private func fail(_ message: String) {
        lastError = message
        notify(.state)
    }

    private func notify(_ change: PlayerChange) {
        for handler in changeHandlers.values { handler(change) }
    }

    // MARK: Internals: audio settings

    private func applyAudioSettingsToAllEngines() {
        for provider in providers.values { applyAudioSettings(to: provider.playbackEngine) }
    }

    private func applyAudioSettings(to engine: any PlaybackEngine) {
        guard let engine = engine as? any ConfigurableAudioEngine else { return }
        if engine.normalizationEnabled != normalizationEnabled { engine.normalizationEnabled = normalizationEnabled }
        if engine.crossfadeDuration != crossfadeDuration { engine.crossfadeDuration = crossfadeDuration }
        if engine.outputDeviceUID != outputDeviceUID { engine.outputDeviceUID = outputDeviceUID }
    }

    // MARK: Internals: queue editing

    @discardableResult
    private func insertUserEntries(_ tracks: [Track], at index: Int, context: PlaybackContext?) -> [UUID] {
        learnCatalogDurations(tracks)
        let entries = tracks.filter(\.isPlayable).map { QueueEntry(track: withKnownDuration($0), isUserQueued: true, context: context) }
        guard !entries.isEmpty else { return [] }
        if isPrivate { queueIsPrivate = true }
        queue.insert(contentsOf: entries, at: max(0, min(index, queue.count)))
        if let c = currentIndex, index <= c { currentIndex = c + entries.count }
        queueDidChange()
        return entries.map(\.uid)
    }

    private static func rankMap(_ entries: [QueueEntry]) -> [UUID: Int] {
        Dictionary(entries.enumerated().map { ($1.uid, $0) }, uniquingKeysWith: { a, _ in a })
    }

    private static func dedupe(_ tracks: [Track]) -> [Track] {
        var seen: Set<String> = []
        return tracks.filter { seen.insert($0.id).inserted }
    }

    /// Shuffled as `SmartShuffle` does: artists apart, what was heard in the last days further back, tempos following
    /// each other.
    private func smartShuffled(_ entries: [QueueEntry]) -> [QueueEntry] {
        var heard: [String: Date] = [:]
        for played in recentlyPlayed where (heard[played.track.id] ?? .distantPast) < played.playedAt { heard[played.track.id] = played.playedAt }
        // Asked here, on the main actor, before the order is made.
        var tempos: [UUID: Double] = [:]
        if let shuffleTempo { for entry in entries { tempos[entry.uid] = shuffleTempo(entry.track) } }
        return SmartShuffle.order(entries, artist: { $0.track.artists.first?.name }, lastPlayed: { heard[$0.track.id] },
                                  tempo: { tempos[$0.uid] })
    }

    private func setShuffle(_ on: Bool) {
        guard on != shuffleEnabled else { return }
        if !on { setDiscovers(false) }
        shuffleEnabled = on
        let start = upNextStartIndex
        let head = Array(queue[..<start])
        let tail = Array(queue[start...])
        let pinned = Array(tail.prefix(while: isPutNext))
        let rest = tail.dropFirst(pinned.count)
        let autoEntries = rest.filter(\.isAutoplay)
        let body = rest.filter { !$0.isAutoplay }
        // Autoplay's songs stay behind the queue's own. With none of those left, they are what plays next: shuffle them.
        let onlyAutoplay = body.isEmpty

        if on {
            originalRank = Self.rankMap(queue)
            // One that was reached has its place before the current song: a later page's songs don't go before that.
            movedBehind.subtract(head.map(\.uid))
            queue = head + pinned + smartShuffled(body) + (onlyAutoplay ? smartShuffled(autoEntries) : autoEntries)
        } else {
            // The whole list goes back to its order from before and continues after the current song; what waited and
            // comes earlier follows behind its end.
            if let index = currentIndex, queue.indices.contains(index) {
                let restored = QueueOrder.unshuffled(queue.map(Self.orderItem), current: index, ranks: originalRank ?? [:], moved: movedBehind,
                                                     sent: sentHere)
                queue = Self.entries(queue, in: restored.order)
                currentIndex = restored.current
                movedBehind = Set(restored.moved)
            }
            originalRank = nil
        }
        queueDidChange()
    }

    /// Queued by the listener on this device, or moved by hand: shuffle leaves it where it is.
    private func isPutNext(_ entry: QueueEntry) -> Bool { entry.isUserQueued && !sentHere.contains(entry.uid) }

    private static func orderItem(_ entry: QueueEntry) -> QueueOrder.Item<UUID> {
        .init(id: entry.uid, kind: entry.isAutoplay ? .autoplay : entry.isDiscovery ? .discovery : entry.isUserQueued ? .queued : .own)
    }

    private static func entries(_ entries: [QueueEntry], in order: [UUID]) -> [QueueEntry] {
        let byUID = Dictionary(entries.map { ($0.uid, $0) }, uniquingKeysWith: { a, _ in a })
        return order.compactMap { byUID[$0] }
    }

    // MARK: Internals: Shuffle & Discover

    private func setDiscovers(_ on: Bool) {
        guard on != discovers else { return }
        discovers = on
        resetDiscovery()
        if on {
            addDiscoveries()
        } else if upNext.contains(where: \.isDiscovery) {
            // The ones still waiting go; the queue's own songs stay as they are.
            queue = Array(queue[..<upNextStartIndex]) + upNext.filter { !$0.isDiscovery }
        }
        queueDidChange()
    }

    private func resetDiscovery() {
        discoveryTask?.cancel()
        discoveryTask = nil
        discovery = ShuffleDiscovery()
        discoveryTries = 0
    }

    /// Keeps the next few discoveries in Up Next, and asks for another song's radio when they run low.
    private func addDiscoveries() {
        guard !leavesQueueToOthers, discovers, shuffleEnabled, let index = currentIndex, queue.indices.contains(index), !repeatsPlaylist else { return }
        let start = upNextStartIndex
        let places = upNext.map { entry -> ShuffleDiscovery.Place in
            isPutNext(entry) ? .queued : entry.isDiscovery ? .discovery : .own
        }
        let since = queue[...index].reversed().prefix { !$0.isDiscovery }.prefix(2).count
        let spots = ShuffleDiscovery.spots(in: places, since: since) { Int.random(in: 1...2) }
        let heard = recentlyPlayed.map(\.track)
        var open: Int?
        var changed = queue
        for (added, spot) in spots.enumerated() {
            let at = start + spot + added
            guard let track = discovery.take(before: changed[at - 1].track, after: changed[at].track, queue: changed.map(\.track), heard: heard) else {
                open = at
                break
            }
            changed.insert(QueueEntry(track: withKnownDuration(track), isDiscovery: true, context: changed[at].context), at: at)
        }
        let added = changed.count > queue.count
        if added {
            queue = changed
            queueDidChange()
        }
        if open != nil || (added && discovery.wantsRadio) { askForDiscoveries(near: open ?? index) }
    }

    /// Asks for the radio of one of the queue's own songs, from `place` on.
    private func askForDiscoveries(near place: Int) {
        guard discoveryTask == nil, discoveryTries < 3 else { return }
        let from = max(0, place - 1)
        let seeds = (queue[from...] + queue[..<from]).filter { !$0.isDiscovery && hasStation($0.track) }
        // The others need their copy looked for first (`station(for:)`).
        let ordered = [seeds.lazy.filter { !self.isFromElsewhere($0) }, seeds.lazy.filter { self.isFromElsewhere($0) }].joined()
        guard let seed = discovery.nextSeed(ordered.lazy.map(\.track)) else { return }
        discoveryTries += 1
        let generation = queueGeneration
        discoveryTask = Task { [weak self] in
            let tracks = (try? await self?.station(for: seed)) ?? []
            guard let self, !Task.isCancelled, generation == self.queueGeneration else { return }
            self.discoveryTask = nil
            self.learnCatalogDurations(tracks)
            let usable = self.discovery.add(tracks.filter { !self.blocks($0) })
            diag("player", "discover: \(usable) songs that fit \(seed.title)")
            self.addDiscoveries()
        }
    }

    // MARK: Internals: autoplay radio

    private func extendWithRadioIfNeeded() {
        guard !leavesQueueToOthers, autoplay, repeatMode != .all, currentIndex != nil,
              upNext.lazy.filter({ self.passedOver($0.uid) == nil }).prefix(2).count < 2 else { return }
        requestRadio()
    }

    private func requestRadio() {
        guard radioTask == nil else { return } // a fetch is already running; it will honor pendingRadioAdvance
        // The last song, or the last one before the listener's files that no service's song is known for.
        let last = queue.last { $0.track.provider != .local || hasStation($0.track) }?.track
        guard autoplay, let seed = last, seed.id != exhaustedRadioSeed, hasStation(seed) else {
            guard pendingRadioAdvance != nil else { return }
            clearRadioAdvance()
            endQueue()
            if autoplay, last == nil, let file = queue.last?.track { onAutoplayWithoutMatch?(file) }
            return
        }
        if !online, pendingRadioAdvance != nil { return waitForRadioConnection() }
        radioRetry?.cancel()
        radioRetry = nil
        // While the service answers: `appendRadio` compares names with these.
        let queued = queue.suffix(Self.maxNamesCompared).map(\.track)
        Task.detached(priority: .utility) { SameSongs.learn(queued) }
        let generation = queueGeneration
        radioTask = Task { [weak self] in
            var tracks: [Track] = []
            var failure: (any Error)?
            do { tracks = try await self?.station(for: seed) ?? [] } catch { failure = error }
            guard let self, !Task.isCancelled, generation == self.queueGeneration else { return }
            self.radioTask = nil
            if let failure, !Self.meansNoRadio(failure) {
                self.radioFailed(failure, seed: seed)
            } else {
                self.appendRadio(tracks, seed: seed)
            }
        }
    }

    /// The service has no radio for the song, so asking again gets the same answer.
    private static func meansNoRadio(_ error: any Error) -> Bool {
        switch error as? ProviderError {
        case .notFound?, .notSupported?: true
        default: false
        }
    }

    /// The radio couldn't be fetched. It is asked again when the next song starts, and at the end of the queue: there
    /// after a few seconds, twice, then playback stops (`onAutoplayFailure`).
    private func radioFailed(_ error: any Error, seed: Track) {
        diag("player", "autoplay: no answer for \(seed.title): \(error.localizedDescription)")
        guard pendingRadioAdvance != nil else { return }
        if !online { return waitForRadioConnection() }
        guard radioTries < ConnectionWait.autoplayRetries.count else {
            clearRadioAdvance()
            endQueue()
            onAutoplayFailure?()
            return
        }
        if currentFinished { waitForRadio() }
        radioRetry = scheduler.schedule(after: ConnectionWait.autoplayRetries[radioTries]) { [weak self] in
            self?.radioRetry = nil
            self?.requestRadio()
        }
        radioTries += 1
    }

    /// The last song is over and the next one isn't known yet: the player shows that it is loading.
    private func waitForRadio() {
        guard let plays = pendingRadioAdvance else { return }
        loadAutoplays = plays
        setState(plays ? .loading : .paused)
    }

    /// The queue ran out and there is no network to fetch more: asked again once it is back, unless paused. Not for long:
    /// music shouldn't start by itself long after it ended.
    private func waitForRadioConnection() {
        guard let plays = pendingRadioAdvance else { return }
        radioRetry?.cancel()
        radioRetry = nil
        if currentFinished { waitForRadio() }
        guard plays else { return }
        isWaitingForConnection = true
        scheduleConnection(after: ConnectionWait.autoplayLimit) { player in
            let finished = player.currentFinished
            player.clearRadioAdvance()
            if finished {
                player.endQueue()
                player.onAutoplayFailure?()
            } else {
                // Next was pressed in the last song, which still plays: it plays on.
                player.notify(.state)
            }
        }
        notify(.state)
    }

    /// Asks for Autoplay's songs once more after `onAutoplayFailure`, and plays on with them.
    public func retryAutoplay() {
        guard state == .ended, autoplay, currentIndex != nil, nextIndex(wrapping: false) == nil, pendingRadioAdvance == nil else { return }
        pendingRadioAdvance = true
        currentFinished = true
        waitForRadio()
        requestRadio()
    }

    /// The player doesn't wait on the radio to move on any more. One still being fetched fills Up Next as usual.
    private func clearRadioAdvance() {
        radioRetry?.cancel()
        radioRetry = nil
        radioTries = 0
        currentFinished = false
        guard pendingRadioAdvance != nil else { return }
        pendingRadioAdvance = nil
        endConnectionWait()
    }

    private func appendRadio(_ tracks: [Track], seed: Track) {
        // Turned off while the fetch ran, or the playlist repeats by now: its songs don't come any more.
        guard autoplay, !repeatsPlaylist else {
            if let plays = pendingRadioAdvance {
                clearRadioAdvance()
                if let next = nextIndex(wrapping: false) { startEntry(at: next, autoplay: plays) } else { endQueue() }
            }
            return
        }
        // Radio listings carry lengths. Learn them before dropping songs already queued, so a queued copy
        // that arrived without one (artist top songs) gets it.
        learnCatalogDurations(tracks)
        var seen = Set(queue.map(\.track.id))
        // Nor another service's copy, or another upload, of a song that is there (the last ones).
        let fresh = SameSongs.notAmong(queue.suffix(Self.maxNamesCompared).map(\.track),
                                       tracks.filter { $0.isPlayable && seen.insert($0.id).inserted && !blocks($0) }).prefix(Self.maxRadioBatch)
        if fresh.isEmpty {
            exhaustedRadioSeed = seed.id
        } else {
            queue.append(contentsOf: fresh.map { QueueEntry(track: withKnownDuration($0), isAutoplay: true, context: .autoplay) })
            queueDidChange()
            addDiscoveries()
        }
        if let shouldPlay = pendingRadioAdvance {
            clearRadioAdvance()
            if let next = nextIndex(wrapping: false) { startEntry(at: next, autoplay: shouldPlay) } else { endQueue() }
        }
    }

    private func cancelRadio() {
        radioTask?.cancel()
        radioTask = nil
        clearRadioAdvance()
    }

    // MARK: Durations

    /// Within this many seconds a stream's length and the catalog's describe the same recording, rounded
    /// differently. Beyond it the stream is a different cut (YouTube Music sometimes plays an album track's
    /// official video, a minute longer), and the stream's length is what the listener will hear.
    public nonisolated static let durationTolerance: TimeInterval = 2

    /// The length to show for a song whose listing says `catalog` and whose stream says `stream`: the
    /// catalog's when the two agree within `durationTolerance` (so the player matches the album page),
    /// otherwise the stream's. Either alone is used as is.
    public nonisolated static func reconciledDuration(catalog: TimeInterval?, stream: TimeInterval?) -> TimeInterval? {
        let catalog = catalog.flatMap { $0.isFinite && $0 > 0 ? $0 : nil }
        guard let stream, stream.isFinite, stream > 0 else { return catalog }
        guard let catalog else { return stream }
        return abs(stream - catalog) > durationTolerance ? stream : catalog
    }

    /// Lengths learned for songs by `Track.id`: from streams (playing, or resolved early for the next song)
    /// and from listings that came with one (radio batches, albums). Fills queue entries that arrived
    /// without a length, such as artist top songs, without asking any service. Session only; the queue
    /// entries themselves keep what they learned when the queue is saved.
    @ObservationIgnored private var knownDurations: [String: TimeInterval] = [:]
    static let maxKnownDurations = 2000

    /// Real lengths heard from streams, for album, playlist, search and queue rows (`KnownLengths`).
    /// Its own store, observed per song, so learning a length never redraws rows on the time tick.
    @ObservationIgnored public let knownLengths = KnownLengths()

    /// A song's real length was found out other than by playing it.
    public func learnLength(_ seconds: TimeInterval, for trackID: String) { learnStreamDuration(seconds, for: trackID) }

    /// Records the length of the stream for `trackID` and updates every queued and played copy of the song.
    func learnStreamDuration(_ seconds: TimeInterval, for trackID: String) {
        guard seconds.isFinite, seconds > 0 else { return }
        remember(seconds, for: trackID)
        knownLengths.learn(seconds, for: trackID)
        var changed = false
        for i in queue.indices where queue[i].track.id == trackID {
            let d = Self.reconciledDuration(catalog: queue[i].track.duration, stream: seconds)
            if d != queue[i].track.duration { queue[i].track.duration = d; changed = true }
        }
        for i in recentlyPlayed.indices where recentlyPlayed[i].track.id == trackID {
            let d = Self.reconciledDuration(catalog: recentlyPlayed[i].track.duration, stream: seconds)
            if d != recentlyPlayed[i].track.duration { recentlyPlayed[i].track.duration = d; changed = true }
        }
        if changed { notify(.queue) }
        // Resolved before the item reports a length: show it now rather than jump at the first tick.
        if let entry = currentEntry, entry.track.id == trackID, let d = entry.track.duration,
           Self.reconciledDuration(catalog: duration, stream: d) != duration {
            duration = d
            notify(.timing)
        }
    }

    /// Keeps the lengths a listing came with, and gives them to queued copies that have none.
    private func learnCatalogDurations(_ tracks: [Track]) {
        var learned: [String: TimeInterval] = [:]
        for t in tracks {
            guard let d = t.duration, d.isFinite, d > 0 else { continue }
            // A stream's length is better than a listing's: don't replace one.
            if knownDurations[t.id] == nil { remember(d, for: t.id); learned[t.id] = d }
        }
        guard !learned.isEmpty else { return }
        var changed = false
        for i in queue.indices where queue[i].track.duration == nil {
            if let d = learned[queue[i].track.id] { queue[i].track.duration = d; changed = true }
        }
        if changed { notify(.queue) }
    }

    private func remember(_ seconds: TimeInterval, for trackID: String) {
        if knownDurations.count >= Self.maxKnownDurations, knownDurations[trackID] == nil { knownDurations.removeAll() }
        knownDurations[trackID] = seconds
    }

    /// `track` with the length learned for it, when its own is missing or a known stream says otherwise.
    private func withKnownDuration(_ track: Track) -> Track {
        guard let known = knownDurations[track.id] else { return track }
        var t = track
        t.duration = Self.reconciledDuration(catalog: track.duration, stream: known)
        return t
    }

    // MARK: Internals: history

    /// How much of a tick's position change counts as listened. Small steps count as they are. A larger one counts
    /// only while playing, up to 15 s, and when the clock moved on by about as much: an engine that reports seldom
    /// (Spotify between polls, or after the app was held up) played through the gap; a seek didn't.
    static func listenedDelta(position delta: TimeInterval, wall: TimeInterval?, playing: Bool) -> TimeInterval {
        guard delta > 0 else { return 0 }
        if delta <= 2 { return delta }
        guard playing, delta <= 15, let wall, abs(delta - wall) <= max(1.5, wall * 0.15) else { return 0 }
        return delta
    }

    /// Adds plays reported by a service (Spotify's recently played: songs that played while Songless was asleep)
    /// to History. A song already there within 3 minutes of the play is left as it is; an older entry of the same
    /// song moves to the newer time, as History keeps each song once. Newest first, at most `maxRecentlyPlayed`.
    public func mergePlays(_ plays: [PlayedTrack]) {
        let merged = Self.merged(recentlyPlayed, with: plays, limit: Self.maxRecentlyPlayed)
        guard merged != recentlyPlayed else { return }
        diag("player", "history: \(merged.filter { !recentlyPlayed.contains($0) }.count) play(s) added from the service")
        recentlyPlayed = merged
        notify(.queue)
    }

    /// History › swipe to delete, Clear History: takes these entries (`PlayedTrack.id`) out.
    public func removeFromHistory(_ ids: Set<String>) {
        let kept = recentlyPlayed.filter { !ids.contains($0.id) }
        guard kept.count != recentlyPlayed.count else { return }
        diag("player", "history: \(recentlyPlayed.count - kept.count) entr(ies) removed by the listener")
        recentlyPlayed = kept
        notify(.queue)
    }

    static func merged(_ existing: [PlayedTrack], with plays: [PlayedTrack], limit: Int) -> [PlayedTrack] {
        var out = existing
        for play in plays {
            if let i = out.firstIndex(where: { $0.track.id == play.track.id }) {
                guard play.playedAt.timeIntervalSince(out[i].playedAt) > 180 else { continue }
                out[i].playedAt = play.playedAt
            } else {
                out.append(play)
            }
        }
        out.sort { $0.playedAt > $1.playedAt }
        return Array(out.prefix(limit))
    }

    private func recordPlayIfNeeded() {
        guard !playRecorded, let entry = currentEntry else { return }
        let length = heardLength(duration ?? entry.track.duration)
        let threshold = min(30, (length ?? .infinity) / 2)
        guard listenedSeconds >= max(1, threshold) else { return }
        playRecorded = true
        if isPrivate { return }
        let played = PlayedTrack(track: entry.track, playedAt: scheduler.now, context: entry.context)
        recentlyPlayed.removeAll { $0.track.id == entry.track.id }
        recentlyPlayed.insert(played, at: 0)
        if recentlyPlayed.count > Self.maxRecentlyPlayed { recentlyPlayed.removeLast(recentlyPlayed.count - Self.maxRecentlyPlayed) }
        onTrackPlayed?(played)
        onListened?(entry.track)
        notify(.queue)
    }

    private func noteHeardMost() {
        guard !heardMost, let onHeardMost, let entry = currentEntry,
              Finds.heardMost(listenedSeconds, of: heardLength(duration ?? entry.track.duration)) else { return }
        heardMost = true
        if !isPrivate { onHeardMost(entry) }
    }

    // MARK: Test support

    /// Waits for the in-flight load and radio fetch. Used by tests.
    func settle() async {
        for _ in 0..<10 {
            let load = loadTask
            let radio = radioTask
            await load?.value
            await radio?.value
            let discovered = discoveryTask
            await discovered?.value
            await Task.yield()
            if load == loadTask && radio == radioTask && discovered == discoveryTask { return }
        }
    }
}

// MARK: - Playing in sync with other devices (PlayerSync.swift)

extension PlayerController {
    public var isInSync: Bool { syncGate != nil }

    private var timedEngines: [any TimedPlaybackEngine] {
        var seen: Set<ObjectIdentifier> = []
        return providers.values.compactMap { $0.playbackEngine as? any TimedPlaybackEngine }.filter { seen.insert(ObjectIdentifier($0)).inserted }
    }

    private var leavesQueueToOthers: Bool { syncGate?.extends == false }

    /// From now on songs start and stop with the other devices. What makes a song different here (own tempo, own start
    /// and end, crossfade, Flow, Skip Silence) rests meanwhile.
    public func startSync(_ gate: any SyncGate) {
        // From here on the group says what plays.
        musicWanted()
        syncGate = gate
        for engine in timedEngines { engine.inTime = true }
        adjustmentsDidChange()
        // Repeat One's copy of the song isn't wanted in sync (the group starts it again).
        if repeatMode == .one { updatePrepareNext() }
    }

    /// The player is this device's own again. What waited for its moment plays now, unless `pause`.
    public func endSync(pause: Bool) {
        guard syncGate != nil else { return }
        syncGate = nil
        let waited = syncWaits, loads = syncLoads
        syncWaits = false
        syncHeld = false
        syncLoads = false
        let place = syncPlace ?? currentTime
        syncPlace = nil
        for engine in timedEngines { engine.inTime = false }
        adjustmentsDidChange()
        if repeatMode == .one { updatePrepareNext() }
        if keepToPlaylist() { notify(.queue) }
        if pause {
            self.pause()
            // Silent already: the engine has nothing new to say.
            if state == .loading, !needsLoad { setState(.paused) }
        } else if waited, let i = currentIndex {
            // Still loading to stay silent: again, to play.
            if loads { startEntry(at: i, startAt: place, reason: .again) } else {
                activeEngine?.seek(to: place)
                resume()
            }
        }
        updatePrepareNext()
        extendWithRadioIfNeeded()
    }

    /// The group's queue, and its song at `index` made ready at `position`, silent. Entries that are there already keep
    /// what is known of them (who queued them, from where); `origins` is what the device that sent them knows of each song.
    public func syncLoad(_ tracks: [Track], at index: Int, position: TimeInterval, plays: Bool, repeatMode mode: RepeatMode, origins: [String?] = []) {
        guard tracks.indices.contains(index) else { return }
        let sleeps = sleepsBefore(position)
        let entries = adopt(tracks, origins: origins)
        let here = Set(queue.map(\.uid))
        if !entries.contains(where: { here.contains($0.uid) }) {
            keepEarlierQueue(replacedBy: entries)
            queueIsPrivate = isPrivate
            resetQueueState()
            shuffleEnabled = false
            discovers = false
        } else {
            notePrivate(entries)
        }
        queue = entries
        currentIndex = nil
        if repeatMode != mode { repeatMode = mode }
        notify(.queue)
        ordered { startEntry(at: index, startAt: max(0, position), autoplay: plays && !sleeps && !syncHeld) }
        if sleeps, plays { syncGate?.paused() }
    }

    /// How far from its end a song is over for the sleep timer when the others went on already, and how far into the next
    /// song they may be then (seconds).
    private static let sleepReach: TimeInterval = 3.5

    /// The others' player came to the end of the song first and goes on at `position`, while the sleep timer stops here at
    /// the end of this very song: it wins, and has done its work then.
    private func sleepsBefore(_ position: TimeInterval) -> Bool {
        guard stopsAfterThisSong, !syncHeld, [.playing, .buffering, .loading].contains(state), position < Self.sleepReach,
              let length = duration ?? currentEntry?.track.duration, length > 2 * Self.sleepReach,
              syncPosition ?? currentTime >= length - Self.sleepReach else { return false }
        sleepTimer = .off
        return true
    }

    /// The group's queue around the song that stays.
    public func syncQueue(_ tracks: [Track], at index: Int, repeatMode mode: RepeatMode, origins: [String?] = []) {
        guard tracks.indices.contains(index) else { return }
        let entries = adopt(tracks, current: index, origins: origins)
        notePrivate(entries)
        queue = entries
        currentIndex = index
        movedReached(queue.map(\.uid), at: index)
        if repeatMode != mode { repeatMode = mode }
        queueDidChange()
    }

    /// Songs somebody added in a Private Session: the queue isn't kept, as when they were added here.
    private func notePrivate(_ entries: [QueueEntry]) {
        guard isPrivate else { return }
        let here = Set(queue.map(\.uid))
        if entries.contains(where: { !here.contains($0.uid) }) { queueIsPrivate = true }
    }

    /// The loaded song ready at another place, silent.
    public func syncCue(at position: TimeInterval, plays: Bool) {
        guard let i = currentIndex else { return }
        let sleeps = sleepsBefore(position), stopsGroup = sleeps && plays
        defer { if stopsGroup { syncGate?.paused() } }
        let plays = plays && !sleeps && !syncHeld
        syncWaits = plays
        loadAutoplays = plays
        if syncLoads || pendingLoad != nil || searchesStandIn {
            // It goes there once the song is there.
            pendingLoad?.position = position
            syncPlace = position
            currentTime = position
            return
        }
        guard !needsLoad, state != .ended, state != .failed, state != .idle, let engine = activeEngine as? any TimedPlaybackEngine else {
            return ordered { startEntry(at: i, startAt: position, autoplay: plays, reason: state == .ended ? .turn : .again) }
        }
        waitHere(plays: plays)
        currentTime = position
        lastTickTime = position
        notify(.timing)
        let token = loadToken
        Task { [weak self] in
            let cued = await engine.cue(at: position)
            guard let self, token == self.loadToken, let gate = self.syncGate, let cued else { return }
            if cued { gate.loaded() } else {
                // Its stream died: loaded again.
                self.ordered { self.startEntry(at: i, startAt: position, autoplay: plays, reason: .again) }
            }
        }
    }

    /// The song cued at `position` is heard in `delay` seconds.
    public func syncStart(at position: TimeInterval, in delay: TimeInterval) {
        guard !syncHeld, !syncLoads, let engine = activeEngine as? any TimedPlaybackEngine else { return }
        waitHere(plays: true)
        engine.play(at: position, in: delay)
    }

    /// Where the song is, exactly; nil while nothing is heard.
    public var syncPosition: TimeInterval? {
        guard !syncWaits, !syncLoads, state == .playing else { return nil }
        return (activeEngine as? any TimedPlaybackEngine)?.preciseTime
    }

    public func syncBend(_ rate: Double) { (activeEngine as? any TimedPlaybackEngine)?.bend(rate) }

    /// The song loaded, but isn't what the others play.
    public func syncRefuse(_ why: any Error) {
        guard let syncGate else { return }
        syncError = why
        syncFailed(syncGate, why.localizedDescription)
    }

    /// Stops on this device alone (a call, the headphones unplugged): the others play on, and Play comes back in.
    /// Without a group the same as `pause()`.
    public func pauseHere() {
        guard syncGate != nil else { return pause() }
        musicUnwanted()
        staysOut()
        activeEngine?.pause()
        setState(.paused)
    }

    /// Silent here while the group plays, until `resumeHere` or Play.
    func staysOut() {
        syncHeld = true
        syncWaits = false
        loadAutoplays = false
    }

    /// This device is in a group that is paused: nothing starts here by itself.
    public var isGroupPaused: Bool { syncGate?.plays == false }

    /// What `pauseHere` was for is over (the call ended): back in where the others are. A group that was paused meanwhile
    /// stays so, only Play starts it for everybody. Without a group the same as `resume()`, but while the transition editor
    /// is open only after it.
    public func resumeHere() {
        if editorPause.wouldGoOn() { return }
        guard let syncGate else { return resume() }
        syncHeld = false
        if syncGate.plays { syncGate.resumes() }
    }

    private func waitHere(plays: Bool) {
        syncWaits = plays
        loadAutoplays = plays
        setState(plays ? .loading : .paused)
    }

    private func ordered(_ action: () -> Void) {
        syncOrdered = true
        action()
        syncOrdered = false
    }

    /// The group's songs as this queue's entries.
    private func adopt(_ tracks: [Track], current: Int? = nil, origins: [String?]) -> [QueueEntry] {
        learnCatalogDurations(tracks)
        func key(_ track: Track) -> String { track.extra["substituteFor"] ?? track.id }
        var here: [String: [QueueEntry]] = [:]
        for entry in queue.reversed() where current == nil || entry.uid != currentEntry?.uid { here[key(entry.track), default: []].append(entry) }
        return tracks.enumerated().map { i, track in
            if i == current, let playing = currentEntry { return playing }
            return here[key(track)]?.popLast()
                ?? QueueEntry(track: withKnownDuration(track), origin: origins.indices.contains(i) ? origins[i] : nil)
        }
    }

    // Hooks of the player

    /// The listener (or the player itself) started a song: the others follow.
    private func syncStarts(at index: Int, position: TimeInterval, plays: Bool) {
        syncPlace = nil
        syncError = nil
        syncLoads = syncGate != nil
        guard let syncGate else { return }
        syncWaits = plays
        guard !syncOrdered else { return }
        syncHeld = false
        syncGate.starts(index, position: position, plays: plays, atEnd: syncAtEnd)
    }

    private func checkSync(_ engine: any PlaybackEngine, _ track: Track) throws {
        guard syncGate != nil else { return }
        if !track.isPlayable || !(engine is any TimedPlaybackEngine) { throw NotTimedError(provider: track.provider) }
    }

    /// The song has loaded: put where it was asked for meanwhile, ready to start. False when another one took its place.
    private func syncReady(_ engine: any PlaybackEngine, token: Int) async throws -> Bool {
        guard let engine = engine as? any TimedPlaybackEngine else { return true }
        while true {
            let place = syncPlace ?? currentTime
            syncPlace = nil
            let cued = await engine.cue(at: place)
            guard token == loadToken, let gate = syncGate else { return false }
            if syncPlace != nil { continue }
            guard let cued else { return false }
            guard cued else { throw ProviderError.unplayable("the stream ended") }
            syncLoads = false
            gate.loaded()
            // Not when it was refused (`syncRefuse`).
            return token == loadToken && state != .failed
        }
    }

    private func syncPause(_ gate: any SyncGate) {
        syncWaits = false
        gate.paused()
        pendingLoad?.autoplay = false
        loadAutoplays = false
        guard !needsLoad else { return }
        activeEngine?.pause()
        setState(.paused)
    }

    private func syncSeek(_ gate: any SyncGate, to target: TimeInterval) {
        if syncLoads || pendingLoad != nil || searchesStandIn {
            pendingLoad?.position = target
            syncPlace = target
        } else if state == .playing || state == .buffering {
            waitHere(plays: true)
            activeEngine?.pause()
        }
        currentTime = target
        lastTickTime = target
        notify(.timing)
        gate.seeks(to: target)
    }

    /// A song that can't play here doesn't move the queue on: the others play it.
    private func syncFailed(_ gate: any SyncGate, _ message: String) {
        consecutiveFailures = 0
        syncWaits = false
        syncLoads = false
        loadAutoplays = false
        lastError = message
        if let track = currentEntry?.track { onLoadFailure?(track, message) }
        activeEngine?.stop()
        needsLoad = true
        state = .failed
        notify(.state)
        gate.failed(syncError)
    }
}

// MARK: - A playlist that repeats (PlaylistRepeat)

extension QueueEntry {
    /// What it is while a playlist repeats, and to another device (`origin`), which doesn't know where its songs come from.
    public var part: PlaylistRepeat.Part {
        PlaylistRepeat.part(kind: context?.kind.rawValue, id: context?.id, hasProvider: context?.provider != nil,
                            isPick: isAutoplay || isDiscovery, isUserQueued: isUserQueued, origin: origin)
    }
}

extension PlayerController {
    private var playlistPlays: Bool { PlaylistRepeat.plays(queue.lazy.map(\.part)) }

    /// Repeat All is on and a playlist plays: nothing else is added to it.
    public var repeatsPlaylist: Bool { repeatMode == .all && playlistPlays }

    /// Shuffle & Discover is chosen, but adds nothing while the playlist repeats.
    public var discoverRests: Bool { shuffleMode == .discover && repeatsPlaylist }

    /// While a playlist repeats, what Autoplay and Shuffle & Discover picked leaves the queue; the current song does when the
    /// next one starts. True when the queue changed.
    @discardableResult
    private func keepToPlaylist() -> Bool {
        guard !leavesQueueToOthers, let index = currentIndex, queue.indices.contains(index), repeatsPlaylist else { return false }
        // The queue had run out and waited for Autoplay's songs: it starts over instead.
        let waited = pendingRadioAdvance
        if waited != nil { cancelRadio() }
        let current = queue[index].uid
        var kept = queue.filter { $0.uid == current || $0.part != .pick }
        var changed = kept.count < queue.count
        if changed, let ranks = originalRank {
            let picks = Set(queue.map(\.uid)).subtracting(kept.map(\.uid))
            originalRank = ranks.filter { !picks.contains($0.key) }
        }
        let at = kept.firstIndex { $0.uid == current } ?? index
        // (Entries that are passed over don't come before the start.)
        if kept[(at + 1)...].allSatisfy({ passedOver($0.uid) != nil }), mixPlayedPart(of: &kept, before: at) { changed = true }
        if changed {
            queue = kept
            currentIndex = at
        }
        if let waited, let next = nextIndex(wrapping: true) { go(to: next, autoplay: waited) }
        return changed
    }

    /// What follows when the current song is removed at the queue's end: after one that Autoplay or Shuffle & Discover picked,
    /// a playlist that repeats starts over.
    private func afterPick(removing removed: Set<UUID>) -> UUID? {
        guard repeatsPlaylist, currentEntry?.part == .pick else { return nil }
        let left = queue.filter { !removed.contains($0.uid) }
        return (left.first { passedOver($0.uid) == nil } ?? left.first)?.uid
    }

    /// Shuffle turned on in the middle of a playlist mixes only what follows. Before the queue starts over, the songs before
    /// that, still in the list's order, are mixed too. The one right before the current one stays there: Previous goes to the
    /// song just heard.
    private func mixPlayedPart(of entries: inout [QueueEntry], before end: Int) -> Bool {
        guard shuffleEnabled, let ranks = originalRank else { return false }
        let heard = entries[..<end].lastIndex { passedOver($0.uid) == nil }
        let places = entries.indices.prefix(end).filter { $0 != heard && entries[$0].part == .playlist }
        func inOrder() -> Int { PlaylistRepeat.leadingInOrder(places.map { ranks[entries[$0].uid] ?? -1 }) }
        let head = places.prefix(inOrder())
        guard !head.isEmpty else { return false }
        // Again when chance left them in order.
        for _ in 0..<10 where inOrder() > 0 {
            for (place, song) in zip(head, smartShuffled(head.map { entries[$0] })) { entries[place] = song }
        }
        return true
    }
}
