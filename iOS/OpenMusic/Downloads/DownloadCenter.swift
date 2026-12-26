import AVFoundation
import Foundation
import Network
import Observation
import OpenMusicCore
import UIKit

/// Saves songs for offline listening and keeps the list of saved ones.
///
/// A download is a job: plan it (the service's audio as one file in ranges, or an HLS header and its segments; a
/// Spotify song's YouTube Music copy), fetch every part with a background `URLSession` (it goes on while the app is
/// suspended, and parts that finished are kept, so a job picks up where it stopped), join the parts into one file,
/// then save the lyrics and the Canvas clip with it and measure its silence (Skip Silence). Two jobs run at a time;
/// songs asked for by hand go before liked songs. The jobs are saved, so a relaunch continues them.
@MainActor
@Observable
final class DownloadCenter {
    enum Phase: Equatable {
        case queued
        case downloading(Double)
        case failed(String)
    }

    /// What the center needs from the app: plans, lyrics, Canvas clips, liked songs, messages.
    struct Hooks {
        /// The download plan for a track, and the YouTube Music copy it comes from when that isn't the track itself.
        var plan: @MainActor (Track) async throws -> (DownloadPlan, Track?)
        /// The song's lyrics; the outer nil means the lookup failed (look again later), the inner one "has none".
        var lyrics: @MainActor (Track) async -> Lyrics??
        /// A Canvas clip saved on the phone for the song, if there is one.
        var canvas: @MainActor (Track) async -> URL?
        /// Every liked song of every signed-in service.
        var likedSongs: @MainActor () async -> [Track]
        /// Every song of a kept album or playlist, freshly loaded (Keep Downloaded).
        var keptTracks: @MainActor (KeptCollection) async -> [Track]?
        var report: @MainActor (String) -> Void
    }

    nonisolated struct Job: Codable, Sendable {
        /// The song as chosen: never a stand-in.
        var track: Track
        /// The YouTube Music copy whose audio is saved (Spotify, SoundCloud previews).
        var source: Track?
        var liked: Bool
        var plan: DownloadPlan?
        var planned: Date?
        /// Names this plan's parts: a new plan (expired links) gets a new token, so late parts of the old one are
        /// recognised and dropped.
        var token: String
        var done: Set<Int> = []
        var attempts = 0
        /// Asked for on its own, with nothing else waiting or running: only such a song gets its Canvas with the
        /// download (many at once would each cost a search and a player request). Optional: jobs saved before have none.
        var single: Bool?
        /// The kept collection it was queued for (`KeptCollection.id`): Cancel All says when that would queue it again.
        var kept: String?
        /// Saved by itself (`SmartDownloader`): behind all others, only on Wi-Fi, and left out when it fails.
        var smart: Bool?
        /// The kind of device its file came from (`DownloadedSong.fromDevice`).
        var fromDevice: String?
        /// Another device's file didn't play: from its service then.
        var askedDevices: Bool?
        /// Only in the file: it is saved already, but the index couldn't be written. The next launch takes it in, or
        /// downloads it again when its file isn't whole.
        var saved: DownloadedSong?

        var id: String { track.id }

        /// What came from another device is gone with its part, and asked for again.
        mutating func forgetDevice() {
            if fromDevice != nil { (plan, fromDevice, askedDevices) = (nil, nil, nil) }
        }
    }

    static let sessionIdentifier = "\(Bundle.main.bundleIdentifier ?? "songless").downloads"
    /// Set by the app delegate when iOS wakes the app for finished background downloads.
    static var backgroundCompletion: (() -> Void)?
    static let maxRunning = 2
    /// Links in a plan last about six hours; older plans are made again before their parts are fetched.
    static let planLifetime: TimeInterval = 4 * 3600

    /// The saved songs, newest first.
    var songs: [DownloadedSong] {
        _ = savedShown
        return saved
    }
    /// The songs that play from here: not those whose file holds another version of them (`DownloadStore.holdsAnotherVersion`),
    /// which count as not downloaded until they are downloaded again.
    var downloadedIDs: Set<String> {
        _ = savedShown
        return playableIDs
    }

    // Songs from another device may come several a second, and every 5 % of each is progress: a list, a playlist's row and
    // every song's row on screen would be worked out anew each time. The views are told by these two (`show`), twice a second
    // at the most; what they read then is always the newest.
    private var savedShown = 0
    private var lineShown = 0
    @ObservationIgnored private var saved: [DownloadedSong] = [] { didSet { changed(&isSavedNew) } }
    /// Every saved song, and those that play from here (`downloadedIDs`).
    @ObservationIgnored private var savedIDs: Set<String> = []
    @ObservationIgnored private var playableIDs: Set<String> = []
    /// Read through `phase(_:)`.
    @ObservationIgnored private var phases: [String: Phase] = [:] { didSet { changed(&isLineNew) } }
    @ObservationIgnored private var isSavedNew = false
    @ObservationIgnored private var isLineNew = false
    @ObservationIgnored private var pace = RedrawPace()
    @ObservationIgnored private var showing: Task<Void, Never>?
    @ObservationIgnored private var rests = SavedDownloadRests()
    /// The network is there, and Saved Only is off: songs, lyrics and pictures may come from the internet.
    var isOnline: Bool { networkOnline && !savedOnly }
    /// What the network says, whatever Saved Only says.
    private(set) var networkOnline = true
    /// Saved Only: the app acts as offline on purpose (a flight, abroad, little data left), with only downloads playing.
    var savedOnly = UserDefaults.standard.bool(forKey: "downloads.savedOnly") {
        didSet {
            guard savedOnly != oldValue else { return }
            UserDefaults.standard.set(savedOnly, forKey: "downloads.savedOnly")
            diag("downloads", "saved only \(savedOnly ? "on" : "off")")
            reachabilityChanged(wasOnline: networkOnline && !oldValue)
        }
    }
    /// Cellular (or a hotspot): liked songs wait for Wi-Fi unless Download over Cellular is on.
    private(set) var isExpensive = false
    /// Low Data Mode is on for this network.
    private(set) var isConstrained = false
    /// Nothing that can wait is loaded here by itself.
    var isMetered: Bool { isExpensive || isConstrained }

    var downloadLiked = UserDefaults.standard.bool(forKey: "downloads.liked") {
        didSet {
            UserDefaults.standard.set(downloadLiked, forKey: "downloads.liked")
            if downloadLiked { syncLiked(force: true) }
        }
    }

    /// Albums, playlists and Songless playlists whose new songs download by themselves (Keep Downloaded).
    private(set) var kept: [KeptCollection] = KeptCollection.load()
    @ObservationIgnored private var keptSync: Task<Void, Never>?
    @ObservationIgnored private var keptMixSync: Task<Void, Never>?
    /// When each service's kept collections were loaded last.
    @ObservationIgnored private var keptSyncedAt: [ProviderID: Date] = [:]

    func isKept(_ collection: KeptCollection) -> Bool { kept.contains { $0.id == collection.id } }

    /// Keep Downloaded on: downloads what's missing now and whatever is added later.
    func keep(_ collection: KeptCollection, tracks: [Track]) {
        if !isKept(collection) { kept.append(collection) }
        KeptCollection.save(kept)
        smart.keptChanged()
        download(tracks.filter(\.isPlayable), kept: collection.id)
    }

    /// Keep Downloaded off: new songs aren't fetched any more; what is saved stays.
    func stopKeeping(_ collection: KeptCollection) {
        kept.removeAll { $0.id == collection.id }
        KeptCollection.save(kept)
        smart.keptChanged()
    }

    /// A restored backup's list joins the one here; what is new downloads, as after turning Keep Downloaded on.
    func restoreKept(_ restored: [KeptReference]) {
        let added = restored.compactMap(KeptCollection.init).filter { !isKept($0) }
        guard !added.isEmpty else { return }
        for collection in added where !isKept(collection) { kept.append(collection) }
        KeptCollection.save(kept)
        syncKept(force: true)
    }

