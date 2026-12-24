import Foundation
import Observation
import OpenMusicCore
import SonglessHubKit

/// Your Files: the listener's own music files on this iPhone (docs/own-files.md). Songless plays copies, which it makes itself,
/// and what lies in its folder in the Files app; the originals are only read. Knows the songs, takes files in, checks the
/// folders, and looks for matches, covers and lyrics (OwnCenter+Online.swift).
/// Windows: OwnFilesCenter.
@MainActor
@Observable
final class OwnCenter {
    /// What is known about the files. Views read `version` first: this changes with every file, thousands of times in a row.
    @ObservationIgnored private(set) var library = OwnLibrary()
    /// Goes up a moment after `library` changed.
    private(set) var version = 0
    /// Songs in Your Files.
    private(set) var shownCount = 0
    /// `own-files.json` couldn't be read in full.
    @ObservationIgnored private(set) var loadProblem: SafeJSONFile.Problem?

    /// What is being copied or read now.
    private(set) var run: Run?
    /// What became of the files added last, until the listener puts it away.
    var result: Added?
    /// The copies need space: asked before a large or the first copying.
    var question: SpaceQuestion?
    /// Files that weren't copied, with why; kept until the app ends, for Try Again.
    private(set) var left: [Left] = []

    struct Run: Equatable {
        enum Step { case measuring, copying, reading }
        var step: Step
        var done = 0
        var total = 0
        /// The app isn't in front.
        var isPaused = false
    }

    struct Added: Equatable {
        /// New in Your Files, in the order they were chosen.
        var new: [String] = []
        /// They were there before.
        var known: [String] = []
        var refused = 0
        var isStopped = false
        /// Your Files holds no more songs (`OwnLibrary.maxSongs`).
        var isFull = false
        /// Every song of the selection that is here now, in its order.
        var all: [String] = []
    }

    struct Left: Identifiable {
        let id = UUID()
        var source: OwnFiles.Source
        var why: OwnRefused.Reason
    }

    struct SpaceQuestion: Identifiable {
        let id = UUID()
        var bytes: Int64
        var isFirst: Bool
        fileprivate let answer: (Bool) -> Void
    }

    // MARK: Looking online (OwnCenter+Online.swift)

    /// Matches, covers, lyrics and Canvas for own songs may be looked for without being asked.
    var looksUp: Bool = UserDefaults.standard.object(forKey: OwnCenter.lookupKey) as? Bool ?? true {
        didSet {
            guard looksUp != oldValue else { return }
            UserDefaults.standard.set(looksUp, forKey: Self.lookupKey)
            if !looksUp { stopFetching() }
        }
    }
    static let lookupKey = "own.lookup"
    /// Get Covers and Lyrics is running.
    var fetching: Fetching?
    /// What it found, until the listener puts it away.
    var fetched: Fetched?
    /// A service asked for a break until then.
    var restsUntil: Date?
    @ObservationIgnored var fetchTask: Task<Void, Never>?
    /// The song Match Automatically looks for now.
    var looking: String?
    @ObservationIgnored var matchTask: Task<Void, Never>?
    @ObservationIgnored var lastAsked: ContinuousClock.Instant?

    @ObservationIgnored weak var model: AppModel?
    /// Nil in sample-data runs: nothing is read or kept.
    @ObservationIgnored let isKept: Bool

    @ObservationIgnored private var changes = 0
    @ObservationIgnored private var written = 0
    @ObservationIgnored private var telling: Task<Void, Never>?
    @ObservationIgnored private var saving: Task<Void, Never>?
    @ObservationIgnored private var jobs: [Job] = []
    @ObservationIgnored private var working: Task<Void, Never>?
    /// The one task that copies: Cancel ends it.
    @ObservationIgnored private var copying: Task<Void, Never>?
    @ObservationIgnored private var isInFront = true
    @ObservationIgnored private var waitingForFront: [CheckedContinuation<Void, Never>] = []
    @ObservationIgnored private var checkedAt: Date?
    @ObservationIgnored private var documentsChanged: Date?

