import Foundation
import OpenMusicCore
import SonglessHubKit
import UIKit

/// Your Mix of one day.
struct DayMix: Equatable {
    /// As `DailyMix.day(_:)`.
    let day: String
    let tracks: [Track]
    /// The ids of the songs new to the listener.
    let fresh: Set<String>

    private static let prefix = "daily:"

    var isToday: Bool { day == DailyMix.day(Date()) }
    func isNew(_ track: Track) -> Bool { fresh.contains(track.id) }

    var context: PlaybackContext {
        PlaybackContext(kind: .other, id: Self.prefix + day, title: String(localized: "Your Mix", bundle: .app))
    }

    /// The day of a context that is Your Mix.
    static func day(of context: String) -> String? { context.hasPrefix(prefix) ? String(context.dropFirst(prefix.count)) : nil }
}

/// Your Mix: made once a day from what is known here (the plays, the likes, the Songless playlists) and at most six radios
/// asked one after another. A mix another device made today is shown instead. Nothing is made in a Private Session (also of
/// a device that plays in sync), offline, on mobile data or in Low Power Mode (`OwnLoads`), there only when its page is
/// opened; what is there stays. Windows: SuggestionCenter.Daily.cs.
extension SuggestionCenter {
    /// Today's mix, or the last one while there is none yet (offline, or it is still being made).
    var mix: DayMix? {
        _ = daily.count
        if let knownMix, knownMix.version == daily.version { return knownMix.mix }
        let newest = daily.all.filter { !$0.value.tracks.isEmpty && DayText.number($0.key) != nil }.max { $0.key < $1.key }
        let mix = newest.flatMap { day, record -> DayMix? in
            let tracks = record.tracks.compactMap(Track.init(hub:))
            return tracks.isEmpty ? nil : DayMix(day: day, tracks: tracks, fresh: Set(record.fresh))
        }
        knownMix = (daily.version, mix)
        return mix
    }

    /// Too little was heard or liked so far to make one.
    var knowsTooLittle: Bool { foundTooLittle && mix == nil }

    /// The launch is done: the mix and the day's releases, then a look every quarter of an hour whether a new day has begun.
    func startDay() {
        guard dayTask == nil, let model else { return }
        refreshPlaces()
        dayTask = Task { [weak self, weak model] in
            // First the page, the pictures and the playlists; and another device may have made today's mix already.
            try? await Task.sleep(for: .seconds(model?.options.mock == true ? 1 : 12))
            for _ in 0..<20 where model?.hub?.isPaired == true && model?.hub?.isConnected == false { try? await Task.sleep(for: .seconds(1)) }
            while !Task.isCancelled {
                self?.newDay()
                try? await Task.sleep(for: .seconds(15 * 60))
            }
        }
        NotificationCenter.default.addObserver(forName: UIApplication.didBecomeActiveNotification, object: nil, queue: .main) { [weak self] _ in
            MainActor.assumeIsolated { self?.newDay() }
        }
    }

    /// Songless is on screen or plays: iOS lets nothing finish otherwise.
    private var isAwake: Bool { UIApplication.shared.applicationState != .background || player?.isPlaying == true }

    /// Does what is left to do today.
    func newDay() {
        guard dayTask != nil, isAwake else { return }
        Task { await makeMix() }
        Task { await lookForReleases() }
    }

    /// The listener opened Your Mix: today's is made now, also on mobile data and in Low Power Mode.
    func openedMix() async {
        if dayTask != nil { await makeMix(byHand: true) }
    }

    private func makeMix(byHand: Bool = false) async {
        guard let model else { return }
        let day = DailyMix.day(Date())
        guard !isMakingMix, makesMix, !daily.contains(day), !model.isPrivateNow else { return }
        if let unkeptMix, unkeptMix.day == day { return keep(unkeptMix.record, of: day) }
        guard byHand ? model.ownLoads.mayLoadByHand : model.ownLoads.mayLoad else { return }
        isMakingMix = true
        defer { isMakingMix = false }
        await YouTubeBotCheck.$background.withValue(true) { await makeMix(of: day, model, byHand: byHand) }
    }

    /// The day's mix goes into the list of mixes. While a Private Session is on nothing is written there: it waits here then.
    private func keep(_ record: DailyMixRecord, of day: String) {
        let kept = daily.set(record, for: day)
        unkeptMix = kept == .paused ? (day, record) : nil
        diag("suggestions", "your mix: \(record.tracks.count) songs for \(day), \(record.fresh.count) of them new, \(kept.isDone ? "kept" : "not kept (\(kept))")")
    }

