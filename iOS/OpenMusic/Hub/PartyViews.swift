import OpenMusicCore
import SonglessHubKit
import SwiftUI

/// "Listening Together" in Devices & Hub and in the Devices sheet: only what the hub can do.
struct TogetherSection: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        if let hub = model.hub, let client = hub.client, client.hasParty || hub.party.state != nil || hub.sync.isAvailable || hub.sync.isActive {
            Section {
                if client.hasParty || hub.party.state != nil {
                    NavigationLink { PartyPage() } label: { PartyRow(party: hub.party) }
                }
                if hub.sync.isAvailable || hub.sync.isActive {
                    NavigationLink { SyncPage() } label: { SyncRow(sync: hub.sync) }
                }
            } header: {
                Text("Listening Together").foregroundStyle(.secondaryText)
            }
        }
    }
}

private struct PartyRow: View {
    let party: PartySession

    var body: some View {
        let waiting = party.state?.wishes.filter { $0.status == HubPartyWishStatus.waiting }.count ?? 0
        TogetherLabel(symbol: "person.2.fill", title: "Party", isOn: party.state != nil) {
            if let state = party.state {
                waiting > 0 ? Text("Waiting for your OK: \(waiting)") : Text("Guests: \(state.guests.filter { $0.here && !$0.blocked }.count)")
            } else {
                Text("Guests in your Wi-Fi scan a code, wish for songs and vote.")
            }
        }
    }
}

/// A row of `TogetherSection`: a symbol, a name, and what is going on.
struct TogetherLabel<Detail: View>: View {
    let symbol: String
    let title: LocalizedStringKey
    let isOn: Bool
    @ViewBuilder let detail: Detail

    var body: some View {
        HStack(spacing: 12) {
            Image(systemName: symbol)
                .font(.system(size: 18))
                .frame(width: 34, height: 34)
                .foregroundStyle(isOn ? Color.songless : .primary)
                .accessibilityHidden(true)
            VStack(alignment: .leading, spacing: 2) {
                Text(title).foregroundStyle(isOn ? Color.songless : .primary)
                detail.font(.footnote).foregroundStyle(.secondaryText)
            }
        }
        .accessibilityElement(children: .combine)
    }
}

/// The party: its code, the wishes, the guests and what they may.
struct PartyPage: View {
    @Environment(AppModel.self) private var model
    @State private var confirmsEnd = false
    @AppStorage(PartySession.approveKey) private var approve = false
    @AppStorage(PartySession.limitKey) private var limit = 3
    @AppStorage(PartySession.votesKey) private var votes = true
    @AppStorage(PartySession.hoursKey) private var hours = 6

    var body: some View {
        Form {
            if let hub = model.hub {
                let party = hub.party
                if let state = party.state {
                    invitation(party)
                    wishes(state, party)
                    guests(state, party)
                } else {
                    Section {
                        Button {
                            Task { await party.open() }
                        } label: {
                            HStack {
                                Label("Start a Party", systemImage: "qrcode")
                                Spacer()
                                if party.isStarting { ProgressView() }
                            }
                        }
                        .disabled(party.isStarting || !hub.isConnected)
                    } footer: {
                        VStack(alignment: .leading, spacing: 6) {
                            if let problem = party.problem {
                                Label(problem, systemImage: "exclamationmark.triangle.fill").foregroundStyle(.orange)
                            }
                            Text("Guests in your Wi-Fi scan a code with their phone, wish for songs and vote. They need no app and no account.")
                                .foregroundStyle(.secondaryText)
                        }
                    }
                }
                rules(party)
            }
        }
        .navigationTitle("Party")
        .navigationBarTitleDisplayMode(.inline)
        .confirmationDialog("End the party?", isPresented: $confirmsEnd, titleVisibility: .visible) {
            Button("End the Party", role: .destructive) { Task { await model.hub?.party.end() } }
        } message: {
            Text("The page closes for everyone. Songs already in the queue stay.")
        }
    }

    // MARK: The code

