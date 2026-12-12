import Foundation
import Testing
@testable import SonglessLogic

/// The versions in the SideStore source, what is newer than the one running, and what to show after an update.
@Suite struct AppReleasesTests {
    static let source = Data("""
        {"name":"Songless","someday":1,"apps":[{"name":"Songless","versions":[
          {"version":"1.73.01","buildVersion":"16","localizedDescription":"Third","downloadURL":"https://example.com/a.ipa",
           "songlessNotes":{"de":"Dritte","PL":"Trzecia","fr":""}},
          {"version":"1.9.0","buildVersion":"9","localizedDescription":"First"},
          {"version":"1.73.00","buildVersion":"15","localizedDescription":"Second","songlessNotes":"not an object"},
          {"buildVersion":"1"}, {"version":"1.2.1"}
        ]}]}
        """.utf8)

    @Test func readsEveryVersionNewestFirst() throws {
        let releases = try #require(AppReleases.parse(Self.source))
        #expect(releases.map(\.version) == ["1.73.01", "1.73.00", "1.9.0", "1.2.1"])
        #expect(releases[0].download?.absoluteString == "https://example.com/a.ipa")
        #expect(releases[3].number == .init(version: "1.2.1", build: 0))
        #expect(AppReleases.parse(Data("<html>".utf8)) == nil)
        #expect(AppReleases.parse(Data("{}".utf8)) == nil)
        // Kept on the phone and read again.
        #expect(try JSONDecoder().decode([AppRelease].self, from: JSONEncoder().encode(releases)) == releases)
    }

    @Test func prefersTheAppsLanguage() throws {
        let release = try #require(AppReleases.parse(Self.source)?.first)
        #expect(release.notes(in: "de") == "Dritte")
        #expect(release.notes(in: "de_AT") == "Dritte")
        #expect(release.notes(in: "pl-PL") == "Trzecia")
        #expect(release.notes(in: "en") == "Third")
        #expect(release.notes(in: "fr") == "Third")
    }

    @Test func comparesByNumbersThenBuild() {
        typealias N = AppRelease.Number
        #expect(N(version: "1.9.0", build: 99) < N(version: "1.73.00", build: 1))
        #expect(N(version: "1.73.0", build: 15) < N(version: "1.73.00", build: 16))
        #expect(N(version: "1.73", build: 15) == N(version: "1.73.00", build: 15))
    }

    @Test func everyVersionBetweenTheRunningAndTheNewest() throws {
        let releases = try #require(AppReleases.parse(Self.source))
        #expect(AppReleases.between(.init(version: "1.2.1", build: 5), and: nil, in: releases).map(\.version) == ["1.73.01", "1.73.00", "1.9.0"])
        #expect(AppReleases.between(.init(version: "1.73.01", build: 16), and: nil, in: releases).isEmpty)
        #expect(AppReleases.between(.init(version: "1.9.0", build: 9), and: .init(version: "1.73.00", build: 15), in: releases).map(\.version) == ["1.73.00"])
    }

    @Test func whatsNewComesOnceAfterAnUpdate() throws {
        let releases = try #require(AppReleases.parse(Self.source))
        let running = AppRelease.Number(version: "1.73.01", build: 16), old = AppRelease.Number(version: "1.9.0", build: 9)
        #expect(WhatsNew.decide(seen: nil, running: running, usedBefore: false) == .nothing)
        #expect(WhatsNew.decide(seen: running, running: running, usedBefore: true) == .nothing)
        #expect(WhatsNew.decide(seen: running, running: old, usedBefore: true) == .nothing)
        // From a version that didn't remember itself: only the notes of the one running.
        let first = WhatsNew.decide(seen: nil, running: running, usedBefore: true)
        #expect(first.releases(running: running, in: releases).map(\.version) == ["1.73.01"])
        let update = WhatsNew.decide(seen: old, running: running, usedBefore: true)
        #expect(update.releases(running: running, in: releases).map(\.version) == ["1.73.01", "1.73.00"])
        // The source doesn't know the running version (yet).
        #expect(update.releases(running: .init(version: "1.80.00", build: 30), in: releases).isEmpty)
    }
}