    init(isKept: Bool) { self.isKept = isKept }

    // MARK: Changing and saving

    /// The one way the library changes.
    @discardableResult
    func change<T>(_ work: (inout OwnLibrary) -> T) -> T {
        let result = work(&library)
        changes += 1
        tellSoon()
        saveSoon()
        return result
    }

    /// The same away from the main actor, for what looks at every song.
    private func changeAside<T: Sendable>(_ work: @escaping @Sendable (inout OwnLibrary) -> T) async -> T {
        for _ in 0..<3 {
            let before = changes, now = library
            let (after, result) = await Task.detached(priority: .utility) {
                var library = now
                let result = work(&library)
                return (library, result)
            }.value
            guard changes == before else { continue }
            change { $0 = after }
            return result
        }
        return change(work)
    }

    /// Lists draw once for many songs that came in a row.
    private func tellSoon() {
        guard telling == nil else { return }
        telling = Task {
            try? await Task.sleep(for: .milliseconds(run == nil ? 60 : 350))
            telling = nil
            tell()
        }
    }

    private func tell() {
        OwnPictures.shared.use(library)
        shownCount = library.songs.all.count { !$0.places.isEmpty && !library.songs.isHidden($0.id) }
        version += 1
        model?.lookAtOwnSkips()
    }

    private func saveSoon() {
        guard isKept, saving == nil, loadProblem?.savesBlocked != true else { return }
        saving = Task {
            try? await Task.sleep(for: .seconds(2))
            await save()
            saving = nil
            if written != changes { saveSoon() }
        }
    }

    private func save() async {
        guard isKept, written != changes, loadProblem?.savesBlocked != true else { return }
        let now = changes, library = library
        let isDone = await Task.detached(priority: .utility) {
            do {
                try SafeJSONFile.write(library.encoded(), to: OwnFiles.index, options: [.completeFileProtectionUntilFirstUserAuthentication])
                return true
            } catch {
                diag("own-files", "the index couldn't be saved: \((error as NSError).domain) \((error as NSError).code)")
                return false
            }
        }.value
        if isDone { written = now }
    }

    // MARK: Launch and coming back

    /// Reads what is known, before the queue is restored: it may hold own songs. The folders are looked at later (`check`).
    func load() async {
        guard isKept else { return }
        let read = await Task.detached(priority: .userInitiated) { () -> (OwnLibrary?, SafeJSONFile.Problem?) in
            do { try OwnFiles.prepare() } catch { diag("own-files", "the folder couldn't be made: \((error as NSError).code)") }
            let read = SafeJSONFile.read(OwnFiles.index) { try OwnLibrary.decode($0) }
            return (read.value, read.problem)
        }.value
        loadProblem = read.1
        library = read.0 ?? OwnLibrary()
        library.addRoot(OwnRoot(id: OwnFiles.copies, kind: .copies, name: "Songless"))
        library.addRoot(OwnRoot(id: OwnFiles.documents, kind: .documents, name: "Songless"))
        tell()
    }

    /// The app came to the front or left it. Copying waits meanwhile: iOS stops the app soon after.
    func sceneChanged(isInFront: Bool) {
        guard self.isInFront != isInFront else { return }
        self.isInFront = isInFront
        if run?.step == .copying { run?.isPaused = !isInFront }
        if isInFront {
            let waiting = waitingForFront
            waitingForFront = []
            for go in waiting { go.resume() }
            checkIfDue()
        } else {
            Task { await save() }
        }
    }

    private func untilInFront() async {
        guard !isInFront else { return }
        await withCheckedContinuation { waitingForFront.append($0) }
    }

    // MARK: Jobs, one after the other

    private enum Job {
        case add([OwnFiles.Source]?, urls: [URL], mix: UUID?)
        case check(again: Bool)
    }

    private func start(_ job: Job) {
        jobs.append(job)
        guard working == nil else { return }
        working = Task {
            while !jobs.isEmpty {
                switch jobs.removeFirst() {
                case .add(let sources, let urls, let mix):
                    let task = Task { await add(sources, urls: urls, mix: mix) }
                    copying = task
                    await task.value
                    copying = nil
                case .check(let again):
                    await check(again: again)
                }
            }
            run = nil
            working = nil
        }
    }

