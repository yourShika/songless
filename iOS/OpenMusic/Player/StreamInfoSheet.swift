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
        /// Shown instead of `value` where the name only exists as a view's text (a preset, a transition).
        var shown: Text?
    }

    /// How the playing song plays, as far as the engine and AVPlayer know. Nothing in it names an address or an
    /// account, so the copied text can go into a bug report. The Windows twin: Services/StreamInfo.cs.
    func streamInfo() async -> [StreamInfoLine] {
        guard let track = player.current else { return [] }
        let engine = player.provider(for: track.provider)?.playbackEngine as? AVPlaybackEngine
        let facts = await engine?.streamFacts()
        guard player.current?.id == track.id else { return [] }
        var lines: [StreamInfoLine] = []
        func add(_ id: String, _ title: String.LocalizationValue, _ value: String?, shown: Text? = nil) {
            if let value { lines.append(StreamInfoLine(id: id, title: String(localized: title, bundle: .app), value: value, shown: shown)) }
        }
        func text(_ key: String.LocalizationValue) -> String { String(localized: key, bundle: .app) }

        let service = PlayingService(track)
        add("service", "Service", (service.standInFor ?? track.provider).displayName)
        if let chosen = service.standInFor {
            add("standin", "Stand-In", text("Playing from \(track.provider.displayName) instead of \(chosen.displayName)"))
        }
        if engine != nil {
            let saved = facts?.isFile == true ? downloads.song(track) : nil
            add("from", "Plays From", saved.map { text("Downloaded") + " · " + DownloadsFormat.size($0.bytes) }
                ?? facts.map { text($0.isFile ? "Downloaded" : "Streamed") })
            add("codec", "Codec", StreamText.codec(mimeType: facts?.mimeType, fourLetters: facts?.fourLetters) ?? text("Not known"))
            let kbps = StreamText.kbps(bitrate: facts?.bitrate, bytes: saved?.bytes, seconds: facts?.duration ?? track.duration)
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
            add("equalizer", "Equalizer", preset.rawValue, shown: Text(preset.title))
        } else {
            add("equalizer", "Equalizer", engine != nil && eq.isOn ? text("Custom") : text("Off"))
        }
        if let choice = transition(after: track) {
            add("transitions", "Transitions", "\(choice.style.rawValue) \(choice.beats)", shown: transitionLine(choice))
        } else {
            let seconds = Int(playback.settings.crossfadeSeconds.rounded())
            add("transitions", "Transitions", seconds > 0 ? text("Crossfade · \(seconds) s") : text("Off"))
        }
        add("silence", "Skip Silence", engine == nil ? text("Off") : silenceText(facts))
        return lines
    }

    private func loudnessText(_ facts: StreamFacts?) -> String {
        guard playback.settings.normalizeVolume else { return String(localized: "Sound Check is off", bundle: .app) }
        guard let change = StreamText.adjustmentDB(loudnessDB: facts?.loudnessDB) else { return String(localized: "Not known", bundle: .app) }
        let number = abs(change).formatted(.number.precision(.fractionLength(change == 0 ? 0 : 1)).locale(locale))
        return String(localized: "\((change > 0 ? "+" : change < 0 ? "−" : "") + number) dB", bundle: .app)
    }

    /// The one into the next song, where the listener picked one or Flow is on; nil when the crossfade setting applies.
    private func transition(after track: Track) -> TransitionChoice? {
        playback.settings.resolvedTransition(from: DownloadCenter.songID(track), to: player.upNext.first.map { DownloadCenter.songID($0.track) },
                                             in: player.currentContext)
    }

    /// On or off, and the part of this song that is heard once its silence was measured.
    private func silenceText(_ facts: StreamFacts?) -> String {
        guard playback.settings.skipSilence else { return String(localized: "Off", bundle: .app) }
        guard let info = facts?.silence else { return String(localized: "On", bundle: .app) }
        func time(_ seconds: TimeInterval) -> String {
            Duration.seconds(seconds).formatted(.time(pattern: .minuteSecond))
        }
        return switch (info.introSkip, info.endTime(duration: facts?.duration)) {
        case let (start?, end?): String(localized: "On · plays \(time(start)) to \(time(end))", bundle: .app)
        case let (start?, nil): String(localized: "On · starts at \(time(start))", bundle: .app)
        case let (nil, end?): String(localized: "On · ends at \(time(end))", bundle: .app)
        default: String(localized: "On · nothing to skip", bundle: .app)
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
                            (line.shown ?? Text(verbatim: line.value)).multilineTextAlignment(.trailing)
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
                .sheetToasts()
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
