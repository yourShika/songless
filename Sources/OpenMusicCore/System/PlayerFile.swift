import Foundation

/// A small JSON file the player keeps beside its queue (the earlier queues, each song's tempo and its own start and end):
/// read at launch, written off the main actor, always the newest state last (`SafeJSONFile` keeps a damaged file and goes
/// back to the last good one). Port: windows/src/OpenMusic.Core/Playback/PlayerFile.cs.
final class PlayerFile<Value: Codable & Sendable>: @unchecked Sendable {
    private let url: URL
    /// One read or write at a time, in the order asked for.
    private let queue = DispatchQueue(label: "songless.player-file", qos: .utility)
    /// The file couldn't be opened at launch: it is left as it is until the next one. Only used on `queue`.
    private var blocked = false
    /// What is taken out on purpose doesn't stay in the .bak either.
    private let alsoAsBackup: Bool

    init(url: URL, alsoAsBackup: Bool = true) {
        self.url = url
        self.alsoAsBackup = alsoAsBackup
    }

    func load() async -> (value: Value?, problem: SafeJSONFile.Problem?) {
        await withCheckedContinuation { continuation in
            queue.async { [self] in
                let read = SafeJSONFile.read(url) { data in try (value: JSONDecoder().decode(Value.self, from: data), skipped: 0) }
                blocked = read.problem?.savesBlocked == true
                continuation.resume(returning: (read.value, read.problem))
            }
        }
    }

    func save(_ value: Value) {
        queue.async { [self] in
            guard !blocked, let data = try? JSONEncoder().encode(value) else { return }
            try? SafeJSONFile.write(data, to: url, alsoAsBackup: alsoAsBackup)
        }
    }

    /// Waits for what was asked for so far (tests).
    func flush() { queue.sync {} }
}
