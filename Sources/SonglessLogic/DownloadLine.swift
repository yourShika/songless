import Foundation

// The waiting downloads and the index of the saved ones, while a nearly full disk refuses one of them. Port:
// windows/src/OpenMusic.Core/Library/DownloadLine.cs, the same rules on every app.

/// Which saved songs the index on the disk names, and under which file. What is missing in it is kept with the waiting songs,
/// until it can be written. Safe to use from any thread.
public final class ListedDownloads: @unchecked Sendable {
    private let lock = NSLock()
    private var files: [String: String] = [:]

    public init() {}

    /// The index on the disk holds exactly these.
    public func wrote(_ songs: some Sequence<DownloadedSong>) {
        let files = Dictionary(songs.map { ($0.id, $0.file) }) { $1 }
        lock.withLock { self.files = files }
    }

    /// The saved songs it doesn't name, oldest first. `besides`: not these.
    public func missing(from songs: some Sequence<DownloadedSong>, besides: Set<String> = []) -> [DownloadedSong] {
        let files = lock.withLock { self.files }
        return songs.filter { files[$0.id] != $0.file && !besides.contains($0.id) }.sorted { $0.date < $1.date }
    }
}

/// The disk refuses what the downloads write: the listener is told once until it works again, and only while somebody looks.
public struct RefusedWrites: Sendable {
    public private(set) var isRefused = false
    private var isTold = false

    public init() {}

    /// A write was refused. True when the listener is to be told now.
    public mutating func refused(isSeen: Bool) -> Bool {
        isRefused = true
        guard !isTold, isSeen else { return false }
        isTold = true
        return true
    }

    /// Everything is on the disk.
    public mutating func wrote() { (isRefused, isTold) = (false, false) }

    /// The app is in front again. True when nobody was told yet: it is tried once more now, and told if it still doesn't work.
    public func cameBack() -> Bool { isRefused && !isTold }

    /// Whether an error says that there is no space left.
    public static func isDiskFull(_ error: any Error) -> Bool {
        if (error as? CocoaError)?.code == .fileWriteOutOfSpace { return true }
        let error = error as NSError
        if error.domain == NSPOSIXErrorDomain, [Int(ENOSPC), Int(EDQUOT)].contains(error.code) { return true }
        return (error.userInfo[NSUnderlyingErrorKey] as? any Error).map(isDiskFull) ?? false
    }
}

extension DownloadedSong {
    /// The song as a file on the disk names it. Nil when its `file` isn't a plain name: it would lead out of the Downloads folder,
    /// and removing the song would delete what is there. A Canvas named like that is only left out.
    public var checked: DownloadedSong? {
        guard Self.isPlainName(file) else { return nil }
        var song = self
        if let canvas = canvasFile, !Self.isPlainName(canvas) { song.canvasFile = nil }
        return song
    }

    private static func isPlainName(_ name: String) -> Bool {
        !["", ".", ".."].contains(name) && !name.utf8.contains { [0, UInt8(ascii: "/"), UInt8(ascii: "\\"), UInt8(ascii: ":")].contains($0) }
    }

    /// Its file is in `folder` in full, by its size.
    public func isWhole(in folder: URL) -> Bool {
        let size = try? FileManager.default.attributesOfItem(atPath: folder.appendingPathComponent(file).path)[.size] as? NSNumber
        return bytes > 0 && size?.int64Value == bytes
    }
}
