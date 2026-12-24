import Foundation
import OpenMusicCore

/// What the songless:// links and the Siri actions do (`SonglessCommand`, iOS/OpenMusic/Intents): the same code, so a
/// shortcut and a spoken request never differ. Windows: ShellPage.Commands.cs.
extension AppModel {
    /// The app's one model: Siri can start the app in the background, where no window asks for it.
    static let shared = AppModel()

    /// What a command did, for a toast or for Siri to say.
    struct CommandAnswer {
        var text: String
        var symbol = "checkmark.circle.fill"
        var worked = true

        static func failed(_ text: String, symbol: String = "exclamationmark.triangle.fill") -> CommandAnswer {
            CommandAnswer(text: text, symbol: symbol, worked: false)
        }
    }

    /// Starts the app once, whoever asks first: its window or Siri.
    func launchOnce() async {
        if launching == nil { launching = Task { await launch() } }
        await launching?.value
    }

    /// Returns once songs can play (the queue is back, the saved sign-ins are in place).
    func readyToPlay() async {
        guard !isReadyToPlay else { return }
        if launching == nil { launching = Task { await launch() } }
        await withCheckedContinuation { waitingForPlayer.append($0) }
    }

    /// A songless:// link. False when the link rules decide (a service's link in open?url=).
    func handle(_ command: SonglessCommand) -> Bool {
        switch command {
        case .control(.play): player.resume()
        case .control(.pause): player.pause()
        case .control(.toggle): player.togglePlayPause()
        case .control(.next): player.next()
        case .control(.previous): player.previous()
        case .like:
            if let track = player.current, !isLiked(track) { toggleLike(track) }
        case .playlist(let name, let shuffle):
            if let index = SonglessCommand.match(name, in: mixes.mixes.map(\.title)) {
                play(mixes.mixes[index], shuffled: shuffle)
            } else {
                show(Toast(text: String(localized: "No Songless playlist called “\(name)”", bundle: .app), symbol: "music.note.list"))
            }
        case .open:
            return false
        case .search(let words):
            closeCovers()
            tab = .search
            submitSearch(words)
        default:
            Task {
                let before = toast?.id
                say(await run(command), since: before)
            }
        }
        return true
    }

    /// Tells what a command did. `before` is the toast from before it ran: a queue it replaced can be taken back for a few
    /// seconds, and that offer stays.
    func say(_ answer: CommandAnswer?, since before: UUID?) {
        guard let answer else { return }
        if answer.worked, let toast, toast.undo != nil, toast.id != before { return }
        show(Toast(text: answer.text, symbol: answer.symbol), seconds: answer.worked ? 2 : 4)
    }

    /// A button of the widget or Control Center (`ControlCenterIntent`). iOS runs it in the background, also with the
    /// iPhone locked, and puts the app to sleep again soon after it returns; so like Siri's actions it returns once a song
    /// it starts sounds, and a Like once the service has it. What changed is on the widget by then: WidgetKit draws it anew
    /// as the action ends, and a Pause that still showed Play would be tapped again.
    func runFromButton(_ command: SonglessCommand) async {
        await StartsHere.$isOn.withValue(true) { await runButton(command) }
    }

    private func runButton(_ command: SonglessCommand) async {
        await readyToPlay()
        let wasPlaying = player.isPlaying
        switch command {
        case .like:
            if let track = player.current, canLike(track), !isLiked(track) { _ = await toggleLike(track)?.value }
        case .control, .playlist, .open, .search:
            _ = handle(command)
        default:
            let before = toast?.id
            say(await run(command), since: before)
        }
        if command.startsMusic(wasPlaying: wasPlaying), player.current != nil { await Siri.waitForSound() }
        showOnWidgetNow()
    }

