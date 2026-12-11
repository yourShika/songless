import Foundation
import OpenMusicCore

/// One file with everything Songless keeps on the phone: playlists, history, every play (Stats) and settings. Sign-ins
/// are not in it (they stay in the Keychain), so the file can be kept anywhere without giving access to an account.
/// Windows writes and reads the same file (docs/backup.md).
struct SonglessBackup: Codable {
    /// 2 added `plays` and the settings beyond `playback.*` and `canvas.*`; 1 still restores.
    static let currentVersion = 2

    var version = SonglessBackup.currentVersion
    var created = Date()
    var playlists: [Mix]
    var history: [PlayedTrack]
    /// Every play, oldest first, without whether it is on the hub (that belongs to the device). Nil in version 1.
    var plays: [PlayLog.Play]?
    /// The settings of `BackupService.keys`, by key.
    var settings: [String: SettingValue]

    /// A setting's value. What isn't a bool, a number or a text (Flow's transitions, the equalizer's gains) is JSON in a
    /// text.
    enum SettingValue: Codable, Equatable {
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
        .init("playback.sleepTimerMinutes", .number),
        .init("playback.volume", .number, only: .windows),
        .init("playback.outputDeviceUID", .text, only: .windows),
        .init("playback.youtubeStandIn", .bool),
        .init("playback.soundCloudStandIn", .bool),
        .init("playback.keepScreenOn", .number),
        .init("playback.canvas", .bool),
        .init("playback.flow", .bool),
        .init("playback.flowMarker", .bool),
        .init("playback.flowDefault", .data),
        .init("playback.transitions", .data),
        .init("playback.pairTransitions", .data),
        .init("playback.flowPlaylists", .strings),
        .init("nowPlaying.songColoredProgress", .bool),
        .init("nowPlaying.lyricsStyle", .text),
        .init("eq.on", .bool),
        .init("eq.preset", .text),
        .init("eq.gains", .numbers),
        .init("downloads.liked", .bool),
        .init("downloads.cellular", .bool, only: .iPhone),
        .init("app.language", .text),
        .init("history.clearedAt", .number),
        .init("history.forgotten", .strings),
        .init("mixes.removed", .secondsByID),
        // backup-keys:end
    ]

    /// Where Windows put its Flow settings in version 1 backups (one JSON text); still read.
    static let legacyWindowsFlow = "windows.flowSettings"

    // MARK: Saving

