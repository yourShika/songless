import OpenMusicCore
import Observation
import SonglessHubKit
import SoundCloudKit
import SpotifyKit
import SwiftUI
import UIKit
import YouTubeMusicKit

enum AppTab: String, Hashable, CaseIterable {
    case home, library, history, search
}

/// A page pushed on a tab's navigation stack.
enum Route: Hashable {
    case album(Album)
    case artist(Artist)
    case playlist(Playlist)
    /// "See All" for a shelf, or a mood/genre category (an empty shelf with a `moreToken`).
    case shelf(Shelf, ProviderID)
    case library(LibraryKind)
    /// One of the listener's own playlists (`MixStore`), which can mix YouTube Music and Spotify songs.
    case mix(UUID)
    /// Library › Recently Deleted: those playlists for 30 days after they were deleted.
    case deletedMixes
    /// Library › Downloads.
    case downloads
    /// Library › Stats & Recap (also from History).
    case stats
    /// Your Mix, Finds and Release Radar (Home).
    case yourMix, finds, releaseRadar
    /// The mix of the year (Home › For You, in December).
    case yearMix
    /// A Year Ago Today (Home › For You).
    case yearAgo
    /// A song's other versions, opened from a Songless playlist or not.
    case versions(Track, mix: UUID?)
    /// Library › Your Files, all of it or one part.
    case own(OwnList)
}

enum NowPlayingMode: Hashable {
    case artwork, lyrics, queue
}

/// The iPhone app's single source of truth: providers, the one `PlayerController`, navigation, library state.
///
/// The Songless Hub and other features built outside the core screens attach through `player` (`HubSession` drives it
/// like any other caller) and through `extensions` (views shown above the mini player, URL handlers). See
/// `iOS/README.md`.
@MainActor
@Observable
final class AppModel {
    // MARK: Services

    let providers: [any MusicProvider]
    /// The one player. Everything that plays, pauses or queues goes through it.
    let player = PlayerController()
    /// Now Playing and lock screen controls, the audio session, queue persistence and playback settings.
    let playback: PlaybackSystem
    let options: LaunchOptions
    let extensions = AppExtensions()
    /// The listener's own playlists, across services.
    let mixes: MixStore
    /// Songs saved for offline listening.
    let downloads = DownloadCenter()
    /// The listener's own music files (docs/own-files.md).
    let own: OwnCenter
    /// Every play, for Stats and the yearly Recap (sample-data runs keep none).
    let playLog: PlayLog
    /// Listening histories from other services, counted in Stats and Recap.
    let playImports: PlayImports
    /// Private Session: no History, Stats or Discord status for a while.
    let privateSession = PrivateSession()
    /// What the listener's devices give each other, and the pages kept on disk (AppModel+Packs.swift).
    @ObservationIgnored var packs: PackExchange?
    @ObservationIgnored var keptPages: KeptPages?
    @ObservationIgnored var playedElsewhere: PlayedElsewhere?
    /// How often a widget button wrote the widget's shelf itself (`showOnWidgetNow`), for `followWidget` to read it again.
    @ObservationIgnored var widgetWrites = 0
    /// Low Power Mode is on.
    var savesPower = ProcessInfo.processInfo.isLowPowerModeEnabled
    /// Everything small that is the same on every device (`AppModel+SharedRecords.swift`).
    let sharedRecords: SharedRecordStore
    /// Folders in Library and pinned service playlists.
    let folders: PlaylistFolders
    /// Continue Listening, Your Mix, Finds, Release Radar, and what isn't to be suggested.
    let suggestions: SuggestionCenter

    /// Smart and linked playlists, and Library's sheets for them (Lists/PlaylistLists.swift).
    @ObservationIgnored private(set) lazy var lists = PlaylistLists(model: self)

    /// Tempo, start and end, Canvas and equalizer on every device (`AppModel+Sharing.swift`).
    @ObservationIgnored let sharing = SettingSharing()
    /// The weekly backup into a folder (Settings › Backup).
    let autoBackup = AutoBackup()
    let autoMode = AutoMode()
    let systemSearch = SystemSearch()
    /// Saved files that couldn't be read at launch (the playlists, the play log, the queue and History, the downloads
    /// index): each was set aside and its last good version used (`SafeJSONFile`). RootView's alert says so once.
    /// Windows: ShellPage.Files.cs.
    var fileProblems: [FileProblem] = []
    /// mixes.json or play-log.json was damaged: the hub library fetches everything again, once (`HubLibrarySync`), so
    /// the hub fills in what this iPhone lost.
    @ObservationIgnored var libraryStartOver = false
    /// The last activity offered to Siri Suggestions (kept so it stays current).
    @ObservationIgnored var donatedActivity: NSUserActivity?
    /// The listener's own Songless Hub (Settings › Devices & Hub): other devices, remote control, transfer. Nil in
    /// sample-data runs.
    private(set) var hub: HubSession?
    /// Settings › Discord: the song on the listener's Discord profile. Only in builds with Discord's SDK.
    private(set) var discord: DiscordPresence?
    /// The first-run flow (`FirstRunView`, full screen): Welcome, Your Music, Your other devices. Set at the first
    /// launch (`FirstRun.shouldShow`); nil once finished or skipped.
    var firstRun: FirstRunFlow?
    @ObservationIgnored let cache = PageCache()
    /// Page cache keys whose last load wasn't whole (`cached` doesn't keep them).
    @ObservationIgnored private var incompleteLoads: Set<String> = []
    /// The services that didn't answer a search, by `searchKey`, for the note under its results.
    var searchMissing: [String: [ProviderID]] = [:]
    /// Bumped by Try Again under such a search (part of `searchKey`).
    var searchAttempt = 0
    /// Canvas loops by track (nil: the song has no video), for this run.
    @ObservationIgnored var spotifyWaker: SpotifyWaker?
    @ObservationIgnored var canvasMisses: [String: Date] = [:]
    @ObservationIgnored var canvasCache: [String: CanvasClip?] = [:]
    /// Bumped when the listener chooses a song's Canvas (or turns it off, or back to automatic), or a Private Session begins
    /// or ends: Now Playing loads it again.
    var canvasRevision = 0
    /// A newer Songless in the SideStore source (`UpdateCheck`).
    var availableUpdate: AvailableUpdate?
    /// When the source was last asked.
    var updateCheckedAt = UpdateCheck.lastCheck
    /// The notes of the version running since an update: shown once.
    var whatsNew: ReleaseNotes?
    #if DEBUG
    /// Snapshot runs: a real YouTube Music provider for the Canvas check, beside the sample-data ones.
    @ObservationIgnored var debugYouTube: YouTubeMusicProvider?
    #endif

    // MARK: Navigation

    var tab: AppTab = .home
    /// Counts taps on Search in the tab bar while Search is open: each goes a step back towards its start.
    var searchTabTapped = 0
    var paths: [AppTab: [Route]] = [:]
    var isNowPlayingPresented = false
    var nowPlayingMode: NowPlayingMode = .artwork
    var isSettingsPresented = false
    /// Stream Info (the playing song's menu): on Now Playing while that is open, else on the root.
    var isStreamInfoPresented = false
    var settingsPath: [SettingsRoute] = []
    /// Settings was asked for under a full-screen cover or What's New (`openSettings`).
    @ObservationIgnored private var settingsAfterCover = false
    /// The provider whose sign-in sheet is up.
    var signInProvider: ProviderID?
    var toast: Toast?
    /// The song whose version is to be chosen (`chooseVersion`): the view in front takes it and shows the sheet (`ToastView`).
    var versionRequest: Track?
    /// Settings › Playback › When a Song Can't Play: whether another service plays a service's songs, only when it can't or
    /// always (then at once and without a note; its playlists, albums and search stay). See CrossService.swift.
    var songSources = SongSources(saved: .standard) {
        didSet {
            guard songSources != oldValue else { return }
            songSources.save(to: .standard)
            YouTubeBotCheck.standInsPlay = songSources.hasFallback(.youtubeMusic)
            // What waits in the queue is looked for again at once, also a song that was going to be skipped.
            player.sourcesChanged()
        }
    }
    /// The Main Service (`MainService`) as it is saved: a service, or "" for All Services.
    var mainServiceSaved = MainService.valid(UserDefaults.standard.string(forKey: MainService.mainKey)) {
        didSet {
            UserDefaults.standard.set(mainServiceSaved, forKey: MainService.mainKey)
            if mainServiceSaved != oldValue { mainServiceChanged() }
        }
    }
    /// Only This Service: the pages that suggest music show nothing else.
    var onlyMainService = UserDefaults.standard.bool(forKey: MainService.onlyKey) {
        didSet {
            UserDefaults.standard.set(onlyMainService, forKey: MainService.onlyKey)
            if onlyMainService != oldValue { mainServiceChanged() }
        }
    }
    /// The choice in effect.
    var mainService: MainService {
        .of(mainServiceSaved, only: onlyMainService) { id in provider(id).map { $0.isSignedIn || Self.worksSignedOut(id) } ?? false }
    }
    /// A short muted loop of the song's music video behind Now Playing, like Spotify's Canvas.
    /// Minutes the screen stays on while playing (then dims, then Auto-Lock); 0 is off. See `ScreenKeeper`.
    var keepScreenOnMinutes = UserDefaults.standard.integer(forKey: "playback.keepScreenOn") {
        didSet { UserDefaults.standard.set(keepScreenOnMinutes, forKey: "playback.keepScreenOn") }
    }
    /// The screen stays on while the lyrics are shown in Now Playing, playing or not (Android's switch of the same name).
    var keepScreenOnWithLyrics = UserDefaults.standard.object(forKey: "playback.keepScreenOnWithLyrics") as? Bool ?? true {
        didSet { UserDefaults.standard.set(keepScreenOnWithLyrics, forKey: "playback.keepScreenOnWithLyrics") }
    }
    /// "system", "light" or "dark": the app's own, whatever the iPhone is set to (`AppAppearance`).
    var appearance = UserDefaults.standard.string(forKey: "appearance.theme") ?? "system" {
        didSet {
            UserDefaults.standard.set(appearance, forKey: "appearance.theme")
            AppAppearance.apply(appearance)
        }
    }
    var canvasEnabled = UserDefaults.standard.object(forKey: "playback.canvas") as? Bool ?? true {
        didSet { UserDefaults.standard.set(canvasEnabled, forKey: "playback.canvas") }
    }
    /// Now Playing's progress bar takes the song's color (`ArtworkPalette.accent`) instead of white.
    var songColoredProgress = UserDefaults.standard.object(forKey: "nowPlaying.songColoredProgress") as? Bool ?? true {
        didSet { UserDefaults.standard.set(songColoredProgress, forKey: "nowPlaying.songColoredProgress") }
    }
    /// Settings › Now Playing › Clean Up Song Titles: shown titles drop upload noise such as "(Official Video)"
    /// (`Track.displayTitle`, `TitleNoise`). `TitleNoise.isEnabled` is observable itself, so views showing
    /// `displayTitle` redraw when this changes.
    var cleanTitles = TitleNoise.isEnabled {
        didSet {
            UserDefaults.standard.set(cleanTitles, forKey: TitleNoise.defaultsKey)
            TitleNoise.isEnabled = cleanTitles
            playback.nowPlaying.republish()
        }
    }
    /// Settings › Now Playing › Lyrics on the Lock Screen: the sung line stands where the artist does, on the lock screen,
    /// in the Dynamic Island and on a car's display (`LiveLyrics`).
    var lockScreenLyrics = UserDefaults.standard.bool(forKey: "nowPlaying.lockScreenLyrics") {
        didSet {
            UserDefaults.standard.set(lockScreenLyrics, forKey: "nowPlaying.lockScreenLyrics")
            playback.nowPlaying.republish()
        }
    }
    /// Settings › Now Playing › Lyrics Style.
    var lyricsStyle = LyricsStyle(rawValue: UserDefaults.standard.string(forKey: "nowPlaying.lyricsStyle") ?? "") ?? .classic {
        didSet { UserDefaults.standard.set(lyricsStyle.rawValue, forKey: "nowPlaying.lyricsStyle") }
    }
    /// The full lyrics show karaoke. Not kept across launches; turning it off turns Reduce Vocals off.
    var karaoke = false {
        didSet { if !karaoke, VocalReduction.shared.amount != 0 { VocalReduction.shared.amount = 0 } }
    }
    /// Settings › Language: "" follows the iPhone, else "en", "de" or "pl" (`AppLanguage`).
    var language = AppLanguage.choice {
        didSet {
            AppLanguage.set(language)
            ProviderID.nameOwnFiles(String(localized: "Your Files", bundle: .app))
        }
    }
    /// The locale the views get, for the language in use (`RootView` and the sheets it presents).
    var locale: Locale {
        _ = language
        return AppLanguage.locale
    }
    /// Home has shown its shelves once: the launch curtain may lift.
    var homeShown = false
    /// The Recap opened from Home (`HomeStats`): it stays when Home's shelves arrive meanwhile.
    var homeRecap: RecapSpan?
    /// The "New Playlist" sheet, with the songs to put in it.
    var mixPrompt: MixPrompt?
    /// A sheet on Now Playing asks for the name itself (`asksForPlaylistName`): nothing else can show over it.
    var sheetAsksForName = false
    /// The "Rename Playlist" sheet's playlist.
    /// The Songless playlist whose Edit Details sheet is up.
    var mixEdit: UUID?
    /// The Songless playlist the "Add Songs" sheet fills.
    var addSongsTo: UUID?
    /// The "Select Songs" sheet's list.
    var songSelection: SongSelection?
    /// The "Convert Playlist" sheet's source.
    var convertRequest: ConvertRequest?
    /// Playlists in and out as files, text and screenshots.
    let transfer = PlaylistTransfer()
    /// The song for Share as Picture.
    var cardTrack: Track?
    /// The song, album or playlist whose links for all services show (`ShareLinksHost`).
    var linksItem: MediaItem?
    /// What Search looked for when See All opened Your Files.
    @ObservationIgnored var ownSearch: String?
    /// The own song whose match is being chosen (`OwnSheets`).
    var ownMatching: Track?
    /// Own songs whose copies are deleted once the listener said so.
    var ownRemoval: OwnRemoval?
    /// The album (or song) the listener was last told plays from its match.
    @ObservationIgnored var toldNotHere: String?
    /// Own songs of the queue that will be skipped, by entry (AppModel+Own.swift).
    @ObservationIgnored var ownSkips: [UUID: OwnState] = [:]
    /// Bumped when sign-in state changes, so library pages reload.
    var refreshTick = 0