    /// Does what the command says and tells what happened; nil when something else was chosen meanwhile.
    func run(_ command: SonglessCommand) async -> CommandAnswer? {
        switch command {
        case .sleep(let length): return setSleep(length)
        case .liked(let shuffle): return await playLiked(shuffled: shuffle)
        case .downloads(let shuffle): return playDownloads(shuffled: shuffle)
        case .radio:
            guard let track = player.current else { return .failed(String(localized: "Nothing is playing", bundle: .app), symbol: "music.note") }
            return await playRadio(from: track)
        case .shuffle(let wanted):
            player.shuffleMode = switch wanted {
            case .on: .on
            case .off: .off
            case .discover: .discover
            case .toggle: player.shuffleMode == .off ? .on : .off
            }
            return switch player.shuffleMode {
            case .off: CommandAnswer(text: String(localized: "Shuffle Off", bundle: .app), symbol: "arrow.right")
            case .on: CommandAnswer(text: String(localized: "Shuffle On", bundle: .app), symbol: "shuffle")
            case .discover: CommandAnswer(text: player.discoverRests ? String(localized: "Shuffle & Discover: rests while the playlist repeats", bundle: .app)
                : String(localized: "Shuffle & Discover", bundle: .app), symbol: "sparkles")
            }
        case .repeating(let wanted):
            player.repeatMode = switch wanted {
            case .off: .off
            case .all: .all
            case .one: .one
            case .toggle: player.repeatMode == .off ? .all : player.repeatMode == .all ? .one : .off
            }
            return switch player.repeatMode {
            case .off: CommandAnswer(text: String(localized: "Repeat Off", bundle: .app), symbol: "repeat")
            case .all: CommandAnswer(text: String(localized: "Repeat All", bundle: .app), symbol: "repeat")
            case .one: CommandAnswer(text: String(localized: "Repeat One", bundle: .app), symbol: "repeat.1")
            }
        case .flow(let wanted):
            let settings = playback.settings
            if wanted.isOn(now: settings.flow) { settings.pick(.flow) } else { settings.flow = false }
            return CommandAnswer(text: settings.flow ? String(localized: "Flow On", bundle: .app) : String(localized: "Flow Off", bundle: .app),
                                 symbol: "arrow.triangle.merge")
        case .privateSession(let wanted, let hours): return setPrivate(wanted, hours: hours)
        case .mix(let name, let service, let shuffle): return await playMix(name, service: service, shuffled: shuffle)
        case .playSearch(let words):
            if let link = ServiceLink.find(in: words) {
                open(link: link)
                return nil
            }
            guard let request = MusicRequest(words) else { return nil }
            return await play(request)
        case .autoMode:
            openAutoModeFromLink()
            return nil
        case .yourMix(let shuffle): return playYourMix(shuffled: shuffle)
        case .continueListening: return await suggestions.continueNewest()
        case .control, .like, .playlist, .open, .search:
            _ = handle(command)
            return nil
        }
    }

    // MARK: Switches

    private func setSleep(_ length: SonglessCommand.Sleep) -> CommandAnswer {
        switch length {
        case .minutes(let minutes): player.setSleepTimer(minutes: minutes)
        case .lastLength: player.setSleepTimer(minutes: Double(playback.settings.sleepTimerMinutes))
        case .endOfSong:
            guard player.current != nil else {
                return .failed(String(localized: "Nothing is playing", bundle: .app), symbol: "moon.zzz.fill")
            }
            player.setSleepTimerEndOfTrack()
        case .off: player.cancelSleepTimer()
        }
        let text = switch player.sleepTimer {
        case .off: String(localized: "Sleep timer off", bundle: .app)
        case .endOfTrack: String(localized: "Music stops when this song ends.", bundle: .app)
        case .endOfList: String(localized: "Music stops when the playlist or album ends.", bundle: .app)
        case .at(let date): String(localized: "Music stops at \(date.formatted(Date.FormatStyle(date: .omitted, time: .shortened, locale: AppLanguage.locale))).", bundle: .app)
        }
        return CommandAnswer(text: text, symbol: "moon.zzz.fill")
    }

    private func setPrivate(_ wanted: SonglessCommand.Switch, hours: Double?) -> CommandAnswer {
        if !wanted.isOn(now: privateSession.isOn) {
            privateSession.stop()
        } else if let hours {
            privateSession.start(until: Date().addingTimeInterval(hours * 3600))
        } else if !privateSession.isOn {
            privateSession.start(.untilOff)
        }
        return CommandAnswer(text: privateSession.isOn ? String(localized: "Private Session on", bundle: .app) : String(localized: "Private Session off", bundle: .app),
                             symbol: privateSession.isOn ? "eye.slash.fill" : "eye.fill")
    }

    // MARK: Playing