    /// Looks for new songs in every kept collection and queues them: the Songless playlists as they are here, the services'
    /// albums and playlists loaded again, each service's at most every ten minutes. `OwnLoads` doesn't hold them back: the
    /// listener turned it on for these, and their songs wait for Wi-Fi (`keepNew`). `force`: also within the ten minutes.
    func syncKept(force: Bool = false) {
        guard restored, let hooks, !kept.isEmpty, isOnline else { return }
        syncKeptMixes(after: .zero)
        guard force || keptSync == nil else { return }
        let due = kept.filter { collection in
            guard let service = collection.item?.provider, !(service == .youtubeMusic && YouTubeBotCheck.isPaused) else { return false }
            return force || keptSyncedAt[service].map { Date().timeIntervalSince($0) >= 600 } ?? true
        }
        guard !due.isEmpty else { return }
        for service in Set(due.compactMap(\.item?.provider)) { keptSyncedAt[service] = Date() }
        keptSync?.cancel()
        keptSync = Task { [weak self] in
            for collection in due {
                guard !Task.isCancelled, let service = collection.item?.provider else { return }
                // YouTube asked for a check meanwhile, or the connection went: the rest another time.
                if service == .youtubeMusic && YouTubeBotCheck.isPaused || self?.isOnline != true {
                    self?.keptSyncedAt[service] = nil
                    continue
                }
                guard let tracks = await hooks.keptTracks(collection), !Task.isCancelled else { continue }
                self?.keepNew(of: collection, tracks)
            }
            if !Task.isCancelled { self?.keptSync = nil }
        }
    }

    /// A Songless playlist changed: only the kept ones are looked at, and nothing is asked anywhere. Several changes within
    /// a few seconds count as one.
    func syncKeptMixes(after delay: Duration = .seconds(3)) {
        guard restored, let hooks, kept.contains(where: { $0.mix != nil }) else { return }
        keptMixSync?.cancel()
        smart.keptChanged()
        keptMixSync = Task { [weak self] in
            try? await Task.sleep(for: delay)
            for collection in self?.kept ?? [] where collection.mix != nil {
                guard !Task.isCancelled, let tracks = await hooks.keptTracks(collection), !Task.isCancelled else { continue }
                self?.keepNew(of: collection, tracks)
            }
        }
    }

    private func keepNew(of collection: KeptCollection, _ tracks: [Track]) {
        guard isOnline, isKept(collection) else { return }
        smart.claim(tracks)
        let missing = CollectionDownloads.downloadable(tracks).filter { $0.isPlayable && !isDownloaded($0) && phase($0) == nil }
        guard !missing.isEmpty else { return }
        diag("downloads", "kept \(collection.id): \(missing.count) new songs")
        // Like Download Liked Songs: automatic, so on cellular it waits for Wi-Fi.
        download(missing, liked: true, kept: collection.id)
    }

    /// Smart Downloads: what they saved and what they're doing.
    let smart = SmartDownloader()

    var overCellular = UserDefaults.standard.bool(forKey: "downloads.cellular") {
        didSet {
            UserDefaults.standard.set(overCellular, forKey: "downloads.cellular")
            pump()
        }
    }

    var totalBytes: Int64 { songs.reduce(0) { $0 + $1.bytes } }

    /// Songs waiting or downloading, in the order they will be saved.
    var waiting: [Track] { line.map(\.track) }
    /// Songs asked for by hand that couldn't be downloaded, newest first, with why: Library › Downloads offers to
    /// try again. Liked songs aren't listed; they are tried again by themselves later (`SavedDownloadRests`).
    /// `isAboutSong`: the song itself was the reason (`isAboutSong(_:)`), not the connection or the space on the iPhone.
    private(set) var failures: [(track: Track, message: String, isAboutSong: Bool)] = []

    @ObservationIgnored let store = DownloadStore.shared
    @ObservationIgnored var hooks: Hooks?
    /// The connection came back.
    @ObservationIgnored var onReconnect: (@MainActor () -> Void)?
    /// Waiting and running downloads, in order.
    @ObservationIgnored private var jobs: [Job] = [] { didSet { changed(&isLineNew) } }
    /// The same for the views (Library › Downloads lists them).
    private var line: [Job] {
        _ = lineShown
        return jobs
    }
    @ObservationIgnored private var running: Set<String> = []
    @ObservationIgnored private var partProgress: [String: [Int: Double]] = [:]
    @ObservationIgnored private var session: URLSession?
    @ObservationIgnored private let monitor = NWPathMonitor()
    /// Told whether there is a network at all, when that changes (a song waiting for the connection goes on).
    @ObservationIgnored var onPathChange: ((_ online: Bool) -> Void)?
    @ObservationIgnored private var likedSync: Task<Void, Never>?
    @ObservationIgnored private var restored = false
    @ObservationIgnored private var finishing: Set<String> = []
    /// The listener's other devices, once this iPhone is paired with a hub.
    @ObservationIgnored weak var hub: HubSession?
    /// Songs coming from another device now, by `Job.token`: the device's kind.
    @ObservationIgnored private var deviceSources: [String: String] = [:] { didSet { changed(&isLineNew) } }
    /// The same songs' transfers, to end them (`devicesOutOfReach`).
    @ObservationIgnored private var deviceTransfers: [String: Task<HubSession.DeviceSong?, Never>] = [:]
    /// The time asked from iOS until the downloads go on without Songless.
    @ObservationIgnored private var handover = UIBackgroundTaskIdentifier.invalid
    /// Songs no other device had during this bot-check pause.
    @ObservationIgnored private var askedInPause: Set<String> = []

    private var partsFolder: URL { store.folder.appendingPathComponent("parts", isDirectory: true) }
    @ObservationIgnored private let jobsFile: LateFile<Line>
    /// The index or the list of downloads couldn't be written.
    @ObservationIgnored private var refused = RefusedWrites()

    /// What `jobsFile` holds. `itself`: songs Smart Downloads saved by themselves; nobody asked for them, so they aren't kept
    /// in line.
    nonisolated private struct Line: Sendable {
        var jobs: [Job]
        var itself: [String]
    }

    init() {
        let store = store, file = store.folder.appendingPathComponent("jobs.json")
        // Song by song: one that can't be read costs only itself. A list that can't be read at all is set aside.
        let read = SafeJSONFile.read(file) { data in
            let entries = try JSONDecoder().decode([LenientEntry<Job>].self, from: data)
            let jobs = entries.compactMap(\.value)
            if jobs.count < entries.count { diag("downloads", "\(entries.count - jobs.count) waiting downloads couldn't be read") }
            return (jobs, 0)
        }
        // It couldn't be opened or set aside: left as it is until the next launch.
        let isBlocked = read.problem?.savesBlocked == true
        if let problem = read.problem { diag("downloads", "the waiting downloads couldn't be read: \(problem.error)") }
        jobsFile = LateFile { line in
            // A saved song is in the index before its download is off the list: whenever the app ends, it is in one of them.
            // While the disk refuses the index, the list is written all the same, with the songs the index lacks, or songs
            // queued since would be lost and cancelled ones come back.
            store.flush()
            let missed = store.unlisted(besides: Set(line.jobs.map(\.id) + line.itself))
            let here = missed.map { Job(track: $0.track, source: $0.source, liked: false, token: UUID().uuidString, saved: $0) }
            if !isBlocked { try JSONEncoder().encode(here + line.jobs).write(to: file, options: .atomic) }
            // Written again without them once the index works.
            if let refusal = store.writeFailure { throw refusal }
        }
        refresh()
        try? FileManager.default.createDirectory(at: partsFolder, withIntermediateDirectories: true)
        if let left = read.value {
            let missed = left.compactMap(\.saved)
            store.adopt(missed)
            if !missed.isEmpty { refresh() }
            // One that was saving itself only goes on when its audio was being fetched already.
            jobs = left.filter { !playableIDs.contains($0.id) && ($0.smart != true || $0.plan != nil) }.map(asOnDisk)
            for job in jobs { phases[job.id] = .queued }
            removeUnsaved()
            // Not `saveJobs`: there may be no UIApplication to ask yet.
            if !missed.isEmpty { jobsFile.set(Line(jobs: jobs, itself: smart.record.songs)) }
        }
        store.watchWrites { [weak self] in Task { @MainActor in self?.diskSaid(DownloadStore.shared.writeFailure) } }
        jobsFile.watch { [weak self] in Task { @MainActor in self?.diskSaid(self?.jobsFile.failure) } }
        // iOS may end Songless in the background without a word.
        for name in [UIApplication.didEnterBackgroundNotification, UIApplication.willTerminateNotification] {
            NotificationCenter.default.addObserver(forName: name, object: nil, queue: .main) { [weak self] _ in
                MainActor.assumeIsolated { self?.flush() }
            }
        }
        // Created once per launch with the same identifier: iOS hands it the downloads that went on meanwhile.
        let delegate = DownloadSessionDelegate(parts: partsFolder) { [weak self] event in
            Task { @MainActor in self?.handle(event) }
        }
        let config = URLSessionConfiguration.background(withIdentifier: Self.sessionIdentifier)
        config.isDiscretionary = false
        config.sessionSendsLaunchEvents = true
        config.httpMaximumConnectionsPerHost = 4
        session = URLSession(configuration: config, delegate: delegate, delegateQueue: nil)
        Self.watch(monitor) { [weak self] online, expensive, constrained in
            Task { @MainActor in self?.pathChanged(online: online, expensive: expensive, constrained: constrained) }
        }
    }

