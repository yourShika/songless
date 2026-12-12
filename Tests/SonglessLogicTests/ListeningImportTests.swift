import Foundation
import Testing
@testable import SonglessLogic

/// Listening histories from Spotify and Google, with made-up songs. The Windows twin is
/// windows/tests/OpenMusic.Core.Tests/ListeningImportTests.cs; both read Fixtures/listening-import.json,
/// imported-history.json and zip-files.json.
@Suite struct ListeningImportTests {
    private struct Files: Decodable {
        struct Case: Decodable {
            var name: String
            var files: [String]
            var files_found: Int?
            var privateTimes: [[Double]]?
            var short: Int
            var notSongs: Int
            var hidden: Int
            var unreadable: Int
            var skippedSoon: Int?
            var plays: [String]
        }
        struct Time: Decodable {
            var text: String
            var seconds: Int64?
            init(from decoder: any Decoder) throws {
                var list = try decoder.unkeyedContainer()
                text = try list.decode(String.self)
                seconds = try list.decodeNil() ? nil : list.decode(Int64.self)
            }
        }
        var cases: [Case]
        var times: [Time]
        var words: [Time]
    }

    private func files() throws -> Files { try JSONDecoder().decode(Files.self, from: fixture("listening-import")) }
    private let utc = TimeZone(secondsFromGMT: 0)!

    private func text(_ history: ImportedHistory) -> [String] {
        history.plays.map { play in
            let song = history.songs[play.song]
            return "\(play.start)|\(play.seconds)|\(song.provider.rawValue)|\(song.trackID ?? "")|\(song.artist)|\(song.title)|\(song.album ?? "")"
        }
    }

    @Test func readsEveryKind() throws {
        for c in try files().cases {
            var reading = ListeningImport(privateTimes: (c.privateTimes ?? []).map { (start: $0[0], end: $0[1]) })
            var found = 0
            for file in c.files where reading.add(Data(file.utf8), zone: utc) { found += 1 }
            let expected = c.files_found ?? c.files.count
            #expect(found == expected, "\(c.name)")
            #expect(reading.files == found, "\(c.name)")
            let left = [reading.short, reading.notSongs, reading.hidden, reading.unreadable], soon = c.skippedSoon ?? 0
            #expect(left == [c.short, c.notSongs, c.hidden, c.unreadable], "\(c.name)")
            #expect(reading.skippedSoon == soon, "\(c.name)")
            let plays = reading.history(name: "x").map(text) ?? []
            #expect(plays == c.plays, "\(c.name)")
        }
    }

    @Test func times() throws {
        for c in try files().times {
            let seconds = ListeningImport.seconds(c.text)
            #expect(seconds == c.seconds, "\(c.text)")
        }
        for c in try files().words {
            let seconds = ListeningImport.seconds(words: c.text, zone: utc)
            #expect(seconds == c.seconds, "\(c.text)")
        }
    }

    // MARK: Together with the play log

    private struct Joins: Decodable {
        struct Record: Decodable { var id: String; var title: String; var artist: String; var at: Int64; var seconds: Double }
        struct Removed: Decodable {
            var song: String
            var at: Int64
            init(from decoder: any Decoder) throws {
                var list = try decoder.unkeyedContainer()
                song = try list.decode(String.self)
                at = try list.decode(Int64.self)
            }
        }
        struct Case: Decodable {
            var name: String
            var log: [Record]
            var imports: [[[Int64]]]
            var removed: [Removed]?
            var cleared: Bool?
            var added: [Int]
            var plays: [String]
        }
        var songs: [[String]]
        var cases: [Case]
    }

    @Test func joinsWithTheLog() throws {
        let joins = try JSONDecoder().decode(Joins.self, from: fixture("imported-history"))
        let songs = joins.songs.map { ImportedSong(provider: ProviderID(rawValue: $0[0])!, trackID: $0[1].isEmpty ? nil : $0[1], title: $0[2], artist: $0[3], album: $0[4]) }
        for c in joins.cases {
            let log = c.log.map { r in
                let parts = r.id.split(separator: ":", maxSplits: 1).map(String.init)
                return PlayRecord(track: Track(providerID: parts[1], provider: ProviderID(rawValue: parts[0])!, title: r.title, artists: [ArtistRef(name: r.artist)]),
                                  at: Date(timeIntervalSince1970: Double(r.at)), seconds: r.seconds)
            }
            let imports = c.imports.enumerated().map { i, plays in
                ImportedHistory(id: UUID(), added: 1_800_000_000 + Int64(i), name: "x", songs: songs,
                                plays: plays.map { ImportedPlay(song: Int($0[0]), start: $0[1], seconds: Int($0[2])) })
            }
            var removals = PlayRemovals()
            for r in c.removed ?? [] {
                let parts = r.song.split(separator: ":", maxSplits: 1).map(String.init)
                removals.remove([PlayRecord(track: Track(providerID: parts[1], provider: ProviderID(rawValue: parts[0])!, title: "x"),
                                            at: Date(timeIntervalSince1970: Double(r.at)), seconds: 1)], now: Date(timeIntervalSince1970: Double(r.at + 60)))
            }
            if c.cleared == true { removals.clear([], now: Date(timeIntervalSince1970: 1_800_000_010)) }
            let joined = ImportedHistory.joined(log, imports, removals: removals)
            let plays = joined.plays.map { play in "\(Int64(play.at.timeIntervalSince1970.rounded(.down)))|\(play.track.id)|\(Int(play.seconds))" }
            #expect(plays == c.plays, "\(c.name)")
            let added = imports.map { joined.added[$0.id] ?? -1 }
            #expect(added == c.added, "\(c.name)")
        }
    }