    /// The whole backup as JSON, the way the file is written.
    static func make(from model: AppModel, defaults: UserDefaults = .standard) throws -> Data {
        let plays = model.playLog.plays.map { play in
            var play = play
            play.synced = nil
            return play
        }
        let backup = SonglessBackup(playlists: model.mixes.mixes, history: model.player.recentlyPlayed, plays: plays,
                                    settings: settings(from: defaults))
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

    /// The settings of `keys` that `defaults` holds, as a backup carries them.
    static func settings(from defaults: UserDefaults) -> [String: SonglessBackup.SettingValue] {
        var settings: [String: SonglessBackup.SettingValue] = [:]
        for key in keys where key.only != .windows {
            guard let object = defaults.object(forKey: key.name), let value = settingValue(object, as: key.kind) else { continue }
            settings[key.name] = value
        }
        return settings
    }

    private static func settingValue(_ object: Any, as kind: BackupKey.Kind) -> SonglessBackup.SettingValue? {
        switch kind {
        case .bool:
            return (object as? NSNumber).map { .bool($0.boolValue) }
        case .number:
            return (object as? NSNumber).map { .number($0.doubleValue) }
        case .text:
            return (object as? String).map { .text($0) }
        case .data:
            guard let data = object as? Data, let text = String(data: data, encoding: .utf8) else { return nil }
            return .text(text)
        case .strings, .numbers, .secondsByID:
            guard JSONSerialization.isValidJSONObject(object),
                  let data = try? JSONSerialization.data(withJSONObject: object, options: [.sortedKeys, .withoutEscapingSlashes]),
                  let text = String(data: data, encoding: .utf8) else { return nil }
            return .text(text)
        }
    }

    // MARK: Restoring

    /// What `apply(_:to:)` couldn't write to UserDefaults itself.
    struct Applied {
        /// Keys whose values couldn't be read (left as they were).
        var skipped: [String] = []
        /// The backup's deleted playlists, for `MixStore.mergeRemoved`.
        var removedMixes: [UUID: Date] = [:]
    }

    /// Restores a backup: playlists replace the ones with the same id and join the rest, history and plays join (no
    /// play twice), settings are taken over and read again by the stores that hold them. Returns how many plays joined.
    @discardableResult
    static func restore(_ backup: SonglessBackup, into model: AppModel) -> Int {
        model.mixes.restore(backup.playlists)
        model.player.mergePlays(backup.history)
        let plays = model.playLog.restore(backup.plays ?? [])
        let applied = apply(backup.settings, to: .standard)
        model.mixes.mergeRemoved(applied.removedMixes)
        for key in applied.skipped { diag("backup", "\(key) unreadable, kept") }
        model.reloadSettings()
        diag("backup", "restored \(backup.playlists.count) playlists, \(backup.history.count) history entries, \(plays) new plays, \(backup.settings.count) settings (version \(backup.version))")
        return plays
    }

    /// Writes a backup's settings into `defaults`. Keys that aren't in it keep their values; forgotten history joins
    /// what is here and the later Clear History wins. Windows-only keys are left out.
    static func apply(_ settings: [String: SonglessBackup.SettingValue], to defaults: UserDefaults) -> Applied {
        var applied = Applied()
        // A version 1 Windows backup's Flow settings; the keys of the list, if there too, win.
        if let legacy = settings[legacyWindowsFlow] {
            var read = false
            if case .text(let json) = legacy { read = applyLegacyFlow(json, to: defaults) }
            if !read { applied.skipped.append(legacyWindowsFlow) }
        }
        for key in keys where key.only != .windows {
            guard let value = settings[key.name] else { continue }
            if !apply(value, for: key, to: defaults, into: &applied) { applied.skipped.append(key.name) }
        }
        // The gains and the preset they came from go together: gains without a preset were set by hand.
        if settings["eq.gains"] != nil, !applied.skipped.contains("eq.gains"), settings["eq.preset"] == nil {
            defaults.removeObject(forKey: "eq.preset")
        }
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
            if key.name == "history.clearedAt" {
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
            let readable = key.name == "playback.flowDefault"
                ? (try? JSONDecoder().decode(TransitionChoice.self, from: data)) != nil
                : (try? JSONDecoder().decode([String: TransitionChoice].self, from: data)) != nil
            guard readable else { return false }
            defaults.set(data, forKey: key.name)
        case (.strings, .text(let json)):
            guard let list = parse(json) as? [String] else { return false }
            if key.name == "history.forgotten" {
                var all = defaults.stringArray(forKey: key.name) ?? []
                for id in list where !all.contains(id) { all.append(id) }
                defaults.set(Array(all.suffix(300)), forKey: key.name)
            } else {
                defaults.set(list, forKey: key.name)
            }
        case (.numbers, .text(let json)):
            guard let list = parse(json) as? [Double] else { return false }
            if key.name == "eq.gains", list.count != Equalizer.frequencies.count { return false }
            defaults.set(list, forKey: key.name)
        case (.secondsByID, .text(let json)):
            guard let seconds = parse(json) as? [String: Double] else { return false }
            for (id, value) in seconds {
                guard let uuid = UUID(uuidString: id), value.isFinite else { continue }
                applied.removedMixes[uuid] = Date(timeIntervalSince1970: value)
            }
        default:
            return false
        }
        return true
    }

    private static func parse(_ json: String) -> Any? {
        try? JSONSerialization.jsonObject(with: Data(json.utf8))
    }

    /// `{"flow", "flowDefault", "transitions", "pairTransitions", "flowPlaylists"}` into the keys PlaybackSettings reads.
    private static func applyLegacyFlow(_ json: String, to defaults: UserDefaults) -> Bool {
        guard let object = parse(json) as? [String: Any] else { return false }
        if let flow = object["flow"] as? Bool { defaults.set(flow, forKey: "playback.flow") }
        for (field, key) in [("flowDefault", "playback.flowDefault"), ("transitions", "playback.transitions"),
                             ("pairTransitions", "playback.pairTransitions")] {
            guard let part = object[field], JSONSerialization.isValidJSONObject(part),
                  let data = try? JSONSerialization.data(withJSONObject: part) else { continue }
            let readable = field == "flowDefault"
                ? (try? JSONDecoder().decode(TransitionChoice.self, from: data)) != nil
                : (try? JSONDecoder().decode([String: TransitionChoice].self, from: data)) != nil
            if readable { defaults.set(data, forKey: key) }
        }
        if let playlists = object["flowPlaylists"] as? [String] { defaults.set(playlists, forKey: "playback.flowPlaylists") }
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
        let style = LyricsStyle(rawValue: defaults.string(forKey: "nowPlaying.lyricsStyle") ?? "") ?? .classic
        if lyricsStyle != style { lyricsStyle = style }
        let liked = defaults.bool(forKey: "downloads.liked")
        if downloads.downloadLiked != liked { downloads.downloadLiked = liked }
        let cellular = defaults.bool(forKey: "downloads.cellular")
        if downloads.overCellular != cellular { downloads.overCellular = cellular }
        let stored = defaults.string(forKey: AppLanguage.defaultsKey) ?? ""
        let choice = AppLanguage.codes.contains(stored) ? stored : ""
        if language != choice { language = choice }
    }
}