    // MARK: Adding

    /// Takes in files and folders the listener chose.
    /// - Parameter mix: a playlist of the listener's that gets them too.
    func add(_ urls: [URL], toMix mix: UUID? = nil) {
        guard isKept, !urls.isEmpty else { return }
        result = nil
        start(.add(nil, urls: urls, mix: mix))
    }

    /// Try Again for what wasn't added.
    func tryAgain() {
        let again = left.map(\.source)
        left = []
        result = nil
        if !again.isEmpty { start(.add(again, urls: [], mix: nil)) }
        start(.check(again: true))
    }

    /// What was copied stays.
    func stopAdding() {
        copying?.cancel()
        // It may be waiting for the answer.
        if let question { answer(question, false) }
    }

    private func add(_ known: [OwnFiles.Source]?, urls: [URL], mix: UUID?) async {
        run = Run(step: .measuring)
        defer { run = nil }
        let found: [OwnFiles.Source]?
        if let known { found = known } else { found = await OwnFiles.sources(urls) }
        guard let sources = found, !Task.isCancelled else { return }
        guard !sources.isEmpty else {
            model?.show(AppModel.Toast(text: String(localized: "No music in this folder.", bundle: .app), symbol: "music.note"), seconds: 3)
            return
        }
        guard await hasSpace(for: sources), !Task.isCancelled else { return }

        run = Run(step: .copying, total: sources.count, isPaused: !isInFront)
        let copies = Copies(library)
        var ids = [String?](repeating: nil, count: sources.count), added = Added(), hasNoSpace = false
        await withTaskGroup(of: (Int, OwnFiles.Copied).self) { group in
            var next = 0
            /// Two at once: more only makes the iPhone warm.
            func more() {
                guard next < sources.count, !hasNoSpace, !added.isFull, !Task.isCancelled else { return }
                let at = next, source = sources[at]
                next += 1
                group.addTask(priority: .utility) { [weak self] in
                    await self?.untilInFront()
                    if Task.isCancelled { return (at, .refused(.noAccess)) }
                    var copied = await OwnFiles.copy(source, isKnown: { copies.prints[$0] != nil }, reserve: { copies.reserve($0.path) })
                    // Put away in the middle of it: once more, now that the app is in front again.
                    if case .refused(.noAccess) = copied, await self?.isInFront == false {
                        await self?.untilInFront()
                        copied = await OwnFiles.copy(source, isKnown: { copies.prints[$0] != nil }, reserve: { copies.reserve($0.path) })
                    }
                    return (at, copied)
                }
            }
            more()
            more()
            while let (at, copied) = await group.next() {
                run?.done += 1
                switch copied {
                case .known(let print):
                    guard let id = copies.prints[print] else { break }
                    // Removed before, and chosen again.
                    if library.songs.isHidden(id) { change { $0.show([id]) } }
                    ids[at] = id
                    added.known.append(id)
                case .done(let reading):
                    guard let file = reading.file, let (outcome, id) = take(reading, byHand: true) else {
                        added.refused += 1
                        left.append(Left(source: sources[at], why: .damaged))
                        break
                    }
                    if outcome == .full {
                        added.isFull = true
                        _ = await OwnFiles.delete([file.place])
                        break
                    }
                    if let print = file.print { copies.prints[print] = id }
                    ids[at] = id
                    if outcome == .new { added.new.append(id) } else { added.known.append(id) }
                case .refused(let why):
                    // One that was only interrupted wasn't refused.
                    if Task.isCancelled { break }
                    added.refused += 1
                    left.append(Left(source: sources[at], why: why))
                case .full:
                    hasNoSpace = true
                }
                more()
            }
        }
        // Folders whose files name no album.
        var folders: [OwnFiles.Source.Folder: [String]] = [:]
        for (at, source) in sources.enumerated() { if let folder = source.folder, let id = ids[at] { folders[folder, default: []].append(id) } }
        change { library in for (folder, songs) in folders { library.nameAlbum(folder: folder.name, isRoot: folder.isRoot, songs: songs) } }

        var seen: Set<String> = []
        added.all = ids.compactMap(\.self).filter { seen.insert($0).inserted }
        let new = Set(added.new)
        added.new = added.all.filter(new.contains)
        added.isStopped = Task.isCancelled || hasNoSpace
        result = added
        if hasNoSpace { model?.show(AppModel.Toast(text: String(localized: "Not enough space on this iPhone", bundle: .app), symbol: "exclamationmark.triangle.fill"), seconds: 4) }
        let tracks = added.all.compactMap(library.track)
        if let mix, !tracks.isEmpty { model?.addOwn(tracks, toMix: mix) }
        await matchWithKnown(added.new)
    }

