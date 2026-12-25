import Foundation
import OpenMusicCore
import SonglessHubKit
import UIKit
import YouTubeMusicKit

/// Your Files in the rest of the app: what a song of the listener's is outside this iPhone, what plays when its file isn't
/// here, and where its lyrics come from. Windows: AppServices.Own.cs.
extension AppModel {
    /// Before the player starts. The songs are known once `own.load()` is done.
    func installOwn() {
        let own = own
        own.model = self
        ProviderID.nameOwnFiles(String(localized: "Your Files", bundle: .app))
        // YouTube Music's engine: songs blend into each other only within one.
        let engine = providers.lazy.compactMap { ($0 as? YouTubeMusicProvider)?.playbackEngine as? AVPlaybackEngine }.first
        player.register(OwnFilesProvider(engine: engine))
        OwnFileStreams.shared.locate = { [weak own] track in own?.file(of: track) }
        OwnFileStreams.shared.measured = { [weak own] id, db in own?.change { $0.setLoudness(id, db) } }
        NowPlayingCenter.localArtwork = { url in
            guard let file = Artwork(images: [ArtworkImage(url: url)]).shownURL(minPixels: 600), file.isFileURL,
                  let image = await ArtworkPipeline.shared.image(file, pixels: 600) else { return nil }
            return UIImage(cgImage: image.cgImage)
        }
        player.matchOf = { [weak self] track in self?.sharedMatch(of: track) }
        YouTubeMusicProvider.canvasMayAsk = { [weak self] song in self?.asksForCanvas(song) ?? true }
        player.onAutoplayWithoutMatch = { [weak self] track in
            self?.show(Toast(text: String(localized: "There's no Autoplay after files without a match.", bundle: .app), symbol: "infinity",
                             undo: { self?.ownMatching = track.chosen }, action: String(localized: "Change Match…", bundle: .app)), seconds: 6)
        }
        own.installMatches()
    }

    // MARK: Matches

    /// Which service's song an own song (or the own song this one stands in for) is. Nothing is looked for.
    func match(of track: Track) -> OwnMatch? {
        let song = track.chosen
        guard song.provider == .local else { return nil }
        return sharedRecords[.own].match(of: song, here: own.song(song)?.link)
    }

    /// The service's song that links, Discord and radios take in place of an own one. Nil without a match.
    func sharedMatch(of track: Track) -> Track? { OwnShare.shared(match(of: track)) }

    func isOwn(_ track: Track) -> Bool { track.chosen.provider == .local }

    /// The song's page on the web; of an own song its match's.
    func link(of track: Track) -> URL? { isOwn(track) ? sharedMatch(of: track)?.webURL : track.webURL }

    /// Whether an own song plays here: its file is here, or a service that plays here has its match.
    func playsOwn(_ track: Track) -> Bool {
        own.isHere(track) || sharedMatch(of: track).map { provider($0.provider) != nil } == true
    }

    /// Whether it plays without a connection: downloaded, or one of the listener's files (else its match, downloaded).
    func playsOffline(_ track: Track) -> Bool {
        guard track.provider == .local else { return downloads.isDownloaded(track) }
        return own.isHere(track) || sharedMatch(of: track).map(downloads.isDownloaded) == true
    }

    /// How a row shows an own song.
    enum OwnRow: Equatable {
        case here
        /// The file isn't here: it plays from its match.
        case plays(ProviderID)
        /// It doesn't play, and why.
        case not(String)

        var problem: String? { if case .not(let why) = self { why } else { nil } }
    }

    func ownRow(_ track: Track) -> OwnRow {
        guard track.provider == .local else { return .here }
        let song = own.song(track)
        if song?.isHere == true { return .here }
        if let match = sharedMatch(of: track) { return .plays(match.provider) }
        return .not(Self.ownText(song?.state ?? .missing))
    }

