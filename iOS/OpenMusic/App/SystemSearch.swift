import AppIntents
import CoreSpotlight
import OpenMusicCore
import SwiftUI
import UIKit
import UniformTypeIdentifiers

/// Songless in the iPhone's search (swipe down on the Home Screen): Songless playlists, downloaded albums and the
/// artists played most, each opening its page (`SystemSearchIndex` decides what is in it). The index stays on the
/// iPhone. Written a while after something changed and only what changed; empty during a Private Session and when
/// switched off, and without a service's music once its account is signed out. The names Siri knows are refreshed along.
@MainActor
@Observable
final class SystemSearch {
    /// Settings › Shortcuts & Action Button. On unless switched off.
    var isOn: Bool { didSet { defaults.set(isOn, forKey: Keys.isOn) } }

    private enum Keys {
        static let isOn = "spotlight.on"
        /// What is in the index: identifier → stamp.
        static let indexed = "spotlight.indexed"
        /// Services the listener signed out of.
        static let signedOut = "spotlight.signedOut"
        static let names = "siri.names"
        /// What was offered to Siri Suggestions from a service's music: "<service> <identifier>", oldest first.
        static let donated = "siri.donated"
    }

    @ObservationIgnored private let defaults: UserDefaults
    @ObservationIgnored private var waiting: Task<Void, Never>?
    @ObservationIgnored private var running: Task<Void, Never>?
    @ObservationIgnored private let index = CSSearchableIndex(name: "songless")
    @ObservationIgnored private let rebuilder = IndexRebuilder()
    @ObservationIgnored private weak var model: AppModel?
    /// Whether this run looked if the index is still the one `Keys.indexed` is about.
    @ObservationIgnored private var isChecked = false
    /// Counts how often iOS asked for entries again, so a writing under way doesn't note them as done.
    @ObservationIgnored private var losses = 0
    /// Kept in the index along with the entries.
    private nonisolated static let state = Data("songless.1".utf8)

    init(defaults: UserDefaults = .standard) {
        self.defaults = defaults
        isOn = defaults.object(forKey: Keys.isOn) as? Bool ?? true
        rebuilder.onLoss = { [weak self] ids in self?.lost(ids) }
        index.indexDelegate = rebuilder
    }

    /// A restored backup may have changed the switch.
    func read() {
        let saved = defaults.object(forKey: Keys.isOn) as? Bool ?? true
        if isOn != saved { isOn = saved }
    }

    /// The service's music goes from the index with the next refresh, and from Siri's suggestions now.
    func signedOut(of provider: ProviderID) {
        var list = defaults.stringArray(forKey: Keys.signedOut) ?? []
        if !list.contains(provider.rawValue) { list.append(provider.rawValue) }
        defaults.set(list, forKey: Keys.signedOut)
        let prefix = provider.rawValue + " "
        let donated = defaults.stringArray(forKey: Keys.donated) ?? []
        defaults.set(donated.filter { !$0.hasPrefix(prefix) }, forKey: Keys.donated)
        takeBack(donated.filter { $0.hasPrefix(prefix) })
    }

    /// Notes an activity made from a service's music, for `signedOut`. Past 300 the oldest is taken back.
    func donated(_ id: String, from provider: ProviderID) {
        let entry = provider.rawValue + " " + id
        var list = defaults.stringArray(forKey: Keys.donated) ?? []
        guard list.last != entry else { return }
        list.removeAll { $0 == entry }
        list.append(entry)
        takeBack(Array(list.dropLast(300)))
        defaults.set(Array(list.suffix(300)), forKey: Keys.donated)
    }

    private func takeBack(_ entries: [String]) {
        let ids = entries.compactMap { $0.split(separator: " ", maxSplits: 1).last.map(String.init) }
        guard !ids.isEmpty else { return }
        enqueue { await NSUserActivity.deleteSavedUserActivities(withPersistentIdentifiers: ids) }
    }