    /// Starts the saved jobs once the app is ready to plan them (sessions restored).
    func start(hooks: Hooks) {
        self.hooks = hooks
        restored = true
        cameBack()
        pump()
        syncLiked()
        syncKept()
    }

    // MARK: What the views are told

    /// Called for every change of what they show.
    private func changed(_ isNew: inout Bool) {
        isNew = true
        guard let wait = pace.changed(at: ProcessInfo.processInfo.systemUptime) else { return }
        // Even at once, that is after everything this turn changes.
        showing = Task { [weak self] in
            if wait > 0 { try? await Task.sleep(for: .seconds(wait)) }
            if !Task.isCancelled { self?.show() }
        }
    }

    /// Tells them now. Whatever the listener did is shown at once: a row that was swiped away doesn't come back for a moment.
    private func show() {
        showing?.cancel()
        showing = nil
        pace.shown(at: ProcessInfo.processInfo.systemUptime)
        if isSavedNew { savedShown &+= 1 }
        if isLineNew { lineShown &+= 1 }
        (isSavedNew, isLineNew) = (false, false)
    }

    // MARK: Questions

    /// The song as chosen, also for its stand-in.
    static func songID(_ track: Track) -> String { track.extra["substituteFor"] ?? track.id }

    /// The id a download is kept under: the song as chosen, and for one of the listener's files its match.
    static func keptID(_ track: Track) -> String { DownloadedSong.keptID(of: track) }

    func isDownloaded(_ track: Track) -> Bool { downloadedIDs.contains(Self.keptID(track)) }

    func phase(_ track: Track) -> Phase? {
        _ = lineShown
        return phases[Self.keptID(track)]
    }

    /// Its file is here but holds another version of the song: it isn't played, and downloading the song again replaces it.
    func holdsAnotherVersion(_ song: DownloadedSong) -> Bool {
        _ = savedShown
        return !playableIDs.contains(song.id)
    }

    func song(_ track: Track) -> DownloadedSong? { isDownloaded(track) ? store.song(Self.keptID(track)) : nil }

    /// Only downloaded songs play: no network at all.
    var isOffline: Bool { !isOnline }

    // MARK: Commands

    /// Library › Downloads › Couldn't Download: swipe to take a song off the list.
    func dismissFailure(_ track: Track) {
        failures.removeAll { $0.track.id == track.id }
        if isFailed(track.id) { phases[track.id] = nil }
        show()
    }

    /// Songs that can't be saved and aren't tried now, unless the listener asks for them.
    var restingIDs: Set<String> { rests.ids }

    /// What has become of a song, for an album's or playlist's row.
    func standing(_ track: Track) -> CollectionDownloads.Song {
        if isDownloaded(track) { return .saved }
        switch phase(track) {
        case .queued?, .downloading?: return .waiting
        case .failed?: return .failed
        case nil: return .none
        }
    }

    /// Queues songs (stand-ins as the song they stand in for). By hand they go before liked songs.
    /// `kept`: the kept collection they belong to.
    func download(_ tracks: [Track], liked: Bool = false, kept: String? = nil) {
        // Nothing else waiting or running (liked songs held back for Wi-Fi don't count): one song queued now is
        // downloaded on its own and gets its Canvas.
        let idle = !jobs.contains { $0.smart != true && !(isExpensive && !overCellular && $0.liked) }
        var added = 0
        var resting = 0
        var lastAdded: String?
        // Never the listener's own files, nor what stands in for one.
        let tracks = CollectionDownloads.downloadable(tracks)
        smart.claim(tracks)
        let songs = tracks.filter(\.isPlayable).map(Self.original)
        // Hundreds may be asked for while hundreds wait: those waiting already are looked for once.
        let asked = Set(songs.map(\.0.id))
        var queued: Set<String> = []
        for at in jobs.indices {
            let id = jobs[at].id
            queued.insert(id)
            guard asked.contains(id) else { continue }
            if let kept { jobs[at].kept = kept }
            // It was saving itself: a download like any other from now on.
            if jobs[at].smart == true {
                jobs[at].smart = nil
                jobs[at].liked = liked
                saveJobs(atOnce: true)
                let job = jobs[at]
                if running.contains(id) { Task { await askAgain(job) } }
            }
        }
        // Asked for by hand: before the liked songs.
        var place = jobs.firstIndex { $0.liked && !running.contains($0.id) } ?? jobs.endIndex
        let restingIDs = liked ? rests.ids : []
        for (song, source) in songs {
            guard !playableIDs.contains(song.id), !queued.contains(song.id) else { continue }
            // Liked songs that can't be saved wait before the next try; asked for by hand they always go.
            if liked, source.map({ rests.isResting(song.id, version: $0.id) }) ?? restingIDs.contains(song.id) { resting += 1; continue }
            if !liked {
                rests.forget(song.id)
                failures.removeAll { $0.track.id == song.id }
            }
            let job = Job(track: song, source: source, liked: liked, token: UUID().uuidString, kept: kept)
            if liked {
                jobs.append(job)
            } else {
                jobs.insert(job, at: place)
                place += 1
            }
            queued.insert(song.id)
            phases[song.id] = .queued
            added += 1
            lastAdded = song.id
        }
        guard added > 0 else {
            if resting > 0 { diag("downloads", "\(resting) liked song(s) couldn't be saved lately, not trying again yet") }
            show()
            return
        }
        // Decided now, so the last song of a batch doesn't count as one on its own.
        if added == 1, idle, let lastAdded, let index = jobs.firstIndex(where: { $0.id == lastAdded }) {
            jobs[index].single = true
        }
        diag("downloads", "queued \(added) song(s)\(liked ? " (liked)" : ""), \(jobs.count) waiting\(resting > 0 ? ", \(resting) resting after a failure" : "")")
        saveJobs(atOnce: true)
        pump()
        show()
    }

    func remove(_ track: Track) { remove([track]) }

    func remove(_ tracks: [Track]) {
        guard let first = tracks.first else { return }
        let ids = tracks.map(Self.songID)
        cancelJobs(ids)
        smart.decline(ids)
        drop(ids)
        for id in ids where phases[id] != nil { phases[id] = nil }
        show()
        diag("downloads", tracks.count == 1 ? "removed \(first.title)" : "removed \(tracks.count) songs")
    }

    /// Stops a queued or running download.
    func cancel(_ track: Track) {
        let id = Self.songID(track)
        if smartJob?.id == id { smart.decline([id]) }
        cancelJobs([id])
        phases[id] = nil
        show()
    }

    // MARK: Smart Downloads

    /// The song that is saving itself.
    var smartJob: Job? { line.first { $0.smart == true } }

    func startSmart(_ track: Track) {
        guard track.isPlayable, !playableIDs.contains(track.id), !jobs.contains(where: { $0.id == track.id }) else { return }
        jobs.append(Job(track: track, liked: true, token: UUID().uuidString, smart: true))
        phases[track.id] = .queued
        saveJobs()
        pump()
    }

    /// Stops the song that is saving itself; it may come again later.
    func dropSmart(onlyWaiting: Bool = false) {
        guard let job = smartJob, !onlyWaiting || !running.contains(job.id) else { return }
        cancelJobs([job.id])
        phases[job.id] = nil
    }

    /// Removes songs that saved themselves to make room.
    func evict(_ ids: [String]) {
        guard !ids.isEmpty else { return }
        drop(ids)
        show()
    }

    /// The saved songs' files and entries.
    private func drop(_ ids: [String]) {
        let gone = savedIDs.intersection(ids)
        guard !gone.isEmpty else { return }
        // The list on the disk may name them: written without them at once, or they would come back.
        let isNamed = jobsFile.failure != nil || !store.unlisted().isEmpty
        defer { if isNamed { saveJobs(atOnce: true) } }
        store.remove(Array(gone))
        savedIDs.subtract(gone)
        playableIDs.subtract(gone)
        saved.removeAll { gone.contains($0.id) }
    }

    /// A song that was saved, or changed, in the list as it is: that isn't read and sorted again for each one.
    private func putSaved(_ song: DownloadedSong) {
        store.save(song)
        playableIDs.insert(song.id)
        if savedIDs.insert(song.id).inserted {
            saved.insert(song, at: saved.firstIndex { $0.date <= song.date } ?? saved.endIndex)
        } else if let at = saved.firstIndex(where: { $0.id == song.id }) {
            saved[at] = song
        }
    }