/// Keep Downloaded in a backup (`downloads.kept`): the same list as Windows' BackupTests.
@Suite struct KeptReferenceTests {
    @Test func readsTheListAndLeavesOutWhatItCant() throws {
        let kept = try #require(KeptReference.list("""
            [{"kind":"mix","providerID":"6A1F3C2E-0B7D-4E59-9C4A-1D2E3F405162","title":"Mixed"},\
            {"kind":"playlist","provider":"spotify","providerID":"p1","title":"P"},\
            {"kind":"playlist","provider":"tape","providerID":"p2","title":"T"},\
            {"kind":"album","providerID":"a1","title":"No service"},\
            {"kind":"mix","providerID":"nope","title":""},5]
            """))
        #expect(kept == [KeptReference(kind: .mix, providerID: "6A1F3C2E-0B7D-4E59-9C4A-1D2E3F405162", title: "Mixed"),
                         KeptReference(kind: .playlist, provider: .spotify, providerID: "p1", title: "P")])
        #expect(KeptReference.list("{") == nil)
        #expect(KeptReference.list("{}") == nil)
        let encoder = JSONEncoder()
        encoder.outputFormatting = .sortedKeys
        #expect(String(decoding: try encoder.encode(kept), as: UTF8.self) == """
            [{"kind":"mix","providerID":"6A1F3C2E-0B7D-4E59-9C4A-1D2E3F405162","title":"Mixed"},{"kind":"playlist","provider":"spotify","providerID":"p1","title":"P"}]
            """)
    }
}

/// The same cases as Windows' SignInAnswerTests.
@Suite struct SignInAnswerTests {
    @Test(arguments: [
        (#"{"responseContext":{"mainAppWebResponseContext":{"loggedOut":true}}}"#, true),
        (#"{"responseContext":{"mainAppWebResponseContext":{"loggedOut":false}}}"#, false),
        (#"{"responseContext":{"serviceTrackingParams":[{"service":"GFEEDBACK","params":[{"key":"logged_in","value":"0"}]}]}}"#, true),
        (#"{"responseContext":{"serviceTrackingParams":[{"service":"CSI","params":[{"key":"c","value":"x"}]},{"service":"GFEEDBACK","params":[{"key":"logged_in","value":"1"}]}]}}"#, false),
        (#"{"responseContext":{}}"#, false),
        (#"{"actions":[]}"#, false),
    ])
    func onlyAClearAnswerIsASignOut(json: String, signedOut: Bool) throws {
        let root = try #require(try JSONSerialization.jsonObject(with: Data(json.utf8)) as? [String: Any])
        #expect(SignInAnswer.saysSignedOut(root) == signedOut)
    }
}

/// An empty page from one Songless can't read. The same cases as Windows' YouTubePageCheckTests.
@Suite(.serialized) struct YouTubePageCheckTests {
    private final class Count: @unchecked Sendable { var value = 0 }

    private func page(_ block: String, _ entries: Int) -> [String: Any] {
        let list = (0..<entries).map { ["lockupViewModel": ["title": "secret", "videoId": "v\($0)"]] }
        let tab: [String: Any] = ["endpoint": ["browseId": "FEmusic_home"],
                                  "content": ["sectionListRenderer": ["contents": [[block: ["contents": list]]]]]]
        return [
            // Ids beside the list: they don't count as its contents.
            "responseContext": ["serviceTrackingParams": [["browseId": "x1"], ["browseId": "x2"], ["browseId": "x3"]]],
            "header": ["musicDetailHeaderRenderer": ["menu": [["playlistId": "h1"], ["videoId": "h2"], ["browseId": "h3"]]]],
            "contents": ["singleColumnBrowseResultsRenderer": ["tabs": [["tabRenderer": tab]]]],
        ]
    }

    @Test func contentNothingWasReadFromIsAChange() {
        YouTubePageCheck.reset()
        #expect(YouTubePageCheck.isUnreadable(page("musicNovelShelfRenderer", 4), read: 0, page: "home"))
        #expect(YouTubePageCheck.isUnreadable(page("musicShelfRenderer", 3), read: 0, page: "home"))
        #expect(Set(YouTubePageCheck.contents(of: page("musicNovelShelfRenderer", 4)).blocks.keys) == ["musicNovelShelfRenderer"])
        #expect(Set(YouTubePageCheck.contents(of: page("musicShelfRenderer", 3)).blocks.keys) == ["lockupViewModel"])
    }

    @Test func anEmptyPageIsEmpty() {
        #expect(!YouTubePageCheck.isUnreadable(page("musicShelfRenderer", 0), read: 0, page: "library"))
        #expect(!YouTubePageCheck.isUnreadable(page("messageRenderer", 2), read: 0, page: "library"))
        #expect(!YouTubePageCheck.isUnreadable([:], read: 0, page: "library"))
        #expect(!YouTubePageCheck.isUnreadable(page("musicNovelShelfRenderer", 4), read: 12, page: "home"))
    }

    @Test(arguments: [(100, 100, 100, false), (100, 100, 130, false), (100, 100, 500, true), (100, 2900, 3000, false), (40, 340, 500, false)])
    func aPlaylistThatStopsAfterAFullPageEndedEarly(onPage: Int, loaded: Int, total: Int, early: Bool) {
        #expect(YouTubePageCheck.endedEarly(onPage: onPage, loaded: loaded, total: total) == early)
    }

    @Test func tellsOncePerRun() {
        YouTubePageCheck.reset()
        let told = Count()
        YouTubePageCheck.onChange = { told.value += 1 }
        defer {
            YouTubePageCheck.onChange = nil
            YouTubePageCheck.reset()
        }
        YouTubePageCheck.noteEnd(onPage: 40, loaded: 240, total: 250)
        #expect(told.value == 0)
        YouTubePageCheck.noteEnd(onPage: 100, loaded: 100, total: 500)
        YouTubePageCheck.noteEnd(onPage: 100, loaded: 100, total: 600)
        #expect(told.value == 1)
    }
}
