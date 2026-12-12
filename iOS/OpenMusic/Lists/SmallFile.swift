import Foundation

/// A small file of this iPhone's that can be made again: read when it is needed, written whole and in the background, the
/// newest version last. Windows: SmallFile in SmartPlaylists.cs.
@MainActor
final class SmallFile {
    /// Nil keeps nothing (sample data).
    nonisolated let url: URL?
    private var writing: Task<Void, Never>?

    init(_ name: String, in directory: URL?) { url = directory?.appendingPathComponent(name) }

    nonisolated static var directory: URL {
        FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0].appendingPathComponent("OpenMusic", isDirectory: true)
    }

    func read<Value: Decodable>(_ type: Value.Type) -> Value? {
        url.flatMap { try? Data(contentsOf: $0) }.flatMap { try? JSONDecoder().decode(type, from: $0) }
    }

    func write<Value: Encodable & Sendable>(_ value: Value) {
        guard let url else { return }
        let before = writing
        before?.cancel()
        writing = Task.detached(priority: .utility) {
            await before?.value
            guard !Task.isCancelled, let data = try? JSONEncoder().encode(value) else { return }
            try? FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
            try? data.write(to: url, options: [.atomic, .completeFileProtectionUntilFirstUserAuthentication])
        }
    }
}