    @ViewBuilder private func invitation(_ party: PartySession) -> some View {
        Section {
            VStack(spacing: 14) {
                if let url = party.url, let image = QRCode.image(url) {
                    Image(uiImage: image)
                        .interpolation(.none)
                        .resizable()
                        .scaledToFit()
                        .frame(maxWidth: 240, maxHeight: 240)
                        .padding(14)
                        .background(.white, in: .rect(cornerRadius: 16))
                        .accessibilityLabel("QR code of the party")
                    Text(verbatim: url.split(separator: "#").first.map(String.init) ?? url)
                        .font(.footnote.monospaced())
                        .foregroundStyle(.secondaryText)
                }
                Text("Scan to join").font(.headline)
                Text("Guests point their phone's camera at the code. They have to be in the same Wi-Fi as your hub.")
                    .font(.subheadline)
                    .multilineTextAlignment(.center)
                    .foregroundStyle(.secondaryText)
                if let ends = party.endsAt {
                    Text("Open until \(ends.formatted(.dateTime.hour().minute().locale(AppLanguage.locale)))")
                        .font(.footnote)
                        .foregroundStyle(.secondaryText)
                }
            }
            .frame(maxWidth: .infinity)
            .padding(.vertical, 8)
            if party.urls.count > 1 {
                Picker("Address", selection: Binding(get: { party.chosenURL }, set: { party.chosenURL = $0 })) {
                    ForEach(Array(party.urls.enumerated()), id: \.offset) { index, url in
                        Text(verbatim: URL(string: url)?.host() ?? url).tag(index)
                    }
                }
            }
            if let url = party.url.flatMap(URL.init(string:)) {
                ShareLink(item: url) { Label("Share the Link", systemImage: "square.and.arrow.up") }
            }
            Button("End the Party", systemImage: "xmark.circle", role: .destructive) { confirmsEnd = true }
        } footer: {
            if party.urls.count > 1 {
                Text("Doesn't the page open? Try another address").foregroundStyle(.secondaryText)
            }
        }
    }

    // MARK: Wishes and guests

    @ViewBuilder private func wishes(_ state: HubPartyState, _ party: PartySession) -> some View {
        let waiting = state.wishes.filter { $0.status == HubPartyWishStatus.waiting }
        let coming = state.wishes.filter { $0.status == HubPartyWishStatus.queued || $0.status == HubPartyWishStatus.playing }
            .sorted { a, b in
                let first = a.status == HubPartyWishStatus.playing, second = b.status == HubPartyWishStatus.playing
                return first != second ? first : a.votes != b.votes ? a.votes > b.votes : a.at < b.at
            }
        if !waiting.isEmpty {
            Section {
                ForEach(waiting) { wish in
                    HStack(spacing: 4) {
                        WishRow(wish: wish, showsVotes: false)
                        Button("Accept", systemImage: "checkmark.circle.fill") { party.act(.accept, wish.id) }
                            .foregroundStyle(Color.songless)
                            .accessibilityLabel("Accept “\(wish.track.displayTitle)”")
                        Button("Decline", systemImage: "xmark.circle.fill") { party.act(.decline, wish.id) }
                            .foregroundStyle(.secondaryText)
                            .accessibilityLabel("Decline “\(wish.track.displayTitle)”")
                    }
                    .buttonStyle(PartyActionStyle())
                }
            } header: {
                Text("Waiting for Your OK").foregroundStyle(.secondaryText)
            }
        }
        Section {
            if coming.isEmpty {
                Text("No wishes yet. They show up here and in the queue.").foregroundStyle(.secondaryText)
            }
            ForEach(coming) { wish in
                HStack(spacing: 4) {
                    WishRow(wish: wish, showsVotes: state.options.votes)
                    if wish.status == HubPartyWishStatus.queued {
                        Button("Remove", systemImage: "xmark.circle.fill") { party.act(.remove, wish.id) }
                            .foregroundStyle(.secondaryText)
                            .accessibilityLabel("Remove “\(wish.track.displayTitle)”")
                    }
                }
                .buttonStyle(PartyActionStyle())
            }
        } header: {
            Text("Wishes").foregroundStyle(.secondaryText)
        }
    }

