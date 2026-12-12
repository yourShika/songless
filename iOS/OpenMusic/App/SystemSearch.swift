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
    }

    @ObservationIgnored private let defaults: UserDefaults
    @ObservationIgnored private var waiting: Task<Void, Never>?
    @ObservationIgnored private var running: Task<Void, Never>?
    @ObservationIgnored private let index = CSSearchableIndex(name: "songless")

    init(defaults: UserDefaults = .standard) {
        self.defaults = defaults
        isOn = defaults.object(forKey: Keys.isOn) as? Bool ?? true
    }

    /// A restored backup may have changed the switch.
    func read() {
        let saved = defaults.object(forKey: Keys.isOn) as? Bool ?? true
        if isOn != saved { isOn = saved }
    }

    func signedOut(of provider: ProviderID) {
        var list = defaults.stringArray(forKey: Keys.signedOut) ?? []
        if !list.contains(provider.rawValue) { list.append(provider.rawValue) }
        defaults.set(list, forKey: Keys.signedOut)
    }

    /// Looks for changes once nothing new came for `delay`.
    func refreshSoon(_ model: AppModel, after delay: Duration = .seconds(8)) {
        guard !model.options.mock, !model.options.demo, !model.options.isSnapshot else { return }
        waiting?.cancel()
        waiting = Task { [weak self, weak model] in
            try? await Task.sleep(for: delay)
            guard !Task.isCancelled, let self, let model else { return }
            // One at a time, the newest last.
            await self.running?.value
            let run = Task { await self.refresh(model) }
            self.running = run
            await run.value
        }
    }

    private func refresh(_ model: AppModel) async {
        tellSiri()
        guard CSSearchableIndex.isIndexingAvailable() else { return }
        var indexed = defaults.dictionary(forKey: Keys.indexed) as? [String: String] ?? [:]
        guard isOn, !model.privateSession.isOn else {
            guard !indexed.isEmpty else { return }
            do {
                try await index.deleteAllSearchableItems()
                defaults.removeObject(forKey: Keys.indexed)
            } catch { diag("search", "couldn't empty the index: \(error.localizedDescription)") }
            return
        }
        // Signed in again: its music may be there again.
        let out = (defaults.stringArray(forKey: Keys.signedOut) ?? []).filter { raw in
            !(ProviderID(rawValue: raw).flatMap(model.provider)?.isSignedIn ?? false)
        }
        defaults.set(out, forKey: Keys.signedOut)
        let allowed = Set(model.providers.filter { ($0.isSignedIn || AppModel.worksSignedOut($0.id)) && !out.contains($0.id.rawValue) }.map(\.id))
        let entries = SystemSearchIndex.entries(mixes: model.mixes.mixes, downloads: DownloadStore.shared.all.map(\.track),
                                                plays: model.playLog.plays, allowed: { allowed.contains($0) })
        let (update, remove) = SystemSearchIndex.changes(from: indexed, to: entries)
        guard !update.isEmpty || !remove.isEmpty else { return }
        do {
            if !remove.isEmpty {
                try await index.deleteSearchableItems(withIdentifiers: remove)
                for id in remove { indexed[id] = nil }
                defaults.set(indexed, forKey: Keys.indexed)
            }
            // A few at a time: each needs its small cover.
            for start in stride(from: 0, to: update.count, by: 10) {
                let part = update[start..<min(start + 10, update.count)]
                var items: [CSSearchableItem] = []
                for entry in part { items.append(await item(for: entry, mixes: model.mixes.mixes)) }
                guard isOn, !model.privateSession.isOn else { return refreshSoon(model, after: .milliseconds(100)) }
                try await index.indexSearchableItems(items)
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
        if attributes.thumbnailData == nil, let url = entry.artwork?.url(minPixels: 180),
           let cover = await ArtworkPipeline.shared.image(url, pixels: 180) {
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

extension AppModel {
    /// An entry was tapped in the iPhone's search.
    func openSearchEntry(_ activity: NSUserActivity) {
        guard let id = activity.userInfo?[CSSearchableItemActivityIdentifier] as? String,
              let page = SystemSearchIndex.Page(identifier: id) else { return }
        Task {
            await readyToPlay()
            isSettingsPresented = false
            autoMode.isPresented = false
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
