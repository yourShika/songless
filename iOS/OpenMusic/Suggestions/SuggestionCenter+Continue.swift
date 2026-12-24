import Foundation
import OpenMusicCore

/// A place to go on from, as Home shows it.
struct ContinuePlace: Identifiable, Equatable {
    enum Start: Equatable {
        /// The queue in the player.
        case player
        /// An earlier queue.
        case queue(UUID)
        /// An album or a playlist of the history.
        case list(PlaybackContext)
        /// A pinned Songless playlist, from its start.
        case pinned(UUID)
    }

    var start: Start
    var list: PlaybackContext?
    var song: Track
    /// The song's place in the queue, and its songs.
    var place = 0
    var count = 0

    var id: String {
        switch start {
        case .player: "player"
        case .queue(let id): id.uuidString
        case .pinned(let id): "pinned|" + id.uuidString
        case .list(let list): "\(list.kind.rawValue)|\(list.provider?.rawValue ?? "")|\(list.id ?? "")"
        }
    }

    /// The album, playlist or radio, else the song.
    var title: String {
        guard let list, !list.title.isEmpty else { return song.displayTitle }
        return switch list.kind {
        case .likedSongs: String(localized: "Liked Songs", bundle: .app)
        case .radio: list.title.hasSuffix("Radio") ? list.title : String(localized: "\(TitleNoise.display(list.title)) Radio", bundle: .app)
        default: list.title
        }
    }

    /// The song it goes on with and where: "Blinding Lights · 3 of 24". A pinned playlist says so:
    /// "Pinned · 24 songs".
    var detail: String {
        if case .pinned = start {
            return String(localized: "Pinned", bundle: .app) + " · "
                + (count == 1 ? String(localized: "1 song", bundle: .app) : String(localized: "\(count) songs", bundle: .app))
        }
        var parts = [list.map { !$0.title.isEmpty } == true ? song.displayTitle : song.artistLine]
        if count > 1 {
            parts.append(String(localized: "\(place) of \(count)", bundle: .app))
        }
        return parts.filter { !$0.isEmpty }.joined(separator: " · ")
    }
}

/// Continue Listening: the queue in the player, the earlier queues, the albums and playlists of the history, and the pinned
/// Songless playlists. Nothing is stored for it and nothing asked of a service until one is chosen. Windows:
/// SuggestionCenter.Continue.cs.
extension SuggestionCenter {
    /// Three columns of two on Home, and up to `ContinueListening.limit` with the pinned playlists.
    static let placesOnHome = 6

    /// Works out Home's places again, once for a burst of changes.
    func refreshPlaces() {
        guard !placesDue else { return }
        placesDue = true
        Task {
            try? await Task.sleep(for: .milliseconds(200))
            placesDue = false
            let now = showsContinue ? findPlaces(limit: Self.placesOnHome, withPinned: true) : []
            if places != now { places = now }
        }
    }

