import Foundation
import Testing
@testable import SonglessLogic

/// The play log (statistics, Recap, the hub's "play" records), Songless playlists (`Mix`, the hub's "mix" records) and
/// the downloads' index, read from files in the shapes the iPhone saves.
@Suite struct PlayLogTests {
    private func log() throws -> [PlayRecord] {
        try JSONDecoder().decode([PlayRecord].self, from: fixture("play-log"))
    }

    @Test func readsTheSavedLog() throws {
        let plays = try log()
        #expect(plays.count == 5)
        #expect(plays[0].synced == true)
        #expect(plays[1].synced == nil)
        #expect(plays[2].synced == false)
        #expect(plays[1].at == utc("2026-03-14T20:00:00Z"))
        #expect(plays[1].id == "youtubeMusic:a@1773518400")
        #expect(plays[4].track.extra["substituteFor"] == "spotify:c1")
        // Written back, it reads the same.
        #expect(try JSONDecoder().decode([PlayRecord].self, from: JSONEncoder().encode(plays)) == plays)
    }

    @Test func aPlayFromHistoryKeepsOnlyWhatTheLogNeeds() {
        var track = song("Song", "Artist", duration: 1200)
        track.extra = ["substituteFor": "spotify:x", "setVideoId": "abc", "downloaded": "1"]
        let long = PlayRecord(played: track, at: utc("2026-01-01T00:00:00Z"))
        #expect(long.track.extra == ["substituteFor": "spotify:x"])
        #expect(long.seconds == 600)
        #expect(PlayRecord(played: song("Unknown Length", "Artist"), at: Date()).seconds == 180)
        #expect(PlayRecord(played: song("Short", "Artist", duration: 95), at: Date()).seconds == 95)
    }

    @Test func theSamePlayIsKeptOnceAndInTimeOrder() {
        let a = song("A", "X", duration: 200, id: "a"), b = song("B", "Y", duration: 200, id: "b")
        let t = utc("2026-03-14T20:00:00Z")
        var plays: [PlayRecord] = []
        #expect(PlayRecord.insert(PlayRecord(track: a, at: t, seconds: 200), into: &plays))
        // The same song 60 s later (History and Spotify both report it): the same play.
        #expect(!PlayRecord.insert(PlayRecord(track: a, at: t.addingTimeInterval(60), seconds: 200), into: &plays))
        // 90 s later is another play.
        #expect(PlayRecord.insert(PlayRecord(track: a, at: t.addingTimeInterval(90), seconds: 200), into: &plays))
        // Another song at the same moment, and an older one, go where their times belong.
        #expect(PlayRecord.insert(PlayRecord(track: b, at: t.addingTimeInterval(30), seconds: 200), into: &plays))
        #expect(PlayRecord.insert(PlayRecord(track: b, at: t.addingTimeInterval(-600), seconds: 200), into: &plays))
        #expect(plays.map { $0.at.timeIntervalSince(t) } == [-600, 0, 30, 90])
        #expect(plays[1].isSame(trackID: a.id, at: t.addingTimeInterval(-89)))
        #expect(!plays[1].isSame(trackID: b.id, at: t))
    }

    @Test func monthsAddUpTheirSecondsBeforeMinutes() {
        // 100 plays of 2:59 in March, 60 of 4:00 in April: March has more (audit 2026-12-20, BUG-28; StatsAndPrivacyTests.cs).
        let a = song("A", "X", duration: 179, id: "a"), b = song("B", "Y", duration: 240, id: "b")
        let march = (0..<100).map { PlayRecord(track: a, at: utc("2026-03-01T08:00:00Z").addingTimeInterval(Double($0 % 28) * 86_400), seconds: 179) }
        let april = (0..<60).map { PlayRecord(track: b, at: utc("2026-04-01T08:00:00Z").addingTimeInterval(Double($0 % 28) * 86_400), seconds: 240) }
        let stats = ListeningStats.year(2026, march + april, calendar: utcCalendar)
        #expect(stats.months[2] == 298)
        #expect(stats.months[3] == 240)
    }

