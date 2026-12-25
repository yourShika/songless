import OpenMusicCore
import SwiftUI

extension AppModel {
    /// The song this iPhone plays (a stand-in counts as the song it stands in for).
    func isPlayingHere(_ track: Track) -> Bool {
        guard hub?.remote == nil, let current = player.current else { return false }
        return DownloadCenter.songID(current) == DownloadCenter.songID(track)
    }

    /// One line of Stream Info.
    struct StreamInfoLine: Identifiable, Equatable {
        let id: String
        let title: String
        let value: String
    }

    /// How the playing song plays, as far as the engine and AVPlayer know. Nothing in it names an address or an
    /// account, so the copied text can go into a bug report. The Windows twin: Services/StreamInfo.cs.
    func streamInfo() async -> [StreamInfoLine] {
        guard let track = player.current else { return [] }
        let engine = player.provider(for: track.provider)?.playbackEngine as? AVPlaybackEngine
        let facts = await engine?.streamFacts(for: track)
        guard player.current?.id == track.id else { return [] }
        var lines: [StreamInfoLine] = []
        func add(_ id: String, _ title: String.LocalizationValue, _ value: String?) {
            if let value { lines.append(StreamInfoLine(id: id, title: String(localized: title, bundle: .app), value: value)) }
        }
        func text(_ key: String.LocalizationValue) -> String { String(localized: key, bundle: .app) }

        let service = PlayingService(track)
        if isOwn(track) { add("match", "Match", ownMatchText(track)) }
        add("service", "Service", (service.standInFor ?? track.provider).displayName)
        if let chosen = service.standInFor {
            add("standin", "Stand-In", text("Playing from \(track.provider.displayName) instead of \(chosen.displayName)"))
        }
        if engine != nil {
            let saved = facts?.isFile == true ? downloads.song(track) : nil
            // One of the listener's own files is where Service says.
            if track.provider != .local { add("from", "Plays From", saved.map { text("Downloaded") + " · " + DownloadsFormat.size($0.bytes) }
                ?? facts.map { text($0.isFile ? "Downloaded" : "Streamed") }) }
            add("codec", "Codec", StreamText.codec(mimeType: facts?.mimeType, fourLetters: facts?.fourLetters) ?? text("Not known"))
            let kbps = own.song(track)?.kbps ?? StreamText.kbps(bitrate: facts?.bitrate, bytes: saved?.bytes, seconds: facts?.duration ?? track.duration)
            add("bitrate", "Bitrate", kbps.map { text("\($0) kbps") } ?? text("Not known"))
            if let rate = facts?.sampleRate {
                let channels = switch facts?.channels { case 1: " · " + text("Mono"); case 2: " · " + text("Stereo"); default: "" }
                let number = (rate / 1000).formatted(.number.precision(.fractionLength(0...1)).locale(locale))
                add("samplerate", "Sample Rate", text("\(number) kHz") + channels)
            }
            add("loudness", "Loudness Adjustment", loudnessText(facts))
        } else {
            add("from", "Plays From", "Spotify Connect")
        }
        add("output", "Output Device", engine == nil ? nil : playback.outputs.currentDevice?.name)
        let eq = Equalizer.shared
        if engine != nil, eq.isOn, let preset = eq.preset {
            add("equalizer", "Equalizer", preset.name)
        } else {
            add("equalizer", "Equalizer", engine != nil && eq.isOn ? text("Custom") : text("Off"))
        }
        if let choice = transition(after: track) {
            add("transitions", "Transitions", transitionName(choice, isOwn: hasOwnTransition(after: track)))
        } else {
            let seconds = Int(playback.settings.crossfadeSeconds.rounded())
            add("transitions", "Transitions", seconds > 0 ? text("Crossfade · \(seconds) s") : text("Off"))
        }
        let trim = player.currentTrim
        add("silence", "Skip Silence", engine == nil ? text("Off") : silenceText(facts, trim))
        add("trim", "Start and End", trim.isEmpty ? nil : trimText(trim))
        add("tempo", "Tempo", player.rate == 1 ? nil : tempoLabel(player.rate))
        return lines
    }

