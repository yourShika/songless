import Foundation
import Observation
import OpenMusicCore
import SonglessHubKit

/// This iPhone's party: guests in the same Wi-Fi open a page the hub serves, wish for songs and vote. The hub asks this
/// iPhone for their searches and tells it their wishes; `PartyWishes` puts those into the queue. Only with a hub that
/// can do it (`HubFeature.party`). Nothing about guests is saved.
@MainActor
@Observable
final class PartySession {
    /// The party as the hub last told it; nil while there is none.
    private(set) var state: HubPartyState?
    private(set) var isStarting = false
    /// Why the last party didn't start.
    private(set) var problem: String?
    /// The address in the QR code: 0 is the likeliest one, the others follow.
    var chosenURL = 0
    /// Moves with the wishes in the queue, so its rows ask again who wished for what.
    private(set) var revision = 0

    @ObservationIgnored private weak var model: AppModel?
    @ObservationIgnored private weak var client: HubClient?
    @ObservationIgnored private var wishes: PartyWishes?
    /// Wishes the host was already told of.
    @ObservationIgnored private var announced: Set<String> = []
    @ObservationIgnored private var telling: Task<Void, Never>?

    // MARK: What guests may (on this iPhone only, not in backups)

    static let approveKey = "party.approve"
    static let limitKey = "party.limit"
    static let votesKey = "party.votes"
    static let hoursKey = "party.hours"

    static var options: HubPartyOptions {
        let d = UserDefaults.standard
        return HubPartyOptions(approve: d.bool(forKey: approveKey), limit: d.object(forKey: limitKey) as? Int ?? 3,
                               votes: d.object(forKey: votesKey) as? Bool ?? true, hours: d.object(forKey: hoursKey) as? Int ?? 6)
    }

    /// The settings changed: they hold for the party that runs too.
    func optionsChanged() {
        guard state != nil, let client else { return }
        Task { try? await client.updateParty(options: Self.options) }
    }

    // MARK: The hub

    var urls: [String] { state.map { [$0.url] + ($0.otherUrls ?? []) } ?? [] }
    var url: String? { urls.indices.contains(chosenURL) ? urls[chosenURL] : urls.first }
    /// When it ends by itself, on this iPhone's clock.
    var endsAt: Date? {
        guard let state, let client else { return nil }
        return Date().addingTimeInterval(Double(state.endsAt - client.hubNow()) / 1000)
    }

    /// A client for the paired hub was made.
    func attach(_ client: HubClient, model: AppModel) {
        self.model = model
        self.client = client
        if wishes == nil { wishes = PartyWishes(player: model.player) }
        over()
        client.onParty = { [weak self] event in self?.received(event) }
    }

    /// Unpaired: the hub ends the party of a device that isn't there any more.
    func detach() {
        client = nil
        over()
    }

    /// Connected again. A hub that still has this iPhone's party says so itself; one that was started anew has none.
    func connected() {
        guard state != nil, let client else { return }
        Task { [weak self] in
            do {
                try await client.updateParty(options: Self.options)
            } catch let error as HubError where error.code == HubErrorCode.noParty {
                self?.over()
            } catch {}
        }
    }

    func open() async {
        guard let client, state == nil, !isStarting else { return }
        isStarting = true
        problem = nil
        defer { isStarting = false }
        do {
            chosenURL = 0
            let opened = try await client.openParty(Self.options, now: now())
            received(.changed(opened))
        } catch let error as HubError where error.code == HubErrorCode.partyBusy {
            problem = String(localized: "Another device already has a party on this hub.", bundle: .app)
        } catch let error as HubError where error.code == HubErrorCode.partyUnavailable {
            problem = String(localized: "The hub can't show the page right now: it isn't in a home network, or other programs use its ports.", bundle: .app)
        } catch {
            problem = HubSession.message(for: error)
        }
    }

