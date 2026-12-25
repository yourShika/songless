import Foundation

/// What `HubStarts` needs of the app: the device's state, and the way to it.
@MainActor
public protocol HubStartsLink: AnyObject {
    func state(of device: String) -> HubPlaybackState?
    /// Throws a `HubError` when the device didn't run it.
    func send(_ command: HubCommand, to device: String) async throws
    /// The picked song didn't start there: the listener is told.
    func startFailed(_ error: any Error, on device: String)
}

/// Songs picked here while another device plays: they start there, with the list around them, and the rest of a long list
/// follows. The same rules as Windows' Transport and the C# `RemoteStarts`.
@MainActor
public final class HubStarts {
    /// Songs before and after the picked one that go with it in one command; the later ones follow it.
    public static let before = 50, after = 400

    /// The device the song picked last goes to, until it answers: it may not say yet that it plays.
    public private(set) var startingOn: String?
    /// A list on its way: shuffle will be as it was sent, whatever the device says meanwhile. Nil when none is.
    public private(set) var shuffles: Bool?

    private weak var link: (any HubStartsLink)?
    private let pause: Duration
    private var starts = 0
    /// Counts the lists sent.
    private var lists = 0
    /// Counts every time the listener moved to another song there.
    private var moves = 0
    /// What was sent last, for the songs that follow it: where to, and which songs.
    private var sentTo: HubDeviceView?
    private var sent: Set<String> = []
    private var sentShuffled = false
    private var sending: Task<Void, Never>?

    /// `pause`: between two looks whether the device plays what was sent.
    public init(link: any HubStartsLink, pause: Duration = .milliseconds(300)) {
        self.link = link
        self.pause = pause
    }

    /// The song itself, also when a copy from another service plays for it.
    public static func key(_ track: HubTrack) -> String { track.extra?["substituteFor"] ?? "\(track.provider):\(track.id)" }

    /// Plays `songs` from `index` on `device`. With `shuffled` they come in the order to play them in.
    public func play(_ songs: [HubTrack], at index: Int, positionMs: Int64 = 0, shuffled: Bool, on device: HubDeviceView) {
        guard songs.indices.contains(index) else { return }
        let window = HubQueuePlaces.window(songs.count, index: index, before: Self.before, after: Self.after)
        let queue = Array(songs[window])
        lists += 1
        starts += 1
        moves += 1
        sentTo = device
        sentShuffled = shuffled
        shuffles = shuffled
        sent = Set(queue.map(Self.key))
        startingOn = device.id
        let (list, start, move, at) = (lists, starts, moves, index - window.lowerBound)
        sending = Task { await self.start(queue, at: at, positionMs: positionMs, shuffled: shuffled, on: device, list: list, start: start, move: move) }
        more(Array(songs[window.upperBound...]))
    }

    /// Songs that belong after the ones sent last: they go on after that device's list, before songs that wait behind its
    /// end, while it still plays those.
    /// So the front of a list started further down comes after its last page (`PlayerController.listEnded`).
    public func more(_ songs: [HubTrack]) {
        guard !songs.isEmpty, let device = sentTo else { return }
        let songs = sentShuffled ? songs.shuffled() : songs
        let before = sending, list = lists
        sending = Task {
            await before?.value
            await self.follow(songs, on: device, list: list)
        }
    }

    /// Pause, Next, Previous or a song of its queue, asked for from here: a start that fails after it is no news.
    public func moved() { moves += 1 }

    /// The hub is gone, or another one took its place.
    public func forget() {
        lists += 1
        starts += 1
        (startingOn, shuffles, sentTo) = (nil, nil, nil)
    }

    private func start(_ queue: [HubTrack], at index: Int, positionMs: Int64, shuffled: Bool, on device: HubDeviceView,
                       list: Int, start: Int, move: Int) async {
        guard let link else { return }
        let song = queue[index]
        // In order: without the word a PC keeps its shuffle on. Shuffled, it takes the songs in the order they come, and
        // shuffle is set afterwards.
        var failure = await run(HubCommand(kind: HubCommandKind.playTrack, positionMs: positionMs, track: song, queue: queue, index: index,
                                           shuffle: shuffled ? nil : false), on: device)
        // A phone that can't play the song stops at the next one, as for music moved to it while another device plays on.
        // Nothing plays here: it goes on.
        if move == moves, (failure as? HubError)?.reason == HubCommandFailure.playbackFailed,
           let now = link.state(of: device.id)?.track, Self.key(now) != Self.key(song) {
            failure = await run(.play, on: device)
        }
        if list == lists {
            if failure != nil, move == moves {
                sentTo = nil
            } else {
                // Older versions keep Repeat One.
                if shuffled, device.runs(HubCommandKind.setShuffle) { _ = await run(.setShuffle(true), on: device) }
                if list == lists, link.state(of: device.id)?.repeat == "one", device.runs(HubCommandKind.setRepeat) {
                    _ = await run(.setRepeat("off"), on: device)
                }
            }
            if list == lists { shuffles = nil }
        }
        // A song picked after it took its place.
        guard start == starts else { return }
        startingOn = nil
        if let failure, move == moves { link.startFailed(failure, on: device.id) }
    }

    private func follow(_ songs: [HubTrack], on device: HubDeviceView, list: Int) async {
        guard device.runs(HubCommandKind.queueAdd) else { return }
        // Its answer may come before what it plays. Something picked on the device itself gets none of these songs.
        var waits = 0
        while !playsSent(device) {
            guard isSent(list), waits < 10 else { return }
            waits += 1
            try? await Task.sleep(for: pause)
        }
        for piece in HubQueuePlaces.pieces(songs.count, next: false) {
            guard isSent(list), playsSent(device) else { return }
            let part = Array(songs[piece])
            // Songs the device can't play are left out there; a whole piece of them doesn't end it.
            if let failure = await run(.queueAdd(part), on: device), (failure as? HubError)?.reason != HubCommandFailure.providerUnavailable { return }
            if isSent(list) { sent.formUnion(part.map(Self.key)) }
        }
    }

    /// Nothing was sent when the start failed.
    private func isSent(_ list: Int) -> Bool { list == lists && sentTo != nil }

    private func playsSent(_ device: HubDeviceView) -> Bool {
        link?.state(of: device.id)?.track.map { sent.contains(Self.key($0)) } ?? false
    }

    /// What went wrong; nil when the device ran it.
    private func run(_ command: HubCommand, on device: HubDeviceView) async -> (any Error)? {
        guard let link else { return CancellationError() }
        do {
            try await link.send(command, to: device.id)
            return nil
        } catch {
            return error
        }
    }
}
