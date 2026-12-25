import Foundation
import Testing
@testable import SonglessHubKit

/// Songs picked here that start on the device that plays (the C# RemoteStartsTests have the same steps).
@MainActor @Suite struct HubStartsTests {
    /// Another device: runs what it is sent, unless told to refuse it.
    private final class Device: HubStartsLink {
        var state: HubPlaybackState?
        var sent: [HubCommand] = []
        var told: [String?] = []
        /// Answers instead of running it.
        var refuse: (HubCommand) -> HubError? = { _ in nil }
        /// Runs before a command is answered.
        var meanwhile: (HubCommand) async -> Void = { _ in }

        var kinds: [String] { sent.map(\.kind) }

        func state(of device: String) -> HubPlaybackState? { state }

        func send(_ command: HubCommand, to device: String) async throws {
            sent.append(command)
            await meanwhile(command)
            if let error = refuse(command) { throw error }
            if command.kind == HubCommandKind.playTrack, let track = command.track {
                state = HubPlaybackState(track: track, positionMs: 0, isPlaying: true, repeat: state?.repeat)
            }
        }

        func startFailed(_ error: any Error, on device: String) { told.append((error as? HubError)?.reason) }
    }

    private func songs(_ count: Int, _ name: String = "s") -> [HubTrack] {
        (0..<count).map { HubTrack(id: "\(name)\($0)", provider: "spotify", title: "\(name) \($0)") }
    }

    private func pc(_ commands: [String] = HubCommandKind.announced) -> HubDeviceView {
        HubDeviceView(id: "pc", name: "PC", kind: "pc", online: true, lastSeenAt: 0, pairedAt: 0, commands: commands)
    }

    private func make() -> (HubStarts, Device) {
        let device = Device()
        return (HubStarts(link: device, pause: .milliseconds(1)), device)
    }

    private func settle(_ condition: () -> Bool) async {
        for _ in 0..<2000 where !condition() { try? await Task.sleep(for: .milliseconds(1)) }
        // Anything that would still come.
        try? await Task.sleep(for: .milliseconds(30))
    }

    @Test func aListGoesWithItsSongAndTheRestFollows() async {
        let (starts, device) = make()
        starts.play(songs(1000), at: 60, positionMs: 5000, shuffled: false, on: pc())
        #expect(starts.startingOn == "pc")
        await settle { device.sent.count == 3 }
        #expect(device.kinds == ["playTrack", "queueAdd", "queueAdd"])
        let first = device.sent[0]
        #expect(first.track?.id == "s60")
        #expect(first.index == 50)
        #expect(first.positionMs == 5000)
        // A PC would keep its shuffle.
        #expect(first.shuffle == false)
        #expect(first.queue?.map(\.id) == (10...460).map { "s\($0)" })
        #expect(device.sent.dropFirst().flatMap { $0.tracks ?? [] }.map(\.id) == (461..<1000).map { "s\($0)" })
        #expect(starts.startingOn == nil)
        #expect(device.told.isEmpty)
    }

    /// A list started at its 61st song, as the player sends it: all of it gets there, in the order it plays in here.
    @Test func theFrontOfAListComesAfterItsLastPage() async {
        let (starts, device) = make()
        let list = songs(500)
        starts.play(Array(list[60...]), at: 0, shuffled: false, on: pc())
        starts.more(songs(3, "page"))
        starts.more(Array(list[..<60]))
        await settle { device.sent.count == 4 }
        #expect(device.sent[0].track?.id == "s60")
        #expect(device.sent[0].index == 0)
        let there = (device.sent[0].queue ?? []) + device.sent.dropFirst().flatMap { $0.tracks ?? [] }
        #expect(there.map(\.id) == (60..<500).map { "s\($0)" } + (0..<3).map { "page\($0)" } + (0..<60).map { "s\($0)" })
    }

    @Test func shuffleAndRepeatOneAreSetOnceItPlays() async {
        let (starts, device) = make()
        device.state = HubPlaybackState(track: songs(1, "old")[0], positionMs: 0, isPlaying: true, repeat: "one")
        starts.play(songs(3), at: 0, shuffled: true, on: pc())
        #expect(starts.shuffles == true)
        await settle { device.sent.count == 3 }
        #expect(device.kinds == ["playTrack", "setShuffle", "setRepeat"])
        #expect(starts.shuffles == nil)
        // Not to a device that can't.
        let (plain, old) = make()
        old.state = device.state
        plain.play(songs(600), at: 0, shuffled: true, on: pc([]))
        await settle { !old.sent.isEmpty }
        #expect(old.kinds == ["playTrack"])
    }

