import Foundation
import OpenMusicCore
import SonglessHubKit

/// Which song of a service a file is, and the covers and lyrics files don't have themselves (docs/own-files.md, "Matching").
/// Adding files asks nobody. The services get title, artist, album and length, never the file or its name.
extension OwnCenter {
    struct Fetching: Equatable {
        var done = 0
        var total = 0
        var isPaused = false
    }

    struct Fetched: Equatable { var covers = 0, lyrics = 0 }

    /// Get Covers and Lyrics goes on after the app was ended.
    private static let fetchingKey = "own.fetching"
    /// Between two songs.
    private static let gap = Duration.seconds(2)
    /// After "too many requests"; the services don't say when they may be asked again.
    private static let rest: TimeInterval = 15 * 60

    // MARK: Whether to ask

    /// Something may be looked for without being asked now.
    var mayLookUp: Bool {
        guard looksUp, let model, isKept else { return false }
        return !model.isPrivateNow && !model.downloads.isOffline && !isResting
    }

    private var isResting: Bool { restsUntil.map { $0 > Date() } ?? false }

    func noteLimit(_ error: any Error) {
        guard case ProviderError.rateLimited = error else { return }
        restsUntil = Date().addingTimeInterval(Self.rest)
        diag("own-files", "a service asked for a break")
    }

    /// Two seconds after the last question, whoever asked it.
    func waitForTurn() async throws {
        if let lastAsked { try await Task.sleep(until: lastAsked + Self.gap, clock: .continuous) }
        lastAsked = .now
    }

    // MARK: Matches

    /// The match that counts, of the one here and the shared one, goes into the library.
    func settle(_ id: String) {
        guard let song = library.song(id), let records = model?.sharedRecords[.own] else { return }
        let match = records.settle(id, here: song.link)
        if match != song.link { change { $0.setLink(id, match) } }
    }

    func installMatches() {
        _ = model?.sharedRecords[.own].onChange { [weak self] change in
            guard let self else { return }
            for id in change.ids where library.song(id) != nil { settle(id) }
        }
    }

    private func takeFound(_ song: Track, for id: String) {
        let match = OwnMatch(song: song, byHand: false, at: Self.now)
        change { $0.setLink(id, match) }
        model?.sharedRecords[.own].set(match, for: id)
    }

    /// Takes the match the listener chose; nil: none, on purpose.
    func choose(_ song: Track?, for own: Track) {
        let match = OwnMatch(song: song, byHand: true, at: Self.now)
        if library.song(own.id) != nil {
            let before = library.song(own.id)
            change { library in
                library.setLink(own.id, match)
                // Names taken from the match and lyrics that were looked up go with it; the file's own stay.
                if song == nil {
                    library.setNames(own.id, nil)
                    if let text = before?.text, text != OwnSong.beside, text != OwnSong.embedded { library.setText(own.id, nil) }
                }
            }
        }
        model?.sharedRecords[.own].set(match, for: own.id)
        model?.matchChanged(own)
    }

    /// Match Automatically: the match goes, here and on every device, and the song is looked for again if that is allowed now.
    func matchAutomatically(_ own: Track) {
        model?.sharedRecords[.own].remove(own.id)
        change { $0.setLink(own.id, nil) }
        model?.matchChanged(own)
        guard mayLookUp, let song = library.song(own.id), OwnMatching.mayAsk(song, now: Self.now) else { return }
        matchTask?.cancel()
        looking = own.id
        matchTask = Task {
            _ = try? await look(for: song, Asking())
            // Another song may be looked for by now.
            if looking == own.id { looking = nil }
        }
    }

    func useNames(of match: Track?, for id: String) {
        change { $0.setNames(id, match.map { OwnSong.Names(title: $0.title, artists: $0.artists.map(\.name)) }) }
    }

