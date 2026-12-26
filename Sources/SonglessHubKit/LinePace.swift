import Foundation

/// How much of the shared library goes into one message, so that it also gets through a thin line (hub/PROTOCOL.md 7a, "Slow
/// lines"): a little at first, four times as much while that comes quickly, less when it takes long or doesn't come at all.
/// C#: `LinePace` in Songless.Hub.Client; both run `Tests/SonglessLogicTests/Fixtures/hub-line-pace.json`.
struct LinePace: Equatable {
    /// A page of the hub's when nobody asks for less, and what the app puts at most.
    static let fullPage = 768 * 1024, fullPut = 700 * 1024
    /// Below this the messages around it weigh more. One record alone may always be bigger.
    static let least = 16 * 1024
    /// A quick message came within this, a slow one took longer than that, and a slow line gets what it carries in `aimMs`.
    static let quickMs = 4_000, slowMs = 12_000, aimMs = 8_000
    /// A connection that broke sooner says nothing about the size.
    static let faultMs = 10_000
    static let mostPatience = 4
    /// What a line carries at least while it isn't known to be thinner: 64 kbit/s.
    static let bytesPerSecond = 8 * 1024
    private static let fullLimit = 500

    /// Bytes to ask for in the next page.
    private(set) var page = Self.fullPage / 4
    /// Bytes to send in the next put.
    private(set) var put = Self.fullPut / 4
    /// How many times as long the line may be quiet while a page or a put is on its way (`quietMs`).
    private(set) var patience = 1
    /// The last page or put took long, or didn't get through.
    private(set) var isSlow = false
    private var recordBytes: Int?

    /// How long the line may be quiet while so many bytes may be under way unseen: URLSession only tells of messages that are
    /// whole.
    func quietMs(usual: Int, bytes: Int) -> Int { (usual + bytes * 1000 / Self.bytesPerSecond) * patience }

    /// What to put into `library.sync`: bytes for a hub that knows them, else as many records as probably fit.
    func ask(byBytes: Bool) -> (maxBytes: Int?, limit: Int?) {
        if page == Self.fullPage { return (nil, nil) }
        if byBytes { return (page, nil) }
        // Nothing known about the records yet: all of them, unless that failed already.
        if recordBytes == nil, page >= Self.fullPage / 4 { return (nil, nil) }
        let limit = max(1, page / (recordBytes ?? Self.least))
        return (nil, limit < Self.fullLimit ? limit : nil)
    }

    mutating func pageCame(bytes: Int, records: Int, ms: Int) {
        if records > 0 { recordBytes = max(1, bytes / records) }
        page = next(page, full: Self.fullPage, bytes: bytes, ms: ms)
    }

    mutating func putCame(bytes: Int, ms: Int) {
        put = next(put, full: Self.fullPut, bytes: bytes, ms: ms)
    }

    mutating func pageFailed(ms: Int) {
        guard failed(ms) else { return }
        page = max(Self.least, page / 4)
        recordBytes = nil
    }

    mutating func putFailed(ms: Int) {
        if failed(ms) { put = max(Self.least, put / 4) }
    }

    private mutating func next(_ now: Int, full: Int, bytes: Int, ms: Int) -> Int {
        isSlow = ms > Self.quickMs
        if ms > Self.slowMs { return min(now, max(Self.least, bytes * Self.aimMs / ms)) }
        // A few bytes are quick on any line.
        if isSlow || bytes < now / 2 { return now }
        let next = min(full, now * 4)
        if next == full { patience = 1 }
        return next
    }

    private mutating func failed(_ ms: Int) -> Bool {
        guard ms >= Self.faultMs else { return false }
        isSlow = true
        patience = min(Self.mostPatience, patience * 2)
        return true
    }
}
