import Foundation
import OpenMusicCore
import SonglessHubKit
import YouTubeMusicKit

/// One file with everything Songless keeps on the phone: playlists, history, every play (Stats) and settings. Sign-ins
/// are not in it (they stay in the Keychain), so the file can be kept anywhere without giving access to an account.
/// Windows writes and reads the same file (docs/backup.md).
nonisolated struct SonglessBackup: Codable, Sendable {
    /// 2 added `plays` and the settings beyond `playback.*` and `canvas.*`; 1 still restores.
    static let currentVersion = 2

    var version = SonglessBackup.currentVersion
    var created = Date()
    var playlists: [Mix]
    var history: [PlayedTrack]
    /// Every play, oldest first, without whether it is on the hub (that belongs to the device). Nil in version 1.
    var plays: [PlayLog.Play]?
    /// The imported listening histories (`ImportedHistories`) as a text; nil when there are none.
    var playImports: String?
    /// The settings of `BackupService.keys`, by key.
    var settings: [String: SettingValue]
    /// Every other collection that is the same on every device (`SharedRecordStore.backup`): the records' data by id, by
    /// collection. Nil when there are none, and in a file from before there were any.
    var shared: HubJSON?
    /// Read from a file: songs (in playlists, History and the plays) that couldn't be read and were left out, for the
    /// listener to be told. Never written.
    var unreadableSongs = 0
    /// Read from a file: entries of its playlists that aren't a playlist this app can read.
    var unreadablePlaylists = 0

    private enum CodingKeys: String, CodingKey {
        case version, created, playlists, history, plays, playImports, settings, shared
    }

    init(version: Int = SonglessBackup.currentVersion, created: Date = Date(), playlists: [Mix], history: [PlayedTrack],
         plays: [PlayLog.Play]? = nil, playImports: String? = nil, settings: [String: SettingValue], shared: HubJSON? = nil) {
        self.version = version
        self.created = created
        self.playlists = playlists
        self.history = history
        self.plays = plays
        self.playImports = playImports
        self.settings = settings
        self.shared = shared
    }

    /// Entry by entry: a song this app can't read (a newer app's service, a damaged entry) costs only itself and is
    /// counted, and so does a setting of a kind it doesn't know (audit 2026-12-20, BUG-27; Windows: `SonglessBackup.Decode`).
    init(from decoder: any Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        version = try c.decode(Int.self, forKey: .version)
        created = try c.decode(Date.self, forKey: .created)
        let lists = LenientMix.read(try c.decode([LenientMix].self, forKey: .playlists))
        playlists = lists.mixes
        let history = try c.decode([LenientEntry<PlayedTrack>].self, forKey: .history)
        self.history = history.compactMap(\.value)
        let plays = try c.decodeIfPresent([LenientEntry<PlayLog.Play>].self, forKey: .plays)
        self.plays = plays?.compactMap(\.value)
        playImports = try c.decodeIfPresent(String.self, forKey: .playImports)
        settings = try c.decode([String: LenientEntry<SettingValue>].self, forKey: .settings).compactMapValues(\.value)
        shared = try c.decodeIfPresent(HubJSON.self, forKey: .shared)
        unreadablePlaylists = lists.unreadablePlaylists
        unreadableSongs = lists.unreadableSongs + history.count - self.history.count + (plays?.count ?? 0) - (self.plays?.count ?? 0)
    }

    /// A setting's value. What isn't a bool, a number or a text (Flow's transitions, the equalizer's gains) is JSON in a
    /// text.
    nonisolated enum SettingValue: Codable, Equatable, Sendable {
        case bool(Bool), number(Double), text(String)
    }
}

/// A setting a backup carries: its UserDefaults key, how it is kept there, and which app it means something to.
struct BackupKey {
    enum Kind {
        case bool, number, text
        /// JSON kept as `Data` (Flow's transitions); in the backup, that JSON as text.
        case data
        /// `[String]`; in the backup, a JSON array as text.
        case strings
        /// `[Double]`; in the backup, a JSON array as text.
        case numbers
        /// `[String: Double]`, unix seconds by UUID; in the backup, a JSON object as text.
        case secondsByID
        /// Keep Downloaded; in the backup, a JSON array of `KeptReference` as text.
        case kept
    }