    /// The services whose music may be named outside the app: signed in, or usable without an account and not signed out of.
    func services(of model: AppModel) -> Set<ProviderID> {
        let out = signedOutNow(model)
        return Set(model.providers.filter { ($0.isSignedIn || AppModel.worksSignedOut($0.id)) && !out.contains($0.id.rawValue) }.map(\.id))
    }

    /// Signed in again: its music may be there again.
    private func signedOutNow(_ model: AppModel) -> [String] {
        (defaults.stringArray(forKey: Keys.signedOut) ?? []).filter { raw in
            !(ProviderID(rawValue: raw).flatMap(model.provider)?.isSignedIn ?? false)
        }
    }

    /// Takes out the activities, which the search also finds, and every entry that may not be there (all of them when
    /// switched off or in a Private Session), at once and in the background too.
    func empty(_ model: AppModel) {
        guard !model.options.mock, !model.options.demo, !model.options.isSnapshot else { return }
        waiting?.cancel()
        defaults.removeObject(forKey: Keys.donated)
        enqueue { [weak self, weak model] in
            await NSUserActivity.deleteAllSavedUserActivities()
            if let self, let model { await self.refresh(model, emptying: true) }
        }
    }

    /// Returns once what was asked for so far is done.
    func settled() async { await running?.value }

    /// One after the other, the newest last.
    @discardableResult
    private func enqueue(_ work: @escaping @MainActor () async -> Void) -> Task<Void, Never> {
        let before = running
        let run = Task {
            await before?.value
            await work()
        }
        running = run
        return run
    }

    /// iOS lost entries (nil: all of them) and wants them again.
    private func lost(_ ids: [String]?) {
        losses += 1
        var indexed = defaults.dictionary(forKey: Keys.indexed) as? [String: String] ?? [:]
        if let ids { for id in ids { indexed[id] = nil } } else { indexed = [:] }
        defaults.set(indexed, forKey: Keys.indexed)
        diag("search", "iOS asked for \(ids.map { String($0.count) } ?? "all") entries again")
        if let model { refreshSoon(model) }
    }

    /// The index is the one that was written to. A backup on a new iPhone brings `Keys.indexed`, but not the index.
    private func isIntact() async -> Bool {
        await withCheckedContinuation { (answer: CheckedContinuation<Bool, Never>) in
            index.fetchLastClientState { @Sendable state, _ in answer.resume(returning: state == Self.state) }
        }
    }

    /// Looks for changes once nothing new came for `delay`.
    func refreshSoon(_ model: AppModel, after delay: Duration = .seconds(8)) {
        guard !model.options.mock, !model.options.demo, !model.options.isSnapshot else { return }
        self.model = model
        waiting?.cancel()
        waiting = Task { [weak self, weak model] in
            try? await Task.sleep(for: delay)
            guard !Task.isCancelled, let self, let model else { return }
            await self.enqueue { await self.refresh(model) }.value
        }
    }

