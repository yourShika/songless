import Foundation
import OpenMusicCore
import Testing
@testable import SoundCloudKit

/// Which of a song's encodings plays, and what is remembered of one that has none. (In the client's suite: they share the stub.)
extension SoundCloudClientTests {
    /// A song that lists these encodings: preset, protocol, kind; and whether they are a preview.
    private static func song(_ id: String, _ encodings: [(String, String, String)], policy: String = "ALLOW", snipped: Bool = false) -> String {
        let list = encodings.map { preset, proto, kind in
            #"{"url":"https://api-v2.soundcloud.com/media/\#(id)/\#(preset)","preset":"\#(preset)","snipped":\#(snipped),"format":{"protocol":"\#(proto)","mime_type":"\#(kind)"}}"#
        }
        return #"{"id":\#(id),"kind":"track","title":"Quiet Harbour","duration":200000,"full_duration":200000,"policy":"\#(policy)","media":{"transcodings":["#
            + list.joined(separator: ",") + "]}}"
    }

    private static let encodings = [("aac_160k", "hls", "audio/mp4; codecs=\\\"mp4a.40.2\\\""), ("abr_sq", "hls", "audio/mpegurl"),
                                    ("mp3_1", "progressive", "audio/mpeg"), ("mp3_0", "hls", "audio/mpeg"), ("opus_0", "hls", "audio/ogg; codecs=\\\"opus\\\"")]