    static func ownText(_ state: OwnSong.State) -> String {
        switch state {
        case .ok, .missing: String(localized: "File not found.", bundle: .app)
        case .damaged: ownText(OwnRefused.Reason.damaged)
        case .protected: ownText(OwnRefused.Reason.protected)
        case .unsupported: ownText(OwnRefused.Reason.unsupported)
        }
    }

    static func ownText(_ why: OwnRefused.Reason) -> String {
        switch why {
        case .protected: String(localized: "This file is copy-protected. Songless can't play it.", bundle: .app)
        case .damaged: String(localized: "This file is damaged.", bundle: .app)
        case .unsupported: String(localized: "This device can't play this format.", bundle: .app)
        case .noAccess: String(localized: "Songless isn't allowed to read this file.", bundle: .app)
        case .cloud: String(localized: "This file is only in the cloud. Download it first.", bundle: .app)
        }
    }

    /// The match was changed by hand: what was looked up with the one before goes.
    func matchChanged(_ track: Track) {
        forgetLyrics(of: track)
        YouTubeMusicProvider.forgetCanvas(track.id)
        canvasCache[track.id] = nil
        canvasMisses[track.id] = nil
        canvasRevision += 1
        // Entries of the queue that hold the match before.
        if player.upNext.contains(where: { $0.track.chosenID == track.id }) { player.chooseCopy(nil, for: track) }
    }

    /// The song on screen: another device's, else the one played here.
    var shownSong: Track? { hub?.remote.flatMap({ Track(hub: $0.track) }) ?? player.current }

    /// A Private Session began or ended, here or in the group: the Canvas and the lyrics of one of the listener's files, played
    /// here or shown for another device, are looked at again. A lookup that waits ends, and afterwards it is made up for; a
    /// saved loop stays (`keepsCanvas`).
    func ownPrivacyChanged() {
        guard let shown = shownSong, OwnShare.isOwnOrFor(shown) else { return }
        canvasRevision += 1
        askLyricsAgain(shown)
    }

    /// Where a song's Canvas (`canvasKey`) may come from now: a service's song's from anywhere. `hasArtist`: a lookup that
    /// runs already has seen to that.
    func canvasFrom(_ song: String, isChosen: Bool, hasArtist: Bool = true) -> OwnShare.Canvas {
        guard song.hasPrefix(OwnSong.idPrefix) else { return .look }
        return OwnShare.canvas(isChosen: isChosen, hasArtist: hasArtist, isRemoved: hasNoMatchOnPurpose(song), looksUp: own.looksUp, isPrivate: isPrivateNow)
    }

    /// Whether a lookup may go on asking (`YouTubeMusicProvider.canvasMayAsk`).
    func asksForCanvas(_ song: String) -> Bool { canvasFrom(song, isChosen: CanvasChoices.choice(for: song) != nil) == .look }

    /// Whether the loop on screen is the one saved for one of the listener's files: then it plays on when its Canvas is
    /// looked at again.
    func keepsCanvas(_ clip: CanvasClip, of track: Track) -> Bool {
        guard case .file(let file) = clip, OwnShare.isOwnOrFor(track) else { return false }
        let key = YouTubeMusicProvider.canvasKey(track), choice = CanvasChoices.choice(for: key)
        guard canvasFrom(key, isChosen: choice != nil, hasArtist: !track.artists.isEmpty) != .none else { return false }
        // The match's, saved with its download.
        if choice == nil, let name = downloads.song(track)?.canvasFile, DownloadStore.shared.fileURL(name) == file { return true }
        return YouTubeMusicProvider.savedCanvas(key)?.file == file
    }

    /// After Remove Match (`song`: the file's id): what was looked up is gone, and stays away.
    func hasNoMatchOnPurpose(_ song: String) -> Bool {
        (sharedRecords[.own].match(song) ?? own.library.song(song)?.link).map { $0.song == nil } ?? false
    }