    private func refresh(_ model: AppModel, emptying: Bool = false) async {
        defaults.set(signedOutNow(model), forKey: Keys.signedOut)
        tellSiri()
        guard CSSearchableIndex.isIndexingAvailable() else { return }
        guard isOn, !model.privateSession.isOn else {
            guard emptying || defaults.dictionary(forKey: Keys.indexed)?.isEmpty == false else { return }
            do {
                try await index.deleteAllSearchableItems()
                defaults.removeObject(forKey: Keys.indexed)
            } catch { diag("search", "couldn't empty the index: \(error.localizedDescription)") }
            return
        }
        if !isChecked {
            let intact = await isIntact()
            isChecked = true
            if !intact { defaults.removeObject(forKey: Keys.indexed) }
        }
        let lossesBefore = losses
        var indexed = defaults.dictionary(forKey: Keys.indexed) as? [String: String] ?? [:]
        let allowed = services(of: model)
        let entries = SystemSearchIndex.entries(mixes: model.mixes.mixes, downloads: DownloadStore.shared.all.map(\.track),
                                                plays: model.playLog.plays, allowed: { allowed.contains($0) })
        let (update, remove) = SystemSearchIndex.changes(from: indexed, to: entries)
        guard !update.isEmpty || !remove.isEmpty else { return }
        do {
            if !remove.isEmpty {
                try await index.deleteSearchableItems(withIdentifiers: remove)
                guard losses == lossesBefore else { return refreshSoon(model) }
                for id in remove { indexed[id] = nil }
                defaults.set(indexed, forKey: Keys.indexed)
            }
            // A few at a time: each needs its small cover.
            for start in stride(from: 0, to: update.count, by: 10) {
                let part = update[start..<min(start + 10, update.count)]
                var items: [CSSearchableItem] = []
                for entry in part { items.append(await item(for: entry, mixes: model.mixes.mixes)) }
                guard isOn, !model.privateSession.isOn else { return refreshSoon(model, after: .milliseconds(100)) }
                index.beginBatch()
                index.indexSearchableItems(items, completionHandler: nil)
                try await index.endBatch(withClientState: Self.state)
                guard losses == lossesBefore else { return refreshSoon(model) }
                for entry in part { indexed[entry.page.identifier] = entry.stamp }
                defaults.set(indexed, forKey: Keys.indexed)
            }
            diag("search", "iPhone search: \(update.count) written, \(remove.count) taken out, \(indexed.count) in all")
        } catch {
            diag("search", "iPhone search: \(error.localizedDescription)")
        }
    }

    private func item(for entry: SystemSearchIndex.Entry, mixes: [Mix]) async -> CSSearchableItem {
        let attributes = CSSearchableItemAttributeSet(contentType: .audio)
        attributes.displayName = entry.title
        attributes.title = entry.title
        let songs = String(localized: "\(entry.songs) songs", bundle: .app)
        var kind: String, keywords = entry.keywords
        switch entry.page {
        case .mix(let id):
            kind = String(localized: "Songless Playlist", bundle: .app)
            attributes.contentDescription = kind + " · " + songs
            if let cover = mixes.first(where: { $0.id == id })?.cover, !cover.isEmpty { attributes.thumbnailData = cover }
        case .album:
            kind = String(localized: "Album", bundle: .app)
            attributes.contentDescription = [entry.artist, String(localized: "Downloaded", bundle: .app)].filter { !$0.isEmpty }.joined(separator: " · ")
            attributes.album = entry.title
            if !entry.artist.isEmpty { attributes.artist = entry.artist; keywords.append(entry.artist) }
        case .artist:
            kind = String(localized: "Artist", bundle: .app)
            attributes.contentDescription = kind
            attributes.artist = entry.title
        }
        attributes.keywords = keywords + [kind]
        if attributes.thumbnailData == nil, let url = entry.artwork?.shownURL(minPixels: 180),
           let cover = await ArtworkPipeline.shared.image(url, pixels: 180, of: entry.artwork) {
            attributes.thumbnailData = UIImage(cgImage: cover.cgImage).jpegData(compressionQuality: 0.8)
        }
        let item = CSSearchableItem(uniqueIdentifier: entry.page.identifier, domainIdentifier: "songless", attributeSet: attributes)
        // Until it is taken out; the default is a month.
        item.expirationDate = .distantFuture
        return item
    }

    /// "Play <name> in Songless": iOS reads the names again when they changed.
    private func tellSiri() {
        let names = SiriSources.choices.map(\.id)
        guard names != defaults.stringArray(forKey: Keys.names) else { return }
        defaults.set(names, forKey: Keys.names)
        diag("siri", "\(names.count) names; actions: \(SiriActions.all.map { String(describing: $0) }.joined(separator: " "))")
        SonglessShortcuts.updateAppShortcutParameters()
    }
}

