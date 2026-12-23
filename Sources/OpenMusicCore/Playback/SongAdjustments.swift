import Foundation

// The player's part of a song's own tempo, its own start and end, and the soft Next. Port:
// windows/src/OpenMusic.Core/Playback/PlayerAdjustments.cs and Contracts/ISongAdjustingEngine.cs.

/// Optional engine feature: a song's own tempo, its own start and end, and the soft Next. Engines that drive another app
/// (Spotify) don't implement it: the tempo isn't offered there, and the controller keeps to the start and end itself.
@MainActor
public protocol SongAdjustingEngine: PlaybackEngine {
    /// Set by `PlayerController`: what the listener set for a song (`.none`: it plays as it always did). Asked whenever
    /// the engine needs it, so it has to be quick.
    var adjustment: (@MainActor (Track) -> SongAdjustment)? { get set }
    /// What `adjustment` says about the song playing now or the next one changed.
    func adjustmentsChanged()
    /// The soft Next is on: the next song is made ready as soon as this one has settled (with the stream `prepareNext`
    /// already looked up, so the service isn't asked anything more).
    var keepsNextReady: Bool { get set }
    /// Next was chosen: `next` fades in while the current song fades out, when it is ready and can start at once. The
    /// controller's load of it then adopts what plays, as after a crossfade; `.finished` isn't sent. False: nothing
    /// happened, Next works as ever.
    func blend(into next: Track, over seconds: TimeInterval) -> Bool
}

/// What the controller knows of it (one value, so that views follow it as one).
struct SongSettings {
    var tempos = SongRecords<SongTempo>()
    var trims = SongRecords<SongTrim>()
    /// Holds for every song without a tempo of its own, until it is reset or the app is closed.
    var sessionTempo = SongTempo.normal
    var softNext = false
}

extension PlayerController {
    /// How long the soft Next takes, seconds.
    public static let softNextSeconds: TimeInterval = 2

    public var tempos: SongRecords<SongTempo> { songSettings.tempos }
    public var trims: SongRecords<SongTrim> { songSettings.trims }

    /// What was saved, at launch. A song changed before it was read keeps the later change. Returns which of the two aren't
    /// as saved then.
    public func addSavedSongRecords(tempos: SongRecords<SongTempo>, trims: SongRecords<SongTrim>) -> (tempos: Bool, trims: Bool) {
        var allTempos = tempos, allTrims = trims
        let newer = (allTempos.merge(songSettings.tempos), allTrims.merge(songSettings.trims))
        setSongRecords(tempos: allTempos, trims: allTrims)
        return newer
    }

    /// Replaces them, as after another device changed them.
    public func setSongRecords(tempos: SongRecords<SongTempo>? = nil, trims: SongRecords<SongTrim>? = nil) {
        if let tempos { songSettings.tempos = tempos }
        if let trims { songSettings.trims = trims }
        adjustmentsDidChange()
    }

    func wireAdjustments(_ engine: any PlaybackEngine) {
        guard let engine = engine as? any SongAdjustingEngine else { return }
        engine.adjustment = { [weak self] in self?.adjustment(of: $0) ?? .none }
        engine.keepsNextReady = songSettings.softNext
    }

    private func adjustment(of track: Track) -> SongAdjustment {
        // In sync every device plays the song as it is.
        if isInSync { return .none }
        let key = track.settingsID
        return SongAdjustment(tempo: songSettings.tempos[key] ?? songSettings.sessionTempo, trim: songSettings.trims[key] ?? .none)
    }

    private func adjusts(_ track: Track?) -> Bool {
        guard let track else { return false }
        return provider(for: track.provider)?.playbackEngine is any SongAdjustingEngine
    }

    func adjustmentsDidChange() {
        for engine in adjustingEngines { engine.adjustmentsChanged() }
        noteOwnEnd(at: currentTime)
        songSettingsChanged()
    }

    private var nowMs: Int64 { Int64((settingsClock.timeIntervalSince1970 * 1000).rounded()) }

    // MARK: Tempo

    /// The song playing now can play at another tempo (not on Spotify Connect, where Spotify's own app plays).
    public var canSetTempo: Bool { !isInSync && adjusts(currentEntry?.track) }

    /// The tempo of the song playing now: the one remembered for it, else the one set for now, which holds for every
    /// song until it is reset or the app is closed.
    public var tempo: SongTempo {
        guard let track = currentEntry?.track, adjusts(track) else { return .normal }
        return adjustment(of: track).tempo
    }

    /// The tempo a song plays at here (Flow's editor plans and plays its preview with it).
    public func tempo(of track: Track) -> SongTempo { adjustment(of: track).tempo }

    /// The tempo set for the song playing now (Tempo & Pitch), 1 at its own: what the listener chose. How fast the position
    /// really moves is `heardRate`.
    public var rate: Double { tempo.rate }

    /// The tempo is remembered for the song playing now.
    public var remembersTempo: Bool {
        guard let track = currentEntry?.track else { return false }
        return songSettings.tempos[track.settingsID] != nil
    }

    /// Plays at `tempo` from now on; for a song whose tempo is remembered, that one changes.
    public func setTempo(_ tempo: SongTempo) {
        guard let track = currentEntry?.track, canSetTempo, tempo != self.tempo else { return }
        if remembersTempo {
            songSettings.tempos.set(tempo, for: track.settingsID, now: nowMs)
            onTemposChanged?(songSettings.tempos)
        } else {
            songSettings.sessionTempo = tempo
        }
        adjustmentsDidChange()
    }