    /// What a lookup of lyrics asks before each request (`OwnLookup`): for one of the listener's files, or what stands in for
    /// it, nobody is asked in a Private Session or with Look Up Online off. `isChosen`: a version they chose comes with that
    /// off too. Nil for songs from services.
    func mayAskForLyrics(_ track: Track, isChosen: Bool = false) -> OwnLookup.MayAsk? {
        guard OwnShare.isOwnOrFor(track) else { return nil }
        return { [weak self] in
            guard let self, !self.isPrivateNow else { return false }
            return isChosen || (track.provider == .local ? self.own.mayLookUp : self.own.looksUp)
        }
    }

    /// The item as links have it: the match of one of the listener's songs.
    func shared(_ item: MediaItem) -> MediaItem {
        guard case .track(let track) = item, isOwn(track) else { return item }
        return sharedMatch(of: track).map(MediaItem.track) ?? item
    }

    /// Stream Info's line about the match: a wrong one shows also where the file has a picture of its own.
    func ownMatchText(_ track: Track) -> String {
        let match = match(of: track)
        guard let song = OwnShare.shared(match) else {
            return own.song(track.chosen)?.looked == nil && match == nil ? String(localized: "Not searched yet", bundle: .app) : String(localized: "Nothing found", bundle: .app)
        }
        let length = song.duration.map { Duration.seconds($0).formatted(.time(pattern: .minuteSecond)) }
        return [song.displayTitle, song.artistLine, song.provider.displayName, length, Self.howFound(match)].compactMap(\.self).filter { !$0.isEmpty }.joined(separator: " · ")
    }

    static func howFound(_ match: OwnMatch?) -> String {
        match?.byHand == true ? String(localized: "Chosen by you", bundle: .app) : String(localized: "Found automatically", bundle: .app)
    }

    // MARK: Pages

    /// Whether the file names an album, for a menu: nothing is looked for.
    func hasOwnAlbum(_ track: Track) -> Bool { isOwn(track) && own.song(track.chosen)?.album?.isEmpty == false }

    /// The album in Your Files, where the file names one.
    func ownAlbum(of track: Track) -> OwnList? {
        guard isOwn(track), let song = own.song(track.chosen) else { return nil }
        return OwnListing.album(of: song, in: own.library)
    }

    func ownArtist(of track: Track) -> OwnList? {
        guard isOwn(track), let artist = own.song(track.chosen)?.shownArtists.first, !artist.isEmpty else { return nil }
        return .artist(artist)
    }

    func openOwnAlbum(of track: Track) {
        guard let list = ownAlbum(of: track) else {
            return show(Toast(text: String(localized: "No album for this song", bundle: .app), symbol: "square.stack"))
        }
        open(.own(list))
    }

    func openOwnArtist(of track: Track) {
        guard let list = ownArtist(of: track) else {
            return show(Toast(text: String(localized: "No artist page for this song", bundle: .app), symbol: "music.mic"))
        }
        open(.own(list))
    }

    /// Files chosen in a playlist go into it too.
    func addOwn(_ tracks: [Track], toMix mix: UUID) { add(tracks, toMix: mix) }

    // MARK: Playing

    /// Play from <service>: the match plays this once, under the song's own name and cover.
    func playMatch(of track: Track) {
        let song = track.chosen, match = match(of: song)
        guard let from = OwnShare.shared(match) else { return }
        let ticket = takePlayTicket()
        Task {
            let stand = try? await withLoadingHint(ticket) { try await matchCopy(for: song, match) }
            guard isCurrent(ticket) else { return }
            guard let stand = stand ?? nil else {
                return show(Toast(text: String(localized: "No YouTube Music copy of this song was found.", bundle: .app), symbol: "exclamationmark.triangle.fill"), seconds: 3)
            }
            diag("own-files", "plays the match on \(from.provider.rawValue)")
            if let current = player.current, current.chosen.id == song.id {
                player.replaceCurrent(with: stand, at: 0)
                if !player.isPlaying { player.resume() }
            } else {
                play([stand], from: nil)
            }
        }
    }

