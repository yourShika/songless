import Foundation

extension Lyrics {
    /// The line sung at `time` (a quarter second early, as the lyrics show it), for the lock screen and the media
    /// notification (Windows `Lyrics.LiveLine`): "♪" for a line without words; nil for unsynced lyrics and before the
    /// first line.
    public func liveLine(at time: TimeInterval) -> String? {
        let now = time + 0.25
        guard let index = lines.indices.last(where: { (lines[$0].time ?? .infinity) <= now }) else { return nil }
        let text = lines[index].text.trimmingCharacters(in: .whitespaces)
        return text.isEmpty ? "♪" : text
    }
}
