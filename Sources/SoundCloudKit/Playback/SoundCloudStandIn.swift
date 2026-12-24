import Foundation
import OpenMusicCore

/// Finds SoundCloud's copy of a song another service can't play (YouTube Music: age-restricted, removed, or the
/// network is behind YouTube's bot check), from title, artists and length alone.
///
/// A candidate must play in full here (no Go+ preview, not blocked, not only protected streams), run within
/// `maxLengthDifference` of the song, be the same kind of recording (version words agree), and be a sure match:
/// either by fields (`SongMatching.score`, a label's upload with clean title and artist) or by words
/// (`SongMatching.Upload`, a fan's "Artist - Title [Free DL]").
public enum SoundCloudStandIn {
    static let maxLengthDifference: TimeInterval = 10

    /// What to search for: the main artist and the title without featured artists.
    public static func query(for song: Track) -> String {
        [song.artists.first?.name, bareTitle(song.title)].compactMap { $0 }.filter { !$0.isEmpty }.joined(separator: " ")
    }

    /// The song as listed, and, when its title is an upload's "Artist - Title" (a channel re-uploaded it, so the
    /// listed artist is the channel: "RAZEGOD - Goodnight" by "scroll忍"), the song as that artist's.
    static func variants(of song: Track) -> [Track] {
        var out = [song]
        let parts = song.title.components(separatedBy: " - ")
        // (What follows in "Song - Sped Up" is a version, not a song.)
        if parts.count >= 2, SongMatching.namesASong(parts.dropFirst().joined(separator: " - ")) {
            let artist = bareTitle(parts[0]).trimmingCharacters(in: .whitespaces)
            let title = cleanUploadTitle(parts.dropFirst().joined(separator: " - "))
            if !artist.isEmpty, !title.isEmpty {
                var named = song
                named.artists = [ArtistRef(id: nil, name: artist)]
                named.title = title
                out.append(named)
            }
        }
        return out
    }

    /// The searches to try, in order, until one finds the song: artist and title as listed, the artist from the
    /// title, then the title alone (a SoundCloud upload often names a different artist, or none).
    public static func queries(for song: Track) -> [String] {
        let variants = variants(of: song)
        var out: [String] = []
        for q in variants.map(query(for:)) + variants.map({ bareTitle($0.title) }) {
            let q = q.trimmingCharacters(in: .whitespaces)
            if q.count >= 2, !out.contains(where: { $0.caseInsensitiveCompare(q) == .orderedSame }) { out.append(q) }
        }
        return out
    }

    /// An upload title's song part: no "| channel stuff", no "(Official Music Video)" or "[Lyrics]", no quotes.
    static func cleanUploadTitle(_ title: String) -> String {
        var t = title
        if let bar = t.range(of: " | ") { t = String(t[..<bar.lowerBound]) }
        t = t.replacingOccurrences(of: #"\s*[(\[][^)\]]*(official|music video|lyric|audio|visuali[sz]er|video|amv)[^)\]]*[)\]]"#,
                                   with: "", options: [.regularExpression, .caseInsensitive])
        t = t.trimmingCharacters(in: CharacterSet(charactersIn: "\"'“”„ ").union(.whitespaces))
        return bareTitle(t)
    }

    /// "Song (feat. X)", "Song [with X]", "Song feat. X" → "Song". Version words ("(Remix)", "(Sped Up)") stay.
    static func bareTitle(_ title: String) -> String {
        var t = title.replacingOccurrences(of: #"\s*[(\[]\s*(feat\.?|ft\.?|featuring|with)\s[^)\]]*[)\]]"#, with: "",
                                           options: [.regularExpression, .caseInsensitive])
        for marker in [" feat. ", " feat ", " ft. ", " ft "] {
            if let r = t.range(of: marker, options: .caseInsensitive) { t = String(t[..<r.lowerBound]) }
        }
        return t.split(separator: " ", omittingEmptySubsequences: true).joined(separator: " ")
    }

    /// Why a search result can't stand in, or nil when it plays in full here.
    static func unplayable(_ candidate: Track) -> String? {
        if candidate.extra[SCMap.policyKey] == "SNIP" { return "Go+ preview" }
        if candidate.extra[SCMap.policyKey] == "BLOCK" { return "blocked here" }
        if candidate.isProtected { return "protected" }
        if !candidate.isPlayable { return "not streamable" }
        if SoundCloudUnavailable.known(for: candidate) != nil { return "unplayable lately" }
        return nil
    }