    // MARK: Library

    /// Every liked song of the signed-in services, kept on this iPhone (the hearts, Search › Your Music).
    let likedSongs = LikedSongsIndex()
    /// Hearts known better than from `likedSongs`: songs asked about one by one, and the listener's own taps.
    private var likeAnswers: [String: (liked: Bool, date: Date)] = [:]
    /// See `hasNoLyrics`.
    private(set) var tracksWithoutLyrics: Set<String> = []
    /// Bumped when the lyrics of one of the listener's files were forgotten, or asked for again after a Private Session: what
    /// shows them loads again (`lyricsLoadID`).
    private(set) var lyricsRevision = 0
    /// The listener's own timing and version of lyrics, what is kept of them, and their translation.
    let lyricsTools: LyricsTools
    /// Like state the provider answered for this session, so Now Playing asks once per track.
    @ObservationIgnored private var likeChecked: Set<String> = []
    /// Lyrics by track id (nil: the song has none), most recent 60.
    @ObservationIgnored private var lyricsCache = LRUCache<String, Lyrics?>(limit: 60)
    /// Those of `lyricsCache` shown because the service couldn't be reached: they are asked for again.
    @ObservationIgnored private var lyricsStandIns: Set<String> = []
    @ObservationIgnored private var lyricsInflight: [String: LyricsRequest] = [:]
    @ObservationIgnored private var memoryWarning: NSObjectProtocol?

    // MARK: Search

    var searchText = ""
    var searchScope: SearchScope = .all
    /// Search › Your Music: the query in the listener's own music instead of the services' catalogs.
    var searchMine = false
    /// The query whose results are showing; set on submit, not on every keystroke.
    var submittedQuery = ""
    private(set) var recentSearches: [String]

    /// A file that couldn't be read at launch, and what it holds.
    struct FileProblem: Identifiable {
        enum Kind { case playlists, stats, history, downloads, shared, earlierQueues, tempos, trims, imports, own }
        let id = UUID()
        let kind: Kind
        let problem: SafeJSONFile.Problem

        /// One paragraph: what the file holds, what happened, and the name the damaged file was kept under.
        var text: String {
            let label = switch kind {
            case .playlists: String(localized: "Playlists", bundle: .app)
            case .stats: String(localized: "Stats", bundle: .app)
            case .history: String(localized: "History", bundle: .app)
            case .downloads: String(localized: "Downloads", bundle: .app)
            case .shared: String(localized: "Library", bundle: .app)
            case .earlierQueues: String(localized: "Earlier Queues", bundle: .app)
            case .tempos: String(localized: "Tempo & Pitch", bundle: .app)
            case .trims: String(localized: "Start and End", bundle: .app)
            case .imports: String(localized: "Imported Listening History", bundle: .app)
            case .own: String(localized: "Your Files", bundle: .app)
            }
            if problem.wasMissing {
                return String(localized: "\(label): the file was missing. Songless went back to the last good copy.", bundle: .app)
            }
            guard let copy = problem.brokenCopy else {
                return String(localized: "\(label): the file couldn't be read. Songless leaves it as it is and won't save changes to it until the next start.", bundle: .app)
            }
            if problem.partlyRead {
                return String(localized: "\(label): some entries couldn't be read and were left out. The full file was kept as \(copy).", bundle: .app)
            }
            if problem.fromBackup {
                return String(localized: "\(label): the file was damaged. Songless kept it as \(copy) and went back to the last good copy.", bundle: .app)
            }
            return String(localized: "\(label): the file was damaged. Songless kept it as \(copy) and started over.", bundle: .app)
        }
    }

    struct Toast: Identifiable, Equatable {
        let id = UUID()
        var text: String
        var symbol: String = "checkmark.circle.fill"
        /// Undo beside the text: puts back what the action changed, then the toast goes.
        var undo: (@MainActor () -> Void)? = nil
        /// The button's title when it does something other than undo.
        var action: String? = nil

        static func == (a: Toast, b: Toast) -> Bool { a.id == b.id && a.text == b.text && a.symbol == b.symbol }
    }

    // MARK: Init

    init(options: LaunchOptions = .current) {
        self.options = options
        if options.demo {
            // Real chart albums and covers, both services signed in as a made-up listener (Debug builds only).
            MockArtwork.demoDirectory = options.demoArt
            providers = [MockProvider(id: .youtubeMusic, signedIn: !options.signedOut, dataset: .demo), MockProvider(id: .spotify, dataset: .demo)]
        } else if options.mock {
            providers = [MockProvider(id: .youtubeMusic, signedIn: !options.signedOut), MockProvider(id: .spotify, signedIn: false)]
        } else {
            let caches = FileManager.default.urls(for: .cachesDirectory, in: .userDomainMask)[0]
            providers = [YouTubeMusicProvider(memoryFile: caches.appendingPathComponent("youtube.json")), SpotifyProvider(), SoundCloudProvider()]
        }
        for provider in providers { player.register(provider) }
        playLog = PlayLog(file: options.mock || options.demo ? nil : PlayLog.defaultURL)
        playImports = PlayImports(file: options.mock || options.demo ? nil : PlayImports.defaultURL)
        // Sample-data runs keep their queue and settings apart, so a real launch never restores a mock song.
        let store = options.mock
            ? QueueStore(url: FileManager.default.temporaryDirectory.appendingPathComponent("openmusic-mock-queue.json"))
            : QueueStore(url: QueueStore.defaultURL)
        let settings = options.mock ? PlaybackSettings(defaults: UserDefaults(suiteName: "medley.mock") ?? .standard) : PlaybackSettings()
        playback = PlaybackSystem(player: player, settings: settings, store: store)
        mixes = MixStore(url: options.mock ? nil : MixStore.defaultURL)
        sharedRecords = SharedRecordStore(directory: options.mock ? nil : SharedRecordStore.defaultDirectory, files: SafeRecordFiles())
        folders = PlaylistFolders(sharedRecords)
        suggestions = SuggestionCenter(sharedRecords)
        own = OwnCenter(isKept: !options.mock && !options.demo)
        lyricsTools = LyricsTools(directory: options.mock || options.demo ? nil : LyricsTools.defaultDirectory)
        recentSearches = options.demo ? ["Olivia Rodrigo", "Tate McRae", "the cure"] : options.mock
            ? ["Mara Vale", "Glass Harbor", "Night drive"]
            : UserDefaults.standard.stringArray(forKey: Keys.recentSearches) ?? []
        libraryStartOver = mixes.loadProblem != nil || mixes.ownProblem != nil || playLog.loadProblem != nil
        memoryWarning = NotificationCenter.default.addObserver(forName: UIApplication.didReceiveMemoryWarningNotification, object: nil, queue: .main) { [weak self] _ in
            MainActor.assumeIsolated { self?.dropCaches() }
        }
        installStandIns()
        installDownloads()
        // The widget's and the Control Center buttons (ControlCenterIntent): their songless:// command, in the background.
        ControlCenterCommands.run = { [weak self] command in
            guard let self, let link = URL(string: "songless://\(command)"), let parsed = SonglessCommand.parse(link) else { return }
            await runFromButton(parsed)
        }
        installSharedRecords()
        installOwnLoads()
        installOwn()
        suggestions.attach(to: self)
        lists.install()
        // Read when Stats asks for them, not at launch.
        playImports.onProblem = { [weak self] in self?.report([FileProblem(kind: .imports, problem: $0)]) }
    }

    /// The stores' launch problems, logged and kept for RootView's alert (not in screenshot runs).
    private func collectFileProblems(_ playerExtras: [FileProblem]) async {
        var problems: [FileProblem] = []
        if let problem = mixes.loadProblem { problems.append(FileProblem(kind: .playlists, problem: problem)) }
        if let problem = mixes.ownProblem { problems.append(FileProblem(kind: .playlists, problem: problem)) }
        if let problem = own.loadProblem { problems.append(FileProblem(kind: .own, problem: problem)) }
        if let problem = playLog.loadProblem { problems.append(FileProblem(kind: .stats, problem: problem)) }
        if let problem = await playback.persistence.store.loadProblem { problems.append(FileProblem(kind: .history, problem: problem)) }
        if let problem = DownloadStore.shared.loadProblem { problems.append(FileProblem(kind: .downloads, problem: problem)) }
        problems += sharedRecords.fileProblems.map { FileProblem(kind: .shared, problem: $0) }
        problems += playerExtras
        report(problems)
    }

    private func report(_ problems: [FileProblem]) {
        for item in problems {
            let problem = item.problem
            diag("files", "\(problem.file) couldn't be read in full (\(problem.error)); set aside: \(problem.brokenCopy ?? (problem.wasMissing ? "nothing, it was missing" : "nothing, left as it is")); from the .bak: \(problem.fromBackup)")
        }
        if !options.isSnapshot { fileProblems += problems }
    }

    /// Low memory: pages and lyrics reload on demand.
    func dropCaches() {
        cache.removeAll()
        lyricsCache.removeAll()
        lyricsStandIns = []
        lyricsTools.forgetIndex()
    }

    private enum Keys {
        static let recentSearches = "recentSearches"
        static let lastPlaylist = "playlists.lastUsed"
    }