    @Test func songsOnlyKnownByNameArentPlayable() {
        let named = ImportedSong(provider: .spotify, trackID: nil, title: "Paper Moon", artist: "Blue Foxes", album: nil).track
        #expect(named.isImportedName && !named.isPlayable)
        let video = ImportedSong(provider: .youtubeMusic, trackID: "aaaaaaaaaa1", title: "Regen", artist: "Anna Ö", album: nil).track
        #expect(!video.isImportedName && video.isPlayable && video.artwork?.images.count == 2)
    }

    // MARK: Saving

    @Test func savedAndReadAgain() throws {
        let history = ImportedHistory(id: UUID(), added: 1_800_000_000, name: "my \"data\".zip",
                                      songs: [ImportedSong(provider: .spotify, trackID: nil, title: "Café/Nacht", artist: "Anna Ö", album: "Wetter"),
                                              ImportedSong(provider: .youtubeMusic, trackID: "aaaaaaaaaa1", title: "Regen", artist: "B", album: nil)],
                                      plays: [ImportedPlay(song: 1, start: 1_700_000_000, seconds: 30), ImportedPlay(song: 0, start: 1_700_000_100, seconds: 600)])
        let read = try ImportedHistories.decode(try ImportedHistories([history]).encoded())
        #expect(read.imports == [history] && read.skipped == 0)
        var all = read
        let again = all.join([history])
        #expect(again == 0)
        let other = all.join([ImportedHistory(id: UUID(), added: 1, name: "", songs: [], plays: [])])
        #expect(other == 1)
    }

    @Test func oneBadImportDoesntCostTheRest() throws {
        let text = """
        {"imports":[{"id":"nope"},{"id":"8B3E3C2A-0000-4000-8000-000000000001","added":5,"songs":[["spotify","","A","B",""]],"plays":[0,1700000000,40,7,1700000000,40,0,1600000000,99999,0,1600000000,50,0]},
        {"id":"8B3E3C2A-0000-4000-8000-000000000002","added":5,"songs":[["tidal","","A","B",""]],"plays":[]}]}
        """
        let read = try ImportedHistories.decode(Data(text.utf8))
        #expect(read.skipped == 2)
        #expect(read.imports.first?.plays == [ImportedPlay(song: 0, start: 1_600_000_000, seconds: 50), ImportedPlay(song: 0, start: 1_700_000_000, seconds: 40)])
    }

    private struct Reads: Decodable {
        struct Case: Decodable { var name: String; var json: String; var added: Int64?; var plays: [Int64]?; var joined: Int? }
        var read: [Case]
    }

    /// A damaged or made-up file: what can't be a time is left out, so counting with the rest can't overflow.
    @Test func timesOutOfRange() throws {
        for c in try JSONDecoder().decode(Reads.self, from: fixture("imported-history")).read {
            let read = try ImportedHistories.decode(Data(c.json.utf8))
            guard let plays = c.plays else {
                #expect(read.imports.isEmpty && read.skipped == 1, "\(c.name)")
                continue
            }
            let history = try #require(read.imports.first)
            #expect(history.plays.map(\.start) == plays, "\(c.name)")
            #expect(history.added == c.added, "\(c.name)")
            let joined = ImportedHistory.joined([], read.imports)
            #expect(joined.plays.count == c.joined, "\(c.name)")
        }
    }

    // MARK: Zip

    private struct Zips: Decodable {
        struct File: Decodable {
            var name: String
            var size: Int
            init(from decoder: any Decoder) throws {
                var list = try decoder.unkeyedContainer()
                name = try list.decode(String.self)
                size = try list.decode(Int.self)
            }
        }
        struct Case: Decodable { var name: String; var files: [File]; var expect: [String] }
        struct Damaged: Decodable { var zip: Data; var unread: [String]; var plays: [String] }
        var damaged: Damaged
        /// Sizes and places near the largest number there is.
        var huge: [Data]
        var small: Data
        var wide: Data
        var names: [Case]
    }

    private func open(_ data: Data) throws -> ZipFiles {
        try ZipFiles(size: data.count, bytes: { at, count in at < 0 || at > data.count ? Data() : Data(data[at..<min(data.count, at + count)]) },
                     // There is no inflate on Linux: what was packed is known here.
                     inflate: { packed, size in size == 33 && packed.count < 33 ? Data("[2,2,2,2,2,2,2,2,2,2,2,2,2,2,2,2]".utf8) : nil })
    }

