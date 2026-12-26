import Foundation
import Testing
@testable import SonglessLogic

/// A cover that doesn't come. The C# twin is windows/tests/OpenMusic.Core.Tests/ArtworkPlanTests.cs; both read
/// Fixtures/artwork-plan.json.
@Suite struct ArtworkPlanTests {
    struct File: Decodable {
        struct Size: Decodable { var name: String, asked: URL, given: [ArtworkImage]?, order: [String] }
        struct Status: Decodable { var status: Int, failure: ArtworkFailure }
        struct Run: Decodable { var name: String, addresses: [String], answers: [String], asks: [String] }
        var sizes: [Size], statuses: [Status], runs: [Run]
    }

    private let file: File

    init() throws { file = try JSONDecoder().decode(File.self, from: fixture("artwork-plan")) }

    @Test func theOtherSizesOfACover() {
        for test in file.sizes {
            #expect(ArtworkSizes.order(test.asked, given: test.given).map(\.absoluteString) == test.order, "\(test.name)")
        }
    }

    @Test func whatAStatusMeans() {
        for test in file.statuses { #expect(ArtworkFailure(status: test.status) == test.failure, "\(test.status)") }
    }

    @Test func whatIsAskedNext() throws {
        for test in file.runs {
            var plan = ArtworkPlan(test.addresses.map { URL(string: "https://img.example/" + $0)! })
            func now() -> String { plan.next.map { "\($0.lastPathComponent) \(Int(plan.wait))" } ?? "over" }
            var asks = [now()]
            for answer in test.answers {
                if answer == "again" { plan.startOver() } else { plan.failed(try #require(ArtworkFailure(rawValue: answer))) }
                asks.append(now())
            }
            #expect(asks == test.asks, "\(test.name)")
        }
    }
}

/// The waits pass a hundred times as fast here.
@Suite struct ArtworkFilesTests {
    private static let sd = URL(string: "https://i.ytimg.com/vi/abcdefghijk/sddefault.jpg")!
    private static let hq = URL(string: "https://i.ytimg.com/vi/abcdefghijk/hqdefault.jpg")!
    private static let lone = URL(string: "https://img.example/lone.jpg")!
    private static let down = ArtworkAnswer.failed(.passing, said: "dropped")
    private static let fine = ArtworkAnswer.file(Data([1, 2, 3]))

    /// A server that says what it's told.
    private final class World: @unchecked Sendable {
        private let lock = NSLock()
        private var _asked: [URL] = [], _log: [String] = [], _answer: @Sendable (URL) -> ArtworkAnswer, _retrying = 0, _most = 0, _holds = false, _stands = false
        private(set) var files: ArtworkFiles!

        /// - Parameter endless: waits this long, or longer, don't end here.
        init(slowness: Double = 0.01, asks: Duration = .zero, endless: TimeInterval = .infinity, _ answer: @escaping @Sendable (URL) -> ArtworkAnswer) {
            _answer = answer
            files = ArtworkFiles(ask: { [unowned self] url in
                let (answer, isRetry) = lock.withLock {
                    let isRetry = _asked.contains(url)
                    _asked.append(url)
                    if isRetry { _retrying += 1 }
                    _most = max(_most, _retrying)
                    return (_answer(url), isRetry)
                }
                if asks > .zero { try? await Task.sleep(for: asks) }
                while holds { try? await Task.sleep(for: .milliseconds(5)) }
                if isRetry { lock.withLock { _retrying -= 1 } }
                return answer
            }, log: { [unowned self] line in lock.withLock { _log.append(line) } }, sleep: { [unowned self] seconds in
                while stands, !Task.isCancelled { try? await Task.sleep(for: .milliseconds(5)) }
                try? await Task.sleep(for: .seconds(seconds >= endless ? 3600 : seconds * slowness))
            })
        }

        var asked: [URL] { lock.withLock { _asked } }
        var log: [String] { lock.withLock { _log } }
        /// New tries under way at once, at most.
        var most: Int { lock.withLock { _most } }
        func says(_ answer: ArtworkAnswer) { lock.withLock { _answer = { _ in answer } } }
        /// While set, answers wait.
        var holds: Bool {
            get { lock.withLock { _holds } }
            set { lock.withLock { _holds = newValue } }
        }

        /// While set, no wait before a new try ends by itself.
        var stands: Bool {
            get { lock.withLock { _stands } }
            set { lock.withLock { _stands = newValue } }
        }

        func until(_ done: @Sendable () async -> Bool) async -> Bool {
            for _ in 0..<3000 {
                if await done() { return true }
                try? await Task.sleep(for: .milliseconds(10))
            }
            return await done()
        }
    }

    @Test func aMissingSizeIsReplacedAtOnceAndNeverAskedForAgain() async {
        let world = World { $0 == Self.sd ? .failed(.missing, said: "404") : Self.fine }
        #expect(await world.files.file(Self.sd) != nil)
        #expect(await world.files.file(Self.sd) != nil)
        #expect(world.asked == [Self.sd, Self.hq, Self.hq])
        #expect(world.log == ["cover: missing at i.ytimg.com (404)"])
    }

    @Test func twoSizesOfACoverAskOnceForWhatBothTurnTo() async {
        let world = World { _ in .failed(.missing, said: "404") }
        async let one = world.files.file(Self.sd, patience: .view)
        async let two = world.files.file(Self.hq, patience: .view)
        let (first, second) = await (one, two)
        #expect(first == nil && second == nil)
        await world.files.networkIsBack()
        #expect(await world.files.file(Self.sd, patience: .view) == nil)
        #expect(world.asked.count == 3 && Set(world.asked).count == 3)
    }

    @Test func aDroppedRequestIsRepeatedOnceForAllItsViews() async {
        let world = World { _ in Self.down }
        world.stands = true
        let views = (0..<3).map { _ in Task { await world.files.file(Self.lone, patience: .view) } }
        #expect(await world.until { await world.files.state(of: Self.lone).waiting == 3 })
        // Who has no time doesn't wait, and doesn't ask for itself either.
        #expect(await world.files.file(Self.lone) == nil)
        #expect(world.asked.count == 1)
        world.says(Self.fine)
        world.stands = false
        for view in views { #expect(await view.value != nil) }
        #expect(world.asked.count == 2)
        #expect(world.log.count == 1)
    }

    @Test func itEndsAndBeginsAnewWithTheNetwork() async {
        let world = World { _ in Self.down }
        let view = Task { await world.files.file(Self.lone, patience: .view) }
        #expect(await world.files.file(Self.lone, patience: .tries) == nil)
        #expect(world.asked.count == 5)
        #expect(await world.files.file(Self.lone) == nil) // just given up
        #expect(world.asked.count == 5)
        world.says(Self.fine)
        await world.files.networkIsBack()
        #expect(await view.value != nil)
        #expect(world.asked.count == 6)
    }

    /// The Share button of a card waits for its cover: some seconds, not until everything was tried.
    @Test func whatHoldsSomethingUpWaitsForTwoNewTries() async {
        let world = World(endless: 10) { _ in Self.down }
        #expect(await world.files.file(Self.lone, patience: .brief) == nil)
        #expect(world.asked.count == 3)
        #expect(await world.files.file(Self.lone, patience: .brief) == nil) // not for the long wait it is in now
        #expect(world.asked.count == 3)

        nonisolated(unsafe) var asks = 0 // under the world's lock
        let other = World(endless: 10) { _ in
            asks += 1
            return asks < 3 ? Self.down : Self.fine
        }
        #expect(await other.files.file(Self.lone, patience: .brief) != nil)
        #expect(other.asked.count == 3)
    }

    @Test func theNetworkEndsAWait() async {
        let world = World(slowness: 60) { _ in Self.down }
        let view = Task { await world.files.file(Self.lone, patience: .view) }
        #expect(await world.until { world.log.count == 1 })
        try? await Task.sleep(for: .milliseconds(50))
        world.says(Self.fine)
        await world.files.networkIsBack()
        #expect(await view.value != nil)
        #expect(world.asked.count == 2)
    }

    @Test(arguments: [ArtworkFiles.Patience.once, .view]) func theNetworkComesBackDuringTheFirstRequest(patience: ArtworkFiles.Patience) async {
        let world = World(slowness: 60) { _ in Self.down }
        world.holds = true
        let view = Task { await world.files.file(Self.lone, patience: patience) }
        #expect(await world.until { world.asked.count == 1 })
        world.says(Self.fine)
        await world.files.networkIsBack()
        world.holds = false
        #expect(await view.value != nil) // without the wait of a minute
        #expect(world.asked.count == 2)
    }

    @Test func whatNobodyLooksAtIsNotRepeated() async {
        let world = World { _ in Self.down }
        world.stands = true
        let view = Task { await world.files.file(Self.lone, patience: .view) }
        #expect(await world.until { world.log.count == 1 })
        view.cancel()
        #expect(await view.value == nil)
        world.stands = false
        #expect(await world.until { await !world.files.state(of: Self.lone).isRunning })
        await world.files.networkIsBack()
        try? await Task.sleep(for: .milliseconds(50))
        #expect(world.asked.count == 1)
        world.says(Self.fine)
        #expect(await world.files.file(Self.lone) != nil) // scrolled back to: asked at once
    }

    @Test func aListIsRepeatedAFewAtATime() async {
        let world = World(asks: .milliseconds(5)) { _ in Self.down }
        world.holds = true
        let list = (0..<40).map { URL(string: "https://img.example/\($0).jpg")! }
        let views = list.map { url in Task { await world.files.file(url, patience: .view) } }
        #expect(await world.until { world.asked.count == 40 })
        world.says(Self.fine)
        world.holds = false
        for view in views { #expect(await view.value != nil) }
        #expect(world.most <= ArtworkFiles.atOnce)
        #expect(world.asked.count == 80)
    }
}