    /// Restores the saved queue and starts Now Playing, the audio session and persistence, then restores the sessions.
    /// What is on this iPhone comes first: the sign-in checks need the network and can take long, and the app can be used
    /// meanwhile.
    func launch() async {
        CrashReports.shared.start()
        YouTubePageCheck.onChange = { [weak self] in
            Task { @MainActor in
                self?.show(Toast(text: String(localized: "YouTube changed something. Songless needs an update.", bundle: .app),
                                 symbol: "exclamationmark.triangle.fill"), seconds: 5)
            }
        }
        // iOS volume is the system volume (buttons, Control Center); the player stays at full.
        playback.settings.volume = 1
        if options.mock { await playback.persistence.store.clear() }
        // Before anything can play: what starts in a Private Session is private from its first song on.
        player.isPrivate = privateSession.isOn
        TracklistStore.shared.isPrivate = { [weak self] in self?.player.isPrivate == true }
        LoopedUploads.shared.onFound = { [weak self] id, seconds in self?.player.learnLength(seconds, for: id) }
        // Saved lists and the queue may still have the length of the whole file.
        for (id, seconds) in LoopedUploads.shared.all { player.learnLength(seconds, for: id) }
        privateSession.onChange = { [weak self] in
            guard let self else { return }
            self.player.isPrivate = self.privateSession.isOn
            self.hub?.sync.privacyChanged()
            self.discord?.privacyChanged()
            self.ownPrivacyChanged()
            if self.privateSession.isOn { self.hideFromSearch() } else {
                self.lyricsTools.dropUnsaved()
                if !self.player.isPrivate { TracklistStore.shared.dropPrivate() }
            }
        }
        let extraProblems = await startPlayerExtras()
        // The queue may hold own songs.
        await own.load()
        await playback.start()
        await collectFileProblems(extraProblems)
        // The lock screen and Control Center heart follow every track change, not only Now Playing.
        _ = player.addChangeHandler { [weak self] change in
            guard change == .track, let self else { return }
            currentTrackChanged()
            if let track = player.current { own.played(track) }
        }
        // Stats count every play from now on, starting with what History already holds.
        let log = playLog
        // Flow keeps two voices apart, when a song's lyrics are here already.
        AVPlaybackEngine.sung = { [weak self] track in SungLine.of(self?.cachedLyrics(track) ?? nil) }
        // The lock screen's cover from the app's own store first: a downloaded song has it offline (audit 2026-12-20, BUG-33).
        playback.nowPlaying.artworkLoader = { track in
            await Self.coverOnPhoneOrLoaded(track, pixels: 600, patience: .tries).map { NowPlayingArtworkImage($0.cgImage) }
        }
        playback.nowPlaying.lyricLine = { [weak self] track, time in
            guard let self, self.lockScreenLyrics, let lyrics = self.cachedLyrics(track) ?? nil else { return nil }
            return lyrics.liveLine(at: time)
        }
        Task { [weak self] in await self?.followLiveLyrics() }
        Task { [weak self] in await self?.followWidget() }
        player.onTrackPlayed = { [weak self] played in
            log.record(played)
            self?.shareMeasurements(of: played.track)
        }
        player.onListened = { [weak self] track in self?.keepPlayed(track) }
        log.merge(player.recentlyPlayed)
        await resumeSessions()
        playerIsReady()
        // Before the sign-in checks: they ask the services, and one that doesn't answer kept the other devices away.
        startHub()
        QuickActions.offer()
        // All at once: one slow service doesn't hold up the others.
        let checks = providers.map { provider in Task { await provider.restoreSession() } }
        for check in checks { await check.value }
        // Whether the song is liked can only be asked now.
        currentTrackChanged()
        let usedBefore = FirstRun.wasAnswered()
        // The first-run flow, decided from what is on this iPhone before any network: a fresh install shows it, one
        // that answered it (or the welcome before it) or restored a service sign-in doesn't. Snapshot runs choose
        // their own screen.
        if !options.isSnapshot, options.selfTest == nil, FirstRun.showAtLaunch(anyServiceSignedIn: providers.contains(where: \.isSignedIn)) {
            firstRun = FirstRunFlow(model: self)
        }
        startDiscord()
        // URL handlers are in place now: take the links that arrived while sessions were restoring.
        isLaunched = true
        let queued = pendingURLs
        pendingURLs = []
        for url in queued { handle(url: url) }
        autoBackup.runIfDue(self)
        await refreshLibraryState(atLaunch: true)
        backfillSpotifyHistory()
        startDownloads()
        own.checkIfDue()
        own.resumeFetching()
        lists.start()
        replaceLyricCanvases()
        restoreFoundUpdate()
        suggestions.startDay()
        // Siri can start Songless without a window: what is said once waits until somebody can see it.
        launchNotes = { [weak self] in
            guard let self else { return }
            showWhatsNew(usedBefore: usedBefore)
            Task { await self.checkForUpdate() }
            noteSignInCheck()
        }
        if UIApplication.shared.applicationState == .active { tellLaunchNotes() }
    }

    /// What `launch()` has to say to the listener, until it was said.
    @ObservationIgnored private var launchNotes: (() -> Void)?

    /// Songless is in front (the end of the launch, or `RootView` when it comes later).
    func tellLaunchNotes() {
        let notes = launchNotes
        launchNotes = nil
        notes?()
    }

    /// Once per run: YouTube didn't confirm the saved sign-in at launch. It stays; its page in Settings has Check Again.
    private func noteSignInCheck() {
        guard firstRun == nil, let youtube = provider(.youtubeMusic) as? YouTubeMusicProvider, youtube.signInNeedsCheck else { return }
        guard !youtube.signInCheckUnreadable else { return YouTubePageCheck.tell() }
        show(Toast(text: String(localized: "Check your YouTube Music sign-in", bundle: .app), symbol: "person.crop.circle.badge.exclamationmark"), seconds: 5)
    }

    @ObservationIgnored private var resuming: Task<Void, Never>?

    /// Takes the saved sign-ins as they are (no network), once: the pages that load at launch wait for it, so Home loads
    /// for the right accounts the first time. `launch()` checks the sign-ins afterwards.
    func resumeSessions() async {
        if resuming == nil {
            resuming = Task { [weak self] in
                guard let self else { return }
                for provider in self.providers { await provider.resumeSavedSession() }
                self.pagesSignIn = self.signedInAccounts
                self.likedSongs.use(self.signedInAccounts)
            }
            if !options.mock {
                let likedSongs = likedSongs
                Task { await likedSongs.restore(from: LikedSongsIndex.defaultURL) }
            }
        }
        await resuming?.value
    }

    private func startDiscord() {
        guard !options.mock, !options.isSnapshot, DiscordPresence.isAvailable, discord == nil else { return }
        let presence = DiscordPresence(model: self)
        discord = presence
        presence.start()
        // Discord's SDK takes its sign-in link itself; this only keeps it from reaching the other handlers.
        extensions.urlHandlers.insert({ url in
            guard url.scheme?.hasPrefix("discord-") == true else { return false }
            diag("discord", "sign-in link reached the app")
            return true
        }, at: 0)
    }

    /// Songless Hub: connects only once this iPhone is paired with one.
    private func startHub() {
        guard !options.mock, hub == nil else { return }
        startPacks()
        let session = HubSession(model: self)
        hub = session
        session.start()
    }

    /// The first-run flow finished or was skipped: Home, and the flow never comes back by itself.
    func finishFirstRun() {
        FirstRun.markFinished()
        hub?.pendingLink = nil
        firstRun = nil
        tab = .home
    }

    /// Opens Settings at `path`. What is in front (Now Playing, Auto Mode, What's New) closes first, and Settings comes
    /// once it, or what the listener is in the middle of, has really gone: a sheet asked for under another never shows.
    func openSettings(_ path: [SettingsRoute]) {
        settingsPath = path
        // Already open (with a sheet of its own, perhaps): only the page changes.
        guard !isSettingsPresented, isCovered || isCoverInUse else {
            isSettingsPresented = true
            return
        }
        settingsAfterCover = true
        // A full-screen cover says when it has gone (`coverDismissed`), the two seconds are only in case; a sheet doesn't.
        let pause: Duration = isNowPlayingPresented || autoMode.isPresented || firstRun != nil ? .seconds(2) : .milliseconds(700)
        closeCovers()
        Task {
            repeat { try? await Task.sleep(for: pause) } while settingsAfterCover && (isCovered || isCoverInUse)
            coverDismissed()
        }
    }

    /// A full-screen cover or What's New has gone (`RootView`).
    func coverDismissed() {
        guard settingsAfterCover else { return }
        settingsAfterCover = false
        isSettingsPresented = true
    }

    // MARK: Providers

    func provider(_ id: ProviderID) -> (any MusicProvider)? { providers.first { $0.id == id } }

    func can(_ capability: ProviderCapabilities, _ id: ProviderID) -> Bool {
        provider(id)?.capabilities.contains(capability) ?? false
    }

    /// Services that can fill Home, New or Search now. YouTube Music and SoundCloud work signed out; Spotify needs an
    /// account.
    func browseProviders(_ capability: ProviderCapabilities) -> [any MusicProvider] {
        providers.filter { $0.capabilities.contains(capability) && ($0.isSignedIn || Self.worksSignedOut($0.id)) }
    }

    /// Those of them whose music the listener wants suggested, the Main Service first.
    func suggestingProviders(_ capability: ProviderCapabilities) -> [any MusicProvider] {
        mainService.shown(browseProviders(capability)) { $0.id }
    }

    /// Home, New and search load again from the services they show now, and the next song from where it plays.
    private func mainServiceChanged() {
        for page in ["home", "new", "search"] { cache.invalidate(prefix: page) }
        // What was asked for before isn't kept any more.
        cacheGeneration += 1
        homeBefore = []
        refreshTick += 1
        player.sourcesChanged()
        suggestions.mainServiceChanged()
    }

    static func worksSignedOut(_ id: ProviderID) -> Bool { id == .youtubeMusic || id == .soundcloud }

    var libraryProviders: [any MusicProvider] {
        providers.filter { $0.isSignedIn && $0.capabilities.contains(.library) }
    }

    // MARK: Navigation

    func path(_ tab: AppTab) -> Binding<[Route]> {
        Binding(get: { self.paths[tab] ?? [] }, set: { self.paths[tab] = $0 })
    }

    /// Pushes a page on the current tab. From Now Playing or Settings, closes them first.
    func open(_ route: Route) {
        if isNowPlayingPresented { isNowPlayingPresented = false }
        if isSettingsPresented { isSettingsPresented = false }
        leaveAutoMode()
        // They would come up again over the page.
        if isStreamInfoPresented { isStreamInfoPresented = false }
        if cardTrack != nil { cardTrack = nil }
        if linksItem != nil { linksItem = nil }
        if ownMatching != nil { ownMatching = nil }
        paths[tab, default: []].append(route)
    }

    func open(item: MediaItem) {
        switch item {
        case .album(let a): open(.album(a))
        case .artist(let a): open(.artist(a))
        case .playlist(let p): open(.playlist(p))
        case .track(let t): play([t], from: nil)
        }
    }

    /// A shared Spotify, YouTube or SoundCloud link (pasted in Search, or songless://open?url=…): a song plays, an
    /// album, playlist or artist opens.
    func open(link: ServiceLink) {
        // A link that plays a song counts as the tap it is: not if something else was chosen while it loaded.
        let ticket: PlayTickets.Ticket? = switch link {
        case .track, .soundcloud, .short: takePlayTicket()
        default: nil
        }
        Task {
            var link = link
            if case .short(let url) = link {
                // Follow the short link to the page it stands for.
                var request = URLRequest(url: url, timeoutInterval: 15)
                request.httpMethod = "HEAD"
                let answer = await withLoadingHint(ticket) { try? await URLSession.shared.data(for: request).1.url }
                guard let final = answer, let parsed = ServiceLink.parse(final), parsed != link else {
                    // Something else was chosen meanwhile: the failed link isn't worth a word.
                    guard isCurrent(ticket) else { return }
                    return show(Toast(text: String(localized: "This link doesn't lead to music Songless can open.", bundle: .app), symbol: "link"))
                }
                link = parsed
            }
            guard let provider = provider(link.provider) else {
                return show(Toast(text: String(localized: "\(link.provider.displayName) isn't set up.", bundle: .app), symbol: "link"))
            }
            do {
                switch link {
                case .track(_, let id):
                    let track = try await withLoadingHint(ticket) { try await provider.track(id: id) }
                    guard isCurrent(ticket) else { return }
                    playLinked(track)
                case .album(let service, let id):
                    open(.album(Album(providerID: id, provider: service, title: "")))
                case .playlist(let service, let id):
                    open(.playlist(Playlist(providerID: id, provider: service, title: "")))
                case .artist(let service, let id):
                    open(.artist(Artist(providerID: id, provider: service, name: "")))
                case .soundcloud(let url):
                    guard let soundcloud = provider as? SoundCloudProvider else { return }
                    let item = try await withLoadingHint(ticket) { try await soundcloud.resolve(link: url) }
                    if case .track(let track) = item {
                        guard isCurrent(ticket) else { return }
                        playLinked(track)
                    } else {
                        open(item: item)
                    }
                case .short:
                    break
                }
            } catch {
                if isCurrent(ticket) { report(error) }
            }
        }
    }

    /// Plays a link's song and says so, unless that replaced a queue that can be taken back.
    private func playLinked(_ track: Track) {
        let before = toast?.id
        play([track], from: nil)
        say(CommandAnswer(text: String(localized: "Playing \(track.displayTitle)", bundle: .app), symbol: "play.fill"), since: before)
    }

    /// "Go to Album" / "Go to Artist" for a track, filling in links the list left out.
    func goToAlbum(_ track: Track) {
        if isOwn(track) { return openOwnAlbum(of: track) }
        Task {
            var track = track
            if track.album?.id == nil, let provider = provider(track.provider) {
                track = (try? await provider.linkedTrack(track)) ?? track
                // A song kept without links (from a stand-in): the service's own entry has them.
                if track.album?.id == nil { track = (try? await provider.track(id: track.providerID)) ?? track }
            }
            guard let ref = track.album, let id = ref.id else {
                return show(Toast(text: String(localized: "No album for this song", bundle: .app), symbol: "square.stack"))
            }
            open(.album(Album(providerID: id, provider: track.provider, title: ref.title, artists: track.artists, artwork: track.artwork)))
        }
    }

