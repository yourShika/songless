import Foundation

// Changes to one Songless playlist on two devices at once (D1), and the versions and playlists that are kept for a month
// after they went. Port: windows/src/OpenMusic.Core/Library/MixMerge.cs, with the same cases (Fixtures/mix-merge.json).

extension Mix {
    /// `now`, but at least a second after `previous`: the hub compares whole seconds, and a change in the same second as
    /// the version it has (or with a clock that is behind) would not count as newer.
    public static func later(than previous: Date, now: Date = Date()) -> Date {
        let next = previous.timeIntervalSince1970.rounded(.down) + 1
        return Date(timeIntervalSince1970: max(now.timeIntervalSince1970.rounded(.down), next))
    }

    /// The version the hub compares: whole Unix seconds of the last change.
    public var version: Int64 { Int64(updated.timeIntervalSince1970.rounded(.down)) }

    /// Dates this far (seconds) ahead of the hub's clock come from a wrong clock.
    static let aheadOfHub: Int64 = 300

    /// The version a change made here goes to the hub with. One dated ahead of the hub's clock (this device's is wrong)
    /// gets the hub's time, or it would win over every later change of the other devices for as long; still later than
    /// `known`, the version the hub has. All in Unix seconds.
    public static func version(_ version: Int64, after known: Int64, hubNow: Int64) -> Int64 {
        version > hubNow + aheadOfHub ? min(version, max(hubNow, known + 1)) : version
    }

    /// The same name, description, cover and songs in the same order (pins and dates don't count).
    public func hasSameContent(as other: Mix) -> Bool {
        title == other.title && (about ?? "") == (other.about ?? "") && (cover ?? Data()) == (other.cover ?? Data())
            && tracks.map(\.id) == other.tracks.map(\.id)
    }
}

/// What a playlist was like the last time a device and the hub had the same version, as little as merging needs. Kept per
/// hub on each device.
public struct MixSnapshot: Codable, Hashable, Sendable {
    /// Unix seconds (`Mix.version`).
    public var version: Int64
    public var title: String
    public var about: String?
    /// `MixSnapshot.hash` of the cover; nil: none.
    public var cover: String?
    /// Unix seconds.
    public var pinned: Int64?
    /// The songs' ids, in order.
    public var songs: [String]

    public init(_ mix: Mix) {
        version = mix.version
        title = mix.title
        about = mix.about
        cover = mix.cover.flatMap { $0.isEmpty ? nil : Self.hash($0) }
        pinned = mix.pinned.map { Int64($0.timeIntervalSince1970.rounded(.down)) }
        songs = mix.tracks.map(\.id)
    }

    /// FNV-1a (64 bit) as 16 hex digits: enough to see whether a cover changed.
    public static func hash(_ data: Data) -> String {
        var hash: UInt64 = 0xcbf2_9ce4_8422_2325
        for byte in data { hash = (hash ^ UInt64(byte)) &* 0x0000_0100_0000_01b3 }
        let text = String(hash, radix: 16)
        return String(repeating: "0", count: 16 - text.count) + text
    }
}

public enum MixMerge {
    /// What a version of a playlist from the hub does to the one here.
    public enum Arrival: String, Sendable {
        /// The newer one stays, as ever (`Mix.takes`).
        case newest
        /// Both were changed since the version they had in common.
        case merge
    }

    /// What the device a change comes from didn't have of the version before: an app that doesn't know parts skips a
    /// playlist whose songs are in parts, and gets one whose cover is in a part without it.
    public enum Unseen: String, Sendable { case nothing, cover, songs }

    /// - Parameters:
    ///   - madeFrom: the version `remote` was made from. Every app that knows parts says it.
    ///   - coverApart: `remote` says that its cover didn't come along.
    ///   - songParts, coverPart: what the hub had in parts of the version before.
    public static func unseen(by remote: Mix, madeFrom: Int64?, coverApart: Bool, songParts: Int, coverPart: Bool) -> Unseen {
        guard madeFrom == nil, !coverApart else { return .nothing }
        if songParts > 0 { return .songs }
        return coverPart && (remote.cover ?? Data()).isEmpty ? .cover : .nothing
    }

    /// - Parameters:
    ///   - known: the version this device and the hub last had in common (0: none yet).
    ///   - madeFrom: the version `remote` was made from, when it says so.
    ///   - own: this device sent it itself.
    ///   - unseen: what its device didn't have; then it is merged even when nothing changed here, so that isn't lost.
    public static func arrival(of remote: Mix, madeFrom: Int64?, own: Bool, local: Mix?, known: Int64, unseen: Unseen = .nothing) -> Arrival {
        guard let local, !own, known > 0, remote.version > known else { return .newest }
        guard unseen != .nothing || (local.version > known && madeFrom != local.version) else { return .newest }
        return local.hasSameContent(as: remote) && local.pinned == remote.pinned ? .newest : .merge
    }

