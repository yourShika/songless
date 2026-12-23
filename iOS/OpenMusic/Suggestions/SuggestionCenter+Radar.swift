import Foundation
import OpenMusicCore
import UIKit
import UserNotifications

/// Release Radar: new albums and singles of the artists the listener hears and follows. At most `ReleaseRadar.perDay`
/// artists a day, one at a time with a pause between them; YouTube is left alone for the day once it asks for a check. Kept
/// in release-radar.json, on this iPhone only. Windows: SuggestionCenter.Radar.cs.
extension SuggestionCenter {
    private static let secondsBetweenArtists = 20

    static var radarFile: URL {
        FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
            .appendingPathComponent("OpenMusic", isDirectory: true).appendingPathComponent("release-radar.json")
    }

    /// What came out, newest first.
    var releases: [ReleaseRadar.Release] { shown(radar.shown(day: Self.today, blocks: blocks)) }

    /// Without the other services' with Only This Service.
    private func shown(_ releases: [ReleaseRadar.Release]) -> [ReleaseRadar.Release] {
        guard let main = model?.mainService else { return releases }
        return releases.filter { main.shows($0.item.provider) }
    }

    static var today: String {
        let c = Calendar(identifier: .gregorian).dateComponents([.year, .month, .day], from: Date())
        return String(format: "%04d-%02d-%02d", c.year ?? 0, c.month ?? 0, c.day ?? 0)
    }

    func readRadar(_ url: URL?) {
        radarURL = url
        guard let url else { return }
        radarRead = Task {
            let read = await Task.detached(priority: .utility) {
                SafeJSONFile.read(url) { (try JSONDecoder().decode(ReleaseRadar.self, from: $0), 0) }
            }.value
            // Damaged: the artists are asked again, nothing of the listener's is lost with it.
            if let problem = read.problem { diag("suggestions", "release radar: \(problem.error)") }
            if let saved = read.value { radar = saved }
        }
    }

    private func saveRadar() {
        guard let url = radarURL else { return }
        let radar = radar, before = radarSaving
        radarSaving = Task.detached(priority: .utility) {
            await before?.value
            do {
                try SafeJSONFile.write(JSONEncoder().encode(radar), to: url, options: [.completeFileProtectionUntilFirstUserAuthentication])
            } catch {
                diag("suggestions", "release radar: couldn't save: \(error.localizedDescription)")
            }
        }
    }

    func lookForReleases() async {
        guard let model, !isLooking, watchesReleases else { return }
        isLooking = true
        defer { isLooking = false }
        await radarRead?.value
        // It goes by what the listener hears and follows: nothing is asked or told of that in a Private Session.
        guard !model.isPrivateNow else { return }
        tellReleases(model)
        guard model.ownLoads.mayLoad, !radar.isDone(day: Self.today) else { return }
        let found = await YouTubeBotCheck.$background.withValue(true) { await askArtists(model) }
        if found > 0 { diag("suggestions", "release radar: \(found) new") }
        if !model.isPrivateNow { tellReleases(model) }
    }

    /// Once a day at most, when the day's artists were all asked; what was found before Songless was closed, at the next
    /// start.
    private func tellReleases(_ model: AppModel) {
        let isFirst = isFirstLook
        isFirstLook = false
        guard radar.hasUntold else { return }
        if !tellsReleases {
            radar.keepQuiet()
        } else {
            guard isFirst || radar.isDone(day: Self.today) else { return }
            let new = shown(radar.tell(day: Self.today, blocks: blocks))
            if !new.isEmpty { notices.tell(new, model) }
        }
        saveRadar()
    }

    /// Returns how many releases are new.
    private func askArtists(_ model: AppModel) async -> Int {
        var found = 0
        let artists = await artists(model)
        for artist in radar.due(artists, day: Self.today) {
            guard watchesReleases, model.ownLoads.mayLoad, let provider = model.provider(artist.provider) else { break }
            let day = Self.today
            let isYouTube = artist.provider == .youtubeMusic
            if isYouTube, YouTubeBotCheck.isPaused { radar.stopYouTube(day: day) }
            // Stopped meanwhile, or the day's artists are done.
            guard radar.due([artist], day: day).contains(artist) else { continue }
            do {
                let out = try await provider.newReleases(artistID: artist.id)
                found += radar.learn(out, of: artist, day: day).count
            } catch {
                // iOS puts the app to sleep in the middle of a request, or the connection went: not the artist's fault.
                if !model.downloads.isOnline || error is CancellationError { break }
                diag("suggestions", "release radar: \(artist.provider.rawValue): \(error.localizedDescription)")
                radar.missed(artist, day: day)
                if isYouTube, YouTubeBotCheck.isBotCheck(error.localizedDescription) || error is YouTubeChangedError { radar.stopYouTube(day: day) }
            }
            saveRadar()
            if !model.options.mock { try? await Task.sleep(for: .seconds(Self.secondsBetweenArtists + Int.random(in: 0...15))) }
        }
        // Nobody is left for today: until tomorrow nothing is loaded to find that out again.
        // Not while a service still has to be asked whom the listener follows there.
        if model.downloads.isOnline, !model.libraryProviders.contains(where: { radar.asksFollowed(on: $0.id, day: Self.today) }),
           radar.due(artists, day: Self.today).isEmpty {
            radar.finish(day: Self.today)
            saveRadar()
        }
        return found
    }

