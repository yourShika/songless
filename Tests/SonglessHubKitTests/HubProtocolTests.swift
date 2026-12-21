import Foundation
import Testing
@testable import SonglessHubKit

/// The wire format against hub/PROTOCOL.md's own examples, pairing links, codes, pins and addresses.
@Suite struct HubProtocolTests {
    @Test func welcomeFromTheSpecDecodes() throws {
        let text = #"""
        {"type":"welcome","re":"hello","data":{"protocol":1,"deviceId":"d1e1","hub":{"id":"0123","name":"Songless Hub (living-room)","version":"0.1.0"},
         "serverTime":1765396800000,"heartbeatSeconds":15,"presenceTimeoutSeconds":45,
         "snapshot":{"devices":[{"id":"d1e1","name":"Riley's iPhone","kind":"iphone","model":"iPhone17,1","appVersion":"1.4.0","online":true,"lastSeenAt":1765396800000,"pairedAt":1765300000000},
                                {"id":"9e41","name":"Desktop","kind":"pc","online":true,"lastSeenAt":1765396790000,"pairedAt":1765300100000,"future":"ignored"}],
                     "states":[{"deviceId":"9e41","state":{"track":{"id":"4uLU6hMCjMI75M1A2tKUQC","provider":"spotify","title":"Get Lucky","artists":[{"name":"Daft Punk"}],"durationMs":369000},"positionMs":133000,"positionAt":1765396795000,"isPlaying":true,"volume":0.5,"updatedAt":1765396795000}}],
                     "activeDeviceId":"9e41"}}}
        """#
        let envelope = try HubEnvelope.parse(text)
        #expect(envelope.type == "welcome")
        #expect(envelope.re == "hello")
        let welcome = try #require(envelope.data(as: HubWelcome.self))
        #expect(welcome.deviceId == "d1e1")
        #expect(welcome.hub.name == "Songless Hub (living-room)")
        #expect(welcome.heartbeatSeconds == 15)
        #expect(welcome.snapshot.devices.count == 2)
        #expect(welcome.snapshot.devices[1].model == nil)
        #expect(welcome.snapshot.activeDeviceId == "9e41")
        let state = try #require(welcome.snapshot.states.first?.state)
        #expect(state.track?.title == "Get Lucky")
        #expect(state.track?.artists == [HubArtist(name: "Daft Punk")])
        #expect(state.volume == 0.5)
        // Live position: 5 s after the anchor, still under the duration.
        #expect(state.livePositionMs(at: 1765396800000) == 138000)
        #expect(state.livePositionMs(at: 1765396795000 + 1_000_000) == 369000)
    }

    @Test func livePositionMovesAtTheSongsTempo() throws {
        let text = #"{"type":"state.changed","data":{"deviceId":"a","state":{"positionMs":2000,"positionAt":1000,"isPlaying":true,"rate":1.5}}}"#
        var state = try #require(try HubEnvelope.parse(text).data(as: StateChangedData.self)?.state)
        #expect(state.livePositionMs(at: 3000) == 5000)
        state.rate = nil
        #expect(state.livePositionMs(at: 3000) == 4000)
    }

    /// `loading` goes out as said, false too, and an older app's state has none.
    @Test func loadingIsSaidAndMayBeMissing() throws {
        let old = #"{"type":"state.changed","data":{"deviceId":"a","state":{"positionMs":0,"isPlaying":false}}}"#
        #expect(try #require(try HubEnvelope.parse(old).data(as: StateChangedData.self)?.state).loading == nil)
        let loads = #"{"type":"state.changed","data":{"deviceId":"a","state":{"positionMs":0,"isPlaying":false,"loading":true}}}"#
        #expect(try #require(try HubEnvelope.parse(loads).data(as: StateChangedData.self)?.state).loading == true)
        let paused = HubPlaybackState(track: nil, positionMs: 0, isPlaying: false, loading: false)
        #expect(try HubEnvelope.encode(HubMessageType.statePublish, data: StatePublishData(state: paused)).contains(#""loading":false"#))
    }

    @Test func nullStateAndActiveDeviceDecode() throws {
        let changed = try HubEnvelope.parse(#"{"type":"state.changed","data":{"deviceId":"9e41","state":null}}"#)
        let data = try #require(changed.data(as: StateChangedData.self))
        #expect(data.deviceId == "9e41")
        #expect(data.state == nil)
        let active = try HubEnvelope.parse(#"{"type":"active.changed","data":{"deviceId":null}}"#)
        #expect(active.data(as: DeviceIDData.self)?.deviceId == nil)
    }

    @Test func errorsCarryReasonAndRetry() throws {
        let envelope = try HubEnvelope.parse(#"{"type":"error","re":"r8","data":{"code":"commandFailed","reason":"providerUnavailable","message":"Spotify isn't signed in on Desktop"}}"#)
        let error = HubError(try #require(envelope.data(as: ErrorData.self)))
        #expect(error.code == "commandFailed")
        #expect(error.reason == "providerUnavailable")
        #expect(envelope.re == "r8")
    }

    @Test func outgoingMessagesLeaveNilFieldsOut() throws {
        let command = CommandSendData(target: "9e41", command: .seek(60000), commandId: "6F1C")
        let text = try HubEnvelope.encode(HubMessageType.commandSend, id: "r7", data: command)
        let object = try #require(try JSONSerialization.jsonObject(with: Data(text.utf8)) as? [String: Any])
        #expect(object["type"] as? String == "command.send")
        #expect(object["id"] as? String == "r7")
        #expect(object["re"] == nil)
        let data = try #require(object["data"] as? [String: Any])
        let sent = try #require(data["command"] as? [String: Any])
        #expect(sent["kind"] as? String == "seek")
        #expect((sent["positionMs"] as? NSNumber)?.int64Value == 60000)
        #expect(sent["track"] == nil)
        #expect(sent["volume"] == nil)
        // No payload: no data field at all.
        let ping = HubEnvelope.encode(HubMessageType.ping, id: "r1")
        #expect(ping == #"{"id":"r1","type":"ping"}"# || ping == #"{"type":"ping","id":"r1"}"#)
    }

    @Test func playbackStateRoundTrips() throws {
        let track = HubTrack(id: "dQw4w9WgXcQ", provider: HubProvider.youtubeMusic, title: "Song", artists: [HubArtist(name: "A", id: "UC1")],
                             album: HubAlbum(title: "Album"), artworkUrl: "https://i.ytimg.com/vi/x/hq.jpg", durationMs: 200_000,
                             extra: ["setVideoId": "abc"])
        let state = HubPlaybackState(track: track, positionMs: 1000, positionAt: 5, isPlaying: true, volume: 1, shuffle: false,
                                     repeat: "all", queue: HubQueueSnapshot(tracks: [track], index: 0, total: 1))
        let text = try HubEnvelope.encode(HubMessageType.statePublish, data: StatePublishData(state: state))
        #expect(text.contains("https://i.ytimg.com/vi/x/hq.jpg"))
        #expect(!text.contains("updatedAt"))
        struct Wrapper: Decodable { var state: HubPlaybackState }
        let back = try #require(try HubEnvelope.parse(text).data(as: Wrapper.self))
        #expect(back.state == state)
    }

    @Test func incomingCommandDecodes() throws {
        let text = #"{"type":"command","data":{"commandId":"c_1a2b","from":"d1e1","command":{"kind":"playTrack","track":{"id":"x","provider":"soundcloud","title":"T","artists":[]},"queue":[{"id":"x","provider":"soundcloud","title":"T"}],"index":0,"positionMs":1000,"positionAt":10,"transferId":"t1"},"expiresAt":1765396820000}}"#
        let command = try #require(try HubEnvelope.parse(text).data(as: HubIncomingCommand.self))
        #expect(command.command.kind == "playTrack")
        #expect(command.command.queue?.first?.artists == [])
        #expect(command.command.transferId == "t1")
        #expect(command.expiresAt == 1765396820000)
    }

    // MARK: Pairing links and codes

    @Test func pairingLinkFromTheSpecParses() throws {
        let text = "songless://pair?hub=https%3A%2F%2F192.168.1.20%3A7843&code=12345678&fp=TqPXI0V6%2BUmw%2B12BEk3eGBbYpbu0WNtEFSWYl1aBSqo%3D&name=Songless%20Hub"
        let link = try #require(HubPairingLink(text))
        #expect(link.hubURL.absoluteString == "https://192.168.1.20:7843")
        #expect(link.code == "12345678")
        #expect(link.fingerprint == "TqPXI0V6+Umw+12BEk3eGBbYpbu0WNtEFSWYl1aBSqo=")
        #expect(link.hubName == "Songless Hub")
        #expect(link.string == text)
        #expect(HubPairingLink(link.string) == link)
    }

    @Test func pairingLinksAreStrict() {
        #expect(HubPairingLink("https://example.com/pair?code=1") == nil)
        #expect(HubPairingLink("songless://pair?code=12345678") == nil)
        #expect(HubPairingLink("songless://pair?hub=ftp%3A%2F%2Fx&code=12345678") == nil)
        let spaced = HubPairingLink("songless://pair?hub=http%3A%2F%2Fhub.local%3A7843&code=1234%205678")
        #expect(spaced?.code == "12345678")
        #expect(spaced?.fingerprint == nil)
    }

    @Test func codes() {
        #expect(HubPairingCode.normalize("1234 5678") == "12345678")
        #expect(HubPairingCode.normalize("1234-5678") == "12345678")
        #expect(HubPairingCode.format("12345678") == "1234 5678")
        #expect(HubPairingCode.isWellFormed("1234 5678"))
        #expect(!HubPairingCode.isWellFormed("1234 567"))
        #expect(!HubPairingCode.isWellFormed("1234 567a"))
        #expect(!HubPairingCode.isWellFormed("１２３４５６７８"))
    }

    // MARK: Pins

    @Test func shortFingerprintMatchesTheHub() {
        #expect(HubFingerprint.short("TqPXI0V6+Umw+12BEk3eGBbYpbu0WNtEFSWYl1aBSqo=") == "4EA3 D723 457A F949")
        #expect(HubFingerprint.short("not base64!") == "not base64!")
    }

    @Test func sha256KnownAnswers() {
        let abc = HubFingerprint.sha256(Data("abc".utf8)).map { String(format: "%02x", $0) }.joined()
        #expect(abc == "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad")
        let long = HubFingerprint.sha256(Data(String(repeating: "a", count: 1000).utf8)).map { String(format: "%02x", $0) }.joined()
        #expect(long == "41edece42d63e8d9bf515a9ba6932e1c20cbc9f5a5d134645adb5db1b9737ea3")
    }

    @Test func pinOfARawP256Key() {
        // Any 65-byte uncompressed point: the pin is SHA-256 over the fixed SPKI header and the point.
        var raw = Data([0x04])
        raw.append(Data((1...64).map { UInt8($0) }))
        let pin = HubFingerprint.pin(rawP256Key: raw)
        #expect(pin == HubFingerprint.sha256(Data(HubFingerprint.p256Header) + raw).base64EncodedString())
        #expect(HubFingerprint.pin(rawP256Key: Data([0x04, 1, 2])) == nil)
        #expect(HubFingerprint.matches("abc=", "abc="))
        #expect(!HubFingerprint.matches("abc=", "abd="))
    }

    // MARK: Addresses

    @Test func localAddresses() {
        // Tailscale's addresses and names count too (LocalNetwork.IsLocal in C#, the same lists).
        for host in ["192.168.1.20", "10.0.0.1", "172.20.1.1", "127.0.0.1", "169.254.3.4", "hub.local", "localhost", "hub", "[fe80::1%en0]", "fd00::5",
                     "living-room.tail1234.ts.net", "HUB.tail1234.ts.net.", "100.101.102.103", "100.64.0.1", "100.127.255.254", "[fd7a:115c:a1e0::1]"] {
            #expect(HubAddress.isLocal(host: host), "\(host)")
        }
        for host in ["8.8.8.8", "172.32.0.1", "hub.example.org", "100.63.255.255", "100.128.0.1", "ts.net", "hub.ts.net.example.com", "2001:db8::1"] {
            #expect(!HubAddress.isLocal(host: host), "\(host)")
        }
        #expect(HubAddress.isAllowed(URL(string: "http://192.168.1.5:7843")!))
        #expect(!HubAddress.isAllowed(URL(string: "http://hub.example.org")!))
        #expect(HubAddress.isAllowed(URL(string: "https://hub.example.org")!))
    }

    @Test func candidatesForTypedAddresses() {
        #expect(HubAddress.candidates("192.168.1.5").map(\.absoluteString) == ["https://192.168.1.5:7843", "http://192.168.1.5:7843"])
        #expect(HubAddress.candidates("hub.local:9000").map(\.absoluteString) == ["https://hub.local:9000", "http://hub.local:9000"])
        // Tailscale: the hub's own port, else where `tailscale serve` puts it.
        #expect(HubAddress.candidates("living-room.tail1234.ts.net").map(\.absoluteString)
            == ["https://living-room.tail1234.ts.net:7843", "https://living-room.tail1234.ts.net", "http://living-room.tail1234.ts.net:7843"])
        #expect(HubAddress.candidates("100.101.102.103").map(\.absoluteString)
            == ["https://100.101.102.103:7843", "https://100.101.102.103", "http://100.101.102.103:7843"])
        #expect(HubAddress.candidates("http://192.168.1.5").map(\.absoluteString) == ["http://192.168.1.5:7843"])
        #expect(HubAddress.candidates("http://hub.example.org").isEmpty)
        #expect(HubAddress.candidates("https://hub.example.org/songless/").map(\.absoluteString) == ["https://hub.example.org/songless"])
        #expect(HubAddress.candidates("  ").isEmpty)
    }

    @Test func webSocketURLs() {
        #expect(HubAddress.webSocketURL(for: URL(string: "https://hub.example.org")!)?.absoluteString == "wss://hub.example.org/v1/ws")
        #expect(HubAddress.webSocketURL(for: URL(string: "http://192.168.1.5:7843/")!)?.absoluteString == "ws://192.168.1.5:7843/v1/ws")
        #expect(HubAddress.endpoint(URL(string: "https://h.org/base/")!, "/v1/pair").absoluteString == "https://h.org/base/v1/pair")
    }
}