/// iOS's word that the index has to be written again: it lost it, or rebuilds it.
private nonisolated final class IndexRebuilder: NSObject, CSSearchableIndexDelegate, @unchecked Sendable {
    /// Set before the index knows this object. Nil: everything.
    @MainActor var onLoss: (([String]?) -> Void)?

    func searchableIndex(_ index: CSSearchableIndex, reindexAllSearchableItemsWithAcknowledgementHandler acknowledgementHandler: @escaping () -> Void) {
        tell(nil, acknowledgementHandler)
    }

    func searchableIndex(_ index: CSSearchableIndex, reindexSearchableItemsWithIdentifiers identifiers: [String], acknowledgementHandler: @escaping () -> Void) {
        tell(identifiers, acknowledgementHandler)
    }

    /// Answered as soon as it is noted what has to be written: the writing follows when there is time.
    private func tell(_ ids: [String]?, _ answer: @escaping () -> Void) {
        nonisolated(unsafe) let done = answer
        Task { @MainActor in
            onLoss?(ids)
            done()
        }
    }
}

extension AppModel {
    /// A Private Session began, or Show in iPhone Search was switched off.
    func hideFromSearch() {
        forgetCurrentActivity()
        systemSearch.empty(self)
    }

    /// The listener signed out of `provider`.
    func signedOutInSearch(_ provider: ProviderID) {
        forgetCurrentActivity()
        systemSearch.signedOut(of: provider)
    }

    /// History and statistics were cleared: what was offered to Siri Suggestions goes, and the artists from the index.
    func forgetPlaysInSearch() {
        forgetCurrentActivity()
        systemSearch.empty(self)
    }

    private func forgetCurrentActivity() {
        donatedActivity?.invalidate()
        donatedActivity = nil
    }

    /// An entry was tapped in the iPhone's search.
    func openSearchEntry(_ activity: NSUserActivity) {
        guard let id = activity.userInfo?[CSSearchableItemActivityIdentifier] as? String,
              let page = SystemSearchIndex.Page(identifier: id) else { return }
        Task {
            await readyToPlay()
            closeCovers()
            switch page {
            case .mix(let id):
                guard mixes.mix(id) != nil else {
                    show(Toast(text: String(localized: "This playlist isn't there anymore.", bundle: .app), symbol: "music.note.list"))
                    return systemSearch.refreshSoon(self, after: .seconds(1))
                }
                open(.mix(id))
            case .album(let provider, let id):
                let song = DownloadStore.shared.all.lazy.map(\.track).first { $0.provider == provider && $0.album?.id == id }
                open(.album(Album(providerID: id, provider: provider, title: song?.album?.title ?? "", artists: song?.artists ?? [], artwork: song?.artwork)))
            case .artist(let provider, let id):
                let name = playLog.plays.lazy.reversed().compactMap { play in play.track.provider == provider ? play.track.artists.first { $0.id == id } : nil }.first?.name
                open(.artist(Artist(providerID: id, provider: provider, name: name ?? "")))
            }
        }
    }
}

/// Keeps the index up to date (`RootView`).
private struct SystemSearchHost: ViewModifier {
    @Environment(AppModel.self) private var model
    @Environment(\.scenePhase) private var scenePhase

    func body(content: Content) -> some View {
        content
            .onContinueUserActivity(CSSearchableItemActionType) { model.openSearchEntry($0) }
            // Switched off: gone at once. A Private Session does the same (`PrivateSession.onChange`).
            .onChange(of: model.systemSearch.isOn) { _, isOn in if !isOn { model.hideFromSearch() } }
            .onChange(of: "\(scenePhase == .active)|\(model.systemSearch.isOn)|\(model.privateSession.isOn)|\(model.mixes.mixes.count)|\(model.downloads.songs.count)", initial: true) {
                guard scenePhase == .active else { return }
                // Emptied at once, filled when there is time.
                let hidden = !model.systemSearch.isOn || model.privateSession.isOn
                model.systemSearch.refreshSoon(model, after: hidden ? .milliseconds(300) : .seconds(8))
            }
    }
}

extension View {
    func systemSearchHost() -> some View { modifier(SystemSearchHost()) }
}
