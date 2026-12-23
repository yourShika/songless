import Dispatch
import Foundation

/// A file that is written whole while what it holds changes often (the downloads index, the waiting downloads): changes are
/// gathered for a moment, and the newest value is written once, on a queue of its own. Whoever holds one calls `flush` before
/// the app may end. Safe to use from any thread.
public final class LateFile<Value: Sendable>: @unchecked Sendable {
    private let lock = NSLock()
    private let queue = DispatchQueue(label: "songless.late-file", qos: .utility)
    private let delay: TimeInterval
    private let retry: TimeInterval
    private let write: @Sendable (Value) throws -> Void
    private var unwritten: Value?
    private var isDue = false
    private var refusal: (any Error)?
    private var isRetryDue = false
    private var watcher: (@Sendable () -> Void)?

    /// `write` runs off the caller's thread, one after the other. A value it throws for is written with the next change, by
    /// `flush`, or by itself after `retry` seconds.
    public init(delay: TimeInterval = 2, retry: TimeInterval = 60, write: @escaping @Sendable (Value) throws -> Void) {
        self.delay = delay
        self.retry = retry
        self.write = write
    }

    /// The file is to hold this. `atOnce`: without waiting for more (something was removed or cancelled, or iOS may suspend
    /// the app any moment).
    public func set(_ value: Value, atOnce: Bool = false) {
        let waits: Bool = lock.withLock {
            unwritten = value
            guard !atOnce, !isDue else { return false }
            isDue = true
            return true
        }
        if atOnce { return queue.async { self.writeNewest() } }
        guard waits else { return }
        queue.asyncAfter(deadline: .now() + delay) {
            self.lock.withLock { self.isDue = false }
            self.writeNewest()
        }
    }

    /// Returns once everything set so far is written. False when it couldn't be.
    @discardableResult public func flush() -> Bool {
        queue.sync { writeNewest() }
        return lock.withLock { unwritten == nil }
    }

    /// Why the last write failed. Nil when it worked.
    public var failure: (any Error)? { lock.withLock { refusal } }

    /// `told` is called when a write failed, and when one works again. Any thread; it doesn't wait for this file.
    public func watch(_ told: @escaping @Sendable () -> Void) { lock.withLock { watcher = told } }

    private func writeNewest() {
        let value: Value? = lock.withLock {
            defer { unwritten = nil }
            return unwritten
        }
        guard let value else { return }
        do {
            try write(value)
            let told = lock.withLock {
                defer { refusal = nil }
                return refusal == nil ? nil : watcher
            }
            told?()
        } catch {
            let (told, isFirst) = lock.withLock {
                if unwritten == nil { unwritten = value }
                refusal = error
                defer { isRetryDue = true }
                return (watcher, !isRetryDue)
            }
            told?()
            guard isFirst else { return }
            queue.asyncAfter(deadline: .now() + retry) { [weak self] in
                guard let self else { return }
                self.lock.withLock { self.isRetryDue = false }
                self.writeNewest()
            }
        }
    }
}
