import Foundation

/// Where the iPhone's copies of the listener's files go, while some are being added: what two copied at once have to know of each
/// other. Only the iPhone copies (docs/own-files.md), so this has no twin on Windows.
public struct OwnCopies: Sendable {
    /// The songs whose file is here, by their prints.
    private var here: [String: String] = [:]
    /// Their copies, as far as nobody replaces them already.
    private var copies: [String: OwnPlace] = [:]
    /// Where the copies of songs are that don't play (damaged) or are missing: the good file goes in their place.
    private var broken: [String: String] = [:]
    /// Paths without their endings: "01.mp3" and "01.m4a" would share the lyrics in "01.lrc".
    private var taken: Set<String> = []

    /// - Parameter root: the id of the folder with the copies.
    public init(_ library: OwnLibrary, root: String) {
        for song in library.songs.all {
            if song.isHere, here[song.print] == nil { here[song.print] = song.id }
            for place in song.places where place.root == root {
                taken.insert(Self.stem(place.path))
                if song.isHere { copies[song.print] = copies[song.print] ?? place } else { broken[song.print] = broken[song.print] ?? place.path }
            }
        }
    }

    /// The song with this print, if its file is here.
    public func song(_ print: String) -> String? { here[print] }

    public mutating func came(_ print: String, _ id: String) { here[print] = id }

    /// The copy of a song that is here. Nil: it lies in the listener's own folder, or is being replaced.
    public func copy(_ print: String) -> OwnPlace? { copies[print] }

    /// The chosen file is the one that was copied: another with the same sound in the selection doesn't replace it.
    public mutating func keep(_ print: String) { copies[print] = nil }

    /// A path no other song has. One that only lies there, from an app that ended in between, is written over.
    public mutating func reserve(_ path: String, print: String?) -> String {
        if let print, let old = copies.removeValue(forKey: print)?.path ?? broken.removeValue(forKey: print) { return old }
        var free = path, number = 2
        let bare = (path as NSString).deletingPathExtension, ending = (path as NSString).pathExtension
        while !taken.insert(Self.stem(free)).inserted {
            free = "\(bare) \(number).\(ending)"
            number += 1
        }
        return free
    }

    /// iOS doesn't tell "A.mp3" from "a.mp3".
    private static func stem(_ path: String) -> String { (path as NSString).deletingPathExtension.precomposedStringWithCanonicalMapping.lowercased() }
}