    private func guests(_ state: HubPartyState, _ party: PartySession) -> some View {
        Section {
            if state.guests.isEmpty { Text("Nobody is here yet.").foregroundStyle(.secondaryText) }
            ForEach(state.guests) { guest in
                HStack {
                    VStack(alignment: .leading, spacing: 2) {
                        Text(verbatim: guest.name)
                        (guest.blocked ? Text("Blocked") : guest.here ? Text("Open wishes: \(guest.open)") : Text("Away"))
                            .font(.footnote)
                            .foregroundStyle(.secondaryText)
                    }
                    Spacer()
                    Button(guest.blocked ? "Unblock" : "Block") { party.act(guest.blocked ? .unblock : .block, guest.id) }
                        .buttonStyle(.bordered)
                        .accessibilityLabel(guest.blocked ? "Unblock \(guest.name)" : "Block \(guest.name)")
                }
            }
        } header: {
            Text("Guests").foregroundStyle(.secondaryText)
        }
    }

    // MARK: What guests may

    private func rules(_ party: PartySession) -> some View {
        Section {
            Toggle(isOn: $approve) {
                Text("Approve Wishes First")
                Text("Off: every wish goes straight into the queue. On: you say yes or no to each one.")
            }
            Picker(selection: $limit) {
                ForEach([1, 2, 3, 5, 10], id: \.self) { Text($0, format: .number).tag($0) }
                Text("No Limit").tag(0)
            } label: {
                Text("Wishes per Guest")
                Text("So many at once. When one has played, there's room for another.")
            }
            Toggle(isOn: $votes) {
                Text("Voting")
                Text("Wishes with more votes play sooner.")
            }
            Picker(selection: $hours) {
                ForEach([2, 4, 6, 12, 24], id: \.self) { Text("\($0) hours").tag($0) }
            } label: {
                Text("Ends by Itself")
                Text("The page closes after this time, also when you forget it.")
            }
        } header: {
            Text("Rules for Guests").foregroundStyle(.secondaryText)
        } footer: {
            Text("Guests see what plays and the next songs, nothing else of yours. Names, wishes and votes are only kept while the party runs. Ending it closes the page for everyone. While this iPhone is asleep with the music paused, guests can't search.")
                .foregroundStyle(.secondaryText)
        }
        .onChange(of: [approve ? 1 : 0, limit, votes ? 1 : 0, hours]) { party.optionsChanged() }
    }
}

/// Symbol buttons in a row: each its own, with room for a finger.
private struct PartyActionStyle: ButtonStyle {
    func makeBody(configuration: Configuration) -> some View {
        configuration.label
            .labelStyle(.iconOnly)
            .font(.title3)
            .frame(width: 44, height: 44)
            .contentShape(.rect)
            .opacity(configuration.isPressed ? 0.5 : 1)
    }
}

private struct WishRow: View {
    let wish: HubPartyWish
    let showsVotes: Bool

    var body: some View {
        HStack(spacing: 12) {
            ArtworkView(artwork: wish.track.artwork, points: 44)
                .frame(width: 44, height: 44)
                .clipShape(.rect(cornerRadius: 6))
            VStack(alignment: .leading, spacing: 2) {
                Text(verbatim: wish.track.displayTitle).lineLimit(1)
                Text(verbatim: wish.track.artistLine).font(.footnote).foregroundStyle(.secondaryText).lineLimit(1)
                HStack(spacing: 8) {
                    Text("Wish from \(wish.guest)")
                    if wish.status == HubPartyWishStatus.playing { Text("Playing").foregroundStyle(Color.songless) }
                    else if showsVotes { Text("Votes: \(wish.votes)") }
                }
                .font(.caption)
                .foregroundStyle(.secondaryText)
                .lineLimit(1)
            }
            Spacer(minLength: 0)
        }
        .accessibilityElement(children: .combine)
    }
}

/// "Wish from Anna" at a song of the queue.
struct WishBadge: View {
    let entry: UUID
    @Environment(AppModel.self) private var model

    var body: some View {
        if let guest = model.hub?.party.guest(of: entry) {
            Label("Wish from \(guest)", systemImage: "person.2.fill")
                .font(.caption2.weight(.semibold))
                .lineLimit(1)
                .padding(.horizontal, 6)
                .padding(.vertical, 2)
                .background(.white.opacity(0.16), in: .capsule)
                .foregroundStyle(.white.opacity(0.9))
        }
    }
}