    /// The app a key means something to when it isn't both. The iPhone neither writes nor takes a Windows-only key (the
    /// PC's volume and speakers); Windows keeps an iPhone-only one as it came and writes it back.
    enum Platform { case iPhone, windows }

    let name: String
    let kind: Kind
    let only: Platform?

    init(_ name: String, _ kind: Kind, only: Platform? = nil) {
        self.name = name
        self.kind = kind
        self.only = only
    }
}

/// Saving and restoring backups, apart from the page: the settings go between UserDefaults and the file here, and
/// `restore(_:into:)` hands the rest to the stores and reads the settings into them again, so they apply at once.
enum BackupService {
    /// The settings a backup carries. The same list, in the same order, is `BackupKeys.All` on Windows
    /// (windows/src/OpenMusic.Core/Library/Backup.cs); docs/backup.md describes each key, and Windows' BackupTests
    /// compares the lists.
    static let keys: [BackupKey] = [
        // backup-keys:begin
        .init("playback.autoplay", .bool),
        .init("playback.normalizeVolume", .bool),
        .init("playback.crossfadeSeconds", .number),
        .init("playback.crossfadeCurve", .text),
        .init("playback.gaplessAlbums", .bool),
        .init("playback.fadeOnPause", .bool),
        .init("playback.skipSilence", .bool),
        .init("playback.softNext", .bool),
        .init("playback.sleepTimerMinutes", .number),
        .init("playback.volume", .number, only: .windows),
        .init("playback.outputDeviceUID", .text, only: .windows),
        .init("playback.youtubeStandIn", .bool),
        .init("playback.soundCloudStandIn", .bool),
        .init("playback.keepScreenOn", .number),
        .init("playback.keepScreenOnWithLyrics", .bool, only: .iPhone),
        .init("playback.shownOnly", .strings),
        .init("playback.playedSongsLimit", .number),
        .init("autoMode.opens", .bool, only: .iPhone),
        .init("autoMode.resumes", .bool, only: .iPhone),
        .init("autoMode.closes", .bool, only: .iPhone),
        .init("autoMode.keepsScreenOn", .bool, only: .iPhone),
        .init("autoMode.like", .bool, only: .iPhone),
        .init("autoMode.button", .text, only: .iPhone),
        .init("autoMode.plainBackground", .bool, only: .iPhone),
        .init("playback.canvas", .bool),
        .init("canvas.choices.v1", .data),
        .init("playback.flow", .bool),
        .init("playback.flowMarker", .bool),
        .init("playback.flowDefault", .data),
        .init("playback.transitions", .data),
        .init("playback.pairTransitions", .data),
        .init("playback.flowPlaylists", .strings),
        .init("playback.flowVersion", .text),
        .init("playback.flowCharacter", .text),
        .init("playback.flowLength", .text),
        .init("playback.flowIntensity", .number),
        .init("playback.flowBassHandover", .bool),
        .init("playback.flowProtectVocals", .bool),
        .init("playback.flowHarmony", .bool),
        .init("playback.flowEvenLoudness", .bool),
        .init("playback.flowNaturalOutros", .bool),
        .init("nowPlaying.songColoredProgress", .bool),
        .init("nowPlaying.cleanTitles", .bool),
        .init("nowPlaying.lyricsStyle", .text),
        .init("nowPlaying.soundPicture", .bool),
        .init("nowPlaying.lockScreenLyrics", .bool),
        .init("lyrics.keep", .bool),
        .init("lyrics.translate", .bool),
        .init("lyrics.translateTo", .text),
        .init("lyrics.size", .text),
        .init("lyrics.align", .text),
        .init("app.accent", .text),
        .init("eq.on", .bool),
        .init("eq.preset", .text),
        .init("eq.gains", .numbers),
        .init("eq.allDevices", .bool),
        .init("downloads.liked", .bool),
        .init("downloads.fromDevices", .bool),
        .init("downloads.kept", .kept),
        .init("downloads.cellular", .bool, only: .iPhone),
        .init("downloads.smart", .bool),
        .init("downloads.smartLimit", .number),
        .init("downloads.smartSources", .strings),
        .init("downloads.smartPlaylists", .kept),
        .init("home.stats", .bool),
        .init("app.language", .text),
        .init("suggest.continueListening", .bool),
        .init("suggest.dailyMix", .bool),
        .init("suggest.finds", .bool),
        .init("suggest.releaseRadar", .bool),
        .init("suggest.releaseNotices", .bool),
        .init("services.main", .text),
        .init("services.onlyMain", .bool),
        .init("own.lookup", .bool),
        .init("spotlight.on", .bool, only: .iPhone),
        .init("history.clearedAt", .number),
        .init("history.forgotten", .strings),
        .init("mixes.removed", .secondsByID),
        // backup-keys:end
    ]