    public struct Match: Sendable {
        public let track: Track
        public let score: Int
        /// "fields" or "upload": which way of matching was sure.
        public let how: String
    }

    /// How surely `candidate` is `song`, or nil when it isn't (or can't play in full).
    static func score(_ candidate: Track, for song: Track) -> Match? {
        guard unplayable(candidate) == nil, !StandInMemory.isBroken(candidate.id) else { return nil }
        if let a = candidate.duration, let b = song.duration, a > 0, b > 0, abs(a - b) > maxLengthDifference { return nil }
        var bare = song
        bare.title = bareTitle(song.title)
        let upload = SongMatching.Upload(candidate)
        // A sped-up, slowed, live or remixed upload is another recording.
        guard upload.versions == SongMatching.Upload(bare).versions else { return nil }
        var best: Match?
        let fields = SongMatching.score(candidate, for: bare)
        if fields.value >= SongMatching.confidentScore, fields.titleMatches, fields.artistMatches, fields.versionDifference.isEmpty {
            best = Match(track: candidate, score: fields.value, how: "fields")
        }
        if let words = upload.score(bare), words >= SongMatching.Upload.sureScore, words > (best?.score ?? 0) {
            best = Match(track: candidate, score: words, how: "upload")
        }
        // The artist's own upload beats a fan's re-upload of the same song.
        if let found = best, let uploader = candidate.artists.last(where: { $0.id != nil }),
           !ownName(uploader.name).isEmpty, song.artists.contains(where: { ownName($0.name) == ownName(uploader.name) }) {
            best = Match(track: candidate, score: found.score + ownUploadBonus, how: found.how + ", own upload")
        }
        return best
    }

    static let ownUploadBonus = 10

    /// The surest candidate (the closer length on a tie), or nil.
    public static func best(_ candidates: [Track], for song: Track) -> Match? {
        func gap(_ m: Match) -> TimeInterval {
            guard let a = m.track.duration, let b = song.duration else { return maxLengthDifference }
            return abs(a - b)
        }
        let variants = variants(of: song)
        return candidates.filter { StandInRules.isSameRecording($0, song) }.compactMap { candidate in
            variants.compactMap { score(candidate, for: $0) }.max { $0.score < $1.score }
        }
        .max { $0.score != $1.score ? $0.score < $1.score : gap($0) > gap($1) }
    }

    /// The SoundCloud track as the song it stands in for: its title, artists (linked only when the uploader is one of
    /// them) and cover, marked with `substituteFor`/`substituteFrom` like YouTube Music's stand-ins.
    public static func mark(_ hit: Track, for song: Track) -> Track {
        var extra = hit.extra
        extra["substituteFor"] = song.id
        extra["substituteFrom"] = song.provider.rawValue
        extra["substituteTitle"] = hit.title
        // Copy Link and Share pass on the original.
        extra[WebLink.key] = song.webURL?.absoluteString
        let uploader = hit.artists.last { $0.id != nil }
        let artists = song.artists.map { artist in
            if let uploader, !ownName(artist.name).isEmpty, ownName(uploader.name) == ownName(artist.name) { return uploader }
            return ArtistRef(id: nil, name: artist.name)
        }
        return Track(providerID: hit.providerID, provider: .soundcloud, title: song.title, artists: artists,
                     album: song.album.map { AlbumRef(id: nil, title: $0.title) }, duration: hit.duration ?? song.duration,
                     artwork: song.artwork ?? hit.artwork, isExplicit: song.isExplicit, isPlayable: true, extra: extra)
    }

    /// A name as letters and digits only: "⚬ RAZEGOD ✝︎" is "razegod".
    static func ownName(_ s: String) -> String {
        s.folding(options: [.caseInsensitive, .diacriticInsensitive], locale: nil).lowercased().filter { $0.isLetter || $0.isNumber }
    }

    // MARK: Memory

    /// Song id → its SoundCloud copy, for a week, so playing it again doesn't search again. That there is none is kept for
    /// half an hour only (`StandInMemory`).
    private struct Entry: Codable {
        var track: Track
        var date: Date
    }