    private func loudnessText(_ facts: StreamFacts?) -> String {
        guard playback.settings.normalizeVolume else { return String(localized: "Sound Check is off", bundle: .app) }
        guard let wanted = StreamText.adjustmentDB(loudnessDB: facts?.loudnessDB),
              let change = StreamText.adjustmentDB(loudnessDB: facts?.loudnessDB, roomDB: facts?.loudnessRoomDB)
        else { return String(localized: "Not known", bundle: .app) }
        let size = abs(change).formatted(.number.precision(.fractionLength(change == 0 ? 0 : 1)).locale(locale))
        let number = (change > 0 ? "+" : change < 0 ? "−" : "") + size
        return change < wanted ? String(localized: "\(number) dB · can't get any louder", bundle: .app)
            : String(localized: "\(number) dB", bundle: .app)
    }

    /// The one into the next song, where the listener picked one or Flow is on; nil when the crossfade setting applies.
    private func transition(after track: Track) -> TransitionChoice? {
        playback.settings.resolvedTransition(from: DownloadCenter.songID(track), to: player.nextEntry.map { DownloadCenter.songID($0.track) },
                                             in: player.currentContext)
    }

    private func hasOwnTransition(after track: Track) -> Bool {
        player.nextEntry.map { playback.settings.transition(from: DownloadCenter.songID(track), to: DownloadCenter.songID($0.track)) != nil } ?? false
    }

    private func clock(_ seconds: TimeInterval) -> String { Duration.seconds(seconds).formatted(.time(pattern: .minuteSecond)) }

    /// The song's own start and end: "0:12 – 3:40".
    private func trimText(_ trim: SongTrim) -> String {
        clock(trim.start ?? 0) + " –" + ((trim.end ?? player.duration).map { " " + clock($0) } ?? "")
    }

    /// On or off, and the part of this song that is heard once its silence was measured. Where the song has its own start
    /// or end, that counts instead.
    private func silenceText(_ facts: StreamFacts?, _ trim: SongTrim) -> String {
        guard playback.settings.skipSilence else { return String(localized: "Off", bundle: .app) }
        guard let info = facts?.silence else { return String(localized: "On", bundle: .app) }
        let start = trim.start == nil ? info.introSkip : nil
        let end = trim.end == nil ? info.endTime(duration: facts?.duration) : nil
        return switch (start, end) {
        case let (start?, end?): String(localized: "On · plays \(clock(start)) to \(clock(end))", bundle: .app)
        case let (start?, nil): String(localized: "On · starts at \(clock(start))", bundle: .app)
        case let (nil, end?): String(localized: "On · ends at \(clock(end))", bundle: .app)
        default: String(localized: "On · nothing to skip", bundle: .app)
        }
    }
}

/// `transitionLine` as a string, to be copied too.
private func transitionName(_ choice: TransitionChoice, isOwn: Bool) -> String {
    let words = choice.wording(isOwn: isOwn)
    let way = words.isCustom ? String(localized: "Custom", bundle: .app) : words.blend?.name ?? words.style?.name
    let name = [words.isOwn ? String(localized: "Your Transition", bundle: .app) : nil, way].compactMap(\.self).joined(separator: " · ")
    if let beats = words.beats { return String(localized: "\(name) · \(beats) beats", bundle: .app) }
    return words.saysAutomaticLength ? String(localized: "\(name) · Automatic Length", bundle: .app) : name
}

private extension TransitionStyle {
    /// `title` as a string.
    var name: String {
        switch self {
        case .auto: String(localized: "Flow (Automatic)", bundle: .app)
        case .blend: String(localized: "Blend", bundle: .app)
        case .filter: String(localized: "Filter Sweep", bundle: .app)
        case .echo: String(localized: "Echo Out", bundle: .app)
        case .cut: String(localized: "Cut on the Beat", bundle: .app)
        case .fade: String(localized: "Crossfade", bundle: .app)
        }
    }
}

private extension FlowBlend {
    /// `title` as a string.
    var name: String {
        switch self {
        case .silk: String(localized: "Silk Blend", bundle: .app)
        case .harmonic: String(localized: "Harmonic Blend", bundle: .app)
        case .bass: String(localized: "Smooth Bass Transfer", bundle: .app)
        case .floating: String(localized: "Floating", bundle: .app)
        case .layered: String(localized: "Layered Blend", bundle: .app)
        case .vocal: String(localized: "Vocal Safe", bundle: .app)
        case .outro: String(localized: "Natural Outro", bundle: .app)
        case .invisible: String(localized: "Invisible", bundle: .app)
        case .bridge: String(localized: "Energy Bridge", bundle: .app)
        case .rhythm: String(localized: "Rhythm Blend", bundle: .app)
        case .separation: String(localized: "Soft Separation", bundle: .app)
        case .ambient: String(localized: "Ambient Blend", bundle: .app)
        }
    }
}