    /// Keeps the current tempo for the song playing now alone (the others are back at their own), or stops doing so (it
    /// then holds for now, as if just set).
    public func rememberTempo(_ remember: Bool) {
        guard let track = currentEntry?.track, canSetTempo, remember != remembersTempo else { return }
        let tempo = tempo
        songSettings.tempos.set(remember ? tempo : nil, for: track.settingsID, now: nowMs)
        songSettings.sessionTempo = remember ? .normal : tempo
        onTemposChanged?(songSettings.tempos)
        adjustmentsDidChange()
    }

    /// One tap back to 1x: for now, and for the song playing now for good. How the pitch was set stays for the next time.
    public func resetTempo() {
        songSettings.sessionTempo = SongTempo(rate: 1, keepPitch: tempo.keepPitch)
        if let track = currentEntry?.track, songSettings.tempos.set(nil, for: track.settingsID, now: nowMs) {
            onTemposChanged?(songSettings.tempos)
        }
        adjustmentsDidChange()
    }

    // MARK: Start and end

    /// The start and end set for a song (its length known or not).
    public func trim(of track: Track) -> SongTrim { songSettings.trims[track.settingsID] ?? .none }

    /// The start and end of the song playing now, as far as they hold for its length.
    public var currentTrim: SongTrim {
        isInSync ? .none : storedTrim
    }

    /// The same also while it plays in sync, where a start and an end rest: what a change goes out from, so the one that
    /// isn't changed stays.
    public var storedTrim: SongTrim {
        guard let track = currentEntry?.track else { return .none }
        return trim(of: track).fitted(to: duration)
    }

    /// Sets a song's start and end; an empty one removes both. False when they are already so.
    @discardableResult
    public func setTrim(_ trim: SongTrim, for track: Track) -> Bool {
        guard songSettings.trims.set(trim.isEmpty ? nil : trim, for: track.settingsID, now: nowMs) else { return false }
        onTrimsChanged?(songSettings.trims)
        adjustmentsDidChange()
        return true
    }

    /// The song playing now starts where it is from now on. It plays on as it is. Returns where it starts now (the end may
    /// be too close for exactly there), nil when nothing changed.
    @discardableResult
    public func startHere() -> TimeInterval? {
        guard let track = currentEntry?.track else { return nil }
        let trim = storedTrim.startingHere(currentTime, length: duration)
        return setTrim(trim, for: track) ? trim.start ?? 0 : nil
    }

    /// The song playing now ends where it is from the next time on. This time it plays on. Returns where it ends now (at
    /// least `SongTrim.minLength` after its start), nil when nothing changed.
    @discardableResult
    public func endHere() -> TimeInterval? {
        guard let track = currentEntry?.track else { return nil }
        let trim = storedTrim.endingHere(currentTime, length: duration)
        return setTrim(trim, for: track) ? trim.end ?? duration : nil
    }

    /// Where the current song starts when it is played from its start, without what the engine knows (Skip Silence).
    var ownStart: TimeInterval { currentTrim.start ?? 0 }

    func noteOwnEnd(at seconds: TimeInterval) {
        pastOwnEnd = currentTrim.end.map { seconds >= $0 - 0.5 } ?? false
    }

    /// An engine that doesn't know about starts and ends is started at the song's own.
    func startPosition(_ engine: any PlaybackEngine, _ track: Track, asked: TimeInterval) -> TimeInterval {
        guard asked <= 0, !(engine is any SongAdjustingEngine) else { return asked }
        return trim(of: track).fitted(to: track.duration).start ?? asked
    }

    /// On such an engine the song is over at its own end, as if it had finished there.
    func reachedOwnEnd(_ seconds: TimeInterval) -> Bool {
        guard state == .playing, !pastOwnEnd, !adjusts(currentEntry?.track), let end = currentTrim.end, seconds >= end,
              !isFromBeforeSeek(seconds) else { return false }
        // Not again for the same song while the next one is still looked for.
        pastOwnEnd = true
        return true
    }

    /// For how long, at most, an engine may go on telling where it was before a jump: Spotify is asked every few seconds only.
    private static let seekSettles: TimeInterval = 8

    /// The song can't be there yet: Spotify still tells where it was before the last jump.
    private func isFromBeforeSeek(_ seconds: TimeInterval) -> Bool {
        guard let sentTo else { return false }
        let since = settingsClock.timeIntervalSince(sentTo.at)
        return (0...Self.seekSettles).contains(since) && seconds > sentTo.position + since + 1.5
    }

    /// How long a song of `length` seconds is listened to from its start to its end.
    func heardLength(_ length: TimeInterval?) -> TimeInterval? {
        let trim = currentTrim
        if trim.isEmpty, rate == 1 { return length }
        return (trim.end ?? length).map { ($0 - (trim.start ?? 0)) / rate }
    }

    // MARK: Soft Next

    /// Next fades the next song in under the one playing, instead of cutting to it. Off: as ever.
    public var softNext: Bool {
        get { songSettings.softNext }
        set {
            guard songSettings.softNext != newValue else { return }
            songSettings.softNext = newValue
            for engine in adjustingEngines { engine.keepsNextReady = newValue }
        }
    }
}

/// One of the two files on disk (speed.json, trim.json), written in the background.
public final class SongRecordStore<Value: Codable & Sendable & Equatable>: Sendable {
    private let file: PlayerFile<SongRecords<Value>>

    public init(url: URL) { file = PlayerFile(url: url, alsoAsBackup: false) }

    public func load() async -> (records: SongRecords<Value>, problem: SafeJSONFile.Problem?) {
        let read = await file.load()
        return (read.value ?? SongRecords(), read.problem)
    }

    public func save(_ records: SongRecords<Value>) { file.save(records) }

    /// Waits for what was asked for so far (tests).
    func flush() { file.flush() }
}