    /// The places, the player's first, then newest first, then the pinned playlists. Offline only what plays from the
    /// downloads.
    func findPlaces(limit: Int, withPinned: Bool = false) -> [ContinuePlace] {
        guard let model else { return [] }
        let player = model.player, downloads = model.downloads
        let offline = downloads.isOffline
        func isReachable(_ song: Track) -> Bool { !offline || model.playsOffline(song) }
        var places: [(place: ContinueListening.Place, shown: ContinuePlace)] = []

        if let index = player.currentIndex, let now = player.currentEntry, !player.isQueuePrivate, isReachable(now.track) {
            let context = now.context.flatMap { $0.kind == .autoplay ? nil : $0 }
            // Autoplay goes on after the album or playlist: that one is over.
            if now.isAutoplay, let list = Self.list(of: player.queue.last { !$0.isAutoplay }?.context) {
                places.append((.init(kind: .over, list: list, at: Date()), ContinuePlace(start: .player, song: now.track)))
            }
            places.append((.init(kind: .now, list: Self.list(of: context), at: Date(), song: now.track),
                           Self.shown(.player, context, now.track, place: index + 1, count: player.queue.count)))
        }
        for kept in player.earlierQueues {
            guard let at = kept.current else { continue }
            var source = kept.source
            let end = ContinueListening.end(isAutoplay: at.isAutoplay, isLast: !kept.queue.dropFirst(kept.currentIndex + 1).contains { !$0.isAutoplay },
                                            position: kept.position, length: at.track.duration)
            if end != .none {
                places.append((.init(kind: .over, list: Self.list(of: source), at: kept.savedAt), ContinuePlace(start: .queue(kept.id), song: at.track)))
                source = nil
            }
            guard end != .finished, isReachable(at.track) else { continue }
            places.append((.init(kind: .queue, list: Self.list(of: source), at: kept.savedAt, song: at.track),
                           Self.shown(.queue(kept.id), source, at.track, place: kept.currentIndex + 1, count: kept.queue.count)))
        }
        for played in player.listeningHistory {
            guard let list = played.context, canOpen(list, at: played.track, offline: offline) else { continue }
            places.append((.init(kind: .history, list: Self.list(of: list), at: played.playedAt, song: played.track),
                           ContinuePlace(start: .list(list), list: list, song: played.track)))
        }
        for mix in withPinned ? model.mixes.sorted.filter({ $0.pinned != nil }) : [] {
            guard let first = mix.tracks.first(where: { $0.isPlayable && isReachable($0) }) else { continue }
            places.append((.init(kind: .pinned, list: Self.list(of: mix.context), at: Date()),
                           ContinuePlace(start: .pinned(mix.id), list: mix.context, song: first, count: mix.tracks.count)))
        }
        return ContinueListening.pick(places.map(\.place), now: Date(), limit: limit).map { places[$0].shown }
    }

    /// The song plays from its beginning (the listener's wish), so the card says where it is in the queue, not what is left.
    private static func shown(_ start: ContinuePlace.Start, _ list: PlaybackContext?, _ song: Track, place: Int, count: Int) -> ContinuePlace {
        ContinuePlace(start: start, list: list, song: song, place: place, count: count)
    }

    /// What tells one album or playlist from another, whichever way it was started. Nil: in none (a search, the library, an
    /// artist's songs).
    private static func list(of context: PlaybackContext?) -> String? {
        guard let context else { return nil }
        switch context.kind {
        case .likedSongs: return "liked"
        case .library: return context.id
        case .album, .playlist, .radio:
            return context.id.flatMap { $0.isEmpty ? nil : "\(context.kind.rawValue)|\(context.provider?.rawValue ?? "")|\($0)" }
        case .other: return context.id.flatMap { DayMix.day(of: $0) == nil ? nil : $0 }
        default: return nil
        }
    }

    private static let downloadsID = "downloads"
    /// Library › Your Files (`OwnSongsPage`).
    static let ownFilesID = "own"

    /// Whether a list of the history can be opened again.
    private func canOpen(_ list: PlaybackContext, at song: Track, offline: Bool) -> Bool {
        guard let model else { return false }
        if list.id == Self.downloadsID { return model.downloads.isDownloaded(song) }
        if list.id == Self.ownFilesID { return model.own.isHere(song) }
        if let mix = mix(of: list) {
            return mix.tracks.contains { $0.settingsID == song.settingsID } && (!offline || model.playsOffline(song))
        }
        switch list.kind {
        case .likedSongs: return !offline
        case .album, .playlist:
            guard !offline, let service = list.provider, let id = list.id, !id.isEmpty else { return false }
            return playingServices.contains(service)
        default: return false
        }
    }

    private func mix(of list: PlaybackContext) -> Mix? {
        guard list.kind == .playlist, let id = list.id, id.hasPrefix("mix:") else { return nil }
        return UUID(uuidString: String(id.dropFirst(4))).flatMap { model?.mixes.mix($0) }
    }

