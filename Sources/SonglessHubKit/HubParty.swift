import Foundation

// A party (section 7b): guests in the same network wish for songs on a page the hub serves; this device searches,
// plays and decides.

/// What the host decided about the party.
public struct HubPartyOptions: Codable, Sendable, Hashable {
    /// Every wish waits for the host's OK. False: it goes straight into the queue.
    public var approve: Bool
    /// How many wishes of one guest may wait or be queued at once; 0 for no limit of the host's.
    public var limit: Int
    /// Guests vote on the wishes in the queue; the ones with more votes come first.
    public var votes: Bool
    /// After so many hours the party ends by itself.
    public var hours: Int

    public init(approve: Bool = false, limit: Int = 3, votes: Bool = true, hours: Int = 6) {
        self.approve = approve
        self.limit = limit
        self.votes = votes
        self.hours = hours
    }
}

/// `HubPartyWish.status`. Unknown ones may appear.
public enum HubPartyWishStatus {
    public static let waiting = "waiting"
    public static let queued = "queued"
    public static let playing = "playing"
    public static let played = "played"
    public static let declined = "declined"
    public static let removed = "removed"
    public static let withdrawn = "withdrawn"
}

public enum HubPartyAction: String, Sendable {
    // On a wish
    case accept, decline, remove
    // On a guest
    case block, unblock
}

public enum HubPartyEndReason {
    public static let host = "host"
    public static let time = "time"
    public static let hostAway = "hostAway"
    public static let stopped = "stopped"
}

public struct HubPartyGuest: Decodable, Sendable, Hashable, Identifiable {
    public var id: String
    public var name: String
    /// The page is open.
    public var here: Bool
    public var blocked: Bool
    /// Wishes that still wait for their turn.
    public var open: Int
}

public struct HubPartyWish: Decodable, Sendable, Hashable, Identifiable {
    public var id: String
    public var guestId: String
    public var guest: String
    public var track: HubTrack
    /// See `HubPartyWishStatus`.
    public var status: String
    public var votes: Int
    public var at: Int64
}

/// The party as the host sees it.
public struct HubPartyState: Decodable, Sendable, Hashable {
    /// What the QR code leads to, with the party's key after the `#`.
    public var url: String
    /// The same for the hub's other addresses, when it is in several networks.
    public var otherUrls: [String]?
    public var options: HubPartyOptions
    /// When it ends by itself (hub time).
    public var endsAt: Int64
    public var guests: [HubPartyGuest]
    public var wishes: [HubPartyWish]
}

public struct HubPartyQueueEntry: Encodable, Sendable, Hashable {
    public var track: HubTrack
    /// The wish it came from.
    public var wishId: String?

    public init(track: HubTrack, wishId: String? = nil) {
        self.track = track
        self.wishId = wishId
    }
}

/// What this device plays and what comes next, for the guests.
public struct HubPartyNow: Encodable, Sendable, Hashable {
    /// Most songs of `queue`.
    public static let maxQueue = 150

    public var current: HubPartyQueueEntry?
    public var isPlaying: Bool
    public var queue: [HubPartyQueueEntry]

    public init(current: HubPartyQueueEntry?, isPlaying: Bool, queue: [HubPartyQueueEntry]) {
        self.current = current
        self.isPlaying = isPlaying
        self.queue = queue
    }
}

/// What the hub tells the device that has the party.
public enum HubPartyEvent: Sendable {
    case changed(HubPartyState)
    /// A guest searches: answer with `partyResult`.
    case search(id: String, query: String)
    case ended(reason: String)
}

private struct PartyOpenData: Encodable { var options: HubPartyOptions; var now: HubPartyNow? }
private struct PartyUpdateData: Encodable { var now: HubPartyNow?; var options: HubPartyOptions? }
private struct PartyActData: Encodable { var action: String; var id: String }
private struct PartyResultData: Encodable { var searchId: String; var tracks: [HubTrack]? }
private struct PartyChangedData: Decodable { var party: HubPartyState }
private struct PartySearchData: Decodable { var searchId: String; var query: String }
private struct PartyEndedData: Decodable { var reason: String }

extension HubClient {
    /// The connected hub can open a party.
    public var hasParty: Bool { features.contains(HubFeature.party) }

    /// Opens a party (or goes on with this device's). Throws `partyBusy`, `partyUnavailable`.
    public func openParty(_ options: HubPartyOptions, now: HubPartyNow?) async throws -> HubPartyState {
        let reply = try await request(HubMessageType.partyOpen, data: PartyOpenData(options: options, now: now))
        guard let opened = reply.data(as: PartyChangedData.self) else { throw HubError(HubErrorCode.internal, "empty party") }
        return opened.party
    }

    public func updateParty(now: HubPartyNow? = nil, options: HubPartyOptions? = nil) async throws {
        _ = try await request(HubMessageType.partyUpdate, data: PartyUpdateData(now: now, options: options))
    }

    public func partyAct(_ action: HubPartyAction, _ id: String) async throws {
        _ = try await request(HubMessageType.partyAct, data: PartyActData(action: action.rawValue, id: id))
    }

    /// The songs for a guest's search; nil: the search failed.
    public func partyResult(_ searchId: String, _ tracks: [HubTrack]?) async throws {
        _ = try await request(HubMessageType.partyResult, data: PartyResultData(searchId: searchId, tracks: tracks))
    }

    public func closeParty() async throws {
        _ = try await request(HubMessageType.partyClose, data: nil as String?)
    }

    func dispatchParty(_ envelope: HubEnvelope) {
        switch envelope.type {
        case HubMessageType.partyChanged:
            if let data = envelope.data(as: PartyChangedData.self) { onParty?(.changed(data.party)) }
        case HubMessageType.partySearch:
            if let data = envelope.data(as: PartySearchData.self) { onParty?(.search(id: data.searchId, query: data.query)) }
        case HubMessageType.partyEnded:
            onParty?(.ended(reason: envelope.data(as: PartyEndedData.self)?.reason ?? ""))
        default:
            break
        }
    }
}