    /// Where Windows put its Flow settings in version 1 backups (one JSON text); still read.
    static let legacyWindowsFlow = "windows.flowSettings"

    // MARK: Saving

    /// The whole backup as JSON, the way the file is written.
    static func make(from model: AppModel, defaults: UserDefaults = .standard) async throws -> Data {
        try encode(await content(of: model, defaults: defaults))
    }

    static func content(of model: AppModel, defaults: UserDefaults = .standard) async -> SonglessBackup {
        let imports = await model.playImports.backupText()
        let plays = model.playLog.plays.map { play in
            var play = play
            play.synced = nil
            return play
        }
        return SonglessBackup(playlists: model.mixes.mixes, history: model.player.recentlyPlayed, plays: plays, playImports: imports,
                              settings: settings(of: model, defaults: defaults), shared: model.sharedRecords.backup())
    }

    /// Apart from `content`, so the automatic backup can encode off the main thread.
    nonisolated static func encode(_ backup: SonglessBackup) throws -> Data {
        let encoder = JSONEncoder()
        encoder.dateEncodingStrategy = .iso8601
        encoder.outputFormatting = [.prettyPrinted, .sortedKeys]
        return try encoder.encode(backup)
    }

    static func decode(_ data: Data) throws -> SonglessBackup {
        let decoder = JSONDecoder()
        decoder.dateDecodingStrategy = .iso8601
        return try decoder.decode(SonglessBackup.self, from: data)
    }