    /// The liked songs of every signed-in service: the lists kept on this iPhone, at once and also without a connection.
    /// A service whose list isn't known yet starts with its first page, and the rest follows while it plays.
    func playLiked(shuffled: Bool) async -> CommandAnswer? {
        let ticket = takePlayTicket()
        await likedSongs.restored()
        let known = LikedStart(libraryProviders.filter { $0.capabilities.contains(.like) }.map {
            (id: $0.id, songs: likedSongs.tracks($0.id), isComplete: likedSongs.isComplete($0.id))
        }, online: downloads.isOnline)
        var songs = known.songs
        var continuations: [ProviderID: String] = [:]
        var failure: (any Error)?
        if !known.ask.isEmpty {
            await withLoadingHint(ticket) {
                let asks = known.ask.compactMap { provider($0) }.map { service in
                    (service.id, Task { try await service.library(.likedSongs, continuation: nil) })
                }
                for (id, ask) in asks {
                    do {
                        let page = try await ask.value
                        for case .track(let track) in page.items { songs.append(track) }
                        continuations[id] = page.continuation
                    } catch {
                        failure = failure ?? error
                        songs += likedSongs.tracks(id)
                    }
                }
            }
        }
        songs = await onceEach(songs)
        guard isCurrent(ticket) else { return nil }
        guard songs.contains(where: \.isPlayable) else {
            if let failure { return .failed(failure.localizedDescription) }
            if known.isCutOff { return .failed(String(localized: "You're Offline", bundle: .app), symbol: "wifi.slash") }
            return .failed(String(localized: "No Liked Songs", bundle: .app), symbol: "heart")
        }
        let title = String(localized: "Liked Songs", bundle: .app)
        let context = PlaybackContext(kind: .likedSongs, title: title)
        play(songs, shuffled: shuffled, from: context)
        if !continuations.isEmpty {
            let generation = playGeneration
            Task { [songs, continuations] in
                guard generation == playGeneration else { return }
                await appendLibraryPages(after: songs, kind: .likedSongs, context: context, continuations: continuations, maxPages: 50)
            }
        }
        return playing(title)
    }

    /// The liked songs of several services with each song once, as Liked Songs shows them; offline the downloaded copy goes
    /// first. `song`, where the list goes on, stays the copy it is.
    func onceEach(_ songs: [Track], keeping song: Track? = nil) async -> [Track] {
        guard let service = songs.first?.provider, songs.contains(where: { $0.provider != service }) else { return songs }
        let main = mainService, elsewhere = playingElsewhere(songs), kept = song?.settingsID
        let offline = downloads.isOffline, saved = offline ? downloads.downloadedIDs : []
        return await Task.detached(priority: .userInitiated) {
            SameSongs.oneRow(songs) {
                ($0.id == kept ? 32 : 0)
                    + main.rowWorth($0, playsElsewhere: elsewhere.contains($0.id), isDownloaded: saved.contains($0.id), isOffline: offline)
            }
        }.value
    }

    /// The ids of the songs another service's copy plays for here.
    func playingElsewhere(_ songs: [Track]) -> Set<String> {
        Set(songs.filter { player.playsElsewhere?($0) == true }.map(\.id))
    }

    /// Songs like this one. As `startRadio`, but it returns once they play and says whether it worked.
    private func playRadio(from track: Track) async -> CommandAnswer? {
        guard provider(track.provider) != nil else {
            return .failed(String(localized: "\(track.provider.displayName) isn't set up.", bundle: .app))
        }
        let ticket = takePlayTicket()
        do {
            let tracks = try await withLoadingHint(ticket) { try await player.station(for: track) }
            guard isCurrent(ticket) else { return nil }
            let blocks = suggestions.blocks
            play([track] + tracks.filter { $0.id != track.id && !blocks.blocks($0) }, from: .radio(title: track.title, seedID: track.providerID, provider: track.provider))
            return CommandAnswer(text: String(localized: "Radio from “\(track.displayTitle)”", bundle: .app), symbol: "dot.radiowaves.left.and.right")
        } catch {
            guard isCurrent(ticket), !(error is CancellationError) else { return nil }
            return .failed(error.localizedDescription)
        }
    }

    /// Today's mix, or the last one there is.
    func playYourMix(shuffled: Bool) -> CommandAnswer {
        guard let mix = suggestions.mix else { return .failed(String(localized: "There is no mix for today yet", bundle: .app), symbol: "music.note.list") }
        suggestions.playMix(shuffled: shuffled)
        return playing(mix.context.title)
    }

    /// Everything downloaded: also without a connection.
    func playDownloads(shuffled: Bool) -> CommandAnswer {
        let songs = DownloadStore.shared.all.map(\.track)
        guard !songs.isEmpty else { return .failed(String(localized: "No Downloads", bundle: .app), symbol: "arrow.down.circle") }
        let title = String(localized: "Downloads", bundle: .app)
        play(songs, shuffled: shuffled, from: PlaybackContext(kind: .library, id: "downloads", title: title))
        return playing(title)
    }