    @Test func statisticsForAYear() throws {
        let stats = ListeningStats.year(2026, try log(), calendar: utcCalendar)
        #expect(!stats.isEmpty)
        #expect(stats.plays == 4)
        #expect(stats.minutes == 19)  // 200 + 200 + 180 + 600 s
        #expect(stats.songs == 3)
        #expect(stats.artists == 2)
        #expect(stats.topSongs.map(\.track.providerID) == ["a", "b", "c"])
        #expect(stats.topSongs.first?.plays == 2)
        let top = try #require(stats.topArtists.first)
        #expect(top.name == "Artist X")
        #expect(top.plays == 3)
        #expect(top.minutes == 16)
        #expect(top.provider == .youtubeMusic)
        // The artist's picture is the cover of their most played song.
        #expect(top.artwork?.images.first?.url.absoluteString == "https://example.com/alpha.jpg")
        #expect(stats.services.map(\.0) == [.youtubeMusic, .spotify])
        #expect(stats.services.map(\.1) == [16, 3])
        #expect(stats.hours[20] == 1 && stats.hours[9] == 2 && stats.hours[23] == 1)
        // Weeks start on Monday here: Saturday is 5, Sunday 6, Tuesday 1.
        #expect(stats.weekdays == [0, 1, 0, 0, 0, 1, 2])
        #expect(stats.busiestDay?.date == utc("2026-03-17T00:00:00Z"))
        #expect(stats.busiestDay?.minutes == 10)
        #expect(stats.streak == 2)  // the 14th and 15th; the 17th starts again
        #expect(stats.firstPlay?.at == utc("2026-03-14T20:00:00Z"))
        // "Beta" was played in 2025 already: only Alpha and Gamma are new this year.
        #expect(stats.discoveries == 2)
        #expect(stats.months[2] == 19)
        #expect(stats.months.reduce(0, +) == 19)
    }

    /// Some plays name the artist without their page (an upload, a song seen in a list): the page comes from one that does.
    @Test func theTopArtistsPageComesFromAnyOfTheirPlays() throws {
        func play(_ id: String?, _ provider: ProviderID, _ hour: Double) -> PlayRecord {
            var track = song("Song \(hour)", "Artist X", duration: 100, provider: provider)
            track.artists = [ArtistRef(id: id, name: "Artist X")]
            return PlayRecord(track: track, at: utc("2026-03-14T00:00:00Z").addingTimeInterval(hour * 3600), seconds: 100)
        }
        let log = [play(nil, .youtubeMusic, 1), play("sp1", .spotify, 2), play("yt1", .youtubeMusic, 3)]
        let top = try #require(ListeningStats.year(2026, log, calendar: utcCalendar).topArtists.first)
        #expect(top.plays == 3)
        #expect(top.artistID == "sp1" && top.provider == .spotify)
        // None knows it: no page, the first play's service.
        let none = try #require(ListeningStats.year(2026, [log[0]], calendar: utcCalendar).topArtists.first)
        #expect(none.artistID == nil && none.provider == .youtubeMusic)
    }

    @Test func anEmptyStretch() throws {
        let stats = ListeningStats.year(2024, try log(), calendar: utcCalendar)
        #expect(stats.isEmpty)
        #expect(stats.busiestDay == nil)
        #expect(stats.streak == 0)
        #expect(stats.topSongs.isEmpty && stats.services.isEmpty)
        #expect(stats.hours.count == 24 && stats.weekdays.count == 7 && stats.months.count == 12)
    }
}

@Suite struct MixTests {
    private func mixes() throws -> [Mix] {
        try Mix.decoder.decode([Mix].self, from: fixture("mixes"))
    }

    @Test func readsThePlaylistsFile() throws {
        let list = try mixes()
        #expect(list.count == 2)
        let gym = list[0]
        #expect(gym.id == UUID(uuidString: "5B3C9A40-1F7E-4C1A-9D2B-0A6E2F1C7D11"))
        #expect(gym.tracks.map(\.provider) == [.youtubeMusic, .spotify, .soundcloud])
        #expect(gym.created == utc("2026-03-01T10:00:00Z"))
        #expect(gym.updated == utc("2026-03-10T08:30:00Z"))
        #expect(gym.about == "Made on the phone")
        #expect(gym.cover?.prefix(3) == Data([0xFF, 0xD8, 0xFF]))
        #expect(gym.pinned == utc("2026-03-02T12:00:00Z"))
        #expect(list[1].about == nil && list[1].cover == nil && list[1].pinned == nil)
        // Saved again: the same dates as text, readable as before.
        let data = try Mix.encoder.encode(list)
        #expect(String(decoding: data, as: UTF8.self).contains("\"2026-03-10T08:30:00Z\""))
        #expect(try Mix.decoder.decode([Mix].self, from: data) == list)
    }

    @Test func aNewPlaylistIsUpdatedWhenMade() {
        let made = utc("2026-01-01T00:00:00Z")
        let mix = Mix(title: "New", created: made)
        #expect(mix.updated == made)
        #expect(mix.tracks.isEmpty && mix.pinned == nil)
    }