private extension Equalizer.Preset {
    /// `title` as a string.
    var name: String {
        switch self {
        case .flat: String(localized: "Flat", bundle: .app)
        case .bassBoost: String(localized: "Bass Booster", bundle: .app)
        case .bassReducer: String(localized: "Bass Reducer", bundle: .app)
        case .trebleBoost: String(localized: "Treble Booster", bundle: .app)
        case .trebleReducer: String(localized: "Treble Reducer", bundle: .app)
        case .vocal: String(localized: "Vocal Booster", bundle: .app)
        case .loudness: String(localized: "Loudness", bundle: .app)
        case .rock: String(localized: "Rock", bundle: .app)
        case .pop: String(localized: "Pop", bundle: .app)
        case .electronic: String(localized: "Electronic", bundle: .app)
        case .hipHop: String(localized: "Hip-Hop", bundle: .app)
        case .acoustic: String(localized: "Acoustic", bundle: .app)
        case .classical: String(localized: "Classical", bundle: .app)
        case .jazz: String(localized: "Jazz", bundle: .app)
        case .lateNight: String(localized: "Late Night", bundle: .app)
        case .smallSpeakers: String(localized: "Small Speakers", bundle: .app)
        }
    }
}

/// Stream Info: how the playing song plays. Follows the song while it is open.
struct StreamInfoSheet: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @State private var lines: [AppModel.StreamInfoLine] = []

    var body: some View {
        NavigationStack {
            List {
                if let track = model.player.current {
                    Section {
                        VStack(alignment: .leading, spacing: 2) {
                            Text(verbatim: track.displayTitle).font(.headline)
                            Text(verbatim: track.artistLine).font(.subheadline).foregroundStyle(.secondary)
                        }
                        .accessibilityElement(children: .combine)
                    }
                }
                Section {
                    ForEach(lines) { line in
                        LabeledContent {
                            Text(verbatim: line.value).multilineTextAlignment(.trailing)
                        } label: {
                            Text(verbatim: line.title)
                        }
                        .accessibilityElement(children: .combine)
                    }
                }
            }
            .overlay {
                if model.player.current == nil { ContentUnavailableView("Nothing is playing", systemImage: "music.note") }
            }
            .navigationTitle("Stream Info")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .topBarLeading) {
                    Button("Copy", systemImage: "doc.on.doc") { copy() }.disabled(lines.isEmpty)
                }
                ToolbarItem(placement: .confirmationAction) {
                    Button("Done") { dismiss() }
                }
            }
        }
        // The codec and the measured silence arrive a moment after the song starts.
        .task {
            while !Task.isCancelled {
                let now = await model.streamInfo()
                if now != lines { lines = now }
                try? await Task.sleep(for: .seconds(1))
            }
        }
    }

    private func copy() {
        guard let track = model.player.current else { return }
        UIPasteboard.general.string = ([track.displayTitle + " – " + track.artistLine] + lines.map { $0.title + ": " + $0.value })
            .joined(separator: "\n")
        model.show(AppModel.Toast(text: String(localized: "Copied", bundle: .app), symbol: "doc.on.doc"))
    }
}

/// Attached to the root and to Now Playing, like the playlist sheets: it shows on the one in front.
private struct StreamInfoPresenter: ViewModifier {
    let inNowPlaying: Bool
    @Environment(AppModel.self) private var model

    func body(content: Content) -> some View {
        let active = model.isNowPlayingPresented == inNowPlaying
        content.sheet(isPresented: Binding(get: { active && model.isStreamInfoPresented }, set: { if !$0 { model.isStreamInfoPresented = false } })) {
            StreamInfoSheet()
                .sheetToasts(givesWay: true)
                .environment(model)
                .environment(\.locale, model.locale)
                .presentationDetents([.medium, .large])
                .presentationDragIndicator(.visible)
        }
    }
}

extension View {
    func streamInfoSheet(inNowPlaying: Bool = false) -> some View { modifier(StreamInfoPresenter(inNowPlaying: inNowPlaying)) }
}