    /// What would queue songs waiting now again after Cancel All: the kept collections they came from, and Download
    /// Liked Songs.
    var queueAgain: (kept: [KeptCollection], liked: Bool) {
        let ids = Set(line.compactMap(\.kept))
        return (kept.filter { ids.contains($0.id) }, downloadLiked && line.contains { $0.liked && $0.kept == nil && $0.smart != true })
    }

    /// Stops every waiting and running download. Returns them for Undo (`putBack`).
    func cancelAll() -> [Job] {
        let stopped = jobs
        guard !stopped.isEmpty else { return [] }
        smart.rest()
        let tokens = Set(stopped.map(\.token))
        cancelTasks(tokens)
        removeParts(tokens)
        jobs = []
        running = []
        for job in stopped {
            phases[job.id] = nil
            partProgress[job.token] = nil
        }
        saveJobs(atOnce: true)
        show()
        diag("downloads", "cancelled \(stopped.count) download(s)")
        return stopped
    }

    /// Undo of Cancel All: the downloads as they were, also their copies and plans, so nothing is looked up again. Their
    /// parts are gone; a new token keeps late parts and plans of the stopped ones apart.
    func putBack(_ stopped: [Job]) {
        let queued = Set(jobs.map(\.id))
        let back = stopped.filter { !playableIDs.contains($0.id) && !queued.contains($0.id) }.map { job in
            var job = job
            job.token = UUID().uuidString
            job.done = []
            job.attempts = 0
            job.forgetDevice()
            return job
        }
        guard !back.isEmpty else { return }
        for job in back { phases[job.id] = .queued }
        // Asked for by hand first, as ever.
        let all = back + jobs
        jobs = all.filter { !$0.liked } + all.filter(\.liked)
        diag("downloads", "put back \(back.count) cancelled download(s)")
        saveJobs(atOnce: true)
        pump()
        show()
    }

    func removeAll() {
        session?.getAllTasks { tasks in tasks.forEach { $0.cancel() } }
        jobs = []
        running = []
        partProgress = [:]
        phases = [:]
        smart.rest(removed: true)
        store.removeAll()
        saveJobs(atOnce: true)
        try? FileManager.default.removeItem(at: partsFolder)
        try? FileManager.default.createDirectory(at: partsFolder, withIntermediateDirectories: true)
        refresh()
        show()
        diag("downloads", "removed all downloads")
    }

    /// Download Liked Songs: queues every liked song that isn't saved yet. At launch at most every 6 hours (reading
    /// the liked list is up to 50 pages from the services), and not while YouTube's bot-check pause runs.
    func syncLiked(force: Bool = false) {
        guard downloadLiked, restored, let hooks else { return }
        let key = "downloads.likedSyncedAt"
        if !force, let last = UserDefaults.standard.object(forKey: key) as? Date, Date().timeIntervalSince(last) < 6 * 3600 { return }
        if YouTubeBotCheck.isPaused { return }
        UserDefaults.standard.set(Date(), forKey: key)
        likedSync?.cancel()
        likedSync = Task { [weak self] in
            let liked = await hooks.likedSongs()
            guard let self, !Task.isCancelled, self.downloadLiked else { return }
            diag("downloads", "liked songs: \(liked.count), \(liked.filter { !self.isDownloaded($0) }.count) not saved")
            self.download(liked, liked: true)
        }
    }

    // MARK: Running jobs

    /// Songs downloaded before covers were saved with them get theirs on the first chance online.
    @ObservationIgnored private var coversPinned = false
    private func pinCoversOnce() {
        guard !coversPinned, !isExpensive else { return }
        coversPinned = true
        let artworks = songs.map(\.track.artwork)
        Task.detached(priority: .utility) {
            for artwork in artworks { await ArtworkPipeline.shared.pin(artwork) }
        }
    }

    /// Gives a downloaded song another Canvas (a copy of `clip`), or none.
    func setCanvas(_ clip: URL?, for track: Track) {
        guard var song = song(track) else { return }
        if let old = song.canvasFile { try? FileManager.default.removeItem(at: store.fileURL(old)) }
        // A new name: black bars found in the old clip are remembered by its file name.
        let name = (song.file as NSString).deletingPathExtension + "-canvas-\(Int(Date().timeIntervalSince1970)).mp4"
        let target = store.fileURL(name)
        if let clip, (try? FileManager.default.copyItem(at: clip, to: target)) != nil {
            song.canvasFile = name
        } else {
            song.canvasFile = nil
        }
        putSaved(song)
        diag("downloads", "\(song.track.title): Canvas \(song.canvasFile == nil ? "removed" : "replaced")")
    }

    /// YouTube asked to confirm we're not a bot: too many requests from this network. Everything waits a while,
    /// since every further request makes it worse and the player needs YouTube too.
    private(set) var pausedUntil: Date?
    static let botPause: TimeInterval = YouTubeBotCheck.pause

    /// Too little space left on the iPhone: downloads wait (said once) and look again every few minutes. Smart Downloads
    /// make room themselves; a song asked for by hand had no check.
    private(set) var isOutOfSpace = false
    static let minimumFree: Int64 = 500_000_000

    /// Off the main thread: iOS may take a moment to say it. Nil when it can't.
    @concurrent private nonisolated static func freeSpace() async -> Int64? {
        let values = try? DownloadStore.shared.folder.resourceValues(forKeys: [.volumeAvailableCapacityForImportantUsageKey])
        return values?.volumeAvailableCapacityForImportantUsage.flatMap { $0 > 0 ? $0 : nil }
    }

    private func pump() {
        guard restored, isOnline, hooks != nil, !isOutOfSpace else { return }
        if let until = pausedUntil {
            guard Date() >= until else { return pumpFromDevices() }
            pausedUntil = nil
        }
        // YouTube's bot-check pause, whoever met it (a played song, a Canvas lookup): downloads wait it out without
        // asking, and go on when it ends.
        if let until = YouTubeBotCheck.pausedUntil, jobs.contains(where: { !running.contains($0.id) && !isFailed($0.id) }) {
            pausedUntil = until
            diag("downloads", "YouTube's bot-check pause runs: downloads wait \(Int(until.timeIntervalSinceNow / 60) + 1) min")
            Task { [weak self] in
                try? await Task.sleep(for: .seconds(until.timeIntervalSinceNow + 1))
                self?.pump()
            }
            return pumpFromDevices()
        }
        askedInPause = []
        pinCoversOnce()
        while running.count < Self.maxRunning,
              let job = jobs.first(where: { !running.contains($0.id) && !isFailed($0.id) && $0.smart != true })
                ?? jobs.first(where: { !running.contains($0.id) && !isFailed($0.id) }) {
            // On cellular only what was asked for by hand, unless Download over Cellular is on.
            if isExpensive, !overCellular || job.smart == true, job.liked { break }
            running.insert(job.id)
            Task { await run(job.id) }
        }
    }

    private func isFailed(_ id: String) -> Bool {
        if case .failed? = phases[id] { return true }
        return false
    }

    /// The download is still the one it was: not cancelled, and not cancelled and queued again, since (`Job.token`).
    private func isCurrent(_ id: String, _ token: String) -> Bool {
        jobs.contains { $0.id == id && $0.token == token }
    }

    private func run(_ id: String) async {
        guard var job = jobs.first(where: { $0.id == id }), let hooks else { running.remove(id); return }
        if let free = await Self.freeSpace(), free < Self.minimumFree {
            running.remove(id)
            phases[id] = .queued
            guard !isOutOfSpace else { return }
            isOutOfSpace = true
            diag("downloads", "only \(free / 1_000_000) MB free: downloads wait")
            hooks.report(String(localized: "There's not enough space on this iPhone. Downloads wait until there is.", bundle: .app))
            Task { [weak self] in
                try? await Task.sleep(for: .seconds(300))
                self?.isOutOfSpace = false
                self?.pump()
            }
            return
        }
        phases[id] = .downloading(progress(of: job))
        if job.plan == nil {
            if await takeFromDevice(id) { return }
            // As it is now: the other devices took a moment to answer.
            guard let current = jobs.first(where: { $0.id == id }) else { return }
            job = current
        }
        if job.plan == nil || Date().timeIntervalSince(job.planned ?? .distantPast) > Self.planLifetime {
            let token = job.token
            // Another may be chosen meanwhile.
            let version = job.source?.id ?? SavedDownloadRests.version(of: id)
            do {
                let target = job.source ?? job.track
                let (plan, matched) = try await hooks.plan(target)
                // Stopped meanwhile, or planned by another run: that one counts (`running` is its own by now).
                guard isCurrent(id, token) else { return }
                removeParts([job.token])
                job.plan = plan
                job.source = job.source ?? matched
                job.planned = Date()
                job.token = UUID().uuidString
                job.done = []
                job.fromDevice = nil
                diag("downloads", "plan for \(job.track.title): \(plan.label), \(plan.parts.count) part(s)"
                     + (job.source.map { " from \($0.provider.displayName) \($0.providerID)" } ?? ""))
            } catch {
                guard isCurrent(id, token) else { return }
                let refusal = (error as? CopyNotAsked)?.refusal ?? error
                let isLasting = !(error is CopyNotAsked) && self.isLasting(refusal)
                if isLasting { rests.failed(id, version: version) }
                fail(id, refusal.localizedDescription, isAboutSong: isAboutSong(refusal), isLasting: isLasting)
                return
            }
            // At once: its parts go on without Songless, and are known by this plan's token only.
            update(job, atOnce: true)
        }
        await enqueueMissingParts(of: job)
    }