    func goToArtist(_ track: Track) {
        if isOwn(track) { return openOwnArtist(of: track) }
        Task {
            var track = track
            if !track.artists.contains(where: { $0.id != nil }), let provider = provider(track.provider) {
                track = (try? await provider.linkedTrack(track)) ?? track
                if !track.artists.contains(where: { $0.id != nil }) { track = (try? await provider.track(id: track.providerID)) ?? track }
            }
            guard let ref = track.artists.first(where: { $0.id != nil }), let id = ref.id else {
                return show(Toast(text: String(localized: "No artist page for this song", bundle: .app), symbol: "music.mic"))
            }
            open(.artist(Artist(providerID: id, provider: track.provider, name: ref.name)))
        }
    }

    func presentNowPlaying(_ mode: NowPlayingMode = .artwork) {
        guard player.current != nil || hub?.remote != nil else { return }
        nowPlayingMode = mode
        isNowPlayingPresented = true
    }

    /// `openmusic://` links. Extension handlers get the first look. Links that arrive before
    /// `launch()` installed the handlers (a cold start from a link) wait for it.
    func handle(url: URL) {
        // Controls for Shortcuts and the Action Button ("Open URL"): songless://play, sleep?minutes=30 and the others
        // (`SonglessCommand`, AppModel+Commands.swift). They only need the player and the saved sign-ins.
        let command = SonglessCommand.parse(url)
        // The Search action on the app's icon (QuickActions): the Search page at its start, at once, also during launch.
        if command == nil, url.scheme?.lowercased() == "songless", url.host()?.lowercased() == "search" {
            closeCovers()
            tab = .search
            paths[.search] = []
            return
        }
        guard isLaunched || (command != nil && isReadyToPlay) else {
            if pendingURLs.count < 8 { pendingURLs.append(url) }
            diag("links", "URL queued until launch finishes")
            return
        }
        // A playlist file opened in Files or a messenger. Never music: the copy handed over is deleted after reading.
        if url.isFileURL { return OwnScan.isMusic(url.path) ? () : transfer.open(url, in: self) }
        if let command, handle(command) { return }
        // The widget, tapped outside its buttons: the song playing, in Now Playing. What can simply go makes way for it;
        // something the listener is in the middle of stays.
        if url.scheme?.lowercased() == "songless", url.host()?.lowercased() == "nowplaying" {
            guard !isNowPlayingPresented, !isCoverInUse else { return }
            if closeCovers() {
                Task { try? await Task.sleep(for: .milliseconds(450)); presentNowPlaying() }
            } else {
                presentNowPlaying()
            }
            return
        }
        // Share Links' songless:// link plays what it's about.
        if let shared = ShareLinks.play(in: url), let link = ServiceLink.find(in: shared.page) { return play(link: link, words: shared.words) }
        // songless://open?url=<a Spotify, YouTube or SoundCloud link> (a Shortcut in the share sheet can send links here).
        if url.host() == "open", let shared = URLComponents(url: url, resolvingAgainstBaseURL: false)?.queryItems?.first(where: { $0.name == "url" })?.value,
           let link = ServiceLink.find(in: shared) {
            return open(link: link)
        }
        for handler in extensions.urlHandlers where handler(url) { return }
    }

    @ObservationIgnored private(set) var isLaunched = false
    @ObservationIgnored private var pendingURLs: [URL] = []
    /// The queue is back and the saved sign-ins are in place: songs can play, though the services weren't asked yet.
    @ObservationIgnored private(set) var isReadyToPlay = false
    /// Siri actions that came before that (`readyToPlay`).
    @ObservationIgnored var waitingForPlayer: [CheckedContinuation<Void, Never>] = []
    /// The one launch, also when Siri started the app in the background first (`launchOnce`).
    @ObservationIgnored var launching: Task<Void, Never>?

    /// Songs can play now: the commands that came meanwhile run, the other links wait for the rest of the launch.
    private func playerIsReady() {
        isReadyToPlay = true
        for waiting in waitingForPlayer { waiting.resume() }
        waitingForPlayer = []
        let commands = pendingURLs.filter { SonglessCommand.parse($0) != nil }
        pendingURLs.removeAll(where: commands.contains)
        for url in commands { handle(url: url) }
    }

    // MARK: Playback

    /// Plays `tracks`, on the device that plays now: from the song tapped (`index`), shuffled, or (a Play button) in order
    /// from the top. A tapped song keeps Shuffle and Shuffle & Discover on: it plays first, the rest is shuffled
    /// (`PlayStart`). `pagesFollow`: more of the list loads after this (`appendPlaylistPages`, `appendLibraryPages`).
    func play(_ tracks: [Track], startAt index: Int? = nil, shuffled: Bool? = nil, from context: PlaybackContext?, pagesFollow: Bool = false) {
        guard !tracks.isEmpty else { return }
        playGeneration += 1
        hideLoadingHint()
        donate(context)
        player.play(tracks, startAt: index, shuffled: PlayStart.shuffle(asked: shuffled, index: index, count: tracks.count), from: context,
                    pagesFollow: pagesFollow)
    }

    /// Whether the music plays from this page: its Play button pauses then, and its rows mark the song.
    func isSource(_ page: PlaybackContext) -> Bool { PlaybackContext.marks(playing: player.currentContext, on: page) }

    /// Whether a row shows `track` as the one that plays. A song a stand-in plays for counts as itself.
    /// - Parameter source: the page's own context, or nil for a list that has none (`PlaybackContext.marks`).
    func isPlaying(_ track: Track, from source: PlaybackContext?) -> Bool {
        player.current?.chosenID == track.chosenID && PlaybackContext.marks(playing: player.currentContext, on: source)
    }

    @ObservationIgnored private var playTickets = PlayTickets()
    /// The "Loading" note of a tap whose songs take a moment (`withLoadingHint`).
    @ObservationIgnored private var loadingHint: Toast?

    /// Taken at the tap by everything that has to load something before it plays. `isCurrent` says afterwards whether it
    /// is still the newest choice.
    func takePlayTicket() -> PlayTickets.Ticket {
        hideLoadingHint()
        return playTickets.take(picks: player.pickCount, goesOn: player.waitsForEditor)
    }

    func isCurrent(_ ticket: PlayTickets.Ticket?) -> Bool {
        guard let ticket else { return true }
        guard playTickets.isCurrent(ticket, picks: player.pickCount) else { return false }
        if playTickets.isFromBeforeEditor(ticket) { player.picksWaitForEditor() }
        return true
    }

    /// The transition editor opens: what was tapped before and still loads doesn't play into it.
    func transitionEditorOpens() { playTickets.editorOpens() }

    /// Runs `load` for a tap; after half a second a small note says that it is loading, until it is done or something
    /// else was chosen.
    func withLoadingHint<T>(_ ticket: PlayTickets.Ticket?, _ load: @MainActor () async throws -> T) async rethrows -> T {
        let hint = Toast(text: String(localized: "Loading", bundle: .app), symbol: "hourglass")
        let waiting = Task {
            try? await Task.sleep(for: .milliseconds(500))
            guard !Task.isCancelled, ticket != nil, isCurrent(ticket) else { return }
            loadingHint = hint
            show(hint, seconds: 60)
            while !Task.isCancelled, loadingHint?.id == hint.id {
                guard isCurrent(ticket) else { return hideLoadingHint() }
                try? await Task.sleep(for: .milliseconds(250))
            }
        }
        defer {
            waiting.cancel()
            if loadingHint?.id == hint.id { hideLoadingHint() }
        }
        return try await load()
    }

    private func hideLoadingHint() {
        if let loadingHint, toast?.id == loadingHint.id { toast = nil }
        loadingHint = nil
    }

    /// Bumped by every play choice: a list that appends its later pages stops once another choice came.
    @ObservationIgnored private(set) var playGeneration = 0
    static let maxPlaylistPages = 40

    /// Plays everything behind an album, playlist or artist.
    func play(_ item: MediaItem, shuffled: Bool = false) {
        let ticket = takePlayTicket()
        Task {
            if case .playlist(let p) = item, let provider = provider(p.provider) {
                do {
                    let detail: PlaylistDetail = try await withLoadingHint(ticket) {
                        try await cached("playlist:\(p.id)") { try await keptPlaylist(p.providerID, from: provider) }
                    }
                    guard isCurrent(ticket) else { return }
                    // Opened from a link, the item has no name of its own.
                    await playPlaylist(detail.tracks, continuation: detail.continuation, playlist: p.title.isEmpty ? detail.playlist : p, shuffled: shuffled ? true : nil, ticket: ticket)
                } catch {
                    if isCurrent(ticket) { report(error) }
                }
                return
            }
            let found = await withLoadingHint(ticket) { await tracks(for: item) }
            guard let (tracks, context) = found, isCurrent(ticket) else { return }
            play(tracks, shuffled: shuffled ? true : nil, from: context)
        }
    }

    /// Starts the loaded part of a playlist at once and appends the rest as it arrives (shuffle loads it all first).
    func playPlaylist(_ loaded: [Track], continuation: String?, playlist: Playlist, startAt index: Int? = nil, shuffled: Bool? = nil,
                      ticket: PlayTickets.Ticket? = nil) async {
        let context = PlaybackContext.playlist(playlist)
        guard let continuation, let provider = provider(playlist.provider) else {
            return play(loaded, startAt: index, shuffled: shuffled, from: context)
        }
        if shuffled == true {
            let ticket = ticket ?? takePlayTicket()
            let rest = await withLoadingHint(ticket) {
                await remainingPlaylistTracks(after: loaded, continuation: continuation, provider: provider)
            }
            guard isCurrent(ticket) else { return }
            play(loaded + rest.items, shuffled: true, from: context)
            if !rest.isComplete { show(Toast(text: TrackList.note(loaded: loaded.count + rest.items.count, total: playlist.trackCount), symbol: "exclamationmark.triangle.fill"), seconds: 4) }
            return
        }
        play(loaded, startAt: index, shuffled: shuffled, from: context, pagesFollow: true)
        await appendPlaylistPages(after: loaded, continuation: continuation, playlist: playlist)
    }

    /// The later pages of a playlist whose loaded part just started, while it is still what plays.
    func appendPlaylistPages(after loaded: [Track], continuation: String, playlist: Playlist) async {
        guard let provider = provider(playlist.provider) else { return }
        let context = PlaybackContext.playlist(playlist)
        let generation = playGeneration, started = player.startedList
        // However it ends: on another device the songs from before the picked one come now (`pagesFollow`).
        defer { player.listEnded(started) }
        var seen = Set(loaded.map(\.id))
        var token: String? = continuation
        var pages = 0
        while let t = token, pages < Self.maxPlaylistPages {
            let page = try? await Retry.run { try await keptTracks(t, from: provider) }
            guard generation == playGeneration, player.isStarted(started) else { return }
            guard let page else {
                return show(Toast(text: TrackList.note(loaded: seen.count, total: playlist.trackCount), symbol: "exclamationmark.triangle.fill"), seconds: 4)
            }
            let fresh = page.items.filter { seen.insert($0.id).inserted }
            if !fresh.isEmpty { player.append(fresh, to: started, from: context) }
            token = page.continuation
            pages += 1
        }
        if token != nil {
            show(Toast(text: TrackList.note(loaded: seen.count, total: playlist.trackCount), symbol: "exclamationmark.triangle.fill"), seconds: 4)
        }
    }

    /// Starts the loaded part of a Library list (Liked Songs, Songs) at once and appends each service's later pages as
    /// they arrive, while it is still what plays. Its progress is its own (tokens and page counts here, not the page's
    /// state), so it ends even when the page is gone: at the last page, a token handed out twice, or `maxPages`. A
    /// service whose page fails is left there and the next one goes on. `pagesDone` is how many pages each service has
    /// loaded already (1 when missing); `only` keeps to the one service the list shows.
    func playLibrary(_ loaded: [Track], startAt index: Int? = nil, kind: LibraryKind, context: PlaybackContext,
                     continuations: [ProviderID: String], pagesDone: [ProviderID: Int], only: ProviderID?, maxPages: Int) async {
        play(loaded, startAt: index, from: context, pagesFollow: continuations.contains { only == nil || only == $0.key })
        await appendLibraryPages(after: loaded, kind: kind, context: context, continuations: continuations, pagesDone: pagesDone, only: only, maxPages: maxPages)
    }

