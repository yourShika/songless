import Foundation
import Testing
@testable import SonglessLogic

private func date(_ seconds: Int64) -> Date { Date(timeIntervalSince1970: TimeInterval(seconds)) }

/// A song by the short id the cases use: `local:p1` is an own one, any other a YouTube Music song.
func ownOr(_ id: String) -> Track {
    id.hasPrefix("local:") ? song(id, "Band", provider: .local, id: String(id.dropFirst(6))) : song(id, "Band", id: id)
}

private func short(_ id: String) -> String { id.hasPrefix("youtubeMusic:") ? String(id.dropFirst(13)) : id }

/// Own songs in playlists beside a Songless that doesn't know them. The Windows twin is
/// windows/tests/OpenMusic.Core.Tests/OwnPlaylistsTests.cs; both read Fixtures/own-playlists.json and mix-merge.json.
@Suite struct OwnPlaylistsTests {
    private struct Named: Decodable, Equatable { var song: String, after: String? }
    private struct Range: Decodable {
        var prefix: String, from: Int, count: Int, at: Int64?, step: Int64?
        var ids: [String] { (from..<from + count).map { prefix + String(repeating: "0", count: 4 - String($0).count) + String($0) } }
        var gone: [String: Int64] { Dictionary(uniqueKeysWithValues: ids.enumerated().map { ($1, at! + Int64($0) * step!) }) }
    }
    private struct Cases: Decodable {
        struct After: Decodable { var songs: [Named], gone: [String: Int64] }
        struct Changed: Decodable { var name: String, now: Int64, before: [String], after: [String], gone: [String: Int64], expect: After }
        struct Restored: Decodable {
            struct Expect: Decodable { var songs: [String], changed: Bool }
            var name: String, songs: [String], own: [Named], gone: [String: Int64], expect: Expect
        }
        struct Trim: Decodable { var name: String, by: String, gone: [Range], removed: [Range], now: Int64, expect: [Range] }
        struct Send: Decodable { var name: String, gone: [String: Int64], songs: [String], expect: [String]? }
        struct Step: Decodable {
            struct Edit: Decodable { var songs: [String], title: String? }
            struct OldVersion: Decodable { var songs: [String], title: String?, reads: Bool?, changed: Bool?, sends: Bool? }
            struct File: Decodable { var version: Int64, songs: [String], title: String? }
            var at: Int64, device: String?, edit: Edit?, sync: Bool?, oldApp: Edit?, oldVersion: OldVersion?, file: File?, start: Bool?, forget: Bool?, lose: Bool?, delete: Bool?, newHub: Bool?
        }
        struct Story: Decodable {
            struct Expect: Decodable { var title: String, songs: [String], hub: Bool, gone: [String: [String]] }
            var name: String, steps: [Step], expect: Expect
        }
        struct File: Decodable {
            struct Expect: Decodable { var mix: UUID, songs: [Named], gone: [String: Int64] }
            var file: OwnPlaylists.File, expect: [Expect]
        }
        var changed: [Changed], restored: [Restored], trims: [Trim], send: [Send], stories: [Story], file: File
    }

    private func cases() throws -> Cases { try JSONDecoder().decode(Cases.self, from: fixture("own-playlists")) }

    private func named(_ songs: [OwnPlaylists.Placed]) -> [Named] { songs.map { Named(song: $0.track.id, after: $0.after.map(short)) } }

    private func entry(_ songs: [Named] = [], _ gone: [String: Int64]) -> OwnPlaylists.Entry {
        OwnPlaylists.Entry(songs: songs.map { .init(track: ownOr($0.song), after: $0.after.map { ownOr($0).id }) }, gone: gone)
    }

    @Test func aChangeMadeHere() throws {
        let cases = try cases().changed
        #expect(cases.count >= 9)
        for c in cases {
            let after = OwnPlaylists.changed(from: c.before.map(ownOr), to: c.after.map(ownOr), entry([], c.gone), now: date(c.now))
            #expect(named(after.songs) == c.expect.songs && after.gone == c.expect.gone, "\(c.name)")
        }
    }