    /// What two copies at once have to know of each other.
    private final class Copies {
        /// The songs whose file is here, by their prints.
        var prints: [String: String]
        private var taken: Set<String>

        init(_ library: OwnLibrary) {
            let here = library.songs.all.filter(\.isHere)
            prints = Dictionary(here.map { ($0.print, $0.id) }, uniquingKeysWith: { a, _ in a })
            taken = Set(here.flatMap(\.places).filter { $0.root == OwnFiles.copies }.map(\.path))
        }

        /// A path no other song has. One that only lies there, from an app that ended in between, is written over.
        func reserve(_ path: String) -> String {
            let free = OwnFiles.freePath(path) { taken.contains($0) }
            taken.insert(free)
            return free
        }
    }

    /// Whether the copies fit, and the listener wants them when they are many or the first ones.
    private func hasSpace(for sources: [OwnFiles.Source]) async -> Bool {
        let bytes = await OwnFiles.bytesNeeded(sources)
        // The system needs some room of its own.
        if let free = OwnFiles.freeBytes(), bytes > 0, bytes + 200_000_000 > free {
            model?.show(AppModel.Toast(text: String(localized: "Not enough space on this iPhone", bundle: .app), symbol: "exclamationmark.triangle.fill"), seconds: 4)
            return false
        }
        let isFirst = !UserDefaults.standard.bool(forKey: Self.toldKey)
        guard isFirst || bytes > 100_000_000 else { return true }
        let answer = await withCheckedContinuation { go in
            question = SpaceQuestion(bytes: bytes, isFirst: isFirst) { go.resume(returning: $0) }
        }
        if answer { UserDefaults.standard.set(true, forKey: Self.toldKey) }
        return answer
    }

    /// The listener was told that the copies aren't in the backup.
    private static let toldKey = "own.toldAboutCopies"

    func answer(_ question: SpaceQuestion, _ goesOn: Bool) {
        guard self.question?.id == question.id else { return }
        self.question = nil
        question.answer(goesOn)
    }

    /// Puts a file that was read among the songs, with its picture, its lyrics and the match other devices know.
    @discardableResult
    private func take(_ reading: OwnFiles.Reading, byHand: Bool) -> (outcome: OwnOutcome, id: String)? {
        guard let file = reading.file else { return nil }
        let added = change { library -> (outcome: OwnOutcome, id: String)? in
            guard let added = library.add(file, byHand: byHand, now: Self.now), added.outcome != .full else { return library.lastOutcome(file) }
            // A copy of the same song in another folder doesn't take its picture away.
            if library.song(added.id)?.places.first == file.place || library.song(added.id)?.cover == nil { library.setCover(added.id, reading.cover) }
            if reading.hasLyrics {
                library.setText(added.id, OwnSong.beside)
            } else if library.song(added.id)?.text == OwnSong.beside {
                library.setText(added.id, file.facts.tags.text != nil || file.facts.tags.timedText != nil ? OwnSong.embedded : nil)
            }
            return added
        }
        if let added, added.outcome != .full { settle(added.id) }
        return added
    }

    static var now: Int64 { Int64(Date().timeIntervalSince1970) }

    // MARK: Checking