    /// Resolves the song; `answers` is the last part of the streams that are there.
    private func resolve(_ id: String, _ song: String, answering there: Set<String>) async throws -> PlayableStream {
        SoundCloudStub.reset { r in
            if r.path == "/tracks/\(id)" { return .json(song) }
            if let name = r.path.split(separator: "/").last.map(String.init), r.path.hasPrefix("/media/"), there.contains(name) {
                return .json(#"{"url":"https://cf-media.sndcdn.com/\#(name)"}"#)
            }
            return .status(404)
        }
        return try await SoundCloudStreamResolver(client: makeClient()).resolveStream(for: Track(providerID: id, provider: .soundcloud, title: "Quiet Harbour"))
    }

    private var askedStreams: [String] { SoundCloudStub.requests.filter { $0.path.hasPrefix("/media/") }.map { $0.url.lastPathComponent } }

    @Test func anEncodingThatIsMissingGivesWayToTheNext() async throws {
        defer { cleanUp() }
        let order = SoundCloudStreamResolver.playable(try JSONDecoder.soundCloud.decode(SCTrack.self, from: Data(Self.song("1", Self.encodings).utf8)).media?.transcodings ?? [])
            .compactMap(\.preset)
        // The master playlist and Opus aren't among them.
        #expect(order.count == 3 && !order.contains("abr_sq") && !order.contains("opus_0"))
        for (i, preset) in order.enumerated() {
            let id = "90000010\(i)"
            let stream = try await resolve(id, Self.song(id, Self.encodings), answering: [preset, "abr_sq"])
            #expect(stream.url.lastPathComponent == preset)
            #expect(askedStreams == Array(order.prefix(i + 1)))
            #expect(SoundCloudUnavailable.remembered(id) == nil)
        }
    }

    @Test func aSongNoneOfWhoseEncodingsIsThereIsGoneForADay() async throws {
        defer { cleanUp() }
        let id = "900000201", now = Date()
        defer { SoundCloudUnavailable.forget(id) }
        do {
            _ = try await resolve(id, Self.song(id, Self.encodings), answering: ["abr_sq"])
            Issue.record("it played")
        } catch {
            #expect(LoadFailures.isFinal(error))
            #expect((error as? SoundCloudUnavailable)?.reason == .missing)
        }
        #expect(!askedStreams.contains("abr_sq"))
        #expect(SoundCloudUnavailable.remembered(id, now: now.addingTimeInterval(23 * 3600)) != nil)
        #expect(SoundCloudUnavailable.remembered(id, now: now.addingTimeInterval(25 * 3600)) == nil)
        // A label's no holds a week.
        SoundCloudUnavailable.remember(.protected, for: id)
        #expect(SoundCloudUnavailable.remembered(id, now: now.addingTimeInterval(6 * 24 * 3600)) != nil)
        #expect(SoundCloudUnavailable.remembered(id, now: now.addingTimeInterval(8 * 24 * 3600)) == nil)
        SoundCloudUnavailable.forget(id)
        #expect(SoundCloudUnavailable.remembered(id) == nil)
    }

    @Test func aPreviewIsFinalAndASoundCloudInTroubleIsNot() async throws {
        defer { cleanUp() }
        let id = "900000301"
        do {
            _ = try await resolve(id, Self.song(id, Self.encodings, policy: "SNIP", snipped: true), answering: ["aac_160k", "mp3_1", "mp3_0"])
            Issue.record("it played")
        } catch {
            #expect(LoadFailures.isFinal(error))
        }
        #expect(askedStreams.isEmpty)
        SoundCloudStub.reset { _ in .status(503) }
        do {
            _ = try await SoundCloudStreamResolver(client: makeClient()).resolveStream(for: Track(providerID: "900000302", provider: .soundcloud, title: "Quiet Harbour"))
            Issue.record("it played")
        } catch {
            #expect(!LoadFailures.isFinal(error))
        }
    }

    // MARK: Copies on SoundCloud

    private func hit(_ id: String, _ title: String, _ duration: TimeInterval = 200) -> Track {
        Track(providerID: id, provider: .soundcloud, title: title, artists: [ArtistRef(name: "Lena Fuchs")], duration: duration)
    }

    @Test func onlyTheSameRecordingStandsIn() {
        let song = Track(providerID: "900000401", provider: .youtubeMusic, title: "Quiet Harbour", artists: [ArtistRef(name: "Lena Fuchs")], duration: 200)
        let others = [hit("1", "Quiet Harbour (8D Audio)"), hit("2", "Quiet Harbour [Bass Boosted]"), hit("3", "Quiet Harbour (Sped Up)")]
        #expect(SoundCloudStandIn.best(others, for: song) == nil)
        #expect(SoundCloudStandIn.best(others + [hit("4", "Quiet Harbour")], for: song)?.track.providerID == "4")
        #expect(SoundCloudStandIn.mark(hit("4", "Quiet Harbour [Free DL]"), for: song).extra["substituteTitle"] == "Quiet Harbour [Free DL]")
    }

    @Test func whatWasKeptBeforeTheRulesIsGone() throws {
        let song = "youtubeMusic:900000501", before = "soundcloud.standIns.v2"
        SoundCloudStandIn.remember(hit("900000502", "Quiet Harbour"), for: song)
        #expect(SoundCloudStandIn.remembered(song) != nil)
        let kept = try #require(UserDefaults.standard.dictionary(forKey: SoundCloudStandIn.key)?[song])
        SoundCloudStandIn.forget(song)
        // The same copy, found by an older version.
        UserDefaults.standard.set([song: kept], forKey: before)
        defer { UserDefaults.standard.removeObject(forKey: before) }
        #expect(SoundCloudStandIn.remembered(song) == nil)
        SoundCloudStandIn.remember(hit("900000502", "Quiet Harbour"), for: song)
        defer { SoundCloudStandIn.forget(song) }
        #expect(SoundCloudStandIn.remembered(song)?.providerID == "900000502")
        #expect(SoundCloudStandIn.remembered(song, now: Date().addingTimeInterval(8 * 24 * 3600)) == nil)
        // One that turned out not to play isn't given again.
        StandInMemory.noteBroken("soundcloud:900000502", for: song)
        #expect(SoundCloudStandIn.remembered(song) == nil)
        StandInMemory.forget(song)
        SoundCloudStandIn.forget(song)
        #expect(SoundCloudStandIn.remembered(song) == nil)
    }
}

private extension JSONDecoder {
    static var soundCloud: JSONDecoder {
        let decoder = JSONDecoder()
        decoder.keyDecodingStrategy = .convertFromSnakeCase
        return decoder
    }
}