    /// A song that was saving itself is the listener's now: its running requests may only use Wi-Fi, so the missing parts
    /// are asked for again by the rules of every download.
    private func askAgain(_ job: Job) async {
        // Still being planned: its parts are asked for with the new rules anyway.
        guard let session, job.plan != nil else { return }
        for task in await session.allTasks where task.taskDescription?.hasPrefix(job.token + "|") == true { task.cancel() }
        await enqueueMissingParts(of: job, all: true)
    }

    /// `all`: also parts that still seem to be on their way (just cancelled).
    private func enqueueMissingParts(of job: Job, all: Bool = false) async {
        guard let session else { return }
        let (id, token) = (job.id, job.token)
        let tasks = all ? [] : await session.allTasks
        let busy = Set(tasks.compactMap(\.taskDescription))
        // As it is now: stopped meanwhile, or planned anew, there is nothing to fetch here.
        guard var job = jobs.first(where: { $0.id == id && $0.token == token }), let plan = job.plan else { return }
        for (index, part) in plan.parts.enumerated() where !job.done.contains(index) {
            if FileManager.default.fileExists(atPath: partURL(job.token, index).path) {
                job.done.insert(index)
                continue
            }
            let key = "\(job.token)|\(index)"
            guard !busy.contains(key) else { continue }
            var request = URLRequest(url: part.url)
            for (name, value) in part.headers { request.setValue(value, forHTTPHeaderField: name) }
            request.allowsCellularAccess = overCellular || !job.liked
            if job.smart == true {
                request.allowsCellularAccess = false
                request.allowsExpensiveNetworkAccess = false
                request.allowsConstrainedNetworkAccess = false
            }
            let task = session.downloadTask(with: request)
            task.taskDescription = key
            task.resume()
        }
        update(job)
        if job.done.count == plan.parts.count { await finish(job) }
    }

    private func handle(_ event: DownloadSessionDelegate.Event) {
        switch event {
        case .progress(let token, let index, let fraction):
            guard let job = jobs.first(where: { $0.token == token }) else { return }
            partProgress[token, default: [:]][index] = fraction
            phases[job.id] = .downloading(progress(of: job))
        case .finished(let token, let index, let error, let status):
            guard var job = jobs.first(where: { $0.token == token }) else {
                try? FileManager.default.removeItem(at: partURL(token, index))
                return
            }
            partProgress[token]?[index] = nil
            if let error {
                partFailed(job, index: index, error: error, status: status)
                return
            }
            job.done.insert(index)
            update(job)
            phases[job.id] = .downloading(progress(of: job))
            if let plan = job.plan, job.done.count == plan.parts.count {
                Task { await finish(job) }
            }
        case .allDelivered:
            flush()
            Self.backgroundCompletion?()
            Self.backgroundCompletion = nil
        }
    }

    private func partFailed(_ job: Job, index: Int, error: String, status: Int?) {
        var job = job
        job.attempts += 1
        diag("downloads", "part \(index) of \(job.track.title) failed (\(status.map(String.init) ?? "-")): \(error)")
        guard job.attempts <= 6 else {
            fail(job.id, error)
            return
        }
        if let status, [401, 403, 404, 410].contains(status) {
            // The links expired or were refused: plan again with fresh ones.
            cancelTasks([job.token])
            job.plan = nil
            update(job)
            Task { await run(job.id) }
            return
        }
        update(job)
        let id = job.id
        Task {
            try? await Task.sleep(for: .seconds(Double(job.attempts) * 3))
            guard let current = jobs.first(where: { $0.id == id && $0.token == job.token }) else { return }
            await enqueueMissingParts(of: current)
        }
    }

    private func finish(_ job: Job) async {
        guard let plan = job.plan, isCurrent(job.id, job.token),
              !finishing.contains(job.id) else { return }
        finishing.insert(job.id)
        defer { finishing.remove(job.id) }
        let parts = plan.parts.indices.map { partURL(job.token, $0) }
        let file = Self.fileName(for: job.track.id, ext: plan.fileExtension)
        let destination = store.fileURL(file)
        let segmented = plan.segmented
        let joined = await Task.detached(priority: .utility) { () -> Int64? in
            try? DownloadJoiner.join(parts, to: destination, segmented: segmented)
        }.value
        guard let bytes = joined, let length = await Self.playableLength(destination) else {
            try? FileManager.default.removeItem(at: destination)
            removeParts([job.token])
            finishing.remove(job.id)
            // Cancelled while its parts were joined.
            guard isCurrent(job.id, job.token) else { return }
            if job.attempts < 3 {
                var retry = job
                retry.plan = nil
                retry.attempts += 2
                update(retry)
                diag("downloads", "joined file of \(job.track.title) doesn't play; planning again")
                Task { await run(job.id) }
            } else {
                fail(job.id, String(localized: "The saved file doesn't play.", bundle: .app))
            }
            return
        }
        removeParts([job.token])
        // Lyrics and the Canvas clip go with it, so both work offline.
        var lyrics: Lyrics?
        var lyricsSaved = false
        if let found = await hooks?.lyrics(job.track) {
            lyrics = found
            lyricsSaved = true
        }
        var canvasFile: String?
        // The Canvas only for a song downloaded on its own (`Job.single`, decided when it was queued): many at once would
        // each cost a search and a player request. Theirs is looked up when they play, and kept with the download then
        // (`AppModel.canvas(for:)`).
        if job.single == true, let clip = await hooks?.canvas(job.track) {
            let name = (file as NSString).deletingPathExtension + "-canvas.mp4"
            let target = store.fileURL(name)
            try? FileManager.default.removeItem(at: target)
            if (try? FileManager.default.copyItem(at: clip, to: target)) != nil { canvasFile = name }
        }
        await ArtworkPipeline.shared.pin(job.track.artwork)
        SilenceAnalyzer.shared.forget("file:" + file)
        await SilenceAnalyzer.shared.measureDownloaded(destination, audioID: (job.source ?? job.track).id)
        // Another device may not know how loud YouTube says the song is: measured then, or Sound Check would leave it louder
        // than its neighbours for good.
        var loudness = plan.loudnessDB
        if loudness == nil, job.fromDevice != nil, (job.source ?? job.track).provider == .youtubeMusic {
            loudness = await LoudnessAnalyzer.relativeDB(of: destination)
        }
        var song = DownloadedSong(track: job.track, source: job.source, file: file, bytes: bytes,
                                  loudnessDB: loudness, duration: plan.duration ?? length,
                                  lyrics: lyrics, lyricsSaved: lyricsSaved, canvasFile: canvasFile)
        if job.smart == true, !jobs.contains(where: { $0.id == job.id }) {
            // Stopped while it was finished (Smart Downloads turned off, the battery low, cancelled): nobody asked for it, and
            // kept it would count as the listener's own.
            if store.song(job.id) == nil {
                for name in [file, canvasFile].compactMap(\.self) { try? FileManager.default.removeItem(at: store.fileURL(name)) }
                SilenceAnalyzer.shared.forget("file:" + file)
            }
            return
        }
        // As it is now: the listener may have asked for it meanwhile.
        if jobs.contains(where: { $0.id == job.id && $0.smart == true }) { smart.finished(job.id) }
        song.fromDevice = job.fromDevice
        rests.forget(job.id)
        let before = store.song(job.id)
        putSaved(song)
        // The file with another version that it replaces, under another ending.
        for name in [before?.file, before?.canvasFile].compactMap(\.self) where name != song.file && name != song.canvasFile {
            try? FileManager.default.removeItem(at: store.fileURL(name))
        }
        // Cancelled and put back meanwhile: that download isn't needed any more.
        if let again = jobs.first(where: { $0.id == job.id }), again.token != job.token {
            cancelTasks([again.token])
            removeParts([again.token])
            partProgress[again.token] = nil
        }
        jobs.removeAll { $0.id == job.id }
        running.remove(job.id)
        partProgress[job.token] = nil
        phases[job.id] = nil
        saveJobs()
        diag("downloads", "saved \(job.track.title): \(bytes / 1024) KB, \(Int(length)) s, lyrics \(lyricsSaved ? (lyrics == nil ? "none" : "yes") : "?"), canvas \(canvasFile == nil ? "no" : "yes")")
        pump()
        if job.smart == true { smart.look() }
    }