    /// Compares new files with the songs Songless knows already: playlists, liked songs, downloads and what was played. Asks
    /// nobody.
    func matchWithKnown(_ ids: [String]) async {
        let now = Self.now, songs = ids.compactMap(library.song).filter { OwnMatching.mayAsk($0, now: now) }
        guard !songs.isEmpty, let model else { return }
        let known = model.mixes.mixes.flatMap(\.tracks) + model.providers.flatMap { model.likedSongs.tracks($0.id) } + model.downloads.songs.map(\.track)
            + model.playLog.plays.map(\.track)
        let found = await Task.detached(priority: .utility) { () -> [(String, Track)] in
            var seen: Set<String> = [], byLength: [Int: [Track]] = [:]
            for track in known where track.provider != .local && track.isPlayable && track.extra["substituteFor"] == nil {
                guard let length = track.duration, length > 0, length < 1e7, seen.insert(track.id).inserted else { continue }
                byLength[Int(length), default: []].append(track)
            }
            func words(_ text: String) -> Set<String> {
                Set(text.folding(options: [.caseInsensitive, .diacriticInsensitive], locale: nil).lowercased().split { !$0.isLetter && !$0.isNumber }.map(String.init))
            }
            return songs.compactMap { own in
                guard own.seconds > 0, own.seconds < 1e7 else { return nil }
                // Only songs as long as this one can be a sure match.
                let track = own.track, title = words(track.title), length = Int(own.seconds)
                let near = (length - 4...length + 4).flatMap { byLength[$0] ?? [] }.filter { !title.isDisjoint(with: words($0.title)) }
                guard !near.isEmpty else { return nil }
                let answer = OwnMatching.answer(near, track, isrc: own.isrc)
                return answer.kind == .sure ? answer.song.map { (own.id, $0) } : nil
            }
        }.value
        for (id, song) in found where library.song(id)?.link == nil { takeFound(song, for: id) }
        if !found.isEmpty { diag("own-files", "\(found.count) of \(songs.count) new songs matched with what is known") }
    }

    /// The song playing has no match: looked for once, when the listener stays with it.
    func played(_ track: Track) {
        matchTask?.cancel()
        looking = nil
        guard track.provider == .local, mayLookUp, let song = library.song(track.id), OwnMatching.mayAsk(song, now: Self.now) else { return }
        matchTask = Task {
            try? await Task.sleep(for: .seconds(8))
            guard !Task.isCancelled, mayLookUp, let song = library.song(track.id), OwnMatching.mayAsk(song, now: Self.now) else { return }
            _ = try? await look(for: song, Asking())
        }
    }

    /// What the services said about a song so far: one that has to be tried again doesn't ask the same once more.
    private actor Asking {
        private var answers: [ProviderID: [Track]] = [:]
        /// YouTube's budget for this is used up for now.
        private(set) var isOutOfBudget = false
        private(set) var limit: ProviderError?

        func ask(_ id: ProviderID, _ search: @Sendable () async throws -> [Track]) async throws -> [Track] {
            if let known = answers[id] { return known }
            // The services behind YouTube wait for it: their answer would be asked for again.
            if isOutOfBudget || limit != nil { throw CancellationError() }
            if id == .youtubeMusic, !YouTubeRequests.tryExtra(.ownSongs) {
                isOutOfBudget = true
                throw ProviderError.rateLimited
            }
            do {
                let found = try await search()
                answers[id] = found
                return found
            } catch {
                if case ProviderError.rateLimited = error { limit = .rateLimited }
                throw error
            }
        }

        func tryBudgetAgain() { isOutOfBudget = false }
    }

    /// Asks the services for one song and keeps the answer. Throws when it was cancelled.
    private func look(for song: OwnSong, _ asking: Asking) async throws -> OwnAnswer {
        guard let model else { throw CancellationError() }
        try await waitForTurn()
        var services: [ProviderID: @Sendable (String) async throws -> [Track]] = [:]
        for provider in model.browseProviders(.search) {
            let id = provider.id
            services[id] = { @MainActor query in
                try await asking.ask(id) { @MainActor in
                    // Gone private since the service before was asked.
                    guard self.mayLookUp else { throw OwnLookup.Ended() }
                    // It never takes the one try YouTube gets during a bot-check pause.
                    return try await YouTubeBotCheck.$background.withValue(true) { try await provider.search(query, scope: .songs).tracks }
                }
            }
        }
        let answer = try await OwnMatching.ask(song.track, isrc: song.isrc, isGuessed: song.isGuessed, services)
        if let limit = await asking.limit { noteLimit(limit) }
        // The listener may have chosen meanwhile, or gone private.
        guard let now = library.song(song.id), now.link == nil, model.isPrivateNow == false else { return answer }
        if answer.kind == .sure, let found = answer.song {
            takeFound(found, for: song.id)
        } else {
            change { $0.setLooked(song.id, answer, now: Self.now) }
        }
        return answer
    }

    // MARK: Get Covers and Lyrics