    /// The settings of `keys` as this iPhone uses them: each one from the store that holds it, with its default when it
    /// was never changed, so iPhone → Windows → iPhone gives back what the iPhone had (a key left out would keep the
    /// other app's value, and come back with it). Only what joins on a restore (History's clears and removals, deleted
    /// playlists, chosen Canvases, Keep Downloaded) is left out when there is none, and `eq.preset` when the gains were set by hand.
    static func settings(of model: AppModel, defaults: UserDefaults = .standard) -> [String: SonglessBackup.SettingValue] {
        let playback = model.playback.settings
        let eq = Equalizer.shared
        var settings: [String: SonglessBackup.SettingValue] = [
            "playback.autoplay": .bool(playback.autoplay),
            "playback.normalizeVolume": .bool(playback.normalizeVolume),
            "playback.crossfadeSeconds": .number(playback.crossfadeSeconds),
            "playback.crossfadeCurve": .text(playback.crossfadeCurve.rawValue),
            "playback.gaplessAlbums": .bool(playback.gaplessAlbums),
            "playback.fadeOnPause": .bool(playback.fadeOnPause),
            "playback.skipSilence": .bool(playback.skipSilence),
            "playback.softNext": .bool(playback.softNext),
            "playback.sleepTimerMinutes": .number(Double(playback.sleepTimerMinutes)),
            "playback.youtubeStandIn": .bool(model.youtubeStandIn),
            "playback.soundCloudStandIn": .bool(model.soundCloudStandIn),
            "playback.keepScreenOn": .number(Double(model.keepScreenOnMinutes)),
            "playback.keepScreenOnWithLyrics": .bool(model.keepScreenOnWithLyrics),
            "playback.playedSongsLimit": .number(Double(PlayedSongs.savedLimit)),
            "autoMode.opens": .bool(model.autoMode.opens),
            "autoMode.resumes": .bool(model.autoMode.resumes),
            "autoMode.closes": .bool(model.autoMode.closes),
            "autoMode.keepsScreenOn": .bool(model.autoMode.keepsScreenOn),
            "autoMode.like": .bool(model.autoMode.showsLike),
            "autoMode.button": .text(model.autoMode.button.rawValue),
            "autoMode.plainBackground": .bool(model.autoMode.plainBackground),
            "playback.canvas": .bool(model.canvasEnabled),
            "playback.flow": .bool(playback.flow),
            "playback.flowMarker": .bool(playback.flowMarker),
            "playback.flowVersion": .text(playback.flowVersion.rawValue),
            "playback.flowCharacter": .text(playback.flowTaste.character.rawValue),
            "playback.flowLength": .text(playback.flowTaste.length.rawValue),
            "playback.flowIntensity": .number(Double(playback.flowTaste.intensity)),
            "playback.flowBassHandover": .bool(playback.flowTaste.bassHandover),
            "playback.flowProtectVocals": .bool(playback.flowTaste.protectVocals),
            "playback.flowHarmony": .bool(playback.flowTaste.harmony),
            "playback.flowEvenLoudness": .bool(playback.flowTaste.evenLoudness),
            "playback.flowNaturalOutros": .bool(playback.flowTaste.naturalOutros),
            "nowPlaying.songColoredProgress": .bool(model.songColoredProgress),
            "nowPlaying.cleanTitles": .bool(model.cleanTitles),
            "nowPlaying.lyricsStyle": .text(model.lyricsStyle.rawValue),
            "nowPlaying.soundPicture": .bool(SoundPictureSetting.shared.isOn),
            "nowPlaying.lockScreenLyrics": .bool(model.lockScreenLyrics),
            "lyrics.size": .text(defaults.string(forKey: LyricsLook.sizeKey) ?? "medium"),
            "lyrics.align": .text(defaults.string(forKey: LyricsLook.alignKey) ?? "left"),
            "lyrics.keep": .bool(model.lyricsTools.keeps),
            "lyrics.translate": .bool(model.lyricsTools.translates),
            "lyrics.translateTo": .text(model.lyricsTools.language),
            "app.accent": .text(AccentStore.shared.choice),
            "eq.on": .bool(eq.isOn),
            "eq.allDevices": .bool(defaults.bool(forKey: SettingSharing.sameEqualizerKey)),
            "downloads.liked": .bool(model.downloads.downloadLiked),
            "downloads.fromDevices": .bool(SongsFromDevices.isOn),
            "downloads.cellular": .bool(model.downloads.overCellular),
            "downloads.smart": .bool(model.downloads.smart.isOn),
            "downloads.smartLimit": .number(Double(model.downloads.smart.limit)),
            "home.stats": .bool(defaults.object(forKey: HomeStats.key) as? Bool ?? true),
            "app.language": .text(model.language),
            "suggest.continueListening": .bool(model.suggestions.showsContinue),
            "suggest.dailyMix": .bool(model.suggestions.makesMix),
            "suggest.finds": .bool(model.suggestions.keepsFinds),
            "suggest.releaseRadar": .bool(model.suggestions.watchesReleases),
            "suggest.releaseNotices": .bool(model.suggestions.tellsReleases),
            "services.main": .text(model.mainServiceSaved),
            "services.onlyMain": .bool(model.onlyMainService),
            "own.lookup": .bool(model.own.looksUp),
            "spotlight.on": .bool(model.systemSearch.isOn),
        ]
        settings["playback.flowDefault"] = encoded(playback.flowDefault)
        settings["playback.transitions"] = encoded(playback.transitions)
        settings["playback.pairTransitions"] = encoded(playback.pairTransitions)
        settings["playback.flowPlaylists"] = encoded(playback.flowPlaylists.sorted())
        settings["playback.shownOnly"] = encoded(model.shownOnly.map(\.rawValue).sorted())
        settings["eq.gains"] = encoded(eq.gains)
        let canvases = CanvasChoices.saved
        if !canvases.isEmpty { settings["canvas.choices.v1"] = encoded(canvases) }
        let kept = model.downloads.kept.compactMap { $0.reference { model.mixes.mix($0)?.title } }
        if !kept.isEmpty { settings["downloads.kept"] = encoded(kept) }
        settings["downloads.smartSources"] = encoded(model.downloads.smart.sources.map(\.rawValue))
        if !model.downloads.smart.playlists.isEmpty { settings["downloads.smartPlaylists"] = encoded(model.downloads.smart.playlists) }
        if let preset = eq.preset { settings["eq.preset"] = .text(preset.rawValue) }
        if let cleared = defaults.object(forKey: "history.clearedAt") as? NSNumber, cleared.doubleValue > 0 {
            settings["history.clearedAt"] = .number(cleared.doubleValue)
        }
        if let forgotten = defaults.stringArray(forKey: "history.forgotten"), !forgotten.isEmpty {
            settings["history.forgotten"] = encoded(forgotten)
        }
        if !model.mixes.removed.isEmpty {
            settings["mixes.removed"] = encoded(Dictionary(uniqueKeysWithValues: model.mixes.removed.map {
                ($0.key.uuidString, $0.value.timeIntervalSince1970)
            }))
        }
        assert(Set(settings.keys).isSubset(of: Set(keys.filter { $0.only != .windows }.map(\.name))),
               "a backup setting that isn't in BackupService.keys")
        return settings
    }

