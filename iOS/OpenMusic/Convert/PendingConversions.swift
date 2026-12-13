import Foundation
import OpenMusicCore

/// Conversions whose playlist exists on the service but hasn't got all its songs yet, kept across launches in
/// Application Support (`convert-pending.json`), so converting the same playlist again offers to go on.
@MainActor
final class PendingConversions {
    static let shared = PendingConversions()

    private var entries: [PendingConversion]?
    private let url: URL = {
        let base = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
        return base.appendingPathComponent("OpenMusic", isDirectory: true).appendingPathComponent("convert-pending.json")
    }()

    private func load() -> [PendingConversion] {
        if let entries { return entries }
        let loaded = (try? Data(contentsOf: url)).flatMap { try? JSONDecoder().decode([PendingConversion].self, from: $0) } ?? []
        // After a month nobody goes on with one.
        let kept = loaded.filter { $0.isKept(at: Date()) }
        entries = kept
        return kept
    }

    /// The unfinished ones of one source, newest first.
    func of(_ source: String) -> [PendingConversion] {
        load().filter { $0.source == source && !$0.isFinished }.sorted { $0.date > $1.date }
    }

    /// As it was last written down.
    func latest(_ job: PendingConversion) -> PendingConversion { load().first { $0.playlist.id == job.playlist.id } ?? job }

    /// Takes the place of an earlier one from the same source to the same service and account.
    func save(_ job: PendingConversion) {
        let others = load().filter {
            $0.playlist.id != job.playlist.id && ($0.source != job.source || $0.target != job.target || ($0.account != nil && $0.account != job.account))
        }
        var job = job
        job.date = Date()
        // The newest 20 are plenty.
        write(Array((others + [job]).suffix(20)))
    }

    func remove(_ job: PendingConversion) { write(load().filter { $0.playlist.id != job.playlist.id }) }

    private func write(_ all: [PendingConversion]) {
        entries = all
        do {
            try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
            try JSONEncoder().encode(all).write(to: url, options: [.atomic, .completeFileProtectionUntilFirstUserAuthentication])
        } catch {
            diag("convert", "couldn't save the unfinished conversions: \(error.localizedDescription)")
        }
    }
}
