import Foundation
import SonglessLogic

// Which service's song a file of the listener's is, on every device the same (collection `own`, hub/PROTOCOL.md 7a and
// docs/own-files.md, "Matching"). Nothing about the file itself is ever shared.
// Port: windows/src/OpenMusic.Core/Library/Own/OwnLink.cs; both run Fixtures/shared-records.json, own.

/// The match of one file; its id is the song's (`local:…`).
public struct OwnLink: Codable, Sendable, Hashable {
    public var song: ServiceSong?
    /// `hand`: the listener chose it. Everything else was found.
    public var by: String?
    /// No match, on purpose.
    public var none: Bool?
    /// Unix ms.
    public var at: Int64

    /// - Parameter at: the time of the change, unix ms.
    public init(_ match: OwnMatch, at: Int64) {
        song = match.song.map(ServiceSong.init)
        by = match.byHand ? "hand" : "auto"
        none = match.song == nil ? true : nil
        self.at = at
    }

    /// Whatever can't be read is left out.
    public init(from decoder: any Decoder) throws {
        let container = try decoder.container(keyedBy: CodingKeys.self)
        song = (try? container.decodeIfPresent(ServiceSong.self, forKey: .song)) ?? nil
        by = (try? container.decodeIfPresent(String.self, forKey: .by)) ?? nil
        none = (try? container.decodeIfPresent(Bool.self, forKey: .none)) ?? nil
        at = container.sharedTime(forKey: .at) ?? 0
    }

    /// The match in a record; nil: it has none this version knows.
    /// - Parameter changedAt: when the record changed (`SharedCollection.changedAt`), unix ms.
    public func match(changedAt: Int64) -> OwnMatch? {
        if none == true { return OwnMatch(song: nil, byHand: by == "hand", at: changedAt / 1000) }
        return song?.track.map { OwnMatch(song: $0, byHand: by == "hand", at: changedAt / 1000) }
    }

    /// The match that counts, of the one here and the shared one.
    /// - Parameters:
    ///   - here: the one in `own-files.json`.
    ///   - shared: the record as it is now; nil: none.
    ///   - removedAt: when the record was removed, unix ms. Nil: never, or only the cap pushed it out.
    /// - Returns: `match` nil: none, so the song may be looked for. `writes`: the one here goes into the collection again, as
    ///   made by hand, so that it is the later one.
    public static func settled(here: OwnMatch?, shared: OwnMatch?, removedAt: Int64?) -> (match: OwnMatch?, writes: Bool) {
        guard let shared else {
            if let here, let removedAt, here.at <= removedAt / 1000 { return (nil, false) }
            return (here, false)
        }
        // The collection only knows "the later one wins"; a chosen match goes before one that was found, however late that
        // comes.
        if let here, here.byHand, !shared.byHand || here.at > shared.at { return (here, true) }
        return (shared, false)
    }
}

extension SharedSpec where Value == OwnLink {
    /// Songless writes them by itself, so not in a Private Session. `own-files.json` has each match too: what the cap pushes
    /// out here still counts there.
    public static var own: SharedSpec<OwnLink> { SharedSpec("own", cap: 5000, isAutomatic: true) }
}

extension SharedCollection where Value == OwnLink {
    /// The shared match of an own song (`Track.id`), with the time of its record.
    public func match(_ id: String) -> OwnMatch? { self[id]?.match(changedAt: changedAt(id) ?? 0) }

    /// What counts for a song whose file is here (`OwnLink.settled`): after it was added, and for the ids of a change
    /// (`onChange`). A chosen match that a found one replaced is written again. The caller puts the result into
    /// `OwnLibrary.setLink` when it isn't the one that is there.
    public func settle(_ id: String, here: OwnMatch?) -> OwnMatch? {
        let (match, writes) = OwnLink.settled(here: here, shared: match(id), removedAt: removedAt(id))
        if writes, let match { set(match, for: id) }
        return match
    }

    /// The match of any own song, also of one this device never had the file of: the shared one, else the one here, else what
    /// the song brought along.
    public func match(of song: Track, here: OwnMatch?) -> OwnMatch? {
        guard song.provider == .local else { return nil }
        return match(song.id) ?? here ?? (removedAt(song.id) == nil ? OwnShare.brought(song) : nil)
    }

    /// Shares a match. A found one (`OwnMatch.byHand` false) is written only where there is none, and not in a Private Session.
    @discardableResult
    public func set(_ match: OwnMatch, for id: String) -> SharedWrite {
        guard match.byHand || !contains(id) else { return .unchanged }
        return set(OwnLink(match, at: store.now()), for: id, byHand: match.byHand)
    }
}
