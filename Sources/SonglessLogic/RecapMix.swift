import Foundation

/// A year's Recap is a little different each time it opens (Windows `RecapMix`): its middle pages in another order,
/// other words and moves on each page, the colors in another order, and other songs playing behind it. The same
/// `seed` always gives the same mix.
public struct RecapMix: Sendable {
    /// Intro and minutes first, the summary last, the rest shuffled; with the year's first song and the song on repeat
    /// when there are such.
    public let pages: [RecapPage]
    /// For each page, the song whose snippet plays behind it (the same as the page before: it plays on); nil for none.
    public let songs: [Track?]
    /// For each page, which of its wordings and moves (an app takes it modulo the ones it has).
    public let variants: [Int]
    /// The order of the apps' palettes, a permutation of `0..<paletteCount`.
    public let palettes: [Int]

    /// Songs played this often on one day are on repeat.
    public static let repeatPlays = 3

    /// - Parameter playable: songs a snippet can play from (not an import's bare name).
    public init(_ numbers: RecapNumbers, seed: UInt64, paletteCount: Int = 6, playable: (Track) -> Bool = { _ in true }) {
        var random = SplitMix(seed)
        let base = numbers.pages
        var blocks: [[RecapPage]] = []
        var index = 0
        let middle = base.filter { $0 != .intro && $0 != .minutes && $0 != .summary }
        while index < middle.count {
            // A top page and its list stay together, the list first now and then (a countdown to the top one).
            let page = middle[index]
            let pair: RecapPage? = page == .topArtist ? .artists : page == .topSong ? .songs : nil
            if let pair, index + 1 < middle.count, middle[index + 1] == pair {
                blocks.append(random.next(3) == 0 ? [pair, page] : [page, pair])
                index += 2
            } else {
                blocks.append([page])
                index += 1
            }
        }
        if numbers.firstSong != nil { blocks.append([.firstSong]) }
        if numbers.onRepeat != nil { blocks.append([.onRepeat]) }
        random.shuffle(&blocks)
        pages = base.filter { $0 == .intro || $0 == .minutes } + blocks.flatMap(\.self) + (base.contains(.summary) ? [.summary] : [])
        variants = pages.map { _ in random.next(1 << 16) }
        var order = Array(0..<max(1, paletteCount))
        random.shuffle(&order)
        palettes = order

        let top = numbers.stats.topSongs.map(\.track).filter(playable)
        let artist = numbers.stats.topArtists.first.map { $0.name.lowercased() }
        let artistSong = top.first { song in song.artists.contains { $0.name.lowercased() == artist } }
        var unused = Array(top.prefix(15))
        func fresh() -> Track? {
            guard !unused.isEmpty else { return top.first }
            return unused.remove(at: random.next(unused.count))
        }
        func take(_ track: Track?) -> Track? {
            if let track { unused.removeAll { $0.id == track.id } }
            return track
        }
        var songs: [Track?] = []
        var heldFor = 0
        for page in pages {
            let own: Track? = switch page {
            case .topSong: take(top.first)
            case .songs: take(top.count > 1 ? top[1 + random.next(min(4, top.count - 1))] : top.first)
            case .topArtist, .artists: take(artistSong ?? top.first)
            case .firstSong: numbers.firstSong.flatMap { playable($0) ? take($0) : nil }
            case .onRepeat: numbers.onRepeat.flatMap { playable($0.track) ? take($0.track) : nil }
            case .summary: top.first
            default: nil
            }
            if let own {
                heldFor = songs.last??.id == own.id ? heldFor + 1 : 1
                songs.append(own)
            } else if let last = songs.last, let last, heldFor < 2 {
                // A snippet is about two pages long: the next page keeps it.
                heldFor += 1
                songs.append(last)
            } else {
                heldFor = 1
                songs.append(fresh())
            }
        }
        self.songs = songs
    }
}

/// A small random number generator with a seed (SplitMix64), the same in Swift and C#.
struct SplitMix {
    private var state: UInt64

    init(_ seed: UInt64) { state = seed }

    mutating func next() -> UInt64 {
        state &+= 0x9E37_79B9_7F4A_7C15
        var z = state
        z = (z ^ (z >> 30)) &* 0xBF58_476D_1CE4_E5B9
        z = (z ^ (z >> 27)) &* 0x94D0_49BB_1331_11EB
        return z ^ (z >> 31)
    }

    /// 0 ..< `count`.
    mutating func next(_ count: Int) -> Int { count <= 1 ? 0 : Int(next() % UInt64(count)) }

    mutating func shuffle<T>(_ list: inout [T]) {
        guard list.count > 1 else { return }
        for i in stride(from: list.count - 1, to: 0, by: -1) { list.swapAt(i, next(i + 1)) }
    }
}
