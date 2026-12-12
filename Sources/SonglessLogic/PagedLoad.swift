import Foundation

/// The rest of a list that comes page by page: what arrived, and whether it was all of it.
public struct PagedLoad<Item> {
    public enum End: Hashable, Sendable {
        /// The last page is in.
        case complete
        /// A page didn't load, also when asked for again.
        case failed
        /// Stopped at the most pages one list loads, with pages left.
        case limit
    }

    public var items: [Item]
    public var end: End
    /// Where the missing part starts: loading can go on from here. Nil when the list is complete.
    public var next: String?

    public init(items: [Item], end: End, next: String? = nil) {
        self.items = items
        self.end = end
        self.next = next
    }

    public var isComplete: Bool { end == .complete }

    /// Loads every page after `token`. A page that fails is asked for up to `retries` more times, `pause` apart; a token
    /// handed out twice ends the list.
    @MainActor
    public static func rest(after token: String?, maxPages: Int, retries: Int = 2, pause: Duration = .seconds(1),
                            page: @MainActor (String) async throws -> (items: [Item], next: String?)) async -> PagedLoad {
        var items: [Item] = []
        var token = token
        var pages = 0
        while let asked = token {
            guard pages < maxPages else { return PagedLoad(items: items, end: .limit, next: asked) }
            do {
                let answer = try await Retry.run(retries, pause: pause) { try await page(asked) }
                items += answer.items
                token = answer.next == asked ? nil : answer.next
            } catch {
                return PagedLoad(items: items, end: .failed, next: asked)
            }
            pages += 1
        }
        return PagedLoad(items: items, end: .complete)
    }
}

extension PagedLoad: Sendable where Item: Sendable {}

public enum Retry {
    /// Runs `work`, and again up to `retries` times when it throws, `pause` apart. Cancelled work isn't tried again.
    @MainActor
    public static func run<T>(_ retries: Int = 2, pause: Duration = .seconds(1),
                              _ work: @MainActor () async throws -> T) async throws -> T {
        var left = retries
        while true {
            do {
                return try await work()
            } catch {
                guard left > 0, !(error is CancellationError), !Task.isCancelled else { throw error }
                left -= 1
                try await Task.sleep(for: pause)
            }
        }
    }
}