    /// The artists heard (in the imported histories too) and those followed on a service, asked for once a day. During
    /// YouTube's pause it isn't asked whom the listener follows there; the ones last known stand in.
    private func artists(_ model: AppModel) async -> [ReleaseRadar.Artist] {
        let services = model.libraryProviders, day = Self.today
        var isLearning = false
        for provider in services where radar.asksFollowed(on: provider.id, day: day) {
            if provider.id == .youtubeMusic && YouTubeBotCheck.isPaused || !model.ownLoads.mayLoad { continue }
            var artists: [ReleaseRadar.Artist] = []
            do {
                // Page after page, as many as are ever looked at.
                var token: String?, asked: Set<String> = [], count = 0
                repeat {
                    if token != nil { try await Task.sleep(for: .seconds(1)) }
                    let page = try await provider.library(.artists, continuation: token)
                    for case .artist(let artist) in page.items {
                        artists.append(.init(name: artist.name, provider: artist.provider, id: artist.providerID))
                        count += 1
                    }
                    token = page.continuation.flatMap { asked.insert($0).inserted ? $0 : nil }
                } while token != nil && count < ReleaseRadar.artistLimit
            } catch {
                // The connection went, or iOS puts the app to sleep: asked again at the next look.
                if !model.downloads.isOnline || error is CancellationError { continue }
                diag("suggestions", "release radar: no followed artists from \(provider.id.rawValue): \(error.localizedDescription)")
                if provider.id == .youtubeMusic, YouTubeBotCheck.isBotCheck(error.localizedDescription) || error is YouTubeChangedError {
                    radar.stopYouTube(day: day)
                    isLearning = true
                    continue
                }
                if artists.isEmpty { artists = radar.followed(on: [provider.id]) }
            }
            radar.follow(artists, on: provider.id, day: day)
            isLearning = true
        }
        if isLearning { saveRadar() }
        let plays = await plays(model), main = model.mainService
        let all = await Self.artists(plays, followed: radar.followed(on: services.map(\.id)), blocks: blocks)
        var artists = all
        // Only This Service: as they are known there.
        if main.only, let id = main.main {
            artists = await Self.artists(plays.filter { $0.track.provider == id }, followed: radar.followed(on: [id]), blocks: blocks)
        }
        if services.allSatisfy({ radar.knowsFollowed(on: $0.id, day: day) }) { radar.forgetOthers(than: all + artists) }
        let usable = shownServices
        return artists.filter { usable.contains($0.provider) }
    }

    @concurrent private nonisolated static func artists(_ plays: [PlayRecord], followed: [ReleaseRadar.Artist],
                                                        blocks: SuggestionBlocks) async -> [ReleaseRadar.Artist] {
        ReleaseRadar.artists(plays: plays, followed: followed, now: Date(), blocks: blocks)
    }

    /// "14 Mar · Single · Queen": the day first, which a long name would push out of the card. Windows: RadarPage.Line.
    static func line(_ release: ReleaseRadar.Release) -> String {
        var kind: String?
        if case .album(let album) = release.item, album.kind != .album { kind = releaseKind(album.kind) }
        let day = date(release.day).map { $0.formatted(.dateTime.day().month(.abbreviated).locale(AppLanguage.locale)) }
        return [day, kind, release.artist].compactMap(\.self).joined(separator: " · ")
    }

    /// Turns the notification on once iOS allows it; says where to allow it otherwise.
    func setTellsReleases(_ on: Bool) {
        guard on else { return tellsReleases = false }
        tellsReleases = true
        Task {
            guard await notices.allowed() == false else { return }
            tellsReleases = false
            model?.show(.init(text: String(localized: "Allow notifications for Songless in the iPhone's Settings first.", bundle: .app), symbol: "bell.slash.fill"), seconds: 4)
        }
    }
}

/// The notification of Release Radar, off unless the listener turned it on. While Songless is on screen a toast says it.
final class ReleaseNotices: NSObject {
    private static let id = "release-radar"

    /// Asks iOS the first time.
    func allowed() async -> Bool {
        (try? await UNUserNotificationCenter.current().requestAuthorization(options: [.alert, .sound])) ?? false
    }

    func tell(_ found: [ReleaseRadar.Release], _ model: AppModel) {
        guard let first = found.first else { return }
        let what = "\(first.item.displayTitle) · \(first.artist)"
        let text = found.count == 1 ? what : String(localized: "\(what) and more", bundle: .app)
        let title = String(localized: "New from your artists", bundle: .app)
        // Songless is on screen: a word there.
        guard UIApplication.shared.applicationState != .active else {
            return model.show(.init(text: "\(title): \(text)", symbol: "sparkles", undo: { model.open(.releaseRadar) },
                                    action: String(localized: "Show", bundle: .app)), seconds: 5)
        }
        let content = UNMutableNotificationContent()
        content.title = title
        content.body = text
        UNUserNotificationCenter.current().add(UNNotificationRequest(identifier: Self.id, content: content, trigger: nil))
    }
}