    @Test func zipFiles() throws {
        let zips = try JSONDecoder().decode(Zips.self, from: fixture("zip-files"))
        let small = try open(zips.small)
        try #require(small.entries.count == 2)
        #expect(small.entries.map(\.name) == ["My Data/StreamingHistory_music_0.json", "My Data/endsong_1.json"])
        #expect(try small.data(small.entries[0], limit: 100) == Data("[1]".utf8))
        #expect(try small.data(small.entries[1], limit: 100) == Data("[2,2,2,2,2,2,2,2,2,2,2,2,2,2,2,2]".utf8))
        #expect(throws: ZipFiles.ReadError.self) { try small.data(small.entries[1], limit: 10) }
        let wide = try open(zips.wide)
        try #require(wide.entries.map(\.size) == [4])
        #expect(try wide.data(wide.entries[0], limit: 100) == Data("[64]".utf8))
        #expect(throws: ZipFiles.ReadError.self) { try open(Data("hello".utf8)) }
        #expect(throws: ZipFiles.ReadError.self) { try open(Data(repeating: 0, count: 4000)) }
        // Cut off at the front: what the end says isn't where it should be.
        #expect(throws: ZipFiles.ReadError.self) { try open(Data(zips.small.dropFirst(20))) }
        for c in zips.names {
            let names = ZipFiles.histories(c.files, name: { $0.name }, size: { $0.size }).map { $0.name }
            #expect(names == c.expect, "\(c.name)")
        }
    }

    @Test func oneDamagedFileInAZipDoesntCostTheOthers() throws {
        let c = try JSONDecoder().decode(Zips.self, from: fixture("zip-files")).damaged
        let zip = try open(c.zip)
        var reading = ListeningImport()
        var unread: [String] = []
        for entry in zip.histories {
            if let data = try? zip.data(entry, limit: 10_000) { _ = reading.add(data) } else { unread.append(entry.name.split(separator: "/").last.map(String.init) ?? "") }
        }
        #expect(unread == c.unread)
        let history = try #require(reading.history(name: "x"))
        #expect(history.plays.map { history.songs[$0.song].title } == c.plays)
    }

    @Test func hugeNumbersInAZipAreDamage() throws {
        for (i, data) in try JSONDecoder().decode(Zips.self, from: fixture("zip-files")).huge.enumerated() {
            #expect(throws: ZipFiles.ReadError.self, "\(i)") {
                let zip = try open(data)
                for entry in zip.entries { _ = try zip.data(entry, limit: .max) }
            }
        }
    }

    // MARK: Many

    /// 200,000 plays of 5,000 songs in years of listening. The limit is far above what it takes (it runs unoptimised
    /// here): it catches something that gets slower with every play.
    @Test func twoHundredThousandPlays() throws {
        var lines: [String] = []
        lines.reserveCapacity(200_000)
        let start = Int64(1_450_000_000)
        func iso(_ t: Int64) -> String { ISO8601DateFormatter.string(from: Date(timeIntervalSince1970: Double(t)), timeZone: utc, formatOptions: .withInternetDateTime) }
        // A thousand dates, then by hand: the formatter would take most of the time.
        let days = (0..<1400).map { String(iso(start + Int64($0) * 86_400).prefix(10)) }
        for i in 0..<200_000 {
            let second = (i % 143) * 600
            let time = String(format: "%02d:%02d:%02d", second / 3600, second / 60 % 60, second % 60)
            let song = (i * 7919) % 5000
            lines.append("{\"ts\":\"\(days[i / 143])T\(time)Z\",\"ms_played\":\(180_000 + i % 1000),\"master_metadata_track_name\":\"Song \(song)\",\"master_metadata_album_artist_name\":\"Artist \(song % 300)\",\"master_metadata_album_album_name\":\"Album \(song % 900)\",\"spotify_track_uri\":\"spotify:track:\(String(format: "%022d", song))\",\"episode_name\":null,\"offline\":false}")
        }
        let data = Data(("[" + lines.joined(separator: ",\n") + "]").utf8)
        let clock = ContinuousClock()
        let began = clock.now
        var reading = ListeningImport()
        let isRead = reading.add(data, zone: utc)
        #expect(isRead)
        let history = try #require(reading.history(name: "x"))
        #expect(history.plays.count == 200_000 && history.songs.count == 5000)
        let saved = try ImportedHistories.decode(try ImportedHistories([history]).encoded())
        #expect(saved.imports == [history])
        let half = ImportedHistory.joined([], [history]).plays.enumerated().filter { $0.offset % 2 == 0 }.map(\.element)
        let joined = ImportedHistory.joined(half, saved.imports)
        #expect(joined.plays.count == 200_000 && joined.added[history.id] == 100_000)
        let took = began.duration(to: clock.now)
        print("200,000 plays: \(took)")
        #expect(took < .seconds(60))
    }
}
