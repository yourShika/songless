import AVFoundation
import CryptoKit
import Foundation
import ImageIO
import OpenMusicCore
import UniformTypeIdentifiers

/// The listener's own files on disk: where the copies and covers are, listing, reading and copying. Never on the main actor.
/// Nothing here writes to a file the listener chose; only Songless's copies are made, moved and deleted.
nonisolated enum OwnFiles {
    /// The folder with the copies (`OwnRoot.Kind.copies`).
    static let copies = "copies"
    /// The folder "Songless" in the Files app (`OwnRoot.Kind.documents`).
    static let documents = "documents"

    /// `own-files.json`, `songs`, `own-covers` and what is being copied.
    static let home = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0].appendingPathComponent("own-files", isDirectory: true)
    static var index: URL { home.appendingPathComponent("own-files.json") }
    static var songs: URL { home.appendingPathComponent("songs", isDirectory: true) }
    static var covers: URL { home.appendingPathComponent("own-covers", isDirectory: true) }
    private static var unfinished: URL { home.appendingPathComponent("unfinished", isDirectory: true) }

    static let maxLyrics = 512 * 1024
    static let maxPixels = 40_000_000

    static func folder(_ root: String) -> URL? {
        switch root {
        case copies: songs
        case documents: .documentsDirectory
        default: nil
        }
    }

    static func url(of place: OwnPlace) -> URL? { folder(place.root)?.appendingPathComponent(place.path) }

    /// Makes the folders. They stay out of the iCloud backup: the listener has the originals, and is told so.
    static func prepare() throws {
        let manager = FileManager.default
        // What an ended app left half done.
        try? manager.removeItem(at: unfinished)
        for folder in [songs, covers, unfinished] { try manager.createDirectory(at: folder, withIntermediateDirectories: true) }
        var home = home
        var values = URLResourceValues()
        values.isExcludedFromBackup = true
        try home.setResourceValues(values)
    }

    // MARK: Listing

    /// The files under a folder by their paths in it, without opening one. Nil: the folder can't be read.
    static func list(_ folder: URL, skipping: Set<String> = []) -> [OwnListed]? {
        guard let files = FileManager.default.enumerator(atPath: folder.path) else { return nil }
        var found: [OwnListed] = []
        while let path = files.nextObject() as? String {
            if Task.isCancelled { return nil }
            let attributes = files.fileAttributes, isFolder = attributes?[.type] as? FileAttributeType == .typeDirectory
            var name = (path as NSString).lastPathComponent, isCloud = false
            // A file iCloud Drive hasn't loaded, as older systems name it.
            if name.hasPrefix("."), name.hasSuffix(".icloud") {
                name = String(name.dropFirst().dropLast(".icloud".count))
                isCloud = true
            }
            if name.hasPrefix(".") || skipping.contains(path) {
                if isFolder { files.skipDescendants() }
                continue
            }
            guard attributes?[.type] as? FileAttributeType == .typeRegular else { continue }
            let folder = (path as NSString).deletingLastPathComponent
            found.append(OwnListed(path: folder.isEmpty ? name : folder + "/" + name, size: (attributes?[.size] as? NSNumber)?.int64Value ?? 0,
                                   changed: seconds(attributes?[.modificationDate] as? Date), isCloud: isCloud))
        }
        return found
    }

    /// What Songless looks at in its visible folder: not what other apps handed over, nor its own test logs.
    static func listDocuments() -> [OwnListed]? {
        list(.documentsDirectory, skipping: ["Inbox"])?.filter { OwnScan.isMusic($0.path) }
    }

    /// When something last came into or went out of Songless's visible folder, or a folder in it.
    @concurrent static func documentsChanged() async -> Date? {
        let top = URL.documentsDirectory
        var newest = (try? FileManager.default.attributesOfItem(atPath: top.path))?[.modificationDate] as? Date
        guard let files = FileManager.default.enumerator(atPath: top.path) else { return newest }
        while let path = files.nextObject() as? String {
            guard let attributes = files.fileAttributes, attributes[.type] as? FileAttributeType == .typeDirectory else { continue }
            if path == "Inbox" || (path as NSString).lastPathComponent.hasPrefix(".") {
                files.skipDescendants()
            } else if let date = attributes[.modificationDate] as? Date, newest.map({ date > $0 }) ?? true {
                newest = date
            }
        }
        return newest
    }

    static func seconds(_ date: Date?) -> Int64 { Int64((date ?? .distantPast).timeIntervalSince1970) }

    /// The place of a file that is there.
    static func place(_ root: String, _ path: String) -> OwnPlace? {
        guard let url = folder(root)?.appendingPathComponent(path), let attributes = try? FileManager.default.attributesOfItem(atPath: url.path) else { return nil }
        return OwnPlace(root: root, path: path, size: (attributes[.size] as? NSNumber)?.int64Value ?? 0, changed: seconds(attributes[.modificationDate] as? Date))
    }

    static func freeBytes() -> Int64? {
        (try? home.resourceValues(forKeys: [.volumeAvailableCapacityForImportantUsageKey]))?.volumeAvailableCapacityForImportantUsage
    }

    // MARK: Reading

    /// The other files of a folder, looked at once for all its songs.
    struct Siblings: Sendable {
        var names: OwnNames.Folder
        /// `cover`, `folder` or `front`.
        var cover: String?
        /// The lyrics files by the names of their songs, without ending.
        var lyrics: [String: String]

        init(_ files: [String]) {
            names = OwnNames.Folder(files.filter(OwnScan.isMusic))
            let pictures = files.filter { ["jpg", "jpeg", "png"].contains(($0 as NSString).pathExtension.lowercased()) }
            cover = ["cover", "folder", "front"].lazy.compactMap { name in pictures.first { OwnFiles.stem($0) == name } }.first
            lyrics = Dictionary(files.filter { ($0 as NSString).pathExtension.lowercased() == "lrc" }.map { (OwnFiles.stem($0), $0) }, uniquingKeysWith: { a, _ in a })
        }
    }

    static func stem(_ name: String) -> String { ((name as NSString).deletingPathExtension).precomposedStringWithCanonicalMapping.lowercased() }

    struct Reading: Sendable {
        /// Nil: it can't be read (any more).
        var file: OwnFile?
        /// Its picture in `own-covers`.
        var cover: String?
        var hasLyrics = false
    }

    /// Reads a file that is in one of Songless's folders, with its picture and whether this iPhone can play it.
    @concurrent static func read(_ place: OwnPlace, _ siblings: Siblings) async -> Reading {
        guard let url = url(of: place), let bytes = OwnBytes(url),
              var file = OwnFile(bytes, place: place, fileName: url.lastPathComponent, folder: siblings.names) else { return Reading() }
        guard file.facts.problem == nil else { return Reading(file: file) }
        guard await isPlayable(url) else {
            file.facts.problem = .unsupported
            return Reading(file: file)
        }
        let folder = url.deletingLastPathComponent()
        let cover = file.facts.tags.picture?.data(from: bytes).flatMap(keepCover) ?? siblings.cover.flatMap { keepCover(folder.appendingPathComponent($0)) }
        return Reading(file: file, cover: cover, hasLyrics: siblings.lyrics[stem(url.lastPathComponent)] != nil)
    }

    /// Whether this iPhone gets a second of sound out of the file: AVFoundation doesn't know every format that has a name.
    static func isPlayable(_ url: URL) async -> Bool {
        let asset = AVURLAsset(url: url)
        guard let track = try? await asset.loadTracks(withMediaType: .audio).first, let reader = try? AVAssetReader(asset: asset) else { return false }
        let output = AVAssetReaderTrackOutput(track: track, outputSettings: [AVFormatIDKey: kAudioFormatLinearPCM])
        guard reader.canAdd(output) else { return false }
        reader.add(output)
        reader.timeRange = CMTimeRange(start: .zero, duration: CMTime(seconds: 1, preferredTimescale: 600))
        guard reader.startReading() else { return false }
        defer { reader.cancelReading() }
        return output.copyNextSampleBuffer() != nil
    }

    // MARK: Lyrics

    /// The text of the `.lrc` beside a song, looked for on disk each time: the listener may put one there later.
    static func lyricsBeside(_ place: OwnPlace) -> String? {
        guard let url = url(of: place) else { return nil }
        let folder = url.deletingLastPathComponent(), name = stem(url.lastPathComponent)
        var file = url.deletingPathExtension().appendingPathExtension("lrc")
        if !FileManager.default.fileExists(atPath: file.path) {
            guard let other = try? FileManager.default.contentsOfDirectory(atPath: folder.path)
                .first(where: { ($0 as NSString).pathExtension.lowercased() == "lrc" && stem($0) == name }) else { return nil }
            file = folder.appendingPathComponent(other)
        }
        guard let size = (try? file.resourceValues(forKeys: [.fileSizeKey]))?.fileSize, size <= maxLyrics, let data = try? Data(contentsOf: file) else { return nil }
        return PlaylistFiles.text(of: data)
    }

    /// The words in the file itself.
    static func lyricsInside(_ place: OwnPlace) -> (timed: String?, plain: String?) {
        guard let url = url(of: place), let bytes = OwnBytes(url), let facts = OwnFacts.read(bytes, fileExtension: url.pathExtension) else { return (nil, nil) }
        return (facts.tags.timedText, facts.tags.text)
    }

    // MARK: Covers

    /// Keeps a picture as `own-covers/<hash>.jpg`, drawn anew: the songs of an album share one file. Nil: it isn't one, or too
    /// large to open.
    static func keepCover(_ data: Data) -> String? {
        let name = SHA256.hash(data: data).prefix(16).map { String(format: "%02x", $0) }.joined() + ".jpg"
        let file = covers.appendingPathComponent(name)
        if FileManager.default.fileExists(atPath: file.path) { return name }
        guard let source = CGImageSourceCreateWithData(data as CFData, [kCGImageSourceShouldCache: false] as CFDictionary),
              let facts = CGImageSourceCopyPropertiesAtIndex(source, 0, nil) as? [CFString: Any],
              let width = facts[kCGImagePropertyPixelWidth] as? Int, let height = facts[kCGImagePropertyPixelHeight] as? Int,
              width > 0, height > 0, width <= maxPixels / height else { return nil }
        let options: [CFString: Any] = [kCGImageSourceCreateThumbnailFromImageAlways: true, kCGImageSourceCreateThumbnailWithTransform: true,
                                        kCGImageSourceThumbnailMaxPixelSize: 1000]
        guard let image = CGImageSourceCreateThumbnailAtIndex(source, 0, options as CFDictionary) else { return nil }
        let made = NSMutableData()
        guard let target = CGImageDestinationCreateWithData(made, UTType.jpeg.identifier as CFString, 1, nil) else { return nil }
        CGImageDestinationAddImage(target, image, [kCGImageDestinationLossyCompressionQuality: 0.85] as CFDictionary)
        guard CGImageDestinationFinalize(target), (try? (made as Data).write(to: file, options: .atomic)) != nil else { return nil }
        return name
    }

    static func keepCover(_ file: URL) -> String? {
        guard let size = (try? file.resourceValues(forKeys: [.fileSizeKey]))?.fileSize, size <= OwnTags.maxPicture, let data = try? Data(contentsOf: file) else { return nil }
        return keepCover(data)
    }

    /// Deletes the covers no song has any more.
    @concurrent static func tidyCovers(_ used: Set<String>) async {
        for name in (try? FileManager.default.contentsOfDirectory(atPath: covers.path)) ?? [] where !used.contains(name) {
            try? FileManager.default.removeItem(at: covers.appendingPathComponent(name))
        }
    }

    // MARK: Copying

    /// A file the listener chose, and where its copy goes.
    struct Source: Sendable {
        var url: URL
        /// What the listener gave access to: the file, or the folder it is in.
        var scope: URL
        /// Its path among the copies.
        var path: String
        var size: Int64
        /// Seconds since 1970.
        var changed: Int64 = 0
        var siblings: Siblings
        /// The folder it lies in, for its album's name: nil for a single file.
        var folder: Folder?
        /// The lyrics file chosen together with a single file. The very address that was chosen: only that one may be opened.
        var lyrics: URL?

        struct Folder: Hashable, Sendable {
            var path: String
            var name: String
            /// The one the listener chose.
            var isRoot: Bool
        }
    }

    /// The music files of what was chosen, in the order the Files app shows them. Nil: cancelled.
    @concurrent static func sources(_ chosen: [URL]) async -> [Source]? {
        var found: [Source] = []
        let loose = chosen.filter { !isFolder($0) }
        // A lyrics file chosen together with its song goes with it; the folder itself can't be looked into then.
        let looseNames = Siblings(loose.map(\.lastPathComponent))
        for url in loose where OwnScan.isMusic(url.lastPathComponent) {
            let facts = scoped(url) { try? url.resourceValues(forKeys: [.fileSizeKey, .contentModificationDateKey]) }
            let lyrics = looseNames.lyrics[stem(url.lastPathComponent)].flatMap { name in loose.first { $0.lastPathComponent == name } }
            found.append(Source(url: url, scope: url, path: url.lastPathComponent, size: Int64(facts?.fileSize ?? 0), changed: seconds(facts?.contentModificationDate),
                                siblings: looseNames, lyrics: lyrics))
        }
        for folder in chosen where isFolder(folder) {
            let name = folder.lastPathComponent
            guard let files = scoped(folder, { list(folder) }) else {
                if Task.isCancelled { return nil }
                continue
            }
            let byFolder = Dictionary(grouping: files) { ($0.path as NSString).deletingLastPathComponent }
            for path in byFolder.keys.sorted(by: { $0.localizedStandardCompare($1) == .orderedAscending }) {
                let here = byFolder[path] ?? [], siblings = Siblings(here.map { ($0.path as NSString).lastPathComponent })
                let place = Source.Folder(path: folder.path + "/" + path, name: path.isEmpty ? name : (path as NSString).lastPathComponent, isRoot: path.isEmpty)
                for file in here.sorted(by: { $0.path.localizedStandardCompare($1.path) == .orderedAscending }) where OwnScan.isMusic(file.path) {
                    found.append(Source(url: folder.appendingPathComponent(file.path), scope: folder, path: name + "/" + file.path, size: file.size, changed: file.changed,
                                        siblings: siblings, folder: place))
                }
            }
        }
        return Task.isCancelled ? nil : found
    }

    private static func isFolder(_ url: URL) -> Bool {
        scoped(url) { (try? url.resourceValues(forKeys: [.isDirectoryKey]))?.isDirectory ?? url.hasDirectoryPath }
    }

    private static func scoped<T>(_ url: URL, _ work: () -> T) -> T {
        let isScoped = url.startAccessingSecurityScopedResource()
        defer { if isScoped { url.stopAccessingSecurityScopedResource() } }
        return work()
    }

    /// The space the copies need that aren't there yet.
    @concurrent static func bytesNeeded(_ sources: [Source]) async -> Int64 {
        sources.reduce(0) { sum, source in
            let there = (try? FileManager.default.attributesOfItem(atPath: songs.appendingPathComponent(source.path).path))?[.size] as? NSNumber
            return there?.int64Value == source.size ? sum : sum + source.size
        }
    }

    enum Copied: Sendable {
        /// The copy is there and was read.
        case done(Reading)
        /// The song is here already, by its print: nothing was copied but the lyrics beside it.
        case known(String, hasLyrics: Bool)
        case refused(OwnRefused.Reason)
        case full
    }

    /// Copies one file under a passing name, looks whether this iPhone can play it, and only then puts it in its place. The place of
    /// the song's copy, when the listener chose a file again that was changed since (its tags, its picture).
    @concurrent static func copy(_ source: Source, places: Places) async -> Copied {
        let isScoped = source.scope.startAccessingSecurityScopedResource()
        defer { if isScoped { source.scope.stopAccessingSecurityScopedResource() } }
        let name = source.url.lastPathComponent
        let looked = await coordinated(source.url) { url -> OwnFile? in
            guard let bytes = OwnBytes(url) else { return nil }
            return OwnFile(bytes, place: OwnPlace(root: copies, path: source.path, size: source.size, changed: 0), fileName: name, folder: source.siblings.names)
        }
        guard let file = looked ?? nil else { return .refused(isInCloud(source.url) ? .cloud : .noAccess) }
        switch file.facts.problem {
        case .protected: return .refused(.protected)
        case .damaged: return .refused(.damaged)
        case .unsupported: return .refused(.unsupported)
        case nil: break
        }
        let folder = source.url.deletingLastPathComponent()
        let lyrics = source.lyrics ?? source.siblings.lyrics[stem(name)].map { folder.appendingPathComponent($0) }
        /// The copy that is replaced has lyrics beside it, which stay.
        var hasLyrics = false
        if let print = file.print, await places.isHere(print) {
            // It lies in the folder the listener has in the Files app: nothing is written there.
            guard let copy = await places.copy(print), let there = url(of: copy) else { return .known(print, hasLyrics: false) }
            if copy.size == source.size, copy.changed == source.changed {
                await places.keep(print)
                guard let lyrics else { return .known(print, hasLyrics: false) }
                return .known(print, hasLyrics: await copyLyrics(lyrics, to: there.deletingPathExtension().appendingPathExtension("lrc"), scope: source.folder == nil))
            }
            hasLyrics = lyricsBeside(copy) != nil
        }

        let manager = FileManager.default
        let passing = unfinished.appendingPathComponent(UUID().uuidString + "." + source.url.pathExtension)
        defer { try? manager.removeItem(at: passing) }
        switch await coordinated(source.url, { url in Result { try manager.copyItem(at: url, to: passing) } }) {
        case .success?: break
        case .failure(let error)?: return (error as NSError).code == NSFileWriteOutOfSpaceError ? .full : .refused(.noAccess)
        case nil: return .refused(isInCloud(source.url) ? .cloud : .noAccess)
        }
        // Tells whether the listener's file was changed when it is chosen again.
        try? manager.setAttributes([.modificationDate: Date(timeIntervalSince1970: TimeInterval(source.changed))], ofItemAtPath: passing.path)
        guard await isPlayable(passing) else { return .refused(.unsupported) }
        guard !Task.isCancelled else { return .refused(.noAccess) }

        let path = await places.reserve(source.path, file.print), target = songs.appendingPathComponent(path)
        try? manager.createDirectory(at: target.deletingLastPathComponent(), withIntermediateDirectories: true)
        // In one step: what lies there is never gone without the new one being there.
        guard rename(passing.path, target.path) == 0 else { return .refused(.noAccess) }
        if let lyrics, await copyLyrics(lyrics, to: target.deletingPathExtension().appendingPathExtension("lrc"), scope: source.folder == nil) {
            hasLyrics = true
        }
        guard let place = place(copies, path), let bytes = OwnBytes(target),
              let copy = OwnFile(bytes, place: place, fileName: name, folder: source.siblings.names) else { return .refused(.noAccess) }
        var cover = copy.facts.tags.picture?.data(from: bytes).flatMap(keepCover)
        if cover == nil, source.folder != nil, let picture = source.siblings.cover {
            cover = await coordinated(folder.appendingPathComponent(picture)) { keepCover($0) } ?? nil
        }
        return .done(Reading(file: copy, cover: cover, hasLyrics: hasLyrics))
    }

    /// - Parameter scope: the file was chosen by itself, so it has its own access.
    private static func copyLyrics(_ file: URL, to target: URL, scope: Bool) async -> Bool {
        let isScoped = scope && file.startAccessingSecurityScopedResource()
        defer { if isScoped { file.stopAccessingSecurityScopedResource() } }
        let data = await coordinated(file) { url -> Data? in
            guard let size = (try? url.resourceValues(forKeys: [.fileSizeKey]))?.fileSize, size <= maxLyrics else { return nil }
            return try? Data(contentsOf: url)
        }
        guard let data = data ?? nil else { return false }
        return (try? data.write(to: target, options: .atomic)) != nil
    }

    /// Reads through the file coordinator: iCloud Drive and other apps' folders load the file first. Nil: it can't be had, or the
    /// listener cancelled: that ends the waiting at once.
    private static func coordinated<T>(_ url: URL, _ work: (URL) -> T) async -> T? {
        // `cancel()` is the one thing of a coordinator that is made to be called from another thread.
        nonisolated(unsafe) let coordinator = NSFileCoordinator()
        return await withTaskCancellationHandler {
            guard !Task.isCancelled else { return nil }
            var problem: NSError?
            var result: T?
            coordinator.coordinate(readingItemAt: url, options: .withoutChanges, error: &problem) { result = work($0) }
            return result
        } onCancel: {
            coordinator.cancel()
        }
    }

    private static func isInCloud(_ url: URL) -> Bool {
        (try? url.resourceValues(forKeys: [.isUbiquitousItemKey]))?.isUbiquitousItem == true
    }

    /// Which songs are here and which paths are free, for two copied at once.
    @MainActor
    final class Places {
        private var copies: OwnCopies

        init(_ library: OwnLibrary) { copies = OwnCopies(library, root: OwnFiles.copies) }

        func song(_ print: String) -> String? { copies.song(print) }
        func isHere(_ print: String) -> Bool { copies.song(print) != nil }
        func copy(_ print: String) -> OwnPlace? { copies.copy(print) }
        func reserve(_ path: String, _ print: String?) -> String { copies.reserve(path, print: print) }
        func keep(_ print: String) { copies.keep(print) }
        func came(_ print: String, _ id: String) { copies.came(print, id) }
    }

    /// Deletes Songless's copies of songs, the lyrics files beside them too. Never anything outside its own folder.
    /// - Returns: the ones that are gone now.
    @concurrent static func delete(_ places: [OwnPlace]) async -> [OwnPlace] {
        let manager = FileManager.default
        return places.filter { place in
            guard place.root == copies, let url = url(of: place) else { return false }
            if manager.fileExists(atPath: url.path) {
                guard (try? manager.removeItem(at: url)) != nil else { return false }
            }
            try? manager.removeItem(at: url.deletingPathExtension().appendingPathExtension("lrc"))
            // Folders that are empty now.
            var folder = url.deletingLastPathComponent()
            while folder.path.count > songs.path.count, folder.path.hasPrefix(songs.path + "/"),
                  (try? manager.contentsOfDirectory(atPath: folder.path))?.isEmpty == true, (try? manager.removeItem(at: folder)) != nil {
                folder = folder.deletingLastPathComponent()
            }
            return true
        }
    }
}