    /// Whether an error says the song can't be played: it is gone, or the service refuses it. Without a connection
    /// nothing says so: no copy is found then either.
    private func isAboutSong(_ error: any Error) -> Bool {
        guard isOnline, let error = error as? ProviderError else { return false }
        return switch error {
        case .notFound, .unplayable: true
        default: false
        }
    }

    /// Whether the song still can't be saved tomorrow (`DownloadRests`).
    private func isLasting(_ error: any Error) -> Bool {
        guard isAboutSong(error) else { return false }
        if case .unplayable(let why)? = error as? ProviderError { return DownloadRests.isLasting(why) }
        return true
    }

    private func fail(_ id: String, _ message: String, isAboutSong: Bool = false, isLasting: Bool = false) {
        guard let job = jobs.first(where: { $0.id == id }) else { running.remove(id); return }
        if message.localizedCaseInsensitiveContains("not a bot") {
            // Not this song's fault: it stays queued, and all downloads pause.
            running.remove(id)
            phases[id] = .queued
            cancelTasks([job.token])
            YouTubeBotCheck.note(message) // Canvas lookups wait too
            if job.smart == true {
                // Asked for by nobody: it isn't tried again for hours.
                smart.failed(id, .botCheck)
                dropSmart()
            }
            // The place is free for a song another device has.
            defer { pumpFromDevices() }
            guard pausedUntil == nil else { return }
            pausedUntil = Date().addingTimeInterval(Self.botPause)
            diag("downloads", "YouTube asks to confirm this isn't a bot: downloads pause for \(Int(Self.botPause / 60)) min")
            Task { [weak self] in
                try? await Task.sleep(for: .seconds(Self.botPause + 1))
                self?.pump()
            }
            return
        }
        if job.smart == true {
            if isOnline { smart.failed(id, isLasting ? .lasting : .passing) }
            diag("downloads", "smart: left out \(job.track.title): \(message)")
            return dropSmart()
        }
        diag("downloads", "failed \(job.track.title): \(message)")
        cancelTasks([job.token])
        removeParts([job.token])
        jobs.removeAll { $0.id == id }
        running.remove(id)
        phases[id] = .failed(message)
        saveJobs()
        if !job.liked {
            failures.removeAll { $0.track.id == job.track.id }
            failures.insert((job.track, message, isAboutSong), at: 0)
            hooks?.report(String(localized: "Couldn't download \(job.track.displayTitle): \(message)", bundle: .app))
        }
        pump()
    }

    private func cancelJobs(_ ids: [String]) {
        let ids = Set(ids), stopped = jobs.filter { ids.contains($0.id) }
        guard !stopped.isEmpty else { return }
        let tokens = Set(stopped.map(\.token))
        cancelTasks(tokens)
        removeParts(tokens)
        jobs.removeAll { ids.contains($0.id) }
        running.subtract(ids)
        for token in tokens { partProgress[token] = nil }
        saveJobs(atOnce: true)
        pump()
    }

    private func pathChanged(online: Bool, expensive: Bool, constrained: Bool) {
        if online != isOnline || expensive != isExpensive {
            diag("downloads", "network: \(online ? (expensive ? "cellular" : "wi-fi") : "offline")")
        }
        let wasOnline = isOnline
        if online, !networkOnline || expensive != isExpensive { ArtworkPipeline.shared.networkIsBack() }
        networkOnline = online
        isExpensive = expensive
        if constrained != isConstrained { isConstrained = constrained }
        // Its requests don't use this network and would only keep a place in the line.
        if isMetered { dropSmart() }
        reachabilityChanged(wasOnline: wasOnline)
    }

    /// The network or Saved Only changed: the player and the waiting downloads hear of it.
    private func reachabilityChanged(wasOnline: Bool) {
        onPathChange?(isOnline)
        pump()
        if isOnline, !wasOnline {
            syncKept()
            onReconnect?()
        }
    }

    // MARK: Helpers

    private func update(_ job: Job, atOnce: Bool = false) {
        guard let i = jobs.firstIndex(where: { $0.id == job.id }) else { return }
        var job = job
        // Asked for by the listener while it was saving itself.
        if job.smart == true, jobs[i].smart != true { (job.smart, job.liked, job.kept) = (nil, jobs[i].liked, jobs[i].kept) }
        jobs[i] = job
        saveJobs(atOnce: atOnce)
    }

    private func progress(of job: Job) -> Double {
        guard let count = job.plan?.parts.count, count > 0 else { return 0 }
        let partial = partProgress[job.token]?.filter { !job.done.contains($0.key) }.values.reduce(0, +) ?? 0
        return min(1, (Double(job.done.count) + partial) / Double(count))
    }

    private func refresh() {
        saved = store.all
        savedIDs = Set(saved.map(\.id))
        playableIDs = savedIDs.filter { !store.holdsAnotherVersion($0) }
    }

    /// Changes close together are one write, off the main thread; what the listener asked for or stopped isn't held back.
    private func saveJobs(atOnce: Bool = false) {
        jobsFile.set(Line(jobs: jobs, itself: smart.record.songs), atOnce: atOnce)
        // iOS may stop everything any moment there.
        if UIApplication.shared.applicationState == .background { flush() }
    }

    /// The index and the list of downloads are on the disk as they are now.
    private func flush() {
        store.flush()
        jobsFile.flush()
    }

    /// The disk refused the index or the list, or takes them again. The listener is told once, when somebody looks.
    private func diskSaid(_ error: (any Error)?) {
        guard let error else {
            // The other one may still wait for its next try.
            if jobsFile.failure == nil, store.writeFailure == nil { refused.wrote() }
            return
        }
        diag("downloads", "the lists of songs couldn't be written: \(error.localizedDescription)")
        guard refused.refused(isSeen: hooks != nil && UIApplication.shared.applicationState == .active) else { return }
        hooks?.report(RefusedWrites.isDiskFull(error)
                      ? String(localized: "There's not enough space on this iPhone. Downloads wait until there is.", bundle: .app)
                      : error.localizedDescription)
    }

    /// The app is in front again: what the disk refused while nobody looked is tried once more, and told if it still doesn't
    /// work.
    func cameBack() {
        if refused.cameBack() { saveJobs(atOnce: true) }
    }

    /// Songless may have ended after a download's parts were joined and before the song was saved: what is gone is fetched
    /// again, instead of joining nothing.
    private func asOnDisk(_ job: Job) -> Job {
        var job = job
        job.saved = nil
        job.done = job.done.filter { FileManager.default.fileExists(atPath: partURL(job.token, $0).path) }
        if job.done.isEmpty { job.forgetDevice() }
        return job
    }

    /// The joined files of such downloads: they are in no list, and may come back under another ending. Not when the index
    /// couldn't be read in full: they may be saved songs then.
    private func removeUnsaved() {
        guard !jobs.isEmpty, store.loadProblem == nil,
              let names = try? FileManager.default.contentsOfDirectory(atPath: store.folder.path) else { return }
        let waiting = Set(jobs.map { Self.fileName(for: $0.id, ext: "") })
        let known = Set(saved.flatMap { [$0.file, $0.canvasFile].compactMap(\.self) })
        for name in names where !known.contains(name) {
            let stem = (name as NSString).deletingPathExtension.replacingOccurrences(of: "-canvas", with: "") + "."
            if waiting.contains(stem) { try? FileManager.default.removeItem(at: store.fileURL(name)) }
        }
    }

    private func partURL(_ token: String, _ index: Int) -> URL {
        partsFolder.appendingPathComponent("\(token)-\(index)")
    }