    private func makeMix(of day: String, _ model: AppModel, byHand: Bool) async {
        let source = await source(model)
        let yesterday = Set((mix?.tracks ?? []).map(ShuffleDiscovery.key))
        let main = model.mainService
        var services = shownServices
        var (familiar, known) = await Self.familiar(source, day: day, avoid: yesterday, blocks: blocks, services: services, main: main.main)
        var radioServices = model.suggestingProviders(.radio)
        // Too little is known of the one service that is shown: from all of them, rather than none.
        if familiar.count < DailyMix.minimum, services != playingServices {
            services = playingServices
            (familiar, known) = await Self.familiar(source, day: day, avoid: yesterday, blocks: blocks, services: services, main: main.main)
            radioServices = model.browseProviders(.radio)
        }
        foundTooLittle = familiar.count < DailyMix.minimum
        guard !foundTooLittle else { return }
        var radios: [[Track]] = []
        for seed in DailyMix.seeds(from: familiar, services: Set(radioServices.map(\.id))) {
            guard let provider = model.provider(seed.provider) else { continue }
            if seed.provider == .youtubeMusic, YouTubeBotCheck.isPaused { continue }
            if !radios.isEmpty { try? await Task.sleep(for: .milliseconds(model.options.mock ? 10 : Int.random(in: 1500...4000))) }
            // A Private Session began, or Wi-Fi went: no further one is asked.
            if let obstacle = model.ownLoads.obstacle, obstacle != .offline, obstacle == .privateSession || !byHand {
                if radios.isEmpty { return }
                break
            }
            do {
                radios.append(try await provider.radio(seed: seed))
            } catch {
                diag("suggestions", "your mix: no radio from \(seed.provider.rawValue): \(error.localizedDescription)")
            }
        }
        // Another device was quicker.
        guard !daily.contains(day) else { return }
        guard let made = DailyMix.arrange(familiar, radios: radios, known: known, day: day, blocks: blocks, services: services) else { return }
        if made.fresh.isEmpty {
            // Nothing new to be had: tried twice more in the next half hour, then the mix goes without.
            withoutNew = (day, withoutNew.day == day ? withoutNew.times + 1 : 1)
            if withoutNew.times < 3 { return }
        }
        keep(DailyMixRecord(tracks: made.tracks.map { HubTrack($0) }, fresh: made.fresh, at: Self.now), of: day)
    }

    @concurrent private nonisolated static func familiar(_ source: DailyMix.Source, day: String, avoid: Set<String>, blocks: SuggestionBlocks,
                                                         services: Set<ProviderID>, main: ProviderID?) async -> (songs: [Track], known: Set<String>) {
        (DailyMix.familiar(source, day: day, now: Date(), avoid: avoid, blocks: blocks, services: services, main: main), source.keys.union(avoid))
    }

    /// The plays (imported ones too), the likes and the Songless playlists.
    private func source(_ model: AppModel) async -> DailyMix.Source {
        await model.likedSongs.restored()
        let since = Date().addingTimeInterval(-2 * 365 * 86400)
        return DailyMix.Source(heard: await plays(model).filter { $0.at > since }.map { DailyMix.Heard(track: $0.track, at: $0.at) },
                               liked: model.libraryProviders.flatMap { model.likedSongs.tracks($0.id) },
                               listed: model.lists.own.flatMap(\.tracks))
    }

    /// Every play known here, as Stats counts them.
    func plays(_ model: AppModel) async -> [PlayRecord] {
        model.playImports.isEmpty ? model.playLog.plays : await model.playImports.counted(with: model.playLog).plays
    }

    /// The services whose songs play here now.
    var playingServices: Set<ProviderID> {
        Set((model?.providers ?? []).filter { $0.isSignedIn || AppModel.worksSignedOut($0.id) }.map(\.id))
    }

    /// Those of them whose music is suggested (Main Service).
    var shownServices: Set<ProviderID> {
        let services = Array(playingServices)
        return Set(model?.mainService.shown(services) { $0 } ?? services)
    }

    /// Plays Your Mix, from `song` on when there is one.
    func playMix(from song: Track? = nil, shuffled: Bool? = nil) {
        guard let model, let mix else { return }
        model.play(mix.tracks, startAt: song.flatMap { song in mix.tracks.firstIndex { $0.id == song.id } }, shuffled: shuffled, from: mix.context)
    }

    /// Your Mix as a Songless playlist of its own, named after its day.
    func keep(_ mix: DayMix) -> Mix? {
        guard let model else { return nil }
        let name = String(localized: "Your Mix", bundle: .app)
        let day = Self.date(mix.day).map { ", " + $0.formatted(.dateTime.day().month(.wide).locale(AppLanguage.locale)) } ?? ""
        return model.mixes.create(title: name + day, tracks: mix.tracks.map(\.chosen))
    }

    /// A day's text as a date here.
    static func date(_ day: String) -> Date? {
        let parts = day.prefix(10).split(separator: "-").compactMap { Int($0) }
        guard DayText.number(day) != nil, parts.count == 3 else { return nil }
        return Calendar(identifier: .gregorian).date(from: DateComponents(year: parts[0], month: parts[1], day: parts[2], hour: 12))
    }
}