    /// v3: only the same recording (`StandInRules`); what was kept before may be an 8D edit.
    static let key = "soundcloud.standIns.v3"
    /// What was kept before, dropped at the first look.
    private static let dropsOld: Void = UserDefaults.standard.removeObject(forKey: "soundcloud.standIns.v2")
    static let lifetime: TimeInterval = 7 * 24 * 3600
    private static let lock = NSLock()

    /// Nil: not looked up lately, or the copy stopped playing since.
    static func remembered(_ songID: String, now: Date = Date()) -> Track? {
        lock.lock(); defer { lock.unlock() }
        _ = dropsOld
        guard let data = (UserDefaults.standard.dictionary(forKey: key) as? [String: Data])?[songID],
              let entry = try? JSONDecoder().decode(Entry.self, from: data),
              now.timeIntervalSince(entry.date) < lifetime else { return nil }
        return SoundCloudUnavailable.known(for: entry.track) == nil && !StandInMemory.isBroken(entry.track.id) ? entry.track : nil
    }

    static func forget(_ songID: String) {
        lock.lock(); defer { lock.unlock() }
        guard var all = UserDefaults.standard.dictionary(forKey: key) as? [String: Data], all.removeValue(forKey: songID) != nil else { return }
        UserDefaults.standard.set(all, forKey: key)
    }

    static func remember(_ track: Track, for songID: String, now: Date = Date()) {
        lock.lock(); defer { lock.unlock() }
        var all = (UserDefaults.standard.dictionary(forKey: key) as? [String: Data]) ?? [:]
        guard let data = try? JSONEncoder().encode(Entry(track: track, date: now)) else { return }
        all[songID] = data
        if all.count > 500 {
            all = all.filter { _, data in
                (try? JSONDecoder().decode(Entry.self, from: data)).map { now.timeIntervalSince($0.date) < lifetime } ?? false
            }
            while all.count > 500, let any = all.keys.first { all.removeValue(forKey: any) }
        }
        UserDefaults.standard.set(all, forKey: key)
    }
}

extension SoundCloudProvider {
    /// SoundCloud's copy of `song` (from another service), marked as standing in for it; nil when SoundCloud has none
    /// that plays in full, or the search failed. A found copy is remembered a week, "none" half an hour (a failed search isn't).
    public func standIn(for song: Track) async -> Track? {
        (try? await findStandIn(for: song)) ?? nil
    }

    /// As `standIn(for:)`, but throws when nothing was found because SoundCloud couldn't be asked: that isn't "no copy"
    /// (Windows: `throwFailed`).
    public func findStandIn(for song: Track) async throws -> Track? {
        if let known = SoundCloudStandIn.remembered(song.id) {
            diag("soundcloud", "stand-in for \(song.title) – \(song.artistLine): remembered \(known.providerID)")
            return SoundCloudStandIn.mark(known, for: song)
        }
        if StandInMemory.hasNone(song.id, on: .soundcloud) { return nil }
        // Search by search until one finds it: with the artist first, then without (uploads often name another one).
        var failure: (any Error)?
        var seen = 0
        let queries = SoundCloudStandIn.queries(for: song)
        for query in queries {
            let results: [Track]
            do {
                results = try await search(query, scope: .songs).tracks
            } catch {
                diag("soundcloud", "stand-in search for \(query) failed: \(error.localizedDescription)")
                failure = failure ?? error
                continue
            }
            seen += results.count
            if let match = SoundCloudStandIn.best(results, for: song) {
                SoundCloudStandIn.remember(match.track, for: song.id)
                diag("soundcloud", "stand-in for \(query): \(match.track.title) – \(match.track.artistLine) (\(match.track.providerID)), score \(match.score) by \(match.how)")
                return SoundCloudStandIn.mark(match.track, for: song)
            }
        }
        // "None" is remembered only when every search went through.
        if failure == nil { StandInMemory.noteNone(song.id, on: .soundcloud) }
        diag("soundcloud", "no stand-in for \(song.title) – \(song.artistLine) after \(queries.count) searches (\(queries.joined(separator: " / "))), \(seen) results")
        if let failure { throw failure }
        return nil
    }
}