    private func removeParts(_ tokens: Set<String>) {
        guard let names = try? FileManager.default.contentsOfDirectory(atPath: partsFolder.path) else { return }
        for name in names {
            // "token-index", and the token has dashes of its own.
            guard let dash = name.lastIndex(of: "-"), tokens.contains(String(name[..<dash])) else { continue }
            try? FileManager.default.removeItem(at: partsFolder.appendingPathComponent(name))
        }
    }

    private func cancelTasks(_ tokens: Set<String>) {
        session?.getAllTasks { tasks in
            for task in tasks {
                guard let name = task.taskDescription, let bar = name.lastIndex(of: "|"), tokens.contains(String(name[..<bar])) else { continue }
                task.cancel()
            }
        }
    }

    /// "youtubeMusic_abc123.m4a": the song's id, safe as a file name.
    static func fileName(for id: String, ext: String) -> String {
        let safe = id.map { $0.isLetter || $0.isNumber || $0 == "-" || $0 == "_" ? $0 : "_" }
        return String(safe) + "." + ext
    }

    /// The song as chosen and the YouTube Music copy behind it. A stand-in becomes the song it stands in for.
    static func original(of track: Track) -> (Track, Track?) {
        let song = track.chosen
        guard song != track else { return (track, nil) }
        var source = track
        for key in ["substituteFor", "substituteFrom", "downloaded", WebLink.key] { source.extra[key] = nil }
        return (song, source)
    }

    /// The file's length if AVFoundation can play it.
    nonisolated static func playableLength(_ url: URL) async -> TimeInterval? {
        let asset = AVURLAsset(url: url)
        guard let loaded = try? await asset.load(.isPlayable, .duration), loaded.0 else { return nil }
        let seconds = loaded.1.seconds
        return seconds.isFinite && seconds > 1 ? seconds : nil
    }

    /// The network monitor's handler, made outside the main actor (it runs on the monitor's queue).
    nonisolated private static func watch(_ monitor: NWPathMonitor, _ changed: @escaping @Sendable (Bool, Bool, Bool) -> Void) {
        monitor.pathUpdateHandler = { path in changed(path.status == .satisfied, path.isExpensive, path.isConstrained) }
        monitor.start(queue: DispatchQueue(label: "songless.downloads.network"))
    }
}

// MARK: - Songs from the other devices

/// A song another of the listener's devices has downloaded comes from there instead of from its service
/// (`HubSession.fetchSong`). Not there: the usual way.
extension DownloadCenter {
    /// "From your PC" while a song comes from there.
    func comesFrom(_ track: Track) -> String? {
        guard !deviceSources.isEmpty, let job = line.first(where: { $0.id == Self.songID(track) }) else { return nil }
        return HubSession.fromDevice(deviceSources[job.token])
    }

    /// The hub answered: songs waiting for YouTube's pause to end may be on another device.
    func devicesChanged() {
        if pausedUntil != nil { pumpFromDevices() }
    }

    /// True when the song came from another device (it is saved then) or isn't wanted any more.
    private func takeFromDevice(_ id: String) async -> Bool {
        guard let hub, hub.hasSongGivers, let job = jobs.first(where: { $0.id == id }), job.plan == nil, job.askedDevices != true else { return false }
        let token = job.token
        let file = partURL(token, 0)
        let transfer = Task {
            await hub.fetchSong(job.track, to: file) { [weak self] device, fraction in
                guard let self, self.isCurrent(id, token) else { return false }
                self.deviceSources[token] = device
                if fraction >= 0 { self.phases[id] = .downloading(fraction) }
                return true
            }
        }
        deviceTransfers[token] = transfer
        let found = await transfer.value
        deviceTransfers[token] = nil
        deviceSources[token] = nil
        guard isCurrent(id, token), var job = jobs.first(where: { $0.id == id }) else {
            try? FileManager.default.removeItem(at: file)
            return true
        }
        guard let found, let address = URL(string: "songless:device") else { return false }
        // Saved as any other download: one part, already here. If it doesn't play, the song is planned anew (`finish`).
        job.plan = DownloadPlan(parts: [DownloadPlan.Part(url: address)], fileExtension: found.file.format, loudnessDB: found.file.loudnessDb,
                                duration: found.file.durationMs.map { Double($0) / 1000 }, label: "from another device")
        job.planned = Date()
        job.source = found.source
        job.done = [0]
        job.fromDevice = found.device
        job.askedDevices = true
        update(job)
        diag("downloads", "\(job.track.title) came from another device (\(found.device)), \(found.file.bytes / 1024) KB")
        await finish(job)
        return true
    }

    /// While YouTube's bot-check pause holds the downloads back, what another device has still comes: that asks YouTube
    /// nothing. Each waiting song is asked for once.
    private func pumpFromDevices() {
        guard let hub, hub.hasSongGivers else { return }
        while running.count < Self.maxRunning,
              let job = jobs.first(where: { !running.contains($0.id) && !isFailed($0.id) && $0.plan == nil && !askedInPause.contains($0.id) }) {
            let id = job.id
            askedInPause.insert(id)
            running.insert(id)
            Task {
                if await takeFromDevice(id) { return }
                // The connection or the app went in the middle of it: once more when it is back.
                if !hub.hasSongGivers { askedInPause.remove(id) }
                running.remove(id)
                phases[id] = .queued
                pump()
            }
        }
    }

    /// Songless was left without music playing, or the hub's connection is let go: iOS suspends the app soon, and a file from
    /// another device stops with it. Those songs come from their service now, as background downloads: they go on by
    /// themselves, and iOS wakes Songless for the next ones. Until they run, iOS is asked for time.
    func devicesOutOfReach() {
        let isSaving = jobs.contains { running.contains($0.id) && $0.fromDevice != nil }
        guard !deviceTransfers.isEmpty || isSaving else { return }
        diag("downloads", "the other devices are out of reach, \(deviceTransfers.count) song(s) come from their service")
        for transfer in deviceTransfers.values { transfer.cancel() }
        guard handover == .invalid else { return }
        handover = UIApplication.shared.beginBackgroundTask(withName: "Songless downloads") { [weak self] in
            MainActor.assumeIsolated { self?.endHandover() }
        }
        Task {
            while handover != .invalid, await !isHandedOver() { try? await Task.sleep(for: .milliseconds(500)) }
            endHandover()
        }
    }

    /// Every running download is one iOS goes on with by itself.
    private func isHandedOver() async -> Bool {
        let tasks = await session?.allTasks.compactMap(\.taskDescription) ?? []
        return deviceTransfers.isEmpty
            && jobs.allSatisfy { job in !running.contains(job.id) || tasks.contains { $0.hasPrefix(job.token + "|") } }
    }

    private func endHandover() {
        guard handover != .invalid else { return }
        UIApplication.shared.endBackgroundTask(handover)
        handover = .invalid
    }
}

/// Joins downloaded parts into one file.
nonisolated enum DownloadJoiner {
    /// Writes the parts in order to `destination` (HLS segments without their `styp`/`sidx`), returns its size.
    static func join(_ parts: [URL], to destination: URL, segmented: Bool) throws -> Int64 {
        let fm = FileManager.default
        try? fm.removeItem(at: destination)
        guard fm.createFile(atPath: destination.path, contents: nil) else { throw CocoaError(.fileWriteUnknown) }
        let out = try FileHandle(forWritingTo: destination)
        defer { try? out.close() }
        var total: Int64 = 0
        for part in parts {
            var data = try Data(contentsOf: part)
            if segmented { data = FragmentedMP4.strippingSegmentBoxes(data) }
            try out.write(contentsOf: data)
            total += Int64(data.count)
        }
        var values = URLResourceValues()
        values.isExcludedFromBackup = true
        var url = destination
        try? url.setResourceValues(values)
        return total
    }
}