    /// The later pages of a Library list whose loaded part just started (`playLibrary`).
    func appendLibraryPages(after loaded: [Track], kind: LibraryKind, context: PlaybackContext, continuations: [ProviderID: String],
                            pagesDone: [ProviderID: Int] = [:], only: ProviderID? = nil, maxPages: Int) async {
        let generation = playGeneration, started = player.startedList
        defer { player.listEnded(started) }
        var seen = Set(loaded.map(\.id))
        var sent = loaded
        let order = ProviderID.allCases.filter { id in continuations[id] != nil && (only == nil || only == id) }
        for id in order {
            guard let provider = provider(id) else { continue }
            var token = continuations[id]
            var pages = pagesDone[id] ?? 1
            while let t = token, pages < maxPages {
                let page: Page<MediaItem>
                do {
                    page = try await provider.library(kind, continuation: t)
                } catch {
                    if !(error is CancellationError) { diag("library", "\(kind) page of \(id.displayName) for the queue: \(error.localizedDescription)") }
                    break
                }
                let new = page.items.compactMap { item -> Track? in
                    guard case .track(let track) = item else { return nil }
                    return seen.insert(track.id).inserted ? track : nil
                }
                // A song that is there from another service already plays once, as the page shows it.
                let here = downloads.isOffline ? downloads.downloadedIDs : []
                let fresh = await Task.detached(priority: .userInitiated) { [sent] in SameSongs.withoutCopies(new, of: sent, here: here) }.value
                guard generation == playGeneration, player.isStarted(started) else { return }
                sent += fresh
                if !fresh.isEmpty { player.append(fresh, to: started, from: context) }
                // A token handed out twice ends this service's list.
                token = page.continuation == t ? nil : page.continuation
                pages += 1
            }
        }
    }

    /// The pages after the loaded ones, each song once, and whether they are all there. A page that fails is tried again.
    private func remainingPlaylistTracks(after loaded: [Track], continuation: String?, provider: any MusicProvider) async -> PagedLoad<Track> {
        var rest = await PagedLoad<Track>.rest(after: continuation, maxPages: Self.maxPlaylistPages) { token in
            let page = try await keptTracks(token, from: provider)
            return (page.items, page.continuation)
        }
        var seen = Set(loaded.map(\.id))
        rest.items = rest.items.filter { seen.insert($0.id).inserted }
        if !rest.isComplete { diag("library", "a long playlist stopped after \(loaded.count + rest.items.count) songs (\(rest.end))") }
        return rest
    }

    func playNext(_ item: MediaItem) {
        Task {
            guard let list = await allTracks(for: item) else { return }
            let added: [UUID] = player.playNext(list.tracks, from: list.context)
            var toast = Toast(text: list.noted(String(localized: "Playing Next", bundle: .app)), symbol: "text.line.first.and.arrowtriangle.forward")
            if !added.isEmpty { toast.undo = unqueueAction(added) }
            show(toast)
        }
    }

    func addToQueue(_ item: MediaItem) {
        Task {
            guard let list = await allTracks(for: item) else { return }
            let added: [UUID] = player.addToQueue(list.tracks, from: list.context)
            var toast = Toast(text: list.noted(String(localized: "Added to Queue", bundle: .app)), symbol: "text.line.last.and.arrowtriangle.forward")
            if !added.isEmpty { toast.undo = unqueueAction(added) }
            show(toast)
        }
    }

    /// Play Next for songs picked one by one, in their order; a whole list of Your Files says what it is (`context`).
    func playNext(_ tracks: [Track], from context: PlaybackContext? = nil) {
        let added: [UUID] = player.playNext(tracks, from: context)
        show(Toast(text: String(localized: "Playing Next", bundle: .app), symbol: "text.line.first.and.arrowtriangle.forward",
                   undo: added.isEmpty ? nil : unqueueAction(added)))
    }

    func addToQueue(_ tracks: [Track], from context: PlaybackContext? = nil) {
        let added: [UUID] = player.addToQueue(tracks, from: context)
        show(Toast(text: String(localized: "Added to Queue", bundle: .app), symbol: "text.line.last.and.arrowtriangle.forward",
                   undo: added.isEmpty ? nil : unqueueAction(added)))
    }

    /// Undo for Play Next / Add to Queue.
    private func unqueueAction(_ uids: [UUID]) -> @MainActor () -> Void {
        let player = player
        return { player.unqueue(uids) }
    }

    func startRadio(_ track: Track) {
        // An own song's radio is its match's.
        guard let seed = isOwn(track) ? sharedMatch(of: track) : track, provider(seed.provider) != nil else { return }
        let ticket = takePlayTicket()
        Task {
            do {
                let tracks = try await withLoadingHint(ticket) { try await player.station(for: track) }
                guard isCurrent(ticket) else { return }
                let blocks = suggestions.blocks
                play([track] + tracks.filter { $0.id != track.id && !blocks.blocks($0) },
                     from: .radio(title: track.title, seedID: seed.providerID, provider: seed.provider))
            } catch {
                if isCurrent(ticket) { report(error) }
            }
        }
    }

    func startRadio(seedID: String, title: String, provider id: ProviderID) {
        guard let provider = provider(id) else { return }
        let ticket = takePlayTicket()
        Task {
            do {
                let tracks = try await withLoadingHint(ticket) { try await provider.radio(seedID: seedID) }
                guard isCurrent(ticket) else { return }
                let blocks = suggestions.blocks, wanted = tracks.filter { !blocks.blocks($0) }
                play(wanted.isEmpty ? tracks : wanted, from: .radio(title: title, seedID: seedID, provider: id))
            } catch {
                if isCurrent(ticket) { report(error) }
            }
        }
    }

    // MARK: Own playlists

    /// Plays one of the listener's own playlists. Each song plays through its own service.
    func play(_ mix: Mix, startAt index: Int? = nil, shuffled: Bool? = nil) {
        donate(mix)
        let playable = mix.tracks.filter(\.isPlayable)
        guard !playable.isEmpty else { return show(Toast(text: String(localized: "This playlist is empty", bundle: .app), symbol: "music.note.list")) }
        let start = index.map { i in i < mix.tracks.count ? playable.firstIndex { $0.id == mix.tracks[i].id } ?? 0 : 0 }
        play(playable, startAt: start, shuffled: shuffled, from: mix.context)
    }

    /// Adds the item's songs to one of the listener's playlists on its own service.
    func add(_ item: MediaItem, toServicePlaylist playlist: Playlist) {
        Task {
            guard let list = await allTracks(for: item), !list.tracks.isEmpty, await confirmed(list) else { return }
            await add(list.tracks.map(\.chosen), toServicePlaylist: playlist)
        }
    }

    /// Adds songs of the playlist's service to it. Returns whether they went in.
    @discardableResult
    func add(_ tracks: [Track], toServicePlaylist playlist: Playlist) async -> Bool {
        guard let provider = provider(playlist.provider), !tracks.isEmpty else { return false }
        do {
            // In batches; after a write that may have landed anyway the playlist is read again, so nothing goes in twice
            // (audit 2026-12-20, BUG-11).
            try await PlaylistAdding.shared.add(tracks.map(\.id), to: playlist.id, send: { _, range in
                try await provider.add(Array(tracks[range]), toPlaylist: playlist.providerID)
            }, read: {
                try await Self.entries(of: playlist.providerID, on: provider)
            }, mayHaveLanded: Self.mayHaveLanded)
            lastPlaylist = .service(playlist.id)
            suggestions.added(tracks)
            forgetPage(playlist)
            show(Toast(text: tracks.count == 1 ? String(localized: "Added to \(playlist.title)", bundle: .app)
                                               : String(localized: "Added \(tracks.count) songs to \(playlist.title)", bundle: .app),
                       symbol: "text.badge.plus"))
            return true
        } catch let stopped as PlaylistAdding.Stopped {
            forgetPage(playlist)
            show(Toast(text: String(localized: "Added \(stopped.added) of \(stopped.total) songs to \(playlist.title). \(stopped.reason.localizedDescription)", bundle: .app),
                       symbol: "exclamationmark.triangle.fill"), seconds: 5)
            return false
        } catch {
            report(error)
            return false
        }
    }

    /// The ids of every entry of a playlist as the service has it now, read past any cache.
    private static func entries(of id: String, on provider: any MusicProvider) async throws -> [String] {
        let detail = try await provider.uncachedPlaylist(id: id)
        var all = detail.tracks.map(\.id)
        var next = detail.continuation
        var pages = 0
        while let token = next {
            pages += 1
            guard pages <= 200 else { throw ProviderError.decoding("the playlist doesn't end") }
            let page = try await provider.uncachedPlaylistTracks(continuation: token)
            all += page.items.map(\.id)
            next = page.continuation
        }
        return all
    }

    /// The service may have taken a request that threw this, and only its answer went missing.
    private nonisolated static func mayHaveLanded(_ error: any Error) -> Bool {
        if let error = error as? URLError { return error.code != .cancelled }
        switch error as? ProviderError {
        case .network, .server: return true
        default: return false
        }
    }

    /// Moves a song in one of the listener's playlists on its service. Returns whether it moved.
    func move(_ track: Track, inServicePlaylist playlist: Playlist, from: Int, to: Int) async -> Bool {
        guard let provider = provider(playlist.provider) else { return false }
        do {
            try await provider.move(track, inPlaylist: playlist.providerID, from: from, to: to)
            forgetPage(playlist)
            return true
        } catch {
            report(error)
            return false
        }
    }

    /// Whether the service can change the order of the listener's own playlists.
    func canReorder(_ playlist: Playlist) -> Bool {
        provider(playlist.provider)?.capabilities.contains(.playlistReorder) == true
    }

    /// Takes a song out of one of the listener's playlists on its service, with Undo. Returns whether it went. The service
    /// takes out every copy of the song: the text says so, and Undo puts each back (audit 2026-12-20, BUG-12).
    /// `place`: where it was in the whole playlist (0-based), for Undo; `restored` runs once Undo put it back.
    func remove(_ track: Track, fromServicePlaylist playlist: Playlist, at place: Int? = nil,
                restored: @escaping @MainActor () -> Void = {}) async -> Bool {
        guard let provider = provider(playlist.provider) else { return false }
        // Where its copies are, read before they go; nil when the playlist can't be read to its end.
        let places = try? await Self.places(of: track, in: playlist.providerID, on: provider)
        do {
            try await provider.remove([track], fromPlaylist: playlist.providerID)
            forgetPage(playlist)
            let back = places.flatMap { $0.isEmpty ? nil : $0 } ?? place.map { [$0] } ?? []
            let text = switch places?.count {
            case nil: String(localized: "Removed every copy from \(playlist.title)", bundle: .app)
            case let count? where count > 1: String(localized: "Removed \(count) copies from \(playlist.title)", bundle: .app)
            default: String(localized: "Removed from \(playlist.title)", bundle: .app)
            }
            show(Toast(text: text, symbol: "minus.circle", undo: { [weak self] in
                Task { if await self?.putBack(track, inServicePlaylist: playlist, at: back) == true { restored() } }
            }))
            return true
        } catch {
            report(error)
            return false
        }
    }

    /// Where the song is in the playlist as the service has it now, every copy, counting the entries the pages leave out
    /// (Spotify's local files); throws when it can't be read to its end.
    private static func places(of track: Track, in id: String, on provider: any MusicProvider) async throws -> [Int] {
        var entries: [String?] = []
        func take(_ tracks: [Track], _ positions: [Int]?) {
            for (i, song) in tracks.enumerated() {
                if let positions, positions.indices.contains(i) {
                    while entries.count < positions[i] { entries.append(nil) }
                }
                entries.append(song.id)
            }
        }
        let first = try await provider.uncachedPlaylist(id: id)
        take(first.tracks, first.positions)
        var next = first.continuation
        // YouTube caps a playlist at 5,000 songs, 100 a page.
        for _ in 0..<60 {
            guard let token = next else { break }
            let page = try await provider.uncachedPlaylistTracks(continuation: token)
            take(page.items, page.positions)
            next = page.continuation == token ? nil : page.continuation
        }
        guard next == nil else { throw ProviderError.decoding("the playlist doesn't end") }
        return entries.indices.filter { entries[$0] == track.id }
    }

