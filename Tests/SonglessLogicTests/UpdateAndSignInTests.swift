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

    private func endpoint(_ id: String, _ type: String) -> [String: Any] {
        ["browseEndpoint": ["browseId": id, "browseEndpointContextSupportedConfigs": ["browseEndpointContextMusicConfig": ["pageType": type]]]]
    }

    private func list(_ key: String, _ rows: [[String: Any]]) -> [String: Any] {
        ["contents": ["sectionListRenderer": ["contents": [["musicShelfRenderer": ["contents": rows.map { [key: $0] }]]]]]]
    }

    /// A song as YouTube sends it: one row links to several things.
    private func song(_ i: Int) -> [String: Any] {
        ["playlistItemData": ["videoId": "v\(i)"],
         "flexColumns": [["column": ["text": ["runs": [["text": "Title", "navigationEndpoint": ["watchEndpoint": ["videoId": "v\(i)", "playlistId": "PL"]]]]]]],
                         ["column": ["text": ["runs": [["text": "Artist", "navigationEndpoint": endpoint("UC1", "MUSIC_PAGE_TYPE_ARTIST")],
                                                       ["text": "Album", "navigationEndpoint": endpoint("MPRE1", "MUSIC_PAGE_TYPE_ALBUM")]]]]]],
         "menu": ["menuRenderer": ["items": [["menuNavigationItemRenderer": ["navigationEndpoint": ["watchEndpoint": ["videoId": "v\(i)"]]]]]]]]
    }

    private func episode(_ i: Int) -> [String: Any] {
        ["title": ["runs": [["text": "Title", "navigationEndpoint": endpoint("MPED\(i)", "MUSIC_PAGE_TYPE_NON_MUSIC_AUDIO_TRACK_PAGE")]]],
         "subtitle": ["runs": [["text": "Show", "navigationEndpoint": endpoint("MPSP\(i)", "MUSIC_PAGE_TYPE_PODCAST_SHOW_DETAIL_PAGE")]]],
         "onTap": ["watchEndpoint": ["videoId": "e\(i)", "watchEndpointMusicSupportedConfigs": ["watchEndpointMusicConfig": ["musicVideoType": "MUSIC_VIDEO_TYPE_PODCAST_EPISODE"]]]]]
    }

    @Test func whatIsSkippedOnPurposeIsNoChange() {
        for count in [1, 20] {
            for row in ["musicMultiRowListItemRenderer", "musicResponsiveListItemRenderer", "lockupViewModel"] {
                #expect(!YouTubePageCheck.isUnreadable(list(row, (0..<count).map(episode)), read: 0, page: "playlist"))
            }
        }
        // A podcast show, an audiobook and a listener's channel.
        for (id, type) in [("MPSP", "MUSIC_PAGE_TYPE_PODCAST_SHOW_DETAIL_PAGE"), ("B", "MUSIC_PAGE_TYPE_AUDIOBOOK"), ("UC", "MUSIC_PAGE_TYPE_USER_CHANNEL")] {
            let rows = (0..<5).map { ["navigationEndpoint": endpoint("\(id)\($0)", type)] as [String: Any] }
            #expect(!YouTubePageCheck.isUnreadable(list("musicResponsiveListItemRenderer", rows), read: 0, page: "library"))
        }
    }

    /// One row links to a song, its artist and its album: still one entry.
    @Test func anEntryCountsOnce() {
        #expect(YouTubePageCheck.contents(of: list("lockupViewModel", [song(0)])) == .init(entries: 1, blocks: ["lockupViewModel": 1]))
        #expect(!YouTubePageCheck.isUnreadable(list("lockupViewModel", [song(0)]), read: 0, page: "search"))
        #expect(YouTubePageCheck.isUnreadable(list("lockupViewModel", (0..<3).map(song)), read: 0, page: "search"))
        // A song someone uploaded themselves links to their channel, and is a song.
        var upload = song(0)
        upload["byline"] = endpoint("UC2", "MUSIC_PAGE_TYPE_USER_CHANNEL")
        #expect(YouTubePageCheck.contents(of: list("lockupViewModel", [upload])).entries == 1)
        // Entries wrapped once more, in a block that is new too.
        let wrapped: [String: Any] = ["contents": ["richGridRenderer": ["contents": (0..<4).map { ["richItemRenderer": ["content": ["lockupViewModel": song($0)]]] }]]]
        #expect(YouTubePageCheck.contents(of: wrapped).entries == 4)
    }

    @Test(arguments: [
        (1, 100, 100, 100, false),
        (1, 100, 100, 130, false), // some removed or private videos
        (1, 100, 100, 416, true), // the second page wasn't found
        (2, 100, 200, 416, true), // nor the third
        (2, 40, 140, 416, false), // a short last page is an end
        (3, 97, 297, 416, false), // both kinds of page led on before: YouTube's own end
        (3, 98, 298, 416, false),
        (29, 100, 2900, 3000, false),
    ])
    func aPlaylistThatStopsAfterAFullPageEndedEarly(page: Int, onPage: Int, loaded: Int, total: Int, early: Bool) {
        #expect(YouTubePageCheck.endedEarly(page: page, onPage: onPage, loaded: loaded, total: total) == early)
    }

    /// A page after the first: songs, then whatever leads on.
    private func nextPage(_ last: [String: Any]...) -> [String: Any] {
        ["onResponseReceivedActions": [["appendContinuationItemsAction": ["continuationItems": [["musicResponsiveListItemRenderer": song(0)]] + last]]]]
    }

    @Test func anEndNamesWhatLeadsOnButNeverItsToken() {
        #expect(YouTubePageCheck.continuations(in: nextPage()).isEmpty)
        #expect(YouTubePageCheck.continuations(in: [:]).isEmpty)
        #expect(YouTubePageCheck.continuations(in: nextPage(["continuationItemRenderer": ["continuationEndpoint": ["browseNextCommand": ["token": "secret"]]]]))
            == ["continuationItems.continuationItemRenderer.continuationEndpoint.browseNextCommand.token"])
        // The token's name is new too.
        #expect(YouTubePageCheck.continuations(in: nextPage(["continuationItemRenderer": ["cursor": "secret"]]))
            == ["onResponseReceivedActions.appendContinuationItemsAction.continuationItems.continuationItemRenderer"])
        // Beside the list, under a key that is an id.
        var beside = nextPage()
        beside["continuationContents"] = ["v1": ["continuations": [["nextContinuationData": ["continuation": "secret"]]]]]
        #expect(YouTubePageCheck.continuations(in: beside) == ["continuationContents.?.continuations.nextContinuationData.continuation"])
    }

    @Test func anEndOnALaterPageIsOnlyLogged() {
        YouTubePageCheck.reset()
        let told = Count()
        YouTubePageCheck.onChange = { told.value += 1 }
        defer {
            YouTubePageCheck.onChange = nil
            YouTubePageCheck.reset()
        }
        #expect(YouTubePageCheck.endLine(page: 3, onPage: 97, loaded: 297, total: 416, answer: nextPage())
            == "playlist: 297 of 416 songs came; ended on page 3 (97 songs), no continuation left")
        #expect(YouTubePageCheck.endLine(page: 3, onPage: 98, loaded: 298, total: 416, answer: nextPage(["continuationItemRenderer": ["cursor": "secret"]]))
            == "playlist: 298 of 416 songs came; ended on page 3 (98 songs), continuation not read: "
            + "onResponseReceivedActions.appendContinuationItemsAction.continuationItems.continuationItemRenderer")
        YouTubePageCheck.noteEnd(page: 3, onPage: 97, loaded: 297, total: 416, answer: nextPage())
        #expect(told.value == 0)
        YouTubePageCheck.noteEnd(page: 2, onPage: 100, loaded: 200, total: 416, answer: nextPage())
        #expect(told.value == 1)
    }

    /// A last page with nothing but the entry for the next one, or with nothing at all, is no change.
    @Test func aLastPageWithoutSongsIsEmpty() {
        let next: [String: Any] = ["continuationItemRenderer": ["continuationEndpoint": ["continuationCommand": ["token": "t"]]]]
        for items in [[], [next]] as [[[String: Any]]] {
            let page: [String: Any] = ["onResponseReceivedActions": [["appendContinuationItemsAction": ["continuationItems": items]]]]
            #expect(!YouTubePageCheck.isUnreadable(page, read: 0, page: "playlist, next page"))
        }
        #expect(!YouTubePageCheck.endedEarly(page: 2, onPage: 0, loaded: 100, total: 416))
    }

    @Test func tellsOncePerRun() {
        YouTubePageCheck.reset()
        let told = Count()
        YouTubePageCheck.onChange = { told.value += 1 }
        defer {
            YouTubePageCheck.onChange = nil
            YouTubePageCheck.reset()
        }
        YouTubePageCheck.noteEnd(page: 3, onPage: 40, loaded: 240, total: 250, answer: [:])
        #expect(told.value == 0)
        YouTubePageCheck.noteEnd(page: 1, onPage: 100, loaded: 100, total: 500, answer: [:])
        YouTubePageCheck.noteEnd(page: 1, onPage: 100, loaded: 100, total: 600, answer: [:])
        YouTubePageCheck.tell()
        #expect(told.value == 1)
    }
}