    @Test func lostSongsComeBackAtTheStart() throws {
        let cases = try cases().restored
        #expect(cases.count >= 9)
        for c in cases {
            var mix = Mix(title: "Road", tracks: c.songs.map(ownOr), created: date(1))
            mix.updated = date(50)
            let restored = OwnPlaylists.restored(mix, entry(c.own, c.gone), now: date(40))
            #expect((restored != nil) == c.expect.changed, "\(c.name)")
            #expect((restored ?? mix).tracks.map { short($0.id) } == c.expect.songs, "\(c.name)")
            // Newer than it was, or the hub's version would win again.
            if let restored { #expect(restored.version == 51 && restored.id == mix.id) }
        }
    }

    @Test func atMostFiveHundredRemovals() throws {
        let cases = try cases().trims
        #expect(cases.count >= 5)
        for c in cases {
            let gone = c.gone.reduce(into: [:]) { $0.merge($1.gone) { a, _ in a } }, removed = c.removed.flatMap(\.ids)
            let after: OwnPlaylists.Entry
            if c.by == "changed" {
                after = OwnPlaylists.changed(from: removed.map(ownOr), to: [], entry([], gone), now: date(c.now))
            } else {
                var mix = Mix(title: "Road", tracks: [ownOr("a")], created: date(1))
                mix.updated = date(c.now)
                var local = mix
                local.updated = date(c.now - 1)
                after = OwnPlaylists.arrived(mix, gone: removed, madeFrom: c.now - 1, own: false, local: local, entry: entry([], gone), known: c.now - 1,
                                             common: MixSnapshot(local), now: date(c.now)).entry
            }
            #expect(after.gone == c.expect.reduce(into: [:]) { $0.merge($1.gone) { a, _ in a } }, "\(c.name)")
        }
    }

    @Test func whatIsSent() throws {
        for c in try cases().send { #expect(OwnPlaylists.toSend(entry([], c.gone), tracks: c.songs.map(ownOr)) == c.expect, "\(c.name)") }
    }

    @Test func theFile() throws {
        let c = try cases().file
        #expect(c.file.ids.count == c.expect.count)
        for expect in c.expect {
            let entry = c.file[expect.mix]
            #expect(entry.songs.map { Named(song: $0.track.id, after: $0.after) } == expect.songs && entry.gone == expect.gone)
        }
        #expect(try JSONDecoder().decode(OwnPlaylists.File.self, from: c.file.encoded()) == c.file)
        // A song without what mixes.json always has reads too; a damaged one costs only itself.
        let id = UUID()
        let damaged = """
        {"version": 1, "mixes": {"\(id.uuidString.lowercased())": {"songs": [{"track": 5}, {"after": "x"}], "gone": {"local:a": 7, "local:b": "x"}}, "nonsense": {}, "\(UUID())": 3}}
        """
        let read = try JSONDecoder().decode(OwnPlaylists.File.self, from: Data(damaged.utf8))
        #expect(read.ids == [id] && read[id].songs.isEmpty && read[id].gone == ["local:a": 7])
        var empty = read
        empty[id] = OwnPlaylists.Entry()
        #expect(empty.ids.isEmpty)
    }

    @Test func readAgainAfterAnOlderVersion() {
        #expect(OwnPlaylists.readFrom(revision: 7, readTo: 7) == 7)
        #expect(OwnPlaylists.readFrom(revision: 7, readTo: 5) == 0)
        #expect(OwnPlaylists.readFrom(revision: 7, readTo: nil) == 0)
    }

    // MARK: Arriving (mix-merge.json)

    private struct Arrivals: Decodable {
        struct Version: Decodable {
            var version: Int64, title: String, songs: [String], gone: [String]?, about: String?, cover: String?, pinned: Int64?

            func mix(_ id: UUID) -> Mix {
                var mix = Mix(id: id, title: title, tracks: songs.map(ownOr), created: date(1))
                mix.updated = date(version)
                mix.about = about
                mix.cover = cover.map { Data($0.utf8) }
                mix.pinned = pinned.map(date)
                return mix
            }
        }
        struct Case: Decodable {
            struct Expect: Decodable {
                var missing: [String], back: [String], arrival: String, version: Int64, title: String, songs: [String], gone: [String: Int64], toHub: Bool
            }
            var name: String, known: Int64, common: Version?, madeFrom: Int64?, own: Bool, unseen: String?, local: Version, gone: [String: Int64]
            var remote: Version, now: Int64, expect: Expect
        }
        var ownSongs: [Case]
    }

    @Test func versionsFromTheHub() throws {
        let cases = try JSONDecoder().decode(Arrivals.self, from: fixture("mix-merge")).ownSongs
        #expect(cases.count >= 50)
        let id = UUID()
        for c in cases {
            let local = c.local.mix(id), remote = c.remote.mix(id), here = entry([], c.gone)
            let arrived = OwnPlaylists.arrived(remote, gone: c.remote.gone ?? [], madeFrom: c.madeFrom, own: c.own, local: local, entry: here, known: c.known,
                                               common: c.common.map { MixSnapshot($0.mix(id)) }, unseen: MixMerge.Unseen(rawValue: c.unseen ?? "nothing")!,
                                               now: date(c.now))
            #expect(arrived.missing == c.expect.missing && arrived.back == c.expect.back, "\(c.name)")
            #expect(arrived.kind.rawValue == c.expect.arrival, "\(c.name)")
            let mix = try #require(arrived.mix)
            #expect(mix.tracks.map { short($0.id) } == c.expect.songs, "\(c.name)")
            #expect(mix.title == c.expect.title && mix.version == c.expect.version, "\(c.name)")
            #expect(arrived.entry.gone == c.expect.gone && arrived.entry.songs == OwnPlaylists.placed(mix.tracks), "\(c.name)")
            #expect((mix.version > max(c.known, remote.version)) == c.expect.toHub, "\(c.name)")
            if arrived.kind == .merge {
                #expect(MixMerge.merge(base: arrived.base, local: local, remote: remote, now: date(c.now)) == mix, "\(c.name)")
            }
        }
    }

    /// Without own songs everything is as it was.
    @Test func playlistsWithoutOwnSongsAreAsBefore() throws {
        struct Case: Decodable {
            var name: String, songParts: Int, coverPart: Bool, coverApart: Bool?, madeFrom: Int64?, now: Int64
            var common: Arrivals.Version, local: Arrivals.Version, remote: Arrivals.Version
        }
        struct Old: Decodable { var oldApps: [Case] }
        let id = UUID()
        for c in try JSONDecoder().decode(Old.self, from: fixture("mix-merge")).oldApps {
            let local = c.local.mix(id), remote = c.remote.mix(id), common = MixSnapshot(c.common.mix(id))
            let unseen = MixMerge.unseen(by: remote, madeFrom: c.madeFrom, coverApart: c.coverApart == true, songParts: c.songParts, coverPart: c.coverPart)
            let arrived = OwnPlaylists.arrived(remote, madeFrom: c.madeFrom, own: false, local: local, entry: .init(), known: common.version, common: common,
                                               unseen: unseen, now: date(c.now))
            #expect(arrived.kind.rawValue == MixMerge.arrival(of: remote, madeFrom: c.madeFrom, own: false, local: local, known: common.version, unseen: unseen).rawValue)
            #expect(arrived.entry.isEmpty)
            if arrived.kind == .merge {
                #expect(arrived.mix == MixMerge.merge(base: MixMerge.base(common, for: remote, unseen: unseen), local: local, remote: remote, now: date(c.now)), "\(c.name)")
            }
        }
    }

    @Test func aPlaylistThatIsNotHere() {
        var remote = Mix(title: "Road", tracks: [ownOr("a"), ownOr("local:p1")], created: date(1))
        remote.updated = date(20)
        let new = OwnPlaylists.arrived(remote, gone: ["local:p2"], madeFrom: nil, own: false, local: nil, entry: .init(), known: 0, common: nil)
        #expect(new.kind == .newest && new.mix == remote && new.entry.gone == ["local:p2": 20] && named(new.entry.songs) == [Named(song: "local:p1", after: "a")])
        // Deleted here since: it stays deleted, and nothing is kept of it.
        let deleted = OwnPlaylists.arrived(remote, madeFrom: nil, own: false, local: nil, entry: .init(), known: 0, common: nil, removedAt: date(30))
        #expect(deleted.mix == nil && deleted.entry.isEmpty)
        // What was known of it stays, for a version that is later than the removal.
        let kept = entry([Named(song: "local:p3", after: "a")], ["local:p4": 5])
        #expect(OwnPlaylists.arrived(remote, madeFrom: nil, own: false, local: nil, entry: kept, known: 0, common: nil, removedAt: date(30)).entry == kept)
        let back = OwnPlaylists.arrived(remote, gone: ["local:p2"], madeFrom: nil, own: false, local: nil, entry: kept, known: 0, common: nil, removedAt: date(10), now: date(40))
        #expect(back.mix?.tracks.map { short($0.id) } == ["a", "local:p3", "local:p1"] && back.mix?.version == 40)
        #expect(back.entry.gone == ["local:p2": 20, "local:p4": 5])
    }

    /// The song as this device knows it stays when both have it: another device's copy has lost its own cover.
    @Test func anOwnSongStaysAsItIsHere() {
        var here = ownOr("local:p1"), there = here
        here.artwork = Artwork(url: URL(string: "songless-own://cover/p1"))
        there.title = "Changed"
        let id = UUID()
        func mix(_ version: Int64, _ tracks: [Track]) -> Mix {
            var mix = Mix(id: id, title: "Road", tracks: tracks, created: date(1))
            mix.updated = date(version)
            return mix
        }
        let base = MixSnapshot(mix(20, [here]))
        let merged = MixMerge.merge(base: base, local: mix(25, [here, ownOr("a")]), remote: mix(30, [there, ownOr("b")]), now: date(40))
        #expect(merged.tracks.first == here && merged.tracks.count == 3)
    }

    // MARK: Whole stories

    private struct Record { var mix: Mix, gone: [String], base: Int64?, by: String, revision: Int64 }

    private final class Hub {
        var record: Record?
        var revision: Int64 = 0

        func put(_ mix: Mix, gone: [String]?, base: Int64?, by: String) {
            guard mix.version > record?.mix.version ?? 0 else { return }
            revision += 1
            record = Record(mix: mix, gone: gone ?? [], base: base, by: by, revision: revision)
        }
    }

    /// A device as the apps are built around `OwnPlaylists`.
    private final class Device {
        let name: String, id: UUID
        var mix: Mix?, entry = OwnPlaylists.Entry()
        var known: Int64 = 0, base: MixSnapshot?, revision: Int64 = 0, readTo: Int64?, removedAt: Date?

        init(_ name: String, _ id: UUID) { (self.name, self.id) = (name, id) }

        func made(_ version: Int64, _ title: String?, _ songs: [String]) -> Mix {
            var mix = Mix(id: id, title: title ?? self.mix?.title ?? "Mix", tracks: songs.map(ownOr), created: date(1))
            mix.updated = date(version)
            return mix
        }

        func edit(_ songs: [String], _ title: String?, at: Int64) {
            let next = made(mix.map { Mix.later(than: $0.updated, now: date(at)) }.map { Int64($0.timeIntervalSince1970) } ?? at, title, songs)
            entry = OwnPlaylists.changed(from: mix?.tracks ?? [], to: next.tracks, entry, now: date(at))
            mix = next
        }

        /// mixes.json is damaged, and so is its .bak: what is known of the hub starts over.
        func lose() {
            mix = nil
            startOver()
        }

        func delete(at: Int64) {
            removedAt = Mix.later(than: mix!.updated, now: date(at))
            mix = nil
        }

        func startOver() { (known, base, revision, readTo) = (0, nil, 0, nil) }

        func sync(_ hub: Hub, at: Int64) {
            if let record = hub.record, record.revision > OwnPlaylists.readFrom(revision: revision, readTo: readTo) {
                let arrived = OwnPlaylists.arrived(record.mix, gone: record.gone, madeFrom: record.base, own: record.by == name, local: mix, entry: entry,
                                                   known: known, common: base?.version == known ? base : nil, removedAt: removedAt, now: date(at))
                mix = arrived.mix
                entry = arrived.entry
                if mix != nil { removedAt = nil }
                if record.mix.version >= known { (known, base) = (record.mix.version, MixSnapshot(record.mix)) }
            }
            if let mix, mix.version > known {
                hub.put(mix, gone: OwnPlaylists.toSend(entry, tracks: mix.tracks), base: known > 0 ? known : nil, by: name)
                (known, base) = (mix.version, MixSnapshot(mix))
            }
            revision = hub.revision
            readTo = revision
        }

        func start(at: Int64) {
            guard let mix else { return }
            self.mix = OwnPlaylists.restored(mix, entry, now: date(at)) ?? mix
            entry.songs = OwnPlaylists.placed(self.mix!.tracks)
        }

        /// This device ran a Songless from before for a while.
        func old(_ old: Cases.Step.OldVersion, _ hub: Hub, at: Int64) {
            if old.reads == true, let record = hub.record {
                var there = record.mix
                there.tracks.removeAll { $0.provider == .local }
                (mix, known, base, revision) = (there, there.version, MixSnapshot(there), hub.revision)
            }
            let last = mix!
            mix = made(old.changed == true ? Mix.later(than: last.updated, now: date(at)).version : last.version, old.title, old.songs)
            guard old.sends == true else { return }
            hub.put(mix!, gone: nil, base: known > 0 ? known : nil, by: name)
            (known, base, revision) = (mix!.version, MixSnapshot(mix!), hub.revision)
        }
    }

    @Test func oldAndNewDevicesTogether() throws {
        let stories = try cases().stories
        #expect(stories.count >= 54)
        for story in stories {
            let hub = Hub(), id = UUID()
            var devices: [String: Device] = [:]
            for step in story.steps {
                if step.newHub == true {
                    (hub.record, hub.revision) = (nil, 0)
                    devices.values.forEach { $0.startOver() }
                    continue
                }
                if let old = step.oldApp {
                    let there = hub.record!.mix
                    var mix = Mix(id: id, title: old.title ?? there.title, tracks: old.songs.map(ownOr), created: date(1))
                    mix.updated = Mix.later(than: there.updated, now: date(step.at))
                    hub.put(mix, gone: nil, base: there.version, by: "old")
                    continue
                }
                let device = devices[step.device!] ?? Device(step.device!, id)
                devices[step.device!] = device
                if let edit = step.edit { device.edit(edit.songs, edit.title, at: step.at) }
                if step.sync == true { device.sync(hub, at: step.at) }
                if step.start == true { device.start(at: step.at) }
                if step.forget == true { device.readTo = nil }
                if step.lose == true { device.lose() }
                if step.delete == true { device.delete(at: step.at) }
                if let file = step.file { device.mix = device.made(file.version, file.title, file.songs) }
                if let old = step.oldVersion { device.old(old, hub, at: step.at) }
            }
            for device in devices.values {
                #expect(device.mix?.tracks.map { short($0.id) } == story.expect.songs && device.mix?.title == story.expect.title, "\(story.name): \(device.name)")
                #expect(device.entry.gone.keys.sorted() == story.expect.gone[device.name] ?? [], "\(story.name): \(device.name)")
            }
            if story.expect.hub {
                #expect(hub.record?.mix.tracks.map { short($0.id) } == story.expect.songs && hub.record?.mix.title == story.expect.title, "\(story.name): hub")
            }
        }
    }

    // MARK: Kept versions

    @Test func versionsWithOwnSongsAreKeptApart() {
        func kept(_ at: Int64, _ songs: String...) -> KeptMix {
            KeptMix(mix: Mix(title: "Road", tracks: songs.map(ownOr), created: date(1)), at: date(at), reason: .replaced)
        }
        let all = [kept(1, "a"), kept(2, "a", "local:p1"), kept(3, "b"), kept(3, "local:p2")]
        let (plain, own) = KeptMix.apart(all)
        #expect(plain == [all[0], all[2]] && own == [all[1], all[3]])
        #expect(KeptMix.together(plain, own) == all)
        // One of the two was written before the app stopped, the other wasn't: nothing is there twice.
        #expect(KeptMix.together(all, own) == all)
    }
}

private extension Date { var version: Int64 { Int64(timeIntervalSince1970) } }