/// The background session's delegate: moves each finished part into the parts folder (it must happen before the
/// callback returns) and tells the center.
nonisolated final class DownloadSessionDelegate: NSObject, URLSessionDownloadDelegate, @unchecked Sendable {
    enum Event: Sendable {
        case progress(token: String, index: Int, fraction: Double)
        case finished(token: String, index: Int, error: String?, status: Int?)
        case allDelivered
    }

    private let parts: URL
    private let send: @Sendable (Event) -> Void
    private let lock = NSLock()
    private var saved: Set<Int> = []
    private var lastReported: [Int: Double] = [:]

    init(parts: URL, send: @escaping @Sendable (Event) -> Void) {
        self.parts = parts
        self.send = send
    }

    private static func key(_ task: URLSessionTask) -> (String, Int)? {
        guard let text = task.taskDescription, let bar = text.lastIndex(of: "|"), let index = Int(text[text.index(after: bar)...]) else { return nil }
        return (String(text[..<bar]), index)
    }

    func urlSession(_ session: URLSession, downloadTask: URLSessionDownloadTask, didFinishDownloadingTo location: URL) {
        guard let (token, index) = Self.key(downloadTask) else { return }
        let status = (downloadTask.response as? HTTPURLResponse)?.statusCode ?? 0
        guard (200..<300).contains(status) else { return }
        let target = parts.appendingPathComponent("\(token)-\(index)")
        try? FileManager.default.createDirectory(at: parts, withIntermediateDirectories: true)
        try? FileManager.default.removeItem(at: target)
        if (try? FileManager.default.moveItem(at: location, to: target)) != nil {
            lock.withLock { _ = saved.insert(downloadTask.taskIdentifier) }
        }
    }

    func urlSession(_ session: URLSession, downloadTask: URLSessionDownloadTask, didWriteData bytesWritten: Int64,
                    totalBytesWritten: Int64, totalBytesExpectedToWrite: Int64) {
        guard totalBytesExpectedToWrite > 0, let (token, index) = Self.key(downloadTask) else { return }
        let fraction = Double(totalBytesWritten) / Double(totalBytesExpectedToWrite)
        let report = lock.withLock { () -> Bool in
            let last = lastReported[downloadTask.taskIdentifier] ?? 0
            guard fraction - last >= 0.05 else { return false }
            lastReported[downloadTask.taskIdentifier] = fraction
            return true
        }
        if report { send(.progress(token: token, index: index, fraction: fraction)) }
    }

    func urlSession(_ session: URLSession, task: URLSessionTask, didCompleteWithError error: (any Error)?) {
        guard let (token, index) = Self.key(task) else { return }
        let wasSaved = lock.withLock { () -> Bool in
            lastReported[task.taskIdentifier] = nil
            return saved.remove(task.taskIdentifier) != nil
        }
        if let error = error as? URLError, error.code == .cancelled { return }
        let status = (task.response as? HTTPURLResponse)?.statusCode
        if let error {
            send(.finished(token: token, index: index, error: error.localizedDescription, status: status))
        } else if !wasSaved {
            send(.finished(token: token, index: index, error: "HTTP \(status ?? 0)", status: status))
        } else {
            send(.finished(token: token, index: index, error: nil, status: status))
        }
    }

    func urlSessionDidFinishEvents(forBackgroundURLSession session: URLSession) {
        send(.allDelivered)
    }
}

/// Hands iOS's "background downloads finished" wake-up to the download center.
final class SonglessAppDelegate: NSObject, UIApplicationDelegate {
    func application(_ application: UIApplication, handleEventsForBackgroundURLSession identifier: String,
                     completionHandler: @escaping () -> Void) {
        guard identifier == DownloadCenter.sessionIdentifier else { return completionHandler() }
        DownloadCenter.backgroundCompletion = completionHandler
    }

    /// The window's scene takes the actions on the app's icon (`QuickActions`); one chosen at a cold start comes along here.
    func application(_ application: UIApplication, configurationForConnecting connectingSceneSession: UISceneSession,
                     options: UIScene.ConnectionOptions) -> UISceneConfiguration {
        if let item = options.shortcutItem { _ = QuickActions.run(item) }
        let configuration = UISceneConfiguration(name: nil, sessionRole: connectingSceneSession.role)
        configuration.delegateClass = QuickActionScene.self
        return configuration
    }

    /// Portrait, except while Now Playing lets the phone turn (`PlayerOrientation`).
    func application(_ application: UIApplication, supportedInterfaceOrientationsFor window: UIWindow?) -> UIInterfaceOrientationMask {
        PlayerOrientation.allowed
    }
}

/// The `DownloadRests` of this iPhone, kept across launches: songs that can't be saved, and until when nothing here tries
/// them of its own accord.
struct SavedDownloadRests {
    private static let key = "downloads.rests"
    private var rests: DownloadRests

    init() {
        rests = UserDefaults.standard.data(forKey: Self.key).flatMap { try? JSONDecoder().decode(DownloadRests.self, from: $0) } ?? DownloadRests()
        // What was kept before.
        UserDefaults.standard.removeObject(forKey: "downloads.failures")
    }

    private static var now: Double { Date().timeIntervalSince1970 }

    /// The copy the listener chose for a song: another choice may work.
    static func version(of song: String) -> String? { StandInChoices.choice(for: song)?.id }

    /// The ids of all songs that rest now.
    var ids: Set<String> {
        guard !rests.songs.isEmpty else { return [] }
        let choices = StandInChoices.everyChoice
        return rests.restingIDs(version: { choices[$0]?.id }, now: Self.now)
    }

    func isResting(_ song: String, version: String) -> Bool { rests.resting(song, version: version, now: Self.now) != nil }

    mutating func failed(_ song: String, version: String?) {
        rests.failed(song, version: version, now: Self.now)
        save()
    }

    mutating func forget(_ song: String) {
        if rests.forget(song) { save() }
    }

    private func save() {
        if let data = try? JSONEncoder().encode(rests) { UserDefaults.standard.set(data, forKey: Self.key) }
    }
}

/// YouTube refused the song, and SoundCloud couldn't be asked for a copy: it is told as the refusal, but the song is tried
/// again as after a lost connection.
struct CopyNotAsked: Error { var refusal: any Error }

/// An album, playlist or Songless playlist kept on this iPhone: songs added to it later download too.
nonisolated struct KeptCollection: Codable, Hashable, Sendable {
    var item: MediaItem?
    var mix: UUID?

    var id: String { mix.map { "mix:\($0.uuidString)" } ?? item?.id ?? "" }

    static func item(_ item: MediaItem) -> KeptCollection { KeptCollection(item: item, mix: nil) }
    static func mix(_ id: UUID) -> KeptCollection { KeptCollection(item: nil, mix: id) }

    var isAlbum: Bool { if case .album? = item { true } else { false } }

    /// As a backup names it; `mixTitle` is a Songless playlist's title. Nil for what can't be kept.
    func reference(mixTitle: (UUID) -> String?) -> KeptReference? {
        if let mix { return KeptReference(kind: .mix, providerID: mix.uuidString, title: mixTitle(mix) ?? "") }
        switch item {
        case .album(let a)?: return KeptReference(kind: .album, provider: a.provider, providerID: a.providerID, title: a.title)
        case .playlist(let p)?: return KeptReference(kind: .playlist, provider: p.provider, providerID: p.providerID, title: p.title)
        default: return nil
        }
    }

    private static let key = "downloads.kept"

    static func load() -> [KeptCollection] {
        guard let data = UserDefaults.standard.data(forKey: key) else { return [] }
        return (try? JSONDecoder().decode([KeptCollection].self, from: data)) ?? []
    }

    static func save(_ kept: [KeptCollection]) {
        UserDefaults.standard.set(try? JSONEncoder().encode(kept), forKey: key)
    }
}

extension KeptCollection {
    /// From a backup; nil when it names nothing.
    nonisolated init?(_ kept: KeptReference) {
        guard kept.isValid else { return nil }
        switch kept.kind {
        case .mix: self = .mix(UUID(uuidString: kept.providerID)!)
        case .album: self = .item(.album(Album(providerID: kept.providerID, provider: kept.provider!, title: kept.title)))
        case .playlist: self = .item(.playlist(Playlist(providerID: kept.providerID, provider: kept.provider!, title: kept.title)))
        }
    }
}

extension DownloadCenter.Job {
    /// `saved` on its own: a record that can't be read costs the file, not the song. It is downloaded again.
    nonisolated init(from decoder: any Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        self.init(track: try c.decode(Track.self, forKey: .track), source: try c.decodeIfPresent(Track.self, forKey: .source),
                  liked: try c.decode(Bool.self, forKey: .liked), plan: try c.decodeIfPresent(DownloadPlan.self, forKey: .plan),
                  planned: try c.decodeIfPresent(Date.self, forKey: .planned), token: try c.decode(String.self, forKey: .token),
                  done: try c.decode(Set<Int>.self, forKey: .done), attempts: try c.decode(Int.self, forKey: .attempts),
                  single: try c.decodeIfPresent(Bool.self, forKey: .single), kept: try c.decodeIfPresent(String.self, forKey: .kept),
                  smart: try c.decodeIfPresent(Bool.self, forKey: .smart), fromDevice: try c.decodeIfPresent(String.self, forKey: .fromDevice),
                  askedDevices: try c.decodeIfPresent(Bool.self, forKey: .askedDevices),
                  saved: try? c.decodeIfPresent(DownloadedSong.self, forKey: .saved))
    }
}
