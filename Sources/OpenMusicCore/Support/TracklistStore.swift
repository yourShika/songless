import Foundation
import Observation

/// The songs of the long sets played here, read from what came with their stream (`Tracklist.parse`): kept, because the
/// next time the stream may come from a download or a cache. Port: windows/src/OpenMusic.Core/Support/TracklistStore.cs.
@MainActor
@Observable
public final class TracklistStore {
    public static let shared = TracklistStore(file: TracklistStore.defaultURL)
    /// The sets played last; older ones are read again when they play.
    static let cap = 200

    struct Kept: Codable, Equatable {
        var entries: [TracklistEntry]
        var at: Date
    }

    private var sets: [String: Kept] = [:]
    /// Of a Private Session: never written.
    @ObservationIgnored private var privateIDs: Set<String> = []
    @ObservationIgnored public var isPrivate: () -> Bool = { false }
    @ObservationIgnored private let file: URL?

    static var defaultURL: URL? {
        FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first?.appendingPathComponent("tracklists.json")
    }

    init(file: URL?) {
        self.file = file
        if let file, let data = try? Data(contentsOf: file), let saved = try? JSONDecoder().decode([String: Kept].self, from: data) { sets = saved }
    }

    public func tracklist(for id: String) -> Tracklist? { sets[id].map { Tracklist(entries: $0.entries) } }

    /// Called with every description that comes along with a stream; short songs and descriptions without times cost nothing.
    public nonisolated static func note(_ description: String?, duration: TimeInterval?, for id: String) {
        guard let description, !description.isEmpty, (duration ?? 0) >= Tracklist.minLength,
              let list = Tracklist.parse(description, duration: duration) else { return }
        Task { @MainActor in shared.put(list, for: id) }
    }

    public func put(_ list: Tracklist, for id: String, at: Date = Date()) {
        if isPrivate() {
            // Kept from before the Private Session: it stays as it is, and isn't dropped with the session.
            if sets[id] != nil, !privateIDs.contains(id) { return }
            privateIDs.insert(id)
        } else {
            privateIDs.remove(id)
        }
        sets[id] = Kept(entries: list.entries, at: at)
        if sets.count > Self.cap, let oldest = sets.min(by: { $0.value.at < $1.value.at }) { sets[oldest.key] = nil }
        save()
    }

    /// A Private Session ended: what came with it goes.
    public func dropPrivate() {
        for id in privateIDs { sets[id] = nil }
        privateIDs = []
    }

    private func save() {
        guard let file else { return }
        let kept = sets.filter { !privateIDs.contains($0.key) }
        Task.detached(priority: .background) {
            guard let data = try? JSONEncoder().encode(kept) else { return }
            try? FileManager.default.createDirectory(at: file.deletingLastPathComponent(), withIntermediateDirectories: true)
            try? data.write(to: file, options: .atomic)
        }
    }
}