    /// A playlist by its name: Songless playlists first (without a service), then the listener's own on the services, then
    /// the ones Home showed last ("Discover Weekly", a daily mix).
    func playMix(_ name: String, service: ProviderID?, shuffled: Bool) async -> CommandAnswer? {
        if service == nil, let index = SonglessCommand.match(name, in: mixes.mixes.map(\.title)) {
            return play(own: mixes.mixes[index], shuffled: shuffled)
        }
        let ticket = takePlayTicket()
        let wanted: Playlist? = await withLoadingHint(ticket) {
            var known: [Playlist] = []
            for provider in libraryProviders where service == nil || provider.id == service {
                known += await libraryPlaylists(provider)
            }
            func add(_ home: [Shelf]) {
                for case .playlist(let p) in home.flatMap(\.items) where service == nil || p.provider == service { known.append(p) }
            }
            let shown: [Shelf]? = cachedValue("home")
            add(shown ?? [])
            var index = SonglessCommand.match(name, in: known.map(\.title))
            // A link that starts the app is here before Home has loaded.
            if index == nil, shown == nil, isCurrent(ticket), let home = try? await loadShelves(self, .home) {
                add(home)
                index = SonglessCommand.match(name, in: known.map(\.title))
            }
            return index.map { known[$0] }
        }
        guard isCurrent(ticket) else { return nil }
        guard let wanted else {
            return .failed(String(localized: "No playlist called “\(name)”", bundle: .app), symbol: "music.note.list")
        }
        return await start(.playlist(wanted), shuffled: shuffled)
    }

    func play(own mix: Mix, shuffled: Bool) -> CommandAnswer {
        guard mix.tracks.contains(where: \.isPlayable) else {
            return .failed(String(localized: "This playlist is empty", bundle: .app), symbol: "music.note.list")
        }
        play(mix, shuffled: shuffled)
        return playing(mix.title)
    }

    /// The service's playlists in the listener's library, kept like a page.
    func libraryPlaylists(_ provider: any MusicProvider) async -> [Playlist] {
        let found: [Playlist]? = try? await cached("library:names:\(provider.id.rawValue)") {
            var found: [Playlist] = []
            var continuation: String?
            var pages = 0
            repeat {
                let page = try await provider.library(.playlists, continuation: continuation)
                for case .playlist(let p) in page.items { found.append(p) }
                continuation = page.continuation
                pages += 1
            } while continuation != nil && pages < 5
            return found
        }
        return found ?? []
    }

    /// Plays what fits the request best: a Songless playlist of that name, or the best the services find.
    func play(_ request: MusicRequest) async -> CommandAnswer? {
        switch request.kind {
        case .liked: return await playLiked(shuffled: true)
        case .downloads: return playDownloads(shuffled: true)
        case .anything: return await playAnything()
        default: break
        }
        // An own playlist of exactly that name: nothing has to be searched.
        let own = mixes.mixes.filter { $0.tracks.contains(where: \.isPlayable) }
        let whole = SongMatching.normalize(request.words), name = SongMatching.normalize(request.name)
        if let mix = own.first(where: {
            let title = SongMatching.normalize($0.title)
            return !title.isEmpty && (title == whole || (request.kind == .playlist && title == name))
        }) {
            return play(own: mix, shuffled: player.shuffleMode != .off)
        }
        // Songless's own lists by their names.
        if suggestions.mix != nil, whole == SongMatching.normalize(String(localized: "Your Mix", bundle: .app)) {
            return playYourMix(shuffled: player.shuffleMode != .off)
        }
        if whole == SongMatching.normalize(String(localized: "Continue Listening", bundle: .app)) { return await suggestions.continueNewest() }
        let ticket = takePlayTicket()
        do {
            let found = try await withLoadingHint(ticket) { try await search(request.query, scope: .all) }
            guard isCurrent(ticket) else { return nil }
            var items: [MediaItem] = found.top.map { [$0] } ?? []
            let tops = items.count
            items += found.tracks.filter(\.isPlayable).map(MediaItem.track)
            items += found.artists.map(MediaItem.artist)
            items += found.albums.map(MediaItem.album)
            items += found.playlists.map(MediaItem.playlist)
            let candidates = items.enumerated().map { Self.candidate($1, top: $0 < tops) }
                + own.map { MusicRequest.Candidate(kind: .playlist, title: $0.title, isOwn: true) }
            guard let best = request.best(of: candidates) else {
                return .failed(String(localized: "Nothing found for “\(request.words)”", bundle: .app), symbol: "magnifyingglass")
            }
            return best < items.count ? await start(items[best], shuffled: false) : play(own: own[best - items.count], shuffled: false)
        } catch {
            guard isCurrent(ticket), !(error is CancellationError) else { return nil }
            return .failed(error.localizedDescription)
        }
    }