    /// The common version as the device that made `remote` had it: songs it doesn't have were never there for it (not
    /// removed), and so was the cover.
    public static func base(_ common: MixSnapshot?, for remote: Mix, unseen: Unseen) -> MixSnapshot? {
        guard var base = common, unseen != .nothing else { return common }
        if unseen == .songs {
            let there = Set(remote.tracks.map(\.id))
            base.songs.removeAll { !there.contains($0) }
        }
        if (remote.cover ?? Data()).isEmpty { base.cover = nil }
        return base
    }

    /// One playlist from two that were changed on different devices since `base`:
    /// - A song removed on either side is gone; songs added on either side are there, once.
    /// - The order is that of the side that moved songs (both: the newer one's); the other side's new songs go behind the
    ///   song they stood behind there.
    /// - Name, description, cover and pin come from the side that changed them (both: the newer one).
    ///
    /// Without a `base` nothing is known to be removed, so every song of both is kept. The result is newer than both.
    public static func merge(base: MixSnapshot?, local: Mix, remote: Mix, now: Date = Date()) -> Mix {
        let localIsNewer = local.version > remote.version
        let newer = localIsNewer ? local : remote, older = localIsNewer ? remote : local
        let newerIDs = unique(newer.tracks.map(\.id)), olderIDs = unique(older.tracks.map(\.id))
        let inNewer = Set(newerIDs), inOlder = Set(olderIDs)
        let baseIDs = base.map { unique($0.songs) } ?? newerIDs.filter(inOlder.contains)
        let inBase = Set(baseIDs)

        // Who moved songs, judged by the ones all three have.
        let both: (String) -> Bool = { inBase.contains($0) && inNewer.contains($0) && inOlder.contains($0) }
        let baseOrder = baseIDs.filter(both)
        // The newer side leads when it did. Else the older one: either it did, or nobody did, and then what was added
        // later stands behind what was added first.
        let newerLeads = newerIDs.filter(both) != baseOrder
        let lead = newerLeads ? newerIDs : olderIDs, other = newerLeads ? olderIDs : newerIDs
        let inLead = newerLeads ? inNewer : inOlder, inOther = newerLeads ? inOlder : inNewer

        // Songs the other side removed leave; songs only the other side added come in.
        var order = lead.filter { inOther.contains($0) || !inBase.contains($0) }
        var placed = Set(order)
        var previous: String?
        for id in other {
            if placed.contains(id) {
                previous = id
                continue
            }
            // In the common version but not in the lead: removed there.
            guard !inLead.contains(id), !inBase.contains(id) else { continue }
            var at = previous.flatMap { order.firstIndex(of: $0) }.map { $0 + 1 } ?? 0
            // Behind the songs the lead added in the same place.
            while at < order.count, !inOther.contains(order[at]) { at += 1 }
            order.insert(id, at: at)
            placed.insert(id)
            previous = id
        }

        var songs: [String: Track] = [:]
        for track in older.tracks { songs[track.id] = songs[track.id] ?? track }
        for track in newer.tracks.reversed() { songs[track.id] = track }
        // The listener's own files are known best where they are: another device's copy came through the hub.
        for track in local.tracks.reversed() where track.provider == .local { songs[track.id] = track }

        // Fields this version doesn't know how to merge come from the newer side.
        var merged = newer
        merged.tracks = order.compactMap { songs[$0] }
        if let base {
            if newer.title == base.title { merged.title = older.title }
            if (newer.about ?? "") == (base.about ?? "") { merged.about = older.about }
            if newer.cover.flatMap({ $0.isEmpty ? nil : MixSnapshot.hash($0) }) == base.cover { merged.cover = older.cover }
            if newer.pinned.map({ Int64($0.timeIntervalSince1970.rounded(.down)) }) == base.pinned { merged.pinned = older.pinned }
        } else {
            merged.about = newer.about ?? older.about
            merged.cover = newer.cover ?? older.cover
        }
        merged.created = min(local.created, remote.created)
        merged.updated = Mix.later(than: max(local.updated, remote.updated), now: now)
        return merged
    }

    private static func unique(_ ids: [String]) -> [String] {
        var seen = Set<String>()
        return ids.filter { seen.insert($0).inserted }
    }
}

/// A playlist that was deleted, or a version of one that was replaced by another device's change, a merge or a restored
/// backup. Kept on this device for a month, for Recently Deleted and Restore Earlier Version. Saved as JSON like the
/// playlists (`mixes-kept.json`), the oldest first.
public struct KeptMix: Identifiable, Codable, Hashable, Sendable {
    public enum Reason: String, Codable, Sendable { case deleted, replaced }