    func end() async {
        guard let client else { return }
        do {
            try await client.closeParty()
            over()
        } catch let error as HubError where error.code == HubErrorCode.noParty {
            over()
        } catch {
            model?.hub?.report(error)
        }
    }

    func act(_ action: HubPartyAction, _ id: String) {
        guard let client else { return }
        Task { try? await client.partyAct(action, id) }
    }

    private func received(_ event: HubPartyEvent) {
        switch event {
        case .changed(let party):
            refresh(party)
        case .search(let id, let query):
            search(id, query)
        case .ended(let reason):
            if state != nil, reason == HubPartyEndReason.time {
                model?.show(AppModel.Toast(text: String(localized: "The party is over: its time was up.", bundle: .app), symbol: "person.2.fill"), seconds: 3)
            }
            over()
        }
    }

    private func refresh(_ party: HubPartyState) {
        guard let wishes else { return }
        // The app was started anew while its party went on: its wishes are in the restored queue already.
        let adopts = state == nil
        state = party
        let items = party.wishes.compactMap { wish in
            Track(hub: wish.track).map {
                PartyWishItem(id: wish.id, guest: wish.guest, track: $0, votes: wish.votes,
                              isQueued: wish.status == HubPartyWishStatus.queued,
                              isOut: [HubPartyWishStatus.removed, HubPartyWishStatus.withdrawn, HubPartyWishStatus.declined].contains(wish.status))
            }
        }
        if adopts { wishes.adopt(items, playing: party.wishes.first { $0.status == HubPartyWishStatus.playing }?.id) }
        wishes.apply(items)
        revision += 1
        for wish in party.wishes where wish.status == HubPartyWishStatus.waiting && announced.insert(wish.id).inserted {
            model?.show(AppModel.Toast(text: String(localized: "\(wish.guest) wishes for “\(wish.track.displayTitle)”", bundle: .app), symbol: "person.2.fill",
                                       undo: { [weak self] in self?.act(.accept, wish.id) }, action: String(localized: "Accept", bundle: .app)), seconds: 5)
        }
        tellSoon()
    }

    private func over() {
        telling?.cancel()
        telling = nil
        announced = []
        wishes?.clear()
        if state != nil { state = nil }
        revision += 1
    }

    /// A guest's search, where this iPhone's own searches go. The hub limits them and remembers the answers.
    private func search(_ id: String, _ query: String) {
        guard let model, let client else { return }
        Task {
            // What was searched for is the guest's: it goes into no log and no search history.
            let found = try? await model.search(query, scope: .songs)
            try? await client.partyResult(id, found.map { $0.tracks.filter(\.isPlayable).prefix(30).map { HubTrack($0).withinLimits() } })
        }
    }

    // MARK: The player

    func playerChanged(_ change: PlayerChange) {
        guard state != nil, change != .timing else { return }
        if change == .queue || change == .track, wishes?.playerChanged() == true { revision += 1 }
        tellSoon()
    }

    /// "Wish from Anna" for a song of the queue a guest wished for, as long as the party runs.
    func guest(of entry: UUID) -> String? {
        _ = revision
        return state == nil ? nil : wishes?.wish(of: entry)?.guest
    }

    private func now() -> HubPartyNow? {
        guard let player = model?.player else { return nil }
        func entry(_ entry: QueueEntry) -> HubPartyQueueEntry {
            HubPartyQueueEntry(track: HubTrack(entry.track).withinLimits(), wishId: wishes?.wish(of: entry.uid)?.id)
        }
        return HubPartyNow(current: player.currentEntry.map(entry), isPlaying: player.isPlaying,
                           queue: player.upNext.prefix(HubPartyNow.maxQueue).map(entry))
    }

    private func tellSoon() {
        telling?.cancel()
        telling = Task { [weak self] in
            try? await Task.sleep(for: .milliseconds(250))
            guard !Task.isCancelled, let self, self.state != nil, let client = self.client, let now = self.now() else { return }
            try? await client.updateParty(now: now)
        }
    }
}