    /// Undo of a removal: each copy back where it was. A service that only adds at the end (YouTube Music) adds them there
    /// and moves them. Returns whether the song is in the playlist again.
    private func putBack(_ track: Track, inServicePlaylist playlist: Playlist, at places: [Int]) async -> Bool {
        guard let provider = provider(playlist.provider) else { return false }
        defer { forgetPage(playlist) }
        let order = places.sorted()
        do {
            if !order.isEmpty, provider.capabilities.contains(.playlistInsert) {
                // In the order they stood: each lands where it was, as the ones before it are back already.
                for place in order { try await provider.insert([track], intoPlaylist: playlist.providerID, at: place) }
                return true
            }
            try await provider.add(Array(repeating: track, count: max(1, order.count)), toPlaylist: playlist.providerID)
        } catch {
            report(error)
            return false
        }
        var moved = false
        if !order.isEmpty, provider.capabilities.contains(.playlistReorder) {
            do {
                let ends = try await Self.places(of: track, in: playlist.providerID, on: provider)
                // The copies just added are the last ones; moving one forward leaves the others where they are.
                if ends.count >= order.count {
                    for (from, to) in zip(ends.suffix(order.count), order) where from != to {
                        try await provider.move(track, inPlaylist: playlist.providerID, from: from, to: to)
                    }
                    moved = true
                }
            } catch {
                diag("library", "putting a removed song back in its place failed: \(error.localizedDescription)")
            }
        }
        if !moved { show(Toast(text: String(localized: "Added back at the end of \(playlist.title)", bundle: .app), symbol: "text.badge.plus")) }
        return true
    }

    /// Takes songs out of a Songless playlist, with Undo. They are looked up as the playlist is now: it may have changed
    /// since the row or menu was drawn (another device on the hub).
    func remove(_ tracks: [Track], fromMix id: UUID) {
        guard let mix = mixes.mix(id) else { return }
        let gone = mix.places(of: tracks)
        guard !gone.isEmpty else { return }
        mixes.remove(at: IndexSet(gone.map(\.offset)), from: id)
        // A smart playlist doesn't find them again.
        let takeBack = lists.smart.leaveOut(tracks.map(\.id), of: id)
        let mixes = mixes
        show(Toast(text: String(localized: "Removed from \(mix.title)", bundle: .app), symbol: "minus.circle",
                   undo: {
                       takeBack()
                       mixes.putBack(gone, in: id)
                   }))
    }

    /// Adds a song, or everything behind an album, playlist or artist, to one of the listener's own playlists.
    func add(_ item: MediaItem, toMix id: UUID) {
        Task {
            guard let list = await allTracks(for: item), await confirmed(list) else { return }
            add(list.tracks, toMix: id)
        }
    }

    func add(_ tracks: [Track], toMix id: UUID) {
        guard !tracks.isEmpty, let mix = mixes.mix(id) else { return }
        lastPlaylist = .mix(id)
        let added = mixes.add(tracks.map(\.chosen), to: id)
        suggestions.added(tracks)
        if added == 0 {
            show(Toast(text: tracks.count == 1 ? String(localized: "Already in \(mix.title)", bundle: .app)
                                : String(localized: "Already all in \(mix.title)", bundle: .app), symbol: "checkmark.circle"))
        } else {
            show(Toast(text: added == 1 ? String(localized: "Added to \(mix.title)", bundle: .app)
                                : String(localized: "Added \(added) songs to \(mix.title)", bundle: .app), symbol: "text.badge.plus"))
        }
    }

    // MARK: The playlist last added to

    /// A playlist songs are added to: one of Songless's own, or one on a service (`Playlist.id`).
    enum AddTarget: Equatable {
        case mix(UUID)
        case service(String)
    }

    /// Where songs were added last: offered first in every "…" menu.
    var lastPlaylist: AddTarget? = AppModel.savedLastPlaylist {
        didSet {
            guard lastPlaylist != oldValue, !options.mock else { return }
            let saved = switch lastPlaylist {
            case .mix(let id)?: "mix:\(id.uuidString)"
            case .service(let id)?: "service:\(id)"
            case nil: String?.none
            }
            UserDefaults.standard.set(saved, forKey: Keys.lastPlaylist)
        }
    }

    private static var savedLastPlaylist: AddTarget? {
        guard let saved = UserDefaults.standard.string(forKey: Keys.lastPlaylist) else { return nil }
        if saved.hasPrefix("mix:") { return UUID(uuidString: String(saved.dropFirst(4))).map(AddTarget.mix) }
        return saved.hasPrefix("service:") ? .service(String(saved.dropFirst(8))) : nil
    }

    /// Opens the "New Playlist" sheet; the item's songs (or `tracks`) go into the new playlist.
    func newMix(with item: MediaItem? = nil, tracks: [Track] = []) {
        mixPrompt = MixPrompt(item: item, tracks: tracks)
    }

    /// The sheet's Create: makes the playlist, fills it, and offers it.
    func createMix(title: String, with item: MediaItem?, tracks: [Track] = []) {
        Task {
            var tracks = tracks
            if let item, let list = await allTracks(for: item) {
                guard await confirmed(list) else { return }
                tracks = list.tracks
            }
            tracks = tracks.map(\.chosen)
            let mix = mixes.create(title: title, tracks: tracks)
            suggestions.added(tracks)
            if !tracks.isEmpty { lastPlaylist = .mix(mix.id) }
            show(Toast(text: tracks.isEmpty ? String(localized: "Created \(mix.title)", bundle: .app)
                                : String(localized: "Added to \(mix.title)", bundle: .app), symbol: "text.badge.plus"))
        }
    }

    /// The tracks behind any item, for play and queue commands. Says so when part of a long playlist didn't load.
    func tracks(for item: MediaItem) async -> ([Track], PlaybackContext?)? {
        guard let list = await allTracks(for: item) else { return nil }
        if list.isPartial { show(Toast(text: TrackList.note(loaded: list.tracks.count, total: list.total), symbol: "exclamationmark.triangle.fill"), seconds: 4) }
        return (list.tracks, list.context)
    }

    /// The songs behind an item, and whether they are all of them.
    struct TrackList {
        var tracks: [Track]
        var context: PlaybackContext?
        /// Pages of a long playlist didn't load, also when tried again.
        var isPartial = false
        /// The songs the service counts in it.
        var total: Int?

        /// "Only 300 of 800 songs could be loaded."
        static func note(loaded: Int, total: Int?) -> String {
            if let total, total > loaded { return String(localized: "Only \(loaded) of \(total) songs could be loaded.", bundle: .app) }
            return String(localized: "Only the first \(loaded) songs could be loaded.", bundle: .app)
        }

        /// `text` for a message, with the note behind it when songs are missing.
        func noted(_ text: String) -> String {
            isPartial ? "\(text). \(Self.note(loaded: tracks.count, total: total))" : text
        }
    }

    /// Part of a playlist is about to be added, converted or downloaded as if it were all of it: "Continue anyway?"
    struct PartialQuestion: Identifiable {
        let id: UUID
        let loaded: Int
        let total: Int?
        let answer: PartialAnswer
    }

    /// Answers once; a question that goes away unanswered is a no.
    final class PartialAnswer {
        private var waiting: CheckedContinuation<Bool, Never>?
        init(_ waiting: CheckedContinuation<Bool, Never>) { self.waiting = waiting }
        func callAsFunction(_ yes: Bool) {
            waiting?.resume(returning: yes)
            waiting = nil
        }
        deinit { waiting?.resume(returning: false) }
    }

    /// The question on screen (`PartialListAlert`).
    var partialQuestion: PartialQuestion?

    /// True when the list is whole, or the listener takes the part that loaded. Cancelled work isn't asked about, and
    /// its open question goes away.
    func confirmed(_ list: TrackList) async -> Bool {
        guard !Task.isCancelled else { return false }
        guard list.isPartial else { return true }
        partialQuestion?.answer(false)
        let id = UUID()
        return await withTaskCancellationHandler {
            await withCheckedContinuation { waiting in
                partialQuestion = PartialQuestion(id: id, loaded: list.tracks.count, total: list.total, answer: PartialAnswer(waiting))
            }
        } onCancel: {
            Task { @MainActor [weak self] in
                guard let self, self.partialQuestion?.id == id else { return }
                self.partialQuestion?.answer(false)
                self.partialQuestion = nil
            }
        }
    }

    /// Every song behind an item. Nil when it couldn't be loaded (the listener is told), or when the work was cancelled.
    func allTracks(for item: MediaItem) async -> TrackList? {
        if case .track(let track) = item { return TrackList(tracks: [track]) }
        guard let provider = provider(item.provider) else { return nil }
        do {
            switch item {
            case .track(let t):
                return TrackList(tracks: [t])
            case .album(let a):
                let detail: AlbumDetail = try await cached("album:\(a.id)") { try await keptAlbum(a.providerID, from: provider) }
                return TrackList(tracks: detail.tracks, context: .album(a.title.isEmpty ? detail.album : a))
            case .playlist(let p):
                let detail: PlaylistDetail = try await cached("playlist:\(p.id)") { try await keptPlaylist(p.providerID, from: provider) }
                let rest = await remainingPlaylistTracks(after: detail.tracks, continuation: detail.continuation, provider: provider)
                guard !Task.isCancelled else { return nil }
                return TrackList(tracks: detail.tracks + rest.items, context: .playlist(p.title.isEmpty ? detail.playlist : p),
                                 isPartial: !rest.isComplete, total: detail.playlist.trackCount ?? p.trackCount)
            case .artist(let a):
                let detail: ArtistDetail = try await cached("artist:\(a.id)") { try await provider.artist(id: a.providerID) }
                return TrackList(tracks: detail.topTracks, context: .artist(a.name.isEmpty ? detail.artist : a))
            }
        } catch {
            // A cancelled request may come back as a network error.
            if !Task.isCancelled { report(error) }
            return nil
        }
    }

    /// Counts the changes of the Main Service: a page asked for before one holds other services' music.
    @ObservationIgnored private var cacheGeneration = 0

    /// Reads through the page cache: a hit returns at once (no spinner for cached pages).
    func cached<T: Sendable>(_ key: String, force: Bool = false, _ load: () async throws -> T) async throws -> T {
        if !force, let hit: (value: T, date: Date) = cache.value(for: key) { return hit.value }
        let generation = cacheGeneration
        let value = try await load()
        // Not all of it came (a search a service didn't answer): shown, but asked again next time.
        if incompleteLoads.remove(key) == nil, generation == cacheGeneration { cache.set(value, for: key) }
        return value
    }

    func cachedValue<T>(_ key: String) -> T? {
        let hit: (value: T, date: Date)? = cache.value(for: key)
        return hit?.value
    }

    // MARK: Library

    // A stand-in's heart, like its playlists and download, is the chosen song's (`Track.chosen`), not the copy's.

    func isLiked(_ track: Track) -> Bool {
        let id = track.chosen.id
        return likeAnswers[id]?.liked ?? likedSongs.ids.contains(id)
    }

    func canLike(_ track: Track) -> Bool {
        let track = track.chosen
        guard let provider = provider(track.provider) else { return false }
        return provider.isSignedIn && provider.capabilities.contains(.like)
    }

    /// The heart changes at once. The task ends with the service's answer: nil, or what went wrong (a toast said it already).
    @discardableResult
    func toggleLike(_ playing: Track) -> Task<(any Error)?, Never>? {
        let track = playing.chosen
        guard canLike(track), let provider = provider(track.provider) else { return nil }
        let liked = !isLiked(track)
        likeAnswers[track.id] = (liked, Date())
        syncLikeCommand()
        return Task {
            do {
                try await provider.setLiked(track, liked: liked)
                noteLibraryEdit(.track(track), added: liked)
                likedSongs.note(track, liked: liked)
                // One row of Liked Songs for a song liked on several services: it goes from all of them.
                if !liked { await unlikeCopies(of: track) }
                // Download Liked Songs: a new like is saved too.
                if liked, downloads.downloadLiked { downloads.download([playing], liked: true) }
                return nil
            } catch {
                likeAnswers[track.id] = (!liked, Date())
                syncLikeCommand()
                report(error)
                return error
            }
        }
    }

    /// The same song on the other services a row of Liked Songs stood for (`SameSongs.oneRow`): taken out there too, where
    /// signed in. One that fails stays; the row's own change counts.
    private func unlikeCopies(of track: Track) async {
        for copy in SameSongs.copies(of: track) {
            guard canLike(copy), let other = provider(copy.provider) else { continue }
            do {
                try await other.setLiked(copy, liked: false)
                likedSongs.note(copy, liked: false)
                noteLibraryEdit(.track(copy), added: false)
            } catch {
                diag("like", "unlike the same song on \(copy.provider.rawValue): \(error.localizedDescription)")
            }
        }
    }