    /// A value as JSON in a text (keys sorted, as the file is written).
    private static func encoded<Value: Encodable>(_ value: Value) -> SonglessBackup.SettingValue? {
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.sortedKeys, .withoutEscapingSlashes]
        guard let data = try? encoder.encode(value), let text = String(data: data, encoding: .utf8) else { return nil }
        return .text(text)
    }

    // MARK: Restoring

    /// What `apply(_:to:)` couldn't write to UserDefaults itself.
    struct Applied {
        /// Keys whose values couldn't be read (left as they were).
        var skipped: [String] = []
        /// The backup's deleted playlists, for `MixStore.mergeRemoved`.
        var removedMixes: [UUID: Date] = [:]
        /// The Canvases chosen by hand, by song, for `CanvasChoices.merge`.
        var canvases: [String: CanvasChoice] = [:]
        /// Keep Downloaded, for `DownloadCenter.restoreKept`.
        var kept: [KeptReference] = []
        /// Smart Downloads' playlists, which join the ones here.
        var smartPlaylists: [KeptReference] = []
    }

    /// Restores a backup: playlists replace the ones with the same id and join the rest, history and plays join (no
    /// play twice), settings are taken over and read again by the stores that hold them. Returns how many plays joined.
    @discardableResult
    static func restore(_ backup: SonglessBackup, into model: AppModel, defaults: UserDefaults = .standard) -> Int {
        model.mixes.restore(backup.playlists)
        model.player.mergePlays(backup.history)
        let plays = model.playLog.restore(backup.plays ?? [])
        let shared = model.sharedRecords.restore(backup.shared)
        if case .object(let all)? = backup.shared, case .object(let rules)? = all[SharedSpec<SmartRules>.rule.name] { model.lists.smart.takeOver(rules.keys) }
        model.sharedRecords.flush()
        Task { await model.playImports.restore(backup.playImports, cleared: model.playLog.removals.cleared) }
        let applied = apply(backup.settings, to: defaults)
        model.mixes.mergeRemoved(applied.removedMixes)
        for key in applied.skipped { diag("backup", "\(key) unreadable, kept") }
        model.reloadSettings(defaults)
        model.restoreCanvasChoices(applied.canvases)
        model.downloads.restoreKept(applied.kept)
        if !applied.smartPlaylists.isEmpty { model.downloads.smart.set(model.downloads.smart.playlists + applied.smartPlaylists) }
        diag("backup", "restored \(backup.playlists.count) playlists, \(backup.history.count) history entries, \(plays) new plays, \(shared) shared records, \(backup.settings.count) settings (version \(backup.version))")
        return plays
    }

    /// Writes a backup's settings into `defaults`. Keys that aren't in it keep their values; Flow's transitions and
    /// playlists, chosen Canvases, Keep Downloaded, forgotten history and deleted playlists join what is here (the backup's wins for the same song, pair
    /// or playlist) and the later Clear History wins. Windows-only keys are left out.
    static func apply(_ settings: [String: SonglessBackup.SettingValue], to defaults: UserDefaults) -> Applied {
        var applied = Applied()
        // A version 1 Windows backup's Flow settings; the keys of the list, if there too, win.
        if let legacy = settings[legacyWindowsFlow] {
            var read = false
            if case .text(let json) = legacy { read = applyLegacyFlow(json, to: defaults) }
            if !read { applied.skipped.append(legacyWindowsFlow) }
        }
        for key in keys where key.only != .windows && key.name != "eq.gains" && key.name != "eq.preset" {
            guard let value = settings[key.name] else { continue }
            if !apply(value, for: key, to: defaults, into: &applied) { applied.skipped.append(key.name) }
        }
        applyEqualizer(gains: settings["eq.gains"], preset: settings["eq.preset"], to: defaults, into: &applied)
        return applied
    }

    private static func apply(_ value: SonglessBackup.SettingValue, for key: BackupKey, to defaults: UserDefaults,
                              into applied: inout Applied) -> Bool {
        switch (key.kind, value) {
        case (.bool, .bool(let b)):
            defaults.set(b, forKey: key.name)
        case (.bool, .number(let n)) where n.isFinite:
            // A version 1 backup may have written a 0 or 1 setting as the other kind.
            defaults.set(n != 0, forKey: key.name)
        case (.number, .number(let n)) where n.isFinite:
            if key.name == "playback.playedSongsLimit" {
                defaults.set(Int(min(100_000, max(0, n))), forKey: key.name)
            } else if key.name == "playback.flowIntensity" {
                defaults.set(Int(min(100, max(0, n))), forKey: key.name)
            } else if key.name == "history.clearedAt" {
                defaults.set(max(defaults.double(forKey: key.name), n), forKey: key.name)
            } else {
                defaults.set(n, forKey: key.name)
            }
        case (.number, .bool(let b)):
            defaults.set(b ? 1.0 : 0.0, forKey: key.name)
        case (.text, .text(let text)):
            defaults.set(text, forKey: key.name)
        case (.data, .text(let json)):
            let data = Data(json.utf8)
            if key.name == "canvas.choices.v1" {
                guard let choices = CanvasChoices.read(json) else { return false }
                applied.canvases = choices
            } else if key.name == "playback.flowDefault" {
                // (one with a place, or a length Settings doesn't offer, is read without them)
                guard let choice = try? JSONDecoder().decode(TransitionChoice.self, from: data) else { return false }
                defaults.set(try? JSONEncoder().encode(choice.asDefault()), forKey: key.name)
            } else {
                guard let incoming = try? JSONDecoder().decode([String: TransitionChoice].self, from: data) else { return false }
                mergeTransitions(incoming, into: key.name, defaults: defaults)
            }
        case (.strings, .text(let json)):
            guard let list = parse(json) as? [String] else { return false }
            if key.name == "downloads.smartSources" {
                defaults.set(list, forKey: key.name)
            } else if key.name == "playback.shownOnly" {
                // The backup's list as it is: a service it leaves out plays from its own app again.
                defaults.set(list.filter { ProviderID(service: $0) != nil }.sorted(), forKey: key.name)
            } else if key.name == "history.forgotten" {
                var all = defaults.stringArray(forKey: key.name) ?? []
                for id in list where !all.contains(id) { all.append(id) }
                defaults.set(Array(all.suffix(300)), forKey: key.name)
            } else {
                // Flow's playlists: the backup's join the ones here.
                mergeStrings(list, into: key.name, defaults: defaults)
            }
        case (.numbers, .text(let json)):
            guard let list = parse(json) as? [Double] else { return false }
            defaults.set(list, forKey: key.name)
        case (.secondsByID, .text(let json)):
            guard let seconds = parse(json) as? [String: Double] else { return false }
            for (id, value) in seconds {
                guard let uuid = UUID(uuidString: id), value.isFinite else { continue }
                applied.removedMixes[uuid] = Date(timeIntervalSince1970: value)
            }
        case (.kept, .text(let json)):
            guard let kept = KeptReference.list(json) else { return false }
            if key.name == "downloads.smartPlaylists" { applied.smartPlaylists = kept } else { applied.kept = kept }
        default:
            return false
        }
        return true
    }

    /// Transitions by song or pair join the ones here; the backup's wins for the same song or pair. Kept as
    /// PlaybackSettings keeps them (JSONEncoder's `Data`).
    private static func mergeTransitions(_ incoming: [String: TransitionChoice], into key: String, defaults: UserDefaults) {
        let here = defaults.data(forKey: key).flatMap { try? JSONDecoder().decode([String: TransitionChoice].self, from: $0) } ?? [:]
        let merged = here.merging(incoming) { _, restored in restored }
        if let data = try? JSONEncoder().encode(merged) { defaults.set(data, forKey: key) }
    }

    private static func mergeStrings(_ incoming: [String], into key: String, defaults: UserDefaults) {
        var all = defaults.stringArray(forKey: key) ?? []
        for item in incoming where !all.contains(item) { all.append(item) }
        defaults.set(all, forKey: key)
    }

    /// The gains and the preset they came from go together, as on Windows: readable gains are clamped to ±12 dB in
    /// half-dB steps and kept with their preset (none when they were set by hand; an unknown preset becomes the one the
    /// gains match, if any); gains that can't be read are skipped with their preset; a preset alone brings its gains.
    private static func applyEqualizer(gains: SonglessBackup.SettingValue?, preset: SonglessBackup.SettingValue?,
                                       to defaults: UserDefaults, into applied: inout Applied) {
        var name: String?
        if let preset {
            if case .text(let text) = preset { name = text } else { applied.skipped.append("eq.preset") }
        }
        if let gains {
            guard case .text(let json) = gains, let list = parse(json) as? [Double], list.count == Equalizer.frequencies.count,
                  list.allSatisfy(\.isFinite) else {
                applied.skipped.append("eq.gains")
                return
            }
            let range = Equalizer.range
            let normalized = list.map { min(range.upperBound, max(range.lowerBound, ($0 * 2).rounded() / 2)) }
            var named: Equalizer.Preset?
            if let name {
                named = Equalizer.Preset(rawValue: name) ?? Equalizer.Preset.allCases.first { $0.gains == normalized }
            }
            defaults.set(normalized, forKey: "eq.gains")
            defaults.set(named?.rawValue, forKey: "eq.preset")
        } else if let name, let named = Equalizer.Preset(rawValue: name) {
            defaults.set(named.gains, forKey: "eq.gains")
            defaults.set(named.rawValue, forKey: "eq.preset")
        }
    }

    private static func parse(_ json: String) -> Any? {
        try? JSONSerialization.jsonObject(with: Data(json.utf8))
    }

    /// `{"flow", "flowDefault", "transitions", "pairTransitions", "flowPlaylists"}` into the keys PlaybackSettings reads;
    /// transitions and playlists join the ones here, as the keys of the list do.
    private static func applyLegacyFlow(_ json: String, to defaults: UserDefaults) -> Bool {
        guard let object = parse(json) as? [String: Any] else { return false }
        if let flow = object["flow"] as? Bool { defaults.set(flow, forKey: "playback.flow") }
        for (field, key) in [("flowDefault", "playback.flowDefault"), ("transitions", "playback.transitions"),
                             ("pairTransitions", "playback.pairTransitions")] {
            guard let part = object[field], JSONSerialization.isValidJSONObject(part),
                  let data = try? JSONSerialization.data(withJSONObject: part) else { continue }
            if field == "flowDefault" {
                if let choice = try? JSONDecoder().decode(TransitionChoice.self, from: data) {
                    defaults.set(try? JSONEncoder().encode(choice.asDefault()), forKey: key)
                }
            } else if let incoming = try? JSONDecoder().decode([String: TransitionChoice].self, from: data) {
                mergeTransitions(incoming, into: key, defaults: defaults)
            }
        }
        if let playlists = object["flowPlaylists"] as? [String] { mergeStrings(playlists, into: "playback.flowPlaylists", defaults: defaults) }
        return true
    }
}