    /// Songs without a picture (one an album) and songs without lyrics.
    func toFetch() -> (covers: [OwnSong], lyrics: [OwnSong]) {
        let shown = library.shown.filter(\.isHere), now = Self.now
        return (OwnMatching.forCovers(shown, now: now), OwnMatching.forLyrics(shown, now: now))
    }

    func fetch() {
        guard isKept, looksUp, fetchTask == nil else { return }
        UserDefaults.standard.set(true, forKey: Self.fetchingKey)
        fetched = nil
        fetching = Fetching()
        fetchTask = Task {
            await runFetch()
            fetchTask = nil
        }
    }

    /// After a launch: goes on where it was.
    func resumeFetching() { if UserDefaults.standard.bool(forKey: Self.fetchingKey) { fetch() } }

    func pauseFetching(_ pauses: Bool) { fetching?.isPaused = pauses }

    func stopFetching() {
        UserDefaults.standard.removeObject(forKey: Self.fetchingKey)
        fetchTask?.cancel()
        fetching = nil
    }

    private func runFetch() async {
        let shown = library, now = Self.now
        let (covers, lyrics) = await Task.detached(priority: .utility) {
            let songs = shown.shown.filter(\.isHere)
            return (OwnMatching.forCovers(songs, now: now).map(\.id), OwnMatching.forLyrics(songs, now: now).map(\.id))
        }.value
        var left = (covers: covers[...], lyrics: lyrics[...]), found = Fetched()
        var asking = Asking(), coversAgain: Date?
        fetching?.total = covers.count + lyrics.count
        while !Task.isCancelled, !(left.covers.isEmpty && left.lyrics.isEmpty) {
            do {
                // Paused, private, offline or resting: it waits, and looks again.
                guard fetching?.isPaused != true, mayLookUp else {
                    try await Task.sleep(for: .seconds(1))
                    continue
                }
                let coversWait = coversAgain.map { $0 > Date() } ?? false
                if let id = left.covers.first, !coversWait {
                    if let song = library.song(id), OwnMatching.mayAsk(song, now: Self.now), library.picture(of: id) == nil {
                        let answer = try await look(for: song, asking)
                        if await asking.isOutOfBudget, answer.kind != .sure {
                            // YouTube's turn comes again: lyrics meanwhile.
                            coversAgain = Date().addingTimeInterval(60)
                            await asking.tryBudgetAgain()
                            continue
                        }
                        if isResting {
                            asking = Asking()
                            continue
                        }
                        // It ended halfway (a Private Session): the rest is asked once it may be.
                        if !mayLookUp, library.song(id)?.link == nil { continue }
                        if answer.kind == .sure, library.picture(of: id) != nil { found.covers += 1 }
                    }
                    asking = Asking()
                    coversAgain = nil
                    left.covers = left.covers.dropFirst()
                    fetching?.done += 1
                } else if let id = left.lyrics.first {
                    if let song = library.song(id), song.text == nil, song.isHere {
                        try await waitForTurn()
                        do {
                            if try await fetchLyrics(song) { found.lyrics += 1 }
                        } catch {
                            try Task.checkCancellation()
                            noteLimit(error)
                            if isResting || error is OwnLookup.Ended { continue }
                        }
                    }
                    left.lyrics = left.lyrics.dropFirst()
                    fetching?.done += 1
                } else {
                    try await Task.sleep(for: .seconds(5))
                }
            } catch {
                break
            }
        }
        guard !Task.isCancelled else { return }
        UserDefaults.standard.removeObject(forKey: Self.fetchingKey)
        fetching = nil
        fetched = found
    }

    /// Asks LRCLIB for a song's lyrics and keeps them. Returns whether there were any.
    private func fetchLyrics(_ song: OwnSong) async throws -> Bool {
        let track = song.track
        let lyrics = try await OwnLookup.$mayAsk.withValue({ [weak self] in self?.mayLookUp ?? false }) {
            try await LRCLibClient().lyrics(title: track.title, artist: track.artistLine, album: track.album?.title, duration: track.duration)
        }
        // Gone private meanwhile: nothing is written, and it is asked again afterwards.
        guard model?.isPrivateNow != true else { throw OwnLookup.Ended() }
        guard library.song(song.id)?.text == nil else { return false }
        guard let lyrics, !lyrics.lines.isEmpty, let model else {
            change { $0.setTextLooked(song.id, now: Self.now) }
            return false
        }
        model.keepLyrics(lyrics, of: track)
        change { $0.setText(song.id, lyrics.source ?? LRCLibClient.source) }
        return true
    }
}