    /// Love on the lock screen and in Control Center: offered only when the current track's service can like it
    /// (signed in), lit when it's liked. Runs on every track change, sign-in change and like.
    private func syncLikeCommand() {
        let track = player.current
        let likeable = track.map(canLike) ?? false
        if likeable, playback.nowPlaying.onLike == nil {
            playback.nowPlaying.onLike = { [weak self] track in self?.toggleLike(track) }
        } else if !likeable, playback.nowPlaying.onLike != nil {
            playback.nowPlaying.onLike = nil
        }
        playback.nowPlaying.isCurrentTrackLiked = likeable && (track.map(isLiked) ?? false)
        syncBlockCommand()
        // The other devices on the hub show the heart too.
        hub?.schedulePublish()
    }

    @ObservationIgnored private var likeLookup: Task<Void, Never>?

    /// A new current track: update the heart now from what's known, then ask the service once.
    private func currentTrackChanged() {
        syncLikeCommand()
        likeLookup?.cancel()
        guard let track = player.current else { return }
        likeLookup = Task { [weak self] in await self?.checkLiked(track) }
    }

    /// Asks the provider once whether the current track is liked (for the Now Playing heart).
    func checkLiked(_ track: Track) async {
        syncLikeCommand()
        let track = track.chosen
        guard !likeChecked.contains(track.id), canLike(track), let provider = provider(track.provider) else { return }
        let asked = Date()
        let account = signedInAccounts[track.provider]
        // Checked only once there is an answer: a failed lookup is asked again with the next chance. One for the account
        // before says nothing about this one.
        guard let liked = try? await provider.isLiked(track), signedInAccounts[track.provider] == account else { return }
        likeChecked.insert(track.id)
        // Tapped while the answer was out: the tap counts.
        if let known = likeAnswers[track.id], known.date > asked { return }
        likeAnswers[track.id] = (liked, Date())
        // Liked or unliked elsewhere: the list kept here learns it too.
        likedSongs.correct(track, liked: liked)
        syncLikeCommand()
    }

    /// What the listener added to or removed from a library in this session (`MediaItem.id`), so menus offer the
    /// opposite at once.
    var savedOverrides: [String: Bool] = [:]
    /// The playlists the listener can add songs to on each service (loaded with the library state).
    var editablePlaylists: [ProviderID: [Playlist]] = [:]
    /// What the listener liked, saved or removed here, in order: an open library list shows it without loading again.
    private(set) var libraryEdits: [LibraryEdit] = []
    /// Lists being read for Search › Your Music right now: the next search waits for the same reading (`savedThings`).
    @ObservationIgnored var savedReads: [String: SavedRead] = [:]

    func setSaved(_ item: MediaItem, saved: Bool) {
        guard let provider = provider(item.provider) else { return }
        Task {
            do {
                try await provider.setSaved(item, saved: saved)
                savedOverrides[item.id] = saved
                forgetKept(item)
                noteLibraryEdit(item, added: saved)
                show(Toast(text: saved ? String(localized: "Added to Library", bundle: .app) : String(localized: "Removed from Library", bundle: .app), symbol: saved ? "plus.circle.fill" : "minus.circle.fill"))
            } catch { report(error) }
        }
    }

    /// The listener added something to a library on its service (or took it out): open lists show it when they come
    /// back, and what the page cache holds of the libraries is loaded again.
    func noteLibraryEdit(_ item: MediaItem, added: Bool) {
        cache.invalidate(prefix: "library")
        let edit = LibraryEdit(item, added: added)
        libraryEdits.append(edit)
        noteSavedThings(edit)
    }

    /// Whose account each service is signed in with now (its id, else its name).
    var signedInAccounts: [ProviderID: String] {
        var accounts: [ProviderID: String] = [:]
        for provider in providers {
            guard case .signedIn(let account) = provider.authStatus else { continue }
            accounts[provider.id] = account.id ?? "name:\(account.name)"
        }
        return accounts
    }

    /// The accounts the pages on screen were loaded for.
    @ObservationIgnored private var pagesSignIn: [ProviderID: String]?
    /// Home's shelves from before the sign-in changed: the reload keeps their order (`loadHome`).
    @ObservationIgnored var homeBefore: [Shelf] = []
    /// Home didn't load: it is tried again once the library answers or the connection is back.
    @ObservationIgnored var homeFailed = false
    /// Services whose playlists didn't load the last time.
    @ObservationIgnored private var playlistsFailed: Set<ProviderID> = []
    /// Whose playlists `editablePlaylists` holds.
    @ObservationIgnored private var playlistsOf: [ProviderID: String] = [:]

    /// Brings the liked songs and own playlists up to date, after a sign-in change and at launch. A service that doesn't
    /// answer keeps what was known. The pages load again when they belong to other accounts than the ones signed in now
    /// (`atLaunch`, where they were loaded for the saved sign-ins already), or when Home couldn't load.
    func refreshLibraryState(atLaunch: Bool = false) async {
        let accounts = signedInAccounts
        let changed = !atLaunch || accounts != pagesSignIn
        cache.invalidate(prefix: "library")
        if changed {
            if let shown: [Shelf] = cachedValue("home") { homeBefore = shown }
            cache.invalidate(prefix: "home")
            cache.invalidate(prefix: "new")
            forgetSavedThings()
        }
        pagesSignIn = accounts
        likeChecked = []
        // Hearts on record belong to the accounts they were asked of.
        if changed { likeAnswers = [:] }
        likedSongs.use(accounts)
        refreshLikedSongs()
        currentTrackChanged()
        if changed { refreshTick += 1 }
        await refreshEditablePlaylists()
        if !changed, homeFailed { refreshTick += 1 }
    }

    /// Brings the liked songs' index up to date in the background.
    func refreshLikedSongs() {
        likedSongs.refresh(libraryProviders.filter { $0.capabilities.contains(.like) }) { [weak self] id, asked in
            // The list is newer than these answers.
            guard let self, self.likedSongs.isComplete(id) else { return }
            self.likeAnswers = self.likeAnswers.filter { !$0.key.hasPrefix(id.rawValue + ":") || $0.value.date > asked }
            self.syncLikeCommand()
        }
    }

    /// The listener's own playlists on each service, offered in Add to Playlist next to Songless Playlists.
    private func refreshEditablePlaylists() async {
        let services = libraryProviders.filter { $0.capabilities.contains(.playlistEditing) }
        let accounts = signedInAccounts
        let tasks = services.map { provider in (provider.id, Task { await Self.ownPlaylists(provider) }) }
        var editable: [ProviderID: [Playlist]] = [:]
        playlistsFailed = []
        for (id, task) in tasks {
            let (found, whole) = await task.value
            if !whole { playlistsFailed.insert(id) }
            // Kept when the service didn't answer, unless they are another account's.
            let known = playlistsOf[id] == accounts[id] ? editablePlaylists[id] ?? [] : []
            let lists = whole || found.count > known.count ? found : known
            if !lists.isEmpty { editable[id] = lists }
        }
        playlistsOf = accounts
        editablePlaylists = editable
    }

    /// One service's playlists the listener can add songs to (at most five pages), and whether every page answered.
    private static func ownPlaylists(_ provider: any MusicProvider) async -> (found: [Playlist], whole: Bool) {
        var found: [Playlist] = []
        var continuation: String?
        var pages = 0
        repeat {
            guard let page = try? await provider.library(.playlists, continuation: continuation) else { return (found, false) }
            for case .playlist(let p) in page.items where p.isEditable { found.append(p) }
            continuation = page.continuation
            pages += 1
        } while continuation != nil && pages < 5
        return (found, true)
    }

    /// The connection is back: whatever didn't load for the lack of it is tried again, once.
    func cameOnline() {
        Task {
            // The route is there a moment before requests go through.
            try? await Task.sleep(for: .seconds(1))
            currentTrackChanged()
            if !likedSongs.failed.isEmpty { refreshLikedSongs() }
            if !playlistsFailed.isEmpty { await refreshEditablePlaylists() }
            if homeFailed { refreshTick += 1 }
        }
    }

    func signOut(_ id: ProviderID) {
        guard let provider = provider(id) else { return }
        Task {
            // `trySignOut` deletes the saved sign-in first and throws (staying signed in) if that fails.
            do {
                try await provider.trySignOut()
                signedOutInSearch(id)
            } catch { report(error) }
            await refreshLibraryState()
            systemSearch.refreshSoon(self, after: .seconds(1))
        }
    }

    func signInFinished() {
        signInProvider = nil
        Task { await refreshLibraryState() }
        systemSearch.refreshSoon(self)
    }

    // MARK: Search

    func submitSearch(_ query: String? = nil) {
        let q = (query ?? searchText).trimmingCharacters(in: .whitespacesAndNewlines)
        guard !q.isEmpty else { return }
        if let query { searchText = query }
        submittedQuery = q
        recentSearches.removeAll { $0.caseInsensitiveCompare(q) == .orderedSame }
        recentSearches.insert(q, at: 0)
        if recentSearches.count > 12 { recentSearches.removeLast(recentSearches.count - 12) }
        if !options.mock { UserDefaults.standard.set(recentSearches, forKey: Keys.recentSearches) }
    }

    func forgetRecentSearch(_ query: String) {
        recentSearches.removeAll { $0 == query }
        if !options.mock { UserDefaults.standard.set(recentSearches, forKey: Keys.recentSearches) }
    }

    func clearRecentSearches() {
        recentSearches = []
        if !options.mock { UserDefaults.standard.removeObject(forKey: Keys.recentSearches) }
    }

    /// The page cache's key for a search; `searchAttempt` is in it, so Try Again under a search a service didn't answer
    /// asks again.
    func searchKey(_ query: String, scope: SearchScope) -> String { "search:\(scope.rawValue):\(query)#\(searchAttempt)" }

    /// Search results merged across services (`SearchMerge`): the services take turns, the same recording on several is
    /// one row. Cancelling the caller (a newer query replaced this one) cancels every provider's request too, and a
    /// cancelled search throws instead of returning. The services that didn't answer are in `searchMissing`, and such a
    /// search isn't kept in the page cache, so the same search later asks again.
    func search(_ query: String, scope: SearchScope) async throws -> SearchResults {
        let key = searchKey(query, scope: scope)
        let providers = suggestingProviders(.search)
        let tasks = providers.map { provider in Task { try await provider.search(query, scope: scope) } }
        return try await withTaskCancellationHandler {
            var answers: [SearchResults] = []
            var errors: [any Error] = []
            var missing: [ProviderID] = []
            for (provider, task) in zip(providers, tasks) {
                do {
                    answers.append(try await task.value)
                } catch {
                    errors.append(error)
                    missing.append(provider.id)
                }
            }
            try Task.checkCancellation()
            let merged = SearchMerge.merge(answers)
            if merged.isEmpty, let first = errors.first { throw first }
            YouTubePageCheck.tell(ifIn: errors)
            searchMissing[key] = missing.isEmpty ? nil : missing
            if !missing.isEmpty { incompleteLoads.insert(key) }
            return merged
        } onCancel: {
            for task in tasks { task.cancel() }
        }
    }

    func suggestions(_ query: String) async -> SearchSuggestions {
        guard let provider = (mainService.only ? suggestingProviders(.search) : browseProviders(.search)).first else { return SearchSuggestions() }
        return (try? await provider.richSearchSuggestions(query)) ?? SearchSuggestions()
    }

    // MARK: Lyrics

    /// What is known of the lyrics Songless finds by itself, or of the version the listener chose (`key`), as their
    /// source times them. What is shown is `cachedLyrics` (AppModel+Lyrics.swift).
    func peekLyrics(_ key: String) -> Lyrics?? { lyricsCache.peek(key) }

    /// The same, unless they only stand in for an answer that didn't come.
    func settledLyrics(_ key: String) -> Lyrics?? { lyricsStandIns.contains(key) ? nil : lyricsCache.value(for: key) }

    func rememberLyrics(_ answer: LyricsLookup.Answer, for key: String) {
        lyricsCache.set(answer.lyrics, for: key)
        if answer.isStandIn { lyricsStandIns.insert(key) } else { lyricsStandIns.remove(key) }
    }

    #if DEBUG
    /// `PerfSelfTest` gives a song realistic (long) lyrics.
    func seedLyricsForTesting(_ lyrics: Lyrics?, for track: Track) { lyricsCache.set(lyrics, for: track.id) }
    #endif

