import Foundation
import Testing
@testable import SonglessHubKit

/// A party of this device on the hub (section 7b).
@MainActor
@Suite(.serialized) struct HubPartyTests {
    private let party = ##"{"url":"http://192.168.1.5:7847/#key","options":{"approve":true,"limit":2,"votes":false,"hours":4},"endsAt":1765400000000,"guests":[{"id":"g1","name":"Anna","here":true,"blocked":false,"open":1}],"wishes":[{"id":"w1","guestId":"g1","guest":"Anna","track":{"id":"t1","provider":"youtubeMusic","title":"One"},"status":"waiting","votes":1,"at":5}]}"##

    private func connected(features: String = #"["library","party"]"#) async throws -> (HubClient, FakeHubTransport.Socket) {
        let transport = FakeHubTransport()
        let client = HubClient(credentials: HubCredentials(hubURL: URL(string: "http://192.168.1.5:7843")!, deviceId: "me", token: "slh1_secret",
                                                           fingerprint: nil, hubId: "h1", hubName: "Test Hub"),
                               device: HubDeviceInfo(kind: "iphone", model: "iPhone17,1", appVersion: "1.1.0"), transport: transport)
        client.start()
        #expect(await eventually { transport.sockets.count == 1 })
        let socket = transport.sockets[0]
        socket.open()
        socket.hubSends(welcomeText().replacingOccurrences(of: #""protocol":1,"deviceId""#, with: #""protocol":1,"features":\#(features),"deviceId""#))
        #expect(await eventually { client.connectionState == .connected })
        return (client, socket)
    }

    @Test func onlyAHubThatCanHasAParty() async throws {
        let (with, _) = try await connected()
        #expect(with.hasParty)
        with.stop()
        let (without, _) = try await connected(features: #"["library"]"#)
        #expect(!without.hasParty)
        without.stop()
    }

    @Test func opensUpdatesAndDecides() async throws {
        let (client, socket) = try await connected()
        let one = HubPartyQueueEntry(track: HubTrack(id: "t1", provider: "youtubeMusic", title: "One"), wishId: "w1")
        let opening = Task { try await client.openParty(HubPartyOptions(approve: true, limit: 2, votes: false, hours: 4),
                                                        now: HubPartyNow(current: one, isPlaying: true, queue: [])) }
        #expect(await eventually { !socket.sent(HubMessageType.partyOpen).isEmpty })
        let open = try #require(socket.sent(HubMessageType.partyOpen).first)
        #expect(socket.sent.contains { $0.contains(#""approve":true"#) && $0.contains(#""wishId":"w1""#) })
        socket.hubSends(#"{"type":"ok","re":"\#(open.id!)","data":{"party":\#(party)}}"#)
        let state = try await opening.value
        #expect(state.url.hasSuffix("#key"))
        #expect(state.options == HubPartyOptions(approve: true, limit: 2, votes: false, hours: 4))
        #expect(state.wishes.first?.track.title == "One")

        let deciding = Task { try await client.partyAct(.accept, "w1") }
        #expect(await eventually { !socket.sent(HubMessageType.partyAct).isEmpty })
        #expect(socket.sent.last?.contains(#""action":"accept""#) == true)
        socket.hubSends(#"{"type":"error","re":"\#(socket.sent(HubMessageType.partyAct)[0].id!)","data":{"code":"noParty"}}"#)
        await #expect(throws: HubError(HubErrorCode.noParty)) { try await deciding.value }
        client.stop()
    }

    @Test func hearsOfWishesSearchesAndTheEnd() async throws {
        let (client, socket) = try await connected()
        var heard: [String] = []
        client.onParty = { event in
            switch event {
            case .changed(let party): heard.append("changed \(party.guests.count)")
            case .search(let id, let query): heard.append("search \(id) \(query)")
            case .ended(let reason): heard.append("ended \(reason)")
            }
        }
        socket.hubSends(#"{"type":"party.changed","data":{"party":\#(party)}}"#)
        socket.hubSends(#"{"type":"party.search","data":{"searchId":"s1","query":"daft punk"}}"#)
        socket.hubSends(#"{"type":"party.ended","data":{"reason":"time"}}"#)
        #expect(await eventually { heard.count == 3 })
        #expect(heard == ["changed 1", "search s1 daft punk", "ended time"])
        client.stop()
    }
}