    /// At launch, and when the app comes to the front after a while or something was put into its folder.
    func checkIfDue() {
        guard isKept, working == nil else { return }
        let changed = (try? FileManager.default.attributesOfItem(atPath: URL.documentsDirectory.path))?[.modificationDate] as? Date
        guard checkedAt.map({ Date().timeIntervalSince($0) > 600 || $0 > Date() }) ?? true || changed != documentsChanged else { return }
        start(.check(again: false))
    }

    /// Check Now.
    func checkNow() {
        guard isKept else { return }
        start(.check(again: true))
    }

    private func check(again: Bool) async {
        documentsChanged = (try? FileManager.default.attributesOfItem(atPath: URL.documentsDirectory.path))?[.modificationDate] as? Date
        checkedAt = Date()
        let found = await Task.detached(priority: .utility) {
            let copies = OwnFiles.list(OwnFiles.songs), documents = OwnFiles.listDocuments()
            return [OwnFound(root: OwnFiles.copies, isReachable: copies != nil, files: copies?.filter { OwnScan.isMusic($0.path) } ?? []),
                    OwnFound(root: OwnFiles.documents, isReachable: documents != nil, files: documents ?? [])]
        }.value
        let plan = await changeAside { $0.check(found, again: again) }
        guard !plan.read.isEmpty || !plan.gone.isEmpty || !plan.back.isEmpty else { return tidy() }
        diag("own-files", "check: \(plan.read.count) to read, \(plan.gone.count) gone, \(plan.back.count) back")

        // The other files of each folder, once for all its songs.
        let folders = Set(plan.read.map { $0.root + "/" + ($0.path as NSString).deletingLastPathComponent })
        let siblings = await Task.detached(priority: .utility) {
            Dictionary(uniqueKeysWithValues: folders.map { folder -> (String, OwnFiles.Siblings) in
                let parts = folder.split(separator: "/", maxSplits: 1, omittingEmptySubsequences: false).map(String.init)
                let url = OwnFiles.folder(parts[0])?.appendingPathComponent(parts.count > 1 ? parts[1] : "")
                return (folder, OwnFiles.Siblings(url.flatMap { try? FileManager.default.contentsOfDirectory(atPath: $0.path) } ?? []))
            })
        }.value
        run = Run(step: .reading, total: plan.read.count)
        defer { run = nil }
        var songs: [String: [String]] = [:], new: [String] = []
        await withTaskGroup(of: (OwnPlace, OwnFiles.Reading).self) { group in
            var next = 0
            func more() {
                guard next < plan.read.count else { return }
                let place = plan.read[next], folder = place.root + "/" + (place.path as NSString).deletingLastPathComponent
                next += 1
                group.addTask(priority: .utility) { (place, await OwnFiles.read(place, siblings[folder] ?? OwnFiles.Siblings([]))) }
            }
            more()
            more()
            while let (place, reading) = await group.next() {
                run?.done += 1
                if reading.file == nil {
                    change { $0.refuse(place, .noAccess) }
                } else if let (outcome, id) = take(reading, byHand: place.root == OwnFiles.copies), outcome != .full {
                    songs[place.root + "/" + (place.path as NSString).deletingLastPathComponent, default: []].append(id)
                    if outcome == .new { new.append(id) }
                }
                more()
            }
        }
        await changeAside { [songs] library in
            library.settle(plan)
            for (folder, ids) in songs {
                let path = folder.split(separator: "/", maxSplits: 1, omittingEmptySubsequences: false).last.map(String.init) ?? ""
                // The top folder of the copies has single files, that of the Files app is the one the listener has.
                library.nameAlbum(folder: (path as NSString).lastPathComponent, isRoot: path.isEmpty, songs: ids)
            }
        }
        await matchWithKnown(new)
        tidy()
    }

    /// Covers no song has any more go.
    private func tidy() {
        let used = Set(library.songs.all.compactMap(\.cover))
        Task { await OwnFiles.tidyCovers(used) }
    }

    // MARK: Removing

    /// Whether removing the songs deletes copies of Songless's: that is asked first.
    func hasCopies(_ ids: [String]) -> Bool { ids.contains { library.song($0)?.places.contains { $0.root == OwnFiles.copies } == true } }

