import Foundation
import Observation
import OpenMusicCore
import SonglessHubKit

/// What the iPhone has for its playlists beside the playlists: smart ones, linked ones, which folders are open, and the
/// sheet that is up (`ListSheets`). `AppModel.lists`.
@MainActor
@Observable
final class PlaylistLists {
    enum Sheet: Identifiable {
        case newFolder(ListedPlaylist?)
        case renameFolder(PlaylistFolder)
        case arrange
        /// The rules of a playlist; nil: a new one.
        case smart(UUID?)
        case link(Playlist)
        case linkOptions(UUID)
        case gone(UUID)
        case flowOrder(FlowOrderInput)
        case tidy(UUID)

        var id: String {
            switch self {
            case .newFolder: "newFolder"
            case .renameFolder(let folder): "rename \(folder.id)"
            case .arrange: "arrange"
            case .smart(let id): "smart \(id?.uuidString ?? "")"
            case .link(let playlist): "link \(playlist.id)"
            case .linkOptions(let id): "options \(id)"
            case .gone(let id): "gone \(id)"
            case .flowOrder(let input): "flow \(input.id)"
            case .tidy(let id): "tidy \(id)"
            }
        }
    }

    var sheet: Sheet?
    let smart: SmartPlaylists
    let links: PlaylistLinks

    @ObservationIgnored private unowned let model: AppModel
    /// Folders that show what is in them, on this iPhone.
    private var open: Set<String>
    private static let openKey = "library.openFolders"

    init(model: AppModel) {
        self.model = model
        smart = SmartPlaylists(model: model, directory: model.options.mock ? nil : SmallFile.directory)
        links = PlaylistLinks(model: model, directory: model.options.mock ? nil : SmallFile.directory)
        open = model.options.mock ? [] : Set(UserDefaults.standard.stringArray(forKey: Self.openKey) ?? [])
    }

    /// Once, when the app's model is made.
    func install() { model.mixes.fillsItself = { [unowned self] in smart.isSmart($0) || links.isLinked($0) } }

    /// Whether the listener puts songs into a Songless playlist and orders them. A smart one does that itself.
    func takesSongs(_ id: UUID) -> Bool { !smart.isSmart(id) }

    /// A playlist whose rules ask for what is downloaded would change with every song saved for it.
    func canStayDownloaded(_ id: UUID) -> Bool { smart.rules(of: id).map(SmartLibrary.asksForDownloads) != true }

    /// The Songless playlists the listener fills, without the smart ones: a song in one of those isn't a choice of theirs.
    var own: [Mix] { model.mixes.mixes.filter { takesSongs($0.id) } }

    func isOpen(_ folder: String) -> Bool { open.contains(folder) }

    func setOpen(_ folder: String, _ on: Bool) {
        if on { open.insert(folder) } else { open.remove(folder) }
        // Folders that are gone are forgotten on the way.
        open = open.filter { model.folders.folder($0) != nil }
        if !model.options.mock { UserDefaults.standard.set(open.sorted(), forKey: Self.openKey) }
    }

    @ObservationIgnored private var background: Task<Void, Never>?
    /// The first minutes after the launch are over.
    @ObservationIgnored private var looksAtLinks = false

    /// Wi-Fi is back, or a Private Session over: the linked playlists that are due don't wait for the next hour.
    func lookAtLinks() {
        guard looksAtLinks else { return }
        Task { await links.checkDue() }
    }

    /// From a few minutes after the launch on: linked playlists with the daily look when they are due, and every six hours
    /// the smart playlists this iPhone filled last.
    func start() {
        guard background == nil, !model.options.mock else { return }
        background = Task { [weak self] in
            try? await Task.sleep(for: .seconds(180))
            var filled = Date.distantPast
            while !Task.isCancelled {
                guard let self else { return }
                self.looksAtLinks = true
                await self.links.checkDue()
                if Date().timeIntervalSince(filled) > 6 * 3600, !ProcessInfo.processInfo.isLowPowerModeEnabled {
                    filled = Date()
                    await self.smart.fillAll()
                }
                try? await Task.sleep(for: .seconds(3600))
            }
        }
    }
}

extension MixStore {
    /// Room for another record about a playlist (its rules, its link): when `records` are full, the ones of playlists that
    /// are gone for good make it.
    func makeRoom(in records: AnySharedCollection) -> Bool {
        if records.count < records.cap { return true }
        return records.makeRoom(here: Set((mixes.map(\.id) + recentlyDeleted.map(\.mix.id)).map(\.uuidString)), gone: Set(removed.keys.map(\.uuidString)))
    }
}