    /// The lyrics Songless finds by itself, as their source times them. `heard` false: for a download, so they aren't kept
    /// among the songs listened to, and nothing stands in for them.
    func foundLyrics(for track: Track, heard: Bool = true) async throws -> LyricsLookup.Answer {
        if let hit = settledLyrics(lyricsKey(track)) { return .init(hit) }
        if track.provider == .local { return noteLyrics(try await ownLyrics(for: track, renews: heard && !player.isPrivate, heard: heard), for: track) }
        let renews = heard && !player.isPrivate
        // What stands in for one of the listener's files is treated like the file: after Remove Match only its own words.
        let isForOwn = OwnShare.isOwnOrFor(track)
        if isForOwn, hasNoMatchOnPurpose(track.chosenID) {
            return noteLyrics(try await ownLyrics(for: track.chosen, renews: renews, heard: heard), for: track)
        }
        // Saved with a download: works offline and needs no lookup.
        if let saved = downloads.song(track), saved.lyricsSaved {
            return noteLyrics(.init(saved.lyrics), for: track)
        }
        guard let provider = provider(track.provider), provider.capabilities.contains(.lyrics) else {
            guard let kept = await lyricsTools.library.usable(track.id, choice: nil, renews: renews) else { return .init(nil) }
            return noteLyrics(.init(kept), for: track)
        }
        // Heard here before: kept on this iPhone. Else the service, and kept ones again when it can't be reached.
        let mayAsk = mayAskForLyrics(track), asks = mayAsk?() ?? true
        let answer: LyricsLookup.Answer
        do {
            answer = try await LyricsLookup.found(track.id, in: lyricsTools.library, renews: renews, standsIn: heard && asks) {
                try await OwnLookup.$mayAsk.withValue(mayAsk) { () async throws -> Lyrics? in
                    try await OwnLookup.check()
                    if let there = await SongPacks.askLyrics(packs, track.id, choice: nil) {
                        if heard { keepLyrics(there.lyrics, of: track, at: there.at) }
                        return there.lyrics
                    }
                    let lyrics = try await askForLyrics(track, provider)
                    if heard { keepLyrics(lyrics, of: track) }
                    return lyrics
                }
            }
        } catch is OwnLookup.Ended {
            // The service wasn't to be asked: what the file itself would show (with only Look Up Online off the listener's
            // other devices are asked for that), else what is kept of any age. It is asked the next time.
            let file = try await ownLyrics(for: track.chosen, renews: renews, heard: heard)
            let kept = heard && file.isStandIn ? await lyricsTools.library.standIn(track.id, renews: renews) : nil
            answer = .init(kept ?? file.lyrics, isStandIn: true)
        }
        // The match was removed meanwhile.
        if isForOwn, hasNoMatchOnPurpose(track.chosenID) { return try await foundLyrics(for: track, heard: heard) }
        return noteLyrics(answer, for: track)
    }

    private func askForLyrics(_ track: Track, _ provider: any MusicProvider) async throws -> Lyrics? {
        // One request per song: the pane opening while Now Playing's prefetch runs waits for that one. The request
        // is cancelled once every caller waiting on it is cancelled (skipping songs quickly), so abandoned songs
        // don't keep fetching.
        let id = lyricsKey(track)
        let request: LyricsRequest
        if let running = lyricsInflight[id], !running.task.isCancelled {
            request = running
        } else {
            request = LyricsRequest(task: Task { try await provider.lyrics(for: track) })
            lyricsInflight[id] = request
        }
        request.waiters += 1
        defer {
            request.waiters -= 1
            if request.waiters == 0, lyricsInflight[id] === request { lyricsInflight[id] = nil }
        }
        return try await withTaskCancellationHandler {
            try await request.task.value
        } onCancel: {
            Task { @MainActor in request.waiterCancelled() }
        }
    }

    /// Whether lyrics can be looked for at all: at its service, or for an own song in the file and at LRCLIB.
    func hasLyricsSource(_ track: Track) -> Bool { track.provider == .local || can(.lyrics, track.provider) }

    /// What was found goes: it is looked for again when it is next needed.
    func forgetLyrics(of track: Track) {
        // Also those of what stands in for it (`lyricsKey`).
        func isIts(_ key: String) -> Bool { key == track.id || key.hasSuffix("|" + track.id) }
        lyricsCache.removeAll { isIts($0) }
        lyricsStandIns = lyricsStandIns.filter { !isIts($0) }
        tracksWithoutLyrics = tracksWithoutLyrics.filter { !isIts($0) }
        lyricsRevision += 1
    }

    private func noteLyrics(_ answer: LyricsLookup.Answer, for track: Track) -> LyricsLookup.Answer {
        let key = lyricsKey(track)
        rememberLyrics(answer, for: key)
        // Observed by Now Playing's lyrics button (crossed out when a song has none). What only stands in for an answer doesn't
        // say that, unless Look Up Online is off: then nothing else will come.
        let isLasting = !answer.isStandIn || (OwnShare.isOwnOrFor(track) && !own.looksUp)
        if isLasting, answer.lyrics?.lines.isEmpty ?? true { tracksWithoutLyrics.insert(key) } else { tracksWithoutLyrics.remove(key) }
        return answer
    }

    /// A lyrics request shared by everyone waiting for the same song.
    @MainActor private final class LyricsRequest {
        let task: Task<Lyrics?, any Error>
        var waiters = 0
        private var cancelled = 0
        init(task: Task<Lyrics?, any Error>) { self.task = task }
        func waiterCancelled() {
            cancelled += 1
            if cancelled >= waiters { task.cancel() }
        }
    }

    /// Fetches the song's lyrics ahead of time (Now Playing calls it when it opens and when the song changes), so
    /// opening the lyrics shows them on the first frame instead of a spinner that swaps mid-transition.
    func prefetchLyrics(_ track: Track) async {
        guard hasLyricsSource(track), !knowsLyrics(track) else { return }
        _ = try? await lyrics(for: track)
    }

    /// A Private Session ended while one of the listener's files (or what stands in for it) is on: lyrics that only stood in
    /// for an answer are asked for now. Lines that show stay until it comes.
    func askLyricsAgain(_ track: Track) {
        guard !isPrivateNow, !knowsLyrics(track) else { return }
        // Forgotten, or not there yet: only an open view asks.
        guard cachedLyrics(track) != nil else {
            lyricsRevision += 1
            return
        }
        // Nothing to show: it goes, so an open view loads, and says so when that fails.
        for key in [lyricsKey(track), lyricsID(track)] where lyricsStandIns.contains(key) {
            if let lines = (peekLyrics(key) ?? nil)?.lines, !lines.isEmpty { continue }
            lyricsStandIns.remove(key)
            lyricsCache.removeAll { $0 == key }
        }
        Task {
            await prefetchLyrics(track)
            if shownSong?.id == track.id { lyricsRevision += 1 }
        }
    }

    // MARK: Feedback

    func show(_ toast: Toast, seconds: Double = 2) {
        // Time to reach Undo, and to read a longer text (an error); with VoiceOver, which reads it out, more.
        var seconds = toast.undo == nil ? seconds : max(seconds, 5)
        seconds = max(seconds, min(8, Double(toast.text.count) / 15))
        if UIAccessibility.isVoiceOverRunning {
            seconds = max(seconds, 7)
            UIAccessibility.post(notification: .announcement, argument: toast.text)
        }
        self.toast = toast
        let id = toast.id
        Task {
            try? await Task.sleep(for: .seconds(seconds))
            if self.toast?.id == id { self.toast = nil }
        }
    }

    /// Copy Link: the page as a URL and as plain text, so it pastes into a message as a link and into any text field.
    func copyLink(_ url: URL) {
        UIPasteboard.general.items = [["public.url": url, "public.utf8-plain-text": url.absoluteString]]
        UINotificationFeedbackGenerator().notificationOccurred(.success)
        show(Toast(text: String(localized: "Link Copied", bundle: .app), symbol: "link"))
    }

    func report(_ error: any Error) {
        guard !(error is CancellationError) else { return }
        show(Toast(text: error.localizedDescription, symbol: "exclamationmark.triangle.fill"), seconds: 5)
    }
}

/// Loaded pages, so Back and tab switches are instant. Keeps the 120 most recently used; a memory warning empties it.
final class PageCache {
    private var store = LRUCache<String, (value: Any, date: Date)>(limit: 120)

    func value<T>(for key: String) -> (value: T, date: Date)? {
        guard let entry = store.value(for: key), let value = entry.value as? T else { return nil }
        return (value, entry.date)
    }

    func set(_ value: Any, for key: String) { store.set((value, Date()), for: key) }
    func invalidate(prefix: String) { store.removeAll { $0.hasPrefix(prefix) } }
    func removeAll() { store.removeAll() }
}

/// A small least-recently-used cache. `value(for:)` and `set` mark a key as used; past `limit`, the oldest goes.
struct LRUCache<Key: Hashable, Value> {
    let limit: Int
    private var values: [Key: Value] = [:]
    /// Keys, least recently used first.
    private var order: [Key] = []

    init(limit: Int) { self.limit = limit }

    var count: Int { values.count }

    /// Reads without marking the key as used (for view bodies).
    func peek(_ key: Key) -> Value? { values[key] }

    mutating func value(for key: Key) -> Value? {
        guard let value = values[key] else { return nil }
        touch(key)
        return value
    }

    mutating func set(_ value: Value, for key: Key) {
        if values.updateValue(value, forKey: key) == nil { order.append(key) } else { touch(key) }
        while order.count > limit { values.removeValue(forKey: order.removeFirst()) }
    }

    mutating func removeAll(where shouldRemove: (Key) -> Bool) {
        order.removeAll(where: shouldRemove)
        values = values.filter { !shouldRemove($0.key) }
    }

    mutating func removeAll() {
        values.removeAll()
        order.removeAll()
    }

    private mutating func touch(_ key: Key) {
        if let i = order.firstIndex(of: key) { order.remove(at: i) }
        order.append(key)
    }
}

/// Places other features plug into without editing the core screens.
///
/// - `urlHandlers`: tried in order for `openmusic://` links; return true to claim the link.
@MainActor
@Observable
final class AppExtensions {
    @ObservationIgnored var urlHandlers: [@MainActor (URL) -> Bool] = []
}

/// Launch arguments, so `simctl launch <udid> dev.openmusic.OpenMusicMobile -OpenMusicMock YES -OpenMusicScreen album` works.
/// All of them are Debug builds only: read from the command line, never from saved defaults, and compiled out of
/// Release builds, where every option keeps its default (real providers, no test code).
/// - `OpenMusicMock`: sample data, no network. `demo` instead of `YES`: real chart albums and covers, signed in as a
///   made-up listener, for screenshots (`scripts/demo-shots.sh`); `OpenMusicDemoArt <dir>` names the downloaded covers.
/// - `OpenMusicSignedOut`: with mock, YouTube Music starts signed out.
/// - `OpenMusicScreen`: open one screen for a screenshot (see `SnapshotDriver`).
/// - `OpenMusicSelfTest`: `live` runs the live YouTube Music check (see `SelfTest`); `perf`, with mock, records frame
///   timings for the main transitions (see `PerfSelfTest`).
/// - `OpenMusicOpenURL`: Debug builds only. Opens this `openmusic://` link at once, before launch finished (as a cold
///   start from a link does).
struct LaunchOptions {
    var mock = false
    var demo = false
    var demoArt: URL?
    var signedOut = false
    var screen: String?
    var selfTest: String?
    var openURL: URL?

    static var current: LaunchOptions {
        var options = LaunchOptions()
        #if DEBUG
        let arguments = ProcessInfo.processInfo.arguments
        let flag = { (name: String) in argument(name, in: arguments).map { ["yes", "1", "true"].contains($0.lowercased()) } ?? false }
        options.mock = flag("Mock") || argument("Mock", in: arguments) == "demo"
        options.demo = argument("Mock", in: arguments) == "demo"
        options.demoArt = argument("DemoArt", in: arguments).map { URL(fileURLWithPath: $0, isDirectory: true) }
        options.signedOut = flag("SignedOut")
        options.screen = argument("Screen", in: arguments)
        options.selfTest = argument("SelfTest", in: arguments)
        options.openURL = argument("OpenURL", in: arguments).flatMap(URL.init(string:))
        #endif
        return options
    }

    /// The value after `-OpenMusic<name>` (or the older `-Medley<name>`) on the command line.
    static func argument(_ name: String, in arguments: [String]) -> String? {
        LaunchEnvironment.argument(name, in: arguments)
    }

    var isSnapshot: Bool { screen != nil }
}

/// The "New Playlist" sheet: what to put in the playlist once it is named.
struct MixPrompt: Identifiable {
    let id = UUID()
    var item: MediaItem?
    /// Songs picked one by one, instead of an item.
    var tracks: [Track] = []
}
