import Foundation

/// What happened lately, for Settings › Diagnostics: Spotify requests and answers, device choices, playback failures
/// and stand-ins, Canvas lookups. Kept in memory (the newest 600 lines) and in Caches, so it survives a crash. Never
/// holds tokens, cookies or other secrets.
public final class DiagnosticsLog: @unchecked Sendable {
    public static let shared = DiagnosticsLog()

    public struct Line: Sendable, Hashable, Identifiable {
        public let id: Int
        public let date: Date
        public let area: String
        public let text: String
    }

    private let lock = NSLock()
    private var lines: [Line] = []
    private var nextID = 0
    private let limit = 600
    /// Nil in a test run: the file is the app's own (on a Mac `~/Library/Caches`, shared with the unsandboxed app's
    /// Settings › Diagnostics), so tests keep their lines in memory only.
    private let file: URL? = DiagnosticsLog.isTestRun ? nil
        : FileManager.default.urls(for: .cachesDirectory, in: .userDomainMask).first?.appendingPathComponent("OpenMusic-diagnostics.log")
    private let formatter: DateFormatter = {
        let f = DateFormatter()
        f.dateFormat = "HH:mm:ss.SSS"
        f.locale = Locale(identifier: "en_US_POSIX")
        return f
    }()

    private init() {
        // The previous run's last lines, marked, so a crash or a relaunch keeps what led up to it.
        if let file, let old = try? String(contentsOf: file, encoding: .utf8) {
            for text in old.split(separator: "\n").suffix(200) {
                lines.append(Line(id: nextID, date: .distantPast, area: "earlier", text: String(text)))
                nextID += 1
            }
        }
    }

    /// `swift test` (XCTest or Swift Testing, macOS or Linux) runs a `….xctest` bundle or executable; Xcode sets
    /// `XCTestConfigurationFilePath` in the process it tests.
    static let isTestRun: Bool = {
        let process = ProcessInfo.processInfo
        if process.environment["XCTestConfigurationFilePath"] != nil || process.environment["XCTestBundlePath"] != nil { return true }
        return process.arguments.contains { $0.hasSuffix(".xctest") || $0.contains(".xctest/") }
    }()

    public func add(_ area: String, _ text: String) {
        let line: Line
        lock.lock()
        // Nothing shaped like a secret is kept, on screen or in the file (`LogRedaction`).
        line = Line(id: nextID, date: Date(), area: area, text: LogRedaction.redact(text))
        nextID += 1
        lines.append(line)
        if lines.count > limit { lines.removeFirst(lines.count - limit) }
        let rendered = render(line)
        lock.unlock()
        append(rendered)
    }

    public var snapshot: [Line] {
        lock.lock(); defer { lock.unlock() }
        return lines
    }

    /// The whole log as text, oldest first, for Copy and Share.
    public var text: String {
        lock.lock(); defer { lock.unlock() }
        return lines.map(render).joined(separator: "\n")
    }

    public func clear() {
        lock.lock()
        lines.removeAll()
        lock.unlock()
        if let file { try? Data().write(to: file) }
    }

    public func render(_ line: Line) -> String {
        line.date == .distantPast ? line.text : "\(formatter.string(from: line.date)) [\(line.area)] \(line.text)"
    }

    private func append(_ text: String) {
        guard let file, let data = (text + "\n").data(using: .utf8) else { return }
        if let handle = try? FileHandle(forWritingTo: file) {
            defer { try? handle.close() }
            _ = try? handle.seekToEnd()
            try? handle.write(contentsOf: data)
            // Keep the file small: past 256 KB, start over with what is in memory.
            if let size = try? handle.offset(), size > 256_000 {
                try? handle.truncate(atOffset: 0)
                try? handle.write(contentsOf: Data(self.text.utf8))
            }
        } else {
            try? data.write(to: file)
        }
    }
}

/// `DiagnosticsLog.shared.add(area, text)`.
public func diag(_ area: String, _ text: @autoclosure () -> String) {
    DiagnosticsLog.shared.add(area, text())
}