    /// Remove from Songless. Its copies are deleted; what lies in the listener's folder stays there and is only hidden.
    func remove(_ ids: [String]) async {
        let places = ids.compactMap(library.song).flatMap(\.places).filter { $0.root == OwnFiles.copies }
        if !places.isEmpty {
            let gone = Set(await OwnFiles.delete(places).map(\.path))
            await changeAside { library in
                var there = library.songs.all.filter { $0.state != .missing }.flatMap(\.places) + library.songs.refused.map(\.place)
                there.removeAll { $0.root != OwnFiles.copies || gone.contains($0.path) }
                let plan = library.check([OwnFound(root: OwnFiles.copies, files: there.map { OwnListed(path: $0.path, size: $0.size, changed: $0.changed) })])
                library.settle(plan)
            }
        }
        change { $0.hide(ids) }
    }

    func showAgain(_ ids: [String]) { change { $0.show(ids) } }

    /// The hidden songs that would play if they were shown.
    var hidden: [OwnSong] {
        _ = version
        return library.hidden.filter(\.isHere)
    }

    /// Files that aren't songs, with why, of the folder in the Files app and of what was copied last.
    var refused: [(name: String, why: OwnRefused.Reason)] {
        _ = version
        return library.songs.refused.filter { $0.why != .cloud }.map { (($0.place.path as NSString).lastPathComponent, $0.why) }
            + left.filter { $0.why != .cloud }.map { ($0.source.url.lastPathComponent, $0.why) }
    }

    /// Files that only iCloud has.
    var inCloud: Int { left.count { $0.why == .cloud } }

    /// The songs that match a search, by title first.
    func found(_ query: String) async -> [Track] {
        let library = library
        return await Task.detached(priority: .userInitiated) { library.search(query).map(\.track) }.value
    }

    // MARK: One song

    /// The song's entry, if this iPhone ever had its file; follows changes.
    func song(_ track: Track) -> OwnSong? {
        guard track.provider == .local else { return nil }
        _ = version
        return library.song(track.id)
    }

    /// Whether the song plays from its file.
    func isHere(_ track: Track) -> Bool { track.provider == .local && library.song(track.id)?.isHere == true }

    /// The song's file, its length and how loud it is, from memory.
    func file(of track: Track) -> (url: URL, seconds: Double, loudness: Double?)? {
        guard track.provider == .local, let song = library.song(track.id), song.isHere else { return nil }
        let urls = song.places.compactMap(OwnFiles.url)
        guard let url = urls.count < 2 ? urls.first : urls.first(where: { FileManager.default.fileExists(atPath: $0.path) }) ?? urls.first else { return nil }
        return (url, song.seconds, song.loudness)
    }

    /// The song didn't play, though its file is known: gone, or damaged after all.
    func noteFailure(_ track: Track) async {
        guard let song = library.song(track.id), song.isHere, let place = song.places.first else { return }
        let state = await Task.detached(priority: .utility) { () -> OwnSong.State? in
            guard let url = OwnFiles.url(of: place) else { return nil }
            guard FileManager.default.fileExists(atPath: url.path) else { return .missing }
            // Before the iPhone is unlocked nothing can be read: that says nothing about the file.
            guard let bytes = OwnBytes(url), let facts = OwnFacts.read(bytes, fileExtension: url.pathExtension) else { return nil }
            if facts.problem == .damaged { return .damaged }
            return await OwnFiles.isPlayable(url) ? nil : .damaged
        }.value
        guard let state, library.song(track.id)?.isHere == true else { return }
        if state == .missing { start(.check(again: false)) }
        change { $0.setState(track.id, state) }
    }
}

private extension OwnLibrary {
    /// The library is full: nothing was taken in.
    mutating func lastOutcome(_ file: OwnFile) -> (outcome: OwnOutcome, id: String)? {
        file.facts.problem == nil && file.print != nil ? (.full, OwnSong.idPrefix + (file.print ?? "")) : nil
    }
}