    @Test func libraryShowsPinnedFirstThenTheNewest() throws {
        var list = try mixes()
        var third = Mix(title: "Newest", created: utc("2026-03-20T00:00:00Z"))
        third.pinned = nil
        var early = Mix(title: "Pinned Earlier", created: utc("2026-01-01T00:00:00Z"))
        early.pinned = utc("2026-02-01T00:00:00Z")
        list += [third, early]
        #expect(Mix.libraryOrder(list).map(\.title) == ["Pinned Earlier", "Gym Mix", "Newest", "Late Night"])
    }

    @Test func songsAreUniqueAndMoveLikeAList() {
        let tracks = (0..<5).map { song("S\($0)", "A", id: "\($0)") }
        #expect(Mix.unique(tracks + [tracks[1], tracks[0]]).map(\.providerID) == ["0", "1", "2", "3", "4"])
        // Drag the first two below the fourth.
        #expect(Mix.moving(tracks, from: [0, 1], to: 4).map(\.providerID) == ["2", "3", "0", "1", "4"])
        // The last one to the top.
        #expect(Mix.moving(tracks, from: [4], to: 0).map(\.providerID) == ["4", "0", "1", "2", "3"])
        // Past the end, and offsets that aren't there.
        #expect(Mix.moving(tracks, from: [2], to: 99).map(\.providerID) == ["0", "1", "3", "4", "2"])
        #expect(Mix.moving(tracks, from: [7], to: 0).map(\.providerID) == ["0", "1", "2", "3", "4"])
    }

    @Test func anotherDevicesVersionWinsOnlyWhenNewer() throws {
        let here = try mixes()[0]
        var newer = here
        newer.updated = here.updated.addingTimeInterval(60)
        newer.title = "Renamed on the PC"
        var older = here
        older.updated = here.updated.addingTimeInterval(-60)
        #expect(Mix.takes(newer, over: here, removedAt: nil))
        #expect(!Mix.takes(older, over: here, removedAt: nil))
        #expect(!Mix.takes(here, over: here, removedAt: nil))
        // Not here: taken, unless it was deleted here after that version.
        #expect(Mix.takes(older, over: nil, removedAt: nil))
        #expect(!Mix.takes(newer, over: nil, removedAt: newer.updated))
        #expect(Mix.takes(newer, over: nil, removedAt: newer.updated.addingTimeInterval(-1)))
        // A removal elsewhere removes it here unless it changed here later.
        #expect(Mix.removal(at: here.updated, removes: here))
        #expect(!Mix.removal(at: here.updated.addingTimeInterval(-1), removes: here))
    }
}

@Suite struct DownloadedSongTests {
    private func index(missing: Set<String> = ["youtubeMusic-gone.m4a"]) throws -> [String: DownloadedSong] {
        DownloadedSong.index(from: try fixture("downloads-index")) { !missing.contains($0) }
    }

    @Test func readsTheIndexAndDropsSongsWhoseFileIsGone() throws {
        let songs = try index()
        #expect(Set(songs.keys) == ["spotify:sp1", "youtubeMusic:yt2"])
        let saved = try #require(songs["spotify:sp1"])
        #expect(saved.bytes == 4_200_000)
        #expect(saved.loudnessDB == -9.5)
        #expect(saved.source?.provider == .youtubeMusic)
        #expect(songs["youtubeMusic:yt2"]?.canvasFile == "youtubeMusic-yt2.mp4")
        #expect(songs["youtubeMusic:yt2"]?.lyricsSaved == true)
        #expect(DownloadedSong.index(from: Data("not json".utf8)) { _ in true }.isEmpty)
    }

    @Test func aSpotifySongPlaysFromItsSavedYouTubeCopy() throws {
        let saved = try #require(try index()["spotify:sp1"])
        let playable = saved.playableTrack
        #expect(playable.provider == .youtubeMusic)
        #expect(playable.providerID == "yt1")
        #expect(playable.title == "Saved From Spotify")
        #expect(playable.extra["substituteFor"] == "spotify:sp1")
        #expect(playable.extra["substituteFrom"] == "spotify")
        #expect(playable.extra["downloaded"] == "1")
        #expect(playable.extra[WebLink.key] == "https://open.spotify.com/track/sp1")
        // A song saved from its own service plays as it is.
        #expect(try #require(try index()["youtubeMusic:yt2"]).playableTrack.id == "youtubeMusic:yt2")
    }

