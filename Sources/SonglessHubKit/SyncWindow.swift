/// Which songs of a long queue the others get: everything of one with up to `max` songs, else a piece around the current
/// one that stays the same for a hundred songs (and has room to grow). The same as SyncWindow in PlayerSync.cs.
public enum SyncWindow {
    public static let max = 450
    private static let piece = 300

    public static func of(count: Int, index: Int) -> Range<Int> {
        guard count > max else { return 0..<count }
        let start = Swift.max(0, index / 100 * 100 - 50)
        return start..<min(count, start + piece)
    }
}