    /// What plays in place of an own song: its match, or the copy of that where its own service doesn't play it here. Only a
    /// known match, never a search for the song.
    func matchCopy(for song: Track, _ match: OwnMatch?) async throws -> Track? {
        guard let from = OwnShare.shared(match) else { return nil }
        if let saved = savedMatch(from) { return OwnShare.standIn(song, copy: saved, of: from.id) }
        return OwnShare.standIn(song, copy: try await copyOfMatch(from) ?? from, of: from.id)
    }

    /// The player asks for something else to play than an own song: its file is gone or damaged, or was never here.
    /// Throws when the service of its match couldn't be asked: that isn't "no copy".
    func substituteOwn(_ track: Track, _ error: any Error) async throws -> Track? {
        let playsElsewhere = error is PlaysElsewhereError
        if !playsElsewhere { await own.noteFailure(track) }
        let match = match(of: track)
        guard OwnShare.shared(match) != nil, let stand = try await matchCopy(for: track, match) else { return nil }
        // (A file that failed ahead: told when the match is heard, `tellCopy`.)
        if playsElsewhere { tellNotHere(track, from: stand.provider) }
        return stand
    }

    /// Told once a song, not for each of an album whose files aren't here.
    func tellNotHere(_ track: Track, from service: ProviderID) {
        guard toldNotHere != track.album?.title ?? track.id else { return }
        toldNotHere = track.album?.title ?? track.id
        show(Toast(text: String(localized: "The file isn't on this device. Playing from \(service.displayName).", bundle: .app),
                   symbol: "arrow.triangle.swap"), seconds: 4)
    }

    // MARK: Own songs that will be skipped

    /// Whether an own song's file is here, and its match.
    struct OwnState { var isHere: Bool, match: String? }

    private func ownState(_ song: Track) -> OwnState { OwnState(isHere: own.isHere(song), match: sharedMatch(of: song)?.id) }

    func notePassedOver(_ uid: UUID, _ song: Track) {
        if song.provider == .local { ownSkips[uid] = ownState(song) }
    }

    /// Files or matches changed. An own song of the queue that was going to be skipped is tried again before its turn once its
    /// file is there again or it has a match. C#: `OwnSkips`.
    func lookAtOwnSkips() {
        for (uid, was) in ownSkips {
            guard player.passedOver(uid) != nil, let entry = player.queue.first(where: { $0.uid == uid }) else {
                ownSkips[uid] = nil
                continue
            }
            let song = entry.playsFor ?? entry.track, now = ownState(song)
            ownSkips[uid] = now
            // Only for something new to play: a broken file is told once, not with every change.
            if now.isHere && !was.isHere || now.match != nil && now.match != was.match { player.chooseCopy(nil, for: song) }
        }
    }

    /// What the player does with an own song before it loads (`PlayerController.beforeLoad`).
    func loadsOwn(_ track: Track) -> PlayerController.LoadDecision {
        if own.isHere(track) { return .play(track) }
        guard let from = sharedMatch(of: track) else { return .play(track) }
        if let saved = savedMatch(from) { return .play(OwnShare.standIn(track, copy: saved, of: from.id)) }
        guard !downloads.isOnline else { return .play(track) }
        return .unavailable(downloads.savedOnly ? String(localized: "Saved Only is on, and this song isn't downloaded.", bundle: .app)
                                                : String(localized: "You're offline, and this song isn't downloaded.", bundle: .app))
    }

    // MARK: Lyrics