extension AppModel {
    /// Reads the settings a restored backup wrote to UserDefaults into the stores that hold them, so they apply now
    /// instead of at the next launch. Only the system's own language (dates, system sheets) waits for the next launch.
    func reloadSettings(_ defaults: UserDefaults = .standard) {
        playback.settings.reload()
        Equalizer.shared.reload()
        let youtube = defaults.object(forKey: "playback.youtubeStandIn") as? Bool ?? true
        if youtubeStandIn != youtube { youtubeStandIn = youtube }
        let soundCloud = defaults.object(forKey: "playback.soundCloudStandIn") as? Bool ?? true
        if soundCloudStandIn != soundCloud { soundCloudStandIn = soundCloud }
        let screen = defaults.integer(forKey: "playback.keepScreenOn")
        if keepScreenOnMinutes != screen { keepScreenOnMinutes = screen }
        let canvas = defaults.object(forKey: "playback.canvas") as? Bool ?? true
        if canvasEnabled != canvas { canvasEnabled = canvas }
        let colored = defaults.object(forKey: "nowPlaying.songColoredProgress") as? Bool ?? true
        if songColoredProgress != colored { songColoredProgress = colored }
        let clean = defaults.object(forKey: "nowPlaying.cleanTitles") as? Bool ?? true
        if cleanTitles != clean { cleanTitles = clean }
        let style = LyricsStyle(rawValue: defaults.string(forKey: "nowPlaying.lyricsStyle") ?? "") ?? .classic
        if lyricsStyle != style { lyricsStyle = style }
        let lockScreen = defaults.bool(forKey: "nowPlaying.lockScreenLyrics")
        if lockScreenLyrics != lockScreen { lockScreenLyrics = lockScreen }
        let withLyrics = defaults.object(forKey: "playback.keepScreenOnWithLyrics") as? Bool ?? true
        if keepScreenOnWithLyrics != withLyrics { keepScreenOnWithLyrics = withLyrics }
        let shown = Set((defaults.stringArray(forKey: "playback.shownOnly") ?? []).compactMap(ProviderID.init(service:)))
        if shownOnly != shown { shownOnly = shown }
        let mainService = MainService.valid(defaults.string(forKey: MainService.mainKey)), onlyMain = defaults.bool(forKey: MainService.onlyKey)
        if mainServiceSaved != mainService { mainServiceSaved = mainService }
        if onlyMainService != onlyMain { onlyMainService = onlyMain }
        let looksUp = defaults.object(forKey: OwnCenter.lookupKey) as? Bool ?? true
        if own.looksUp != looksUp { own.looksUp = looksUp }
        // Its setter hands the limit to the store of played songs.
        let playedLimit = PlayedSongs.savedLimit
        PlayedSongs.savedLimit = playedLimit
        lyricsTools.reload()
        SoundPictureSetting.shared.reload()
        AccentStore.shared.reload()
        autoMode.read()
        systemSearch.read()
        let liked = defaults.bool(forKey: "downloads.liked")
        if downloads.downloadLiked != liked { downloads.downloadLiked = liked }
        let cellular = defaults.bool(forKey: "downloads.cellular")
        if downloads.overCellular != cellular { downloads.overCellular = cellular }
        downloads.smart.restore(defaults)
        let stored = defaults.string(forKey: AppLanguage.defaultsKey) ?? ""
        let choice = AppLanguage.codes.contains(stored) ? stored : ""
        if language != choice { language = choice }
        suggestions.readSwitches()
    }
}