    @Test func aStartThatFailsIsToldAndNothingFollows() async {
        let (starts, device) = make()
        device.state = HubPlaybackState(track: songs(1, "old")[0], positionMs: 0, isPlaying: true)
        device.refuse = { _ in HubError(HubErrorCode.commandFailed, reason: HubCommandFailure.providerUnavailable) }
        starts.play(songs(600), at: 0, shuffled: false, on: pc())
        await settle { !device.told.isEmpty }
        #expect(device.told == [HubCommandFailure.providerUnavailable])
        #expect(device.kinds == ["playTrack"])
        starts.more(songs(2, "late"))
        await settle { device.sent.count > 1 }
        #expect(device.kinds == ["playTrack"])
    }

    @Test func aDeviceThatStopsAtTheNextSongGoesOn() async {
        let (starts, device) = make()
        let list = songs(3)
        device.refuse = { command in
            guard command.kind == HubCommandKind.playTrack else { return nil }
            device.state = HubPlaybackState(track: list[1], positionMs: 0, isPlaying: false)
            return HubError(HubErrorCode.commandFailed, reason: HubCommandFailure.playbackFailed)
        }
        starts.play(list, at: 0, shuffled: false, on: pc())
        await settle { device.sent.count == 2 }
        #expect(device.kinds == ["playTrack", "play"])
        #expect(device.told.isEmpty)
    }

    @Test func theSongPickedLastCounts() async {
        let (starts, device) = make()
        var answers = false
        device.meanwhile = { command in
            while command.track?.id == "a0", !answers { try? await Task.sleep(for: .milliseconds(1)) }
        }
        device.refuse = { $0.track?.id == "a0" ? HubError(HubErrorCode.commandFailed, reason: HubCommandFailure.failed) : nil }
        starts.play(songs(600, "a"), at: 0, shuffled: false, on: pc())
        await settle { device.sent.count == 1 }
        starts.play(songs(2, "b"), at: 0, shuffled: false, on: pc())
        await settle { starts.startingOn == nil }
        answers = true
        try? await Task.sleep(for: .milliseconds(80))
        // The first one's failure is no news, and its later songs stay away.
        #expect(device.kinds == ["playTrack", "playTrack"])
        #expect(device.told.isEmpty)
        // Paused before the song had started: no news either, and its list is still set and followed.
        let list = songs(600, "c")
        device.refuse = { [unowned device] command in
            guard command.kind == HubCommandKind.playTrack else { return nil }
            device.state = HubPlaybackState(track: list[0], positionMs: 0, isPlaying: false)
            return HubError(HubErrorCode.commandFailed, reason: HubCommandFailure.playbackFailed)
        }
        device.sent = []
        starts.play(list, at: 0, shuffled: true, on: pc())
        starts.moved()
        await settle { device.sent.count == 3 }
        #expect(device.told.isEmpty)
        #expect(device.kinds == ["playTrack", "setShuffle", "queueAdd"])
    }

    @Test func somethingPickedThereGetsNoneOfTheseSongs() async {
        let (starts, device) = make()
        starts.play(songs(2), at: 0, shuffled: false, on: pc())
        await settle { starts.startingOn == nil }
        device.state = HubPlaybackState(track: songs(1, "there")[0], positionMs: 0, isPlaying: true)
        starts.more(songs(2, "late"))
        await settle { device.sent.count > 1 }
        #expect(device.kinds == ["playTrack"])
        // A copy that plays for the song is the song.
        var copy = HubTrack(id: "copy", provider: "youtubeMusic", title: "s 1")
        copy.extra = ["substituteFor": "spotify:s1"]
        device.state = HubPlaybackState(track: copy, positionMs: 0, isPlaying: true)
        starts.more(songs(2, "late"))
        await settle { device.sent.count > 1 }
        #expect(device.kinds == ["playTrack", "queueAdd"])
    }
}