    /// Plays on from a place. The song starts from its beginning, also a long set (the listener's wish); only the song that
    /// plays now goes on, by opening Now Playing.
    func start(_ place: ContinuePlace) {
        guard let model else { return }
        switch place.start {
        case .player:
            if model.player.isPlaying { return model.presentNowPlaying() }
            guard let entry = model.player.currentEntry else { return model.player.resume() }
            model.player.forgetWhereLeft(entry.track)
            model.jump(to: entry.uid)
        case .queue(let id):
            model.playEarlierQueue(id, fromStart: true)
        case .list(let list):
            Task { await goOn(with: list, at: place.song) }
        case .pinned(let id):
            guard let mix = model.mixes.mix(id) else { return }
            if model.downloads.isOnline { return model.play(mix) }
            model.play(mix.tracks.filter { $0.isPlayable && model.playsOffline($0) }, from: mix.context)
        }
    }

    /// Opens the album or playlist again and plays it from `song`. One that isn't in it any more is said, since the list then
    /// plays from its start.
    private func goOn(with list: PlaybackContext, at song: Track) async {
        guard let model else { return }
        model.player.forgetWhereLeft(song)
        func sayMissing() {
            model.show(.init(text: String(localized: "Couldn't find “\(song.displayTitle)” there any more, so it plays from the start", bundle: .app),
                             symbol: "music.note.list"), seconds: 4)
        }
        func play(_ songs: [Track], _ context: PlaybackContext?) {
            guard !songs.isEmpty else { return }
            let index = ContinueListening.index(of: song, in: songs)
            model.player.forgetWhereLeft(songs[index ?? 0])
            model.play(songs, startAt: index ?? 0, from: context ?? list)
            if index == nil { sayMissing() }
        }
        if list.id == Self.downloadsID { return play(DownloadStore.shared.all.map(\.track), nil) }
        if list.id == Self.ownFilesID {
            let ticket = model.takePlayTicket()
            let songs = await OwnListing.make(model.own.library, .all, sort: OwnSongsPage.savedSort, search: "", now: OwnCenter.now).tracks
            if model.isCurrent(ticket) { play(songs.filter(model.playsOwn), nil) }
            return
        }
        if let mix = mix(of: list) {
            return play(mix.tracks.filter { $0.isPlayable && (model.downloads.isOnline || model.playsOffline($0)) }, mix.context)
        }
        if list.kind == .likedSongs {
            let known = model.libraryProviders.flatMap { model.likedSongs.tracks($0.id) }.filter(\.isPlayable)
            if ContinueListening.index(of: song, in: known) != nil {
                let ticket = model.takePlayTicket()
                let songs = await model.onceEach(known, keeping: song)
                if model.isCurrent(ticket) { play(songs, nil) }
                return
            }
            guard let answer = await model.playLiked(shuffled: false) else { return }
            if answer.worked { sayMissing() } else { model.show(.init(text: answer.text, symbol: answer.symbol), seconds: 4) }
            return
        }
        guard let service = list.provider, let id = list.id else { return }
        let ticket = model.takePlayTicket()
        let item: MediaItem = list.kind == .album ? .album(Album(providerID: id, provider: service, title: list.title))
            : .playlist(Playlist(providerID: id, provider: service, title: list.title))
        guard let found = await model.withLoadingHint(ticket, { await model.allTracks(for: item) }), model.isCurrent(ticket) else { return }
        play(found.tracks, found.context)
    }

    /// What "Continue Listening" in a link and for Siri starts: the song in the player, else the newest place.
    func continueNewest() async -> AppModel.CommandAnswer {
        guard let model else { return .failed(String(localized: "Nothing to continue yet", bundle: .app)) }
        if let current = model.player.current {
            model.resumeQueue()
            return .init(text: String(localized: "Playing \(current.displayTitle)", bundle: .app), symbol: "play.fill")
        }
        guard let newest = findPlaces(limit: 1).first else {
            return .failed(String(localized: "Nothing to continue yet", bundle: .app), symbol: "play.slash")
        }
        if case .list(let list) = newest.start { await goOn(with: list, at: newest.song) } else { start(newest) }
        return .init(text: String(localized: "Playing \(newest.title)", bundle: .app), symbol: "play.fill")
    }
}