    public var id: UUID
    public var mix: Mix
    /// When it was deleted or replaced.
    public var at: Date
    public var reason: Reason
    /// The version (`Mix.version`) that replaced it, when that came from the hub. While the playlist still is that
    /// version, nothing was changed here since.
    public var by: Int64?

    public init(id: UUID = UUID(), mix: Mix, at: Date, reason: Reason, by: Int64? = nil) {
        self.id = id
        self.mix = mix
        self.at = at
        self.reason = reason
        self.by = by
    }

    public static let keepFor: TimeInterval = 30 * 86_400
    /// Earlier versions kept of one playlist.
    public static let versionsPerMix = 10
    /// Changes arriving this close together replace one version, not one each: what was there before them is kept.
    public static let sameChangeWindow: TimeInterval = 600

    /// Whole days until it goes for good, at least 1.
    public func daysLeft(now: Date = Date()) -> Int {
        max(1, Int(((Self.keepFor - now.timeIntervalSince(at)) / 86_400).rounded(.up)))
    }

    /// `kept` without what is older than a month.
    public static func current(_ kept: [KeptMix], now: Date = Date()) -> [KeptMix] {
        kept.filter { now.timeIntervalSince($0.at) < keepFor }
    }

    /// `kept` with a deleted playlist (once each, its last deletion).
    public static func deleting(_ mix: Mix, in kept: [KeptMix], now: Date = Date()) -> [KeptMix] {
        current(kept, now: now).filter { !($0.reason == .deleted && $0.mix.id == mix.id) } + [KeptMix(mix: mix, at: now, reason: .deleted)]
    }

    /// `kept` with a version that is being replaced by `replacement`. Nothing is added when both have the same content, or
    /// when `mix` is itself one of several changes arriving from the hub (a song at a time): a version from before them
    /// was kept a moment ago, and nothing was changed here since.
    /// - Parameter fromHub: `replacement` is another device's version, or a merge with one.
    public static func replacing(_ mix: Mix, with replacement: Mix, in kept: [KeptMix], fromHub: Bool, now: Date = Date()) -> [KeptMix] {
        var list = current(kept, now: now)
        let versions = list.filter { $0.reason == .replaced && $0.mix.id == mix.id }
        let by = fromHub ? replacement.version : nil
        let last = list.lastIndex { $0.reason == .replaced && $0.mix.id == mix.id }
        let goesOn = last.map { list[$0].by == mix.version } ?? false
        guard !mix.hasSameContent(as: replacement) else {
            if let last, goesOn { list[last].by = by }
            return list
        }
        if let last, list[last].mix.hasSameContent(as: mix)
            || (fromHub && goesOn && now.timeIntervalSince(list[last].at) < sameChangeWindow) {
            list[last].by = by
            return list
        }
        list.append(KeptMix(mix: mix, at: now, reason: .replaced, by: by))
        let surplus = versions.count + 1 - versionsPerMix
        if surplus > 0 {
            let oldest = Set(versions.prefix(surplus).map(\.id))
            list.removeAll { oldest.contains($0.id) }
        }
        return list
    }

    /// What goes into which file: an app from before reads mixes-kept.json strictly, and one song of `local` in it would cost
    /// all of them. So what holds own songs goes into mixes-kept-own.json. `together` when reading.
    public static func apart(_ kept: [KeptMix]) -> (plain: [KeptMix], own: [KeptMix]) {
        func hasOwn(_ kept: KeptMix) -> Bool { kept.mix.tracks.contains { $0.provider == .local } }
        return (kept.filter { !hasOwn($0) }, kept.filter(hasOwn))
    }

    /// Both files as one list, the oldest first, each entry once.
    public static func together(_ plain: [KeptMix], _ own: [KeptMix]) -> [KeptMix] {
        var seen = Set<UUID>()
        return (plain + own).filter { seen.insert($0.id).inserted }.enumerated()
            .sorted { $0.element.at != $1.element.at ? $0.element.at < $1.element.at : $0.offset < $1.offset }.map(\.element)
    }

    /// Deleted playlists, the last deleted first.
    public static func deleted(_ kept: [KeptMix]) -> [KeptMix] {
        kept.filter { $0.reason == .deleted }.reversed()
    }

    /// Earlier versions of one playlist, the newest first.
    public static func versions(of id: UUID, in kept: [KeptMix]) -> [KeptMix] {
        kept.filter { $0.reason == .replaced && $0.mix.id == id }.reversed()
    }
}