    /// "Play something": goes on with the queue, else the liked songs, else the downloads, shuffled.
    func playAnything() async -> CommandAnswer? {
        if let track = player.current {
            resumeQueue()
            return playing(track.displayTitle)
        }
        if !libraryProviders.isEmpty, downloads.isOnline, let answer = await playLiked(shuffled: true), answer.worked { return answer }
        return playDownloads(shuffled: true)
    }

    /// Loads an item's songs and plays them; what failed is in the answer instead of a toast.
    func start(_ item: MediaItem, shuffled: Bool) async -> CommandAnswer? {
        guard let provider = provider(item.provider) else { return .failed(String(localized: "\(item.provider.displayName) isn't set up.", bundle: .app)) }
        let ticket = takePlayTicket()
        let nothing = CommandAnswer.failed(String(localized: "Nothing found for “\(item.title)”", bundle: .app), symbol: "magnifyingglass")
        do {
            switch item {
            case .track(let track):
                play([track], from: nil)
                let artists = track.artistLine
                return playing(artists.isEmpty ? track.displayTitle : "\(track.displayTitle) – \(artists)")
            case .playlist(let p):
                let detail: PlaylistDetail = try await withLoadingHint(ticket) {
                    try await cached("playlist:\(p.id)") { try await keptPlaylist(p.providerID, from: provider) }
                }
                guard isCurrent(ticket) else { return nil }
                guard detail.tracks.contains(where: \.isPlayable) else { return nothing }
                let playlist = p.title.isEmpty ? detail.playlist : p
                // Shuffled, all of it loads first; in order, it plays at once and the rest follows.
                if shuffled {
                    await playPlaylist(detail.tracks, continuation: detail.continuation, playlist: playlist, shuffled: true, ticket: ticket)
                } else {
                    play(detail.tracks, shuffled: false, from: .playlist(playlist))
                    if let next = detail.continuation {
                        let generation = playGeneration
                        Task {
                            guard generation == playGeneration else { return }
                            await appendPlaylistPages(after: detail.tracks, continuation: next, playlist: playlist)
                        }
                    }
                }
                return playing(playlist.title)
            case .album(let a):
                let detail: AlbumDetail = try await withLoadingHint(ticket) {
                    try await cached("album:\(a.id)") { try await keptAlbum(a.providerID, from: provider) }
                }
                guard isCurrent(ticket) else { return nil }
                guard detail.tracks.contains(where: \.isPlayable) else { return nothing }
                let album = a.title.isEmpty ? detail.album : a
                play(detail.tracks, shuffled: shuffled, from: .album(album))
                return playing(album.title)
            case .artist(let a):
                let detail: ArtistDetail = try await withLoadingHint(ticket) {
                    try await cached("artist:\(a.id)") { try await provider.artist(id: a.providerID) }
                }
                guard isCurrent(ticket) else { return nil }
                guard detail.topTracks.contains(where: \.isPlayable) else { return nothing }
                let artist = a.name.isEmpty ? detail.artist : a
                play(detail.topTracks, shuffled: shuffled, from: .artist(artist))
                return playing(artist.name)
            }
        } catch {
            guard isCurrent(ticket), !(error is CancellationError) else { return nil }
            return .failed(error.localizedDescription)
        }
    }

    private func playing(_ what: String) -> CommandAnswer {
        CommandAnswer(text: String(localized: "Playing \(what)", bundle: .app), symbol: "play.fill")
    }

    private static func candidate(_ item: MediaItem, top: Bool) -> MusicRequest.Candidate {
        switch item {
        case .track(let t): .init(kind: .song, title: t.displayTitle, artists: t.artistLine, isTop: top)
        case .album(let a): .init(kind: .album, title: a.title, artists: a.artistLine, isTop: top)
        case .artist(let a): .init(kind: .artist, title: a.name, isTop: top)
        case .playlist(let p): .init(kind: .playlist, title: p.title, artists: p.owner ?? "", isTop: top)
        }
    }
}

extension SonglessCommand.Switch {
    func isOn(now: Bool) -> Bool {
        switch self {
        case .on: true
        case .off: false
        case .toggle: !now
        }
    }
}