    /// Lyrics of an own song: the file beside it, the timed words in it, what is kept, LRCLIB, its match's on YouTube Music, and
    /// last the words in it without times.
    func ownLyrics(for track: Track, renews: Bool, heard: Bool) async throws -> LyricsLookup.Answer {
        let place = own.library.song(track.id).flatMap { $0.isHere ? $0.places.first : nil }
        let (timed, plain) = await Task.detached(priority: .userInitiated) { () -> (Lyrics?, Lyrics?) in
            guard let place else { return (nil, nil) }
            func lyrics(_ text: String?) -> Lyrics? {
                guard let text, text.contains(where: { !$0.isWhitespace }) else { return nil }
                let lines = LRCLibClient.parseLRC(text)
                if !lines.isEmpty { return Lyrics(lines: lines) }
                return Lyrics(lines: text.components(separatedBy: .newlines).map { LyricLine(text: $0.trimmingCharacters(in: .whitespaces)) })
            }
            // The words beside it go before all others, with times or without.
            if let beside = lyrics(OwnFiles.lyricsBeside(place)) { return (beside, nil) }
            let inside = OwnFiles.lyricsInside(place)
            return (lyrics(inside.timed), lyrics(inside.plain))
        }.value
        if let timed { return .init(timed) }
        // After Remove Match only what Get Covers and Lyrics found since is shown: the listener asked for that.
        func hasOnlyItsWords() -> Bool { hasNoMatchOnPurpose(track.id) && [nil, OwnSong.beside, OwnSong.embedded].contains(own.library.song(track.id)?.text) }
        if hasOnlyItsWords() { return .init(plain) }

        var isAsked = false
        do {
            let answer = try await LyricsLookup.found(track.id, in: lyricsTools.library, renews: renews, standsIn: heard) {
                if let there = await SongPacks.askLyrics(packs, track.id, choice: nil) {
                    if heard { keepLyrics(there.lyrics, of: track, at: there.at) }
                    return there.lyrics
                }
                // Not now: whatever is kept shows, and it is asked the next time.
                guard own.mayLookUp else { throw OwnLookup.Ended() }
                let found = try await OwnLookup.$mayAsk.withValue(mayAskForLyrics(track)) { try await askForOwnLyrics(track) }
                isAsked = true
                if heard { keepLyrics(found, of: track) }
                return found
            }
            if hasOnlyItsWords() { return .init(plain) } // the match was removed meanwhile
            if let lyrics = answer.lyrics, !lyrics.lines.isEmpty {
                if own.library.song(track.id)?.text == nil, !isPrivateNow { own.change { $0.setText(track.id, lyrics.source ?? LRCLibClient.source) } }
                return answer
            }
            if isAsked, plain == nil, !isPrivateNow { own.change { $0.setTextLooked(track.id, now: OwnCenter.now) } }
            // Nobody was asked: that is no answer, and it is asked the next time.
            return .init(plain, isStandIn: !isAsked)
        } catch {
            // The view that asked is gone: its end isn't an answer, and must not take the place of one.
            if error is CancellationError || Task.isCancelled { throw error }
            own.noteLimit(error)
            guard plain != nil || error is OwnLookup.Ended else { throw error }
            return .init(plain, isStandIn: true)
        }
    }

    private func askForOwnLyrics(_ track: Track) async throws -> Lyrics? {
        let found = try await LRCLibClient().lyrics(title: track.title, artist: track.artistLine, album: track.album?.title, duration: track.duration)
        if let found, !found.lines.isEmpty { return found }
        guard let from = sharedMatch(of: track), from.provider == .youtubeMusic, let youtube = provider(.youtubeMusic), youtube.capabilities.contains(.lyrics) else { return nil }
        return try await youtube.lyrics(for: from)
    }

    // MARK: Removing

    /// Remove from Songless: asks first where Songless deletes a copy, else the songs go with an Undo.
    func removeOwn(_ ids: [String]) {
        guard !ids.isEmpty else { return }
        if own.hasCopies(ids) { return ownRemoval = OwnRemoval(ids: ids) }
        let own = own
        Task {
            await own.remove(ids)
            show(Toast(text: Self.removedText(ids.count), symbol: "eye.slash", undo: { own.showAgain(ids) }))
        }
    }

    func confirmRemoval(_ removal: OwnRemoval) {
        Task {
            await own.remove(removal.ids)
            show(Toast(text: Self.removedText(removal.ids.count), symbol: "trash"))
        }
    }

    private static func removedText(_ count: Int) -> String {
        count == 1 ? String(localized: "Removed from Your Files", bundle: .app) : String(localized: "\(count) songs removed from Your Files", bundle: .app)
    }

    struct OwnRemoval: Identifiable {
        let id = UUID()
        var ids: [String]
    }
}