    /// Another version was picked since the copy was saved: that one plays with a connection, the saved one without. (C#:
    /// DownloadedStandInTests.cs, the same cases.)
    @Test func theVersionPickedSincePlaysInsteadOfTheSavedOne() throws {
        let saved = try #require(try index()["spotify:sp1"])
        let picked = song("Saved From Spotify", "Artist", provider: .youtubeMusic, id: "picked", extra: ["substituteFor": "spotify:sp1"])
        #expect(saved.makesWay(for: picked, online: true))
        #expect(!saved.makesWay(for: picked, online: false))
        #expect(!saved.makesWay(for: saved.playableTrack, online: true))
        #expect(!saved.makesWay(for: nil, online: true))
        // What the player asks for, and what plays.
        #expect(saved.played(for: picked, online: true) { _ in picked } == picked)
        #expect(saved.played(for: picked, online: false) { _ in picked } == saved.playableTrack)
        // A copy found by itself makes way for the saved one, and the song's own service comes first with a connection.
        #expect(saved.played(for: picked, online: true) { _ in nil } == saved.playableTrack)
        #expect(saved.played(for: saved.track, online: true) { _ in picked } == saved.track)
        #expect(saved.played(for: saved.track, online: false) { _ in picked } == saved.playableTrack)
    }

    /// (C#: DownloadedStandInTests.cs, the same cases.)
    @Test func whatPlaysForAnOwnFileIsFoundUnderItsMatch() throws {
        let songs = try index()
        let file = song("My Title", "Me", provider: .local, id: "3f0a", extra: [OwnShare.linkKey: "spotify:sp1"])
        #expect(DownloadedSong.keptID(of: file) == "local:3f0a")
        #expect(DownloadedSong.lookup(playing: file, in: songs) == nil)
        // The saved YouTube copy of its match plays for it, and keeps standing in for the file.
        let saved = try #require(songs["spotify:sp1"])
        let stand = OwnShare.standIn(file, copy: saved.playableTrack, of: saved.id)
        #expect(stand.id == "youtubeMusic:yt1" && stand.title == "My Title" && stand.extra["substituteFor"] == "local:3f0a")
        #expect(DownloadedSong.keptID(of: stand) == "spotify:sp1")
        #expect(DownloadedSong.lookup(playing: stand, in: songs)?.file == "spotify-sp1.m4a")
        for online in [true, false] { #expect(saved.played(for: stand, online: online) { _ in nil } == stand) }
        // The match itself stood in; without a connection its saved copy takes over, for the same file.
        let match = OwnShare.standIn(file, copy: saved.track, of: saved.id)
        #expect(match.id == "spotify:sp1" && saved.played(for: match, online: false) { _ in nil } == stand)
        // Another copy of the match isn't the saved file; it makes way only when it wasn't picked.
        var other = OwnShare.standIn(file, copy: song("Upload", "X", provider: .youtubeMusic, id: "yt-other"), of: saved.id)
        #expect(DownloadedSong.lookup(playing: other, in: songs) == nil)
        #expect(saved.played(for: other, online: true) { _ in other } == other)
        #expect(saved.played(for: other, online: true) { _ in nil } == stand)
        // One from before the match's id was kept: found under its own.
        other = OwnShare.standIn(file, copy: try #require(songs["youtubeMusic:yt2"]).track, of: "youtubeMusic:yt2")
        other.extra[OwnShare.linkKey] = nil
        #expect(DownloadedSong.keptID(of: other) == "youtubeMusic:yt2")
        #expect(DownloadedSong.lookup(playing: other, in: songs) != nil)
    }

    @Test func aStandInPlaysTheFileOnlyWhenItIsTheSavedCopy() throws {
        let songs = try index()
        let spotify = song("Saved From Spotify", "Artist", provider: .spotify, id: "sp1")
        #expect(DownloadedSong.lookup(playing: spotify, in: songs)?.file == "spotify-sp1.m4a")
        // Its saved copy, as playableTrack makes it.
        let copy = try #require(songs["spotify:sp1"]).playableTrack
        #expect(DownloadedSong.lookup(playing: copy, in: songs)?.file == "spotify-sp1.m4a")
        // Another YouTube match for the same song (another upload): not the saved file.
        let other = song("Saved From Spotify", "Artist", provider: .youtubeMusic, id: "yt-other", extra: ["substituteFor": "spotify:sp1"])
        #expect(DownloadedSong.lookup(playing: other, in: songs) == nil)
        // The same video id as the saved copy is the saved copy.
        let same = song("Saved From Spotify", "Artist", provider: .youtubeMusic, id: "yt1", extra: ["substituteFor": "spotify:sp1"])
        #expect(DownloadedSong.lookup(playing: same, in: songs) != nil)
        #expect(DownloadedSong.lookup(playing: song("Not Saved", "X", id: "nope"), in: songs) == nil)
    }
}
