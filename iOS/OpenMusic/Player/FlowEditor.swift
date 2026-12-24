import OpenMusicCore
import SwiftUI

/// Flow's measurements for the songs on a playlist page, and the one transition preview: songs are measured as their
/// rows show up, two at a time.
@MainActor
@Observable
final class FlowLab {
    static let shared = FlowLab()

    private(set) var infos: [String: FlowInfo] = [:]
    private(set) var measuring: Set<String> = []
    private(set) var unmeasurable: Set<String> = []
    let preview = FlowPreview()
    /// The preview's two songs are being fetched; it plays right after.
    private(set) var isLoadingPreview = false
    /// A preview plays or is about to.
    var isPreviewing: Bool { isLoadingPreview || preview.isPlaying }
    @ObservationIgnored private var previewTask: Task<Void, Never>?
    /// When a song's audio last couldn't be had while there was a network (a song without a match on YouTube Music, say):
    /// asked again no sooner than `askAgain` later.
    @ObservationIgnored private var notLoaded: [String: Date] = [:]
    private static let askAgain: TimeInterval = 2 * 60
    @ObservationIgnored private var queue: [Track] = []
    @ObservationIgnored private var running = 0
    /// The editor's two songs as they were found, by song: playing the preview again, with another Flow or another way,
    /// asks no service again. Gone when the editor closes (`forgetStreams`).
    @ObservationIgnored private var streams: [String: PlayableStream] = [:]
    /// The recording that was measured for the editor's songs, by song.
    @ObservationIgnored private var audio: [String: String] = [:]
    /// Songs whose stream can't have filters (HLS): only their volume moves, in playback too.
    private(set) var untappable: Set<String> = []

    func info(_ track: Track) -> FlowInfo? {
        if let known = infos[track.id] { return known }
        return FlowAnalyzer.shared.cached(track)
    }

    /// What another device measured counts for showing even while its beat isn't known well enough here to mix on.
    func shown(_ track: Track) -> FlowInfo? { info(track) ?? FlowAnalyzer.shared.shown(track) }

    /// The song's tempo: the beat at its end, else at its start (only beats Flow trusts).
    func bpm(_ track: Track) -> Double? {
        guard let info = shown(track) else { return nil }
        if let tail = info.tail, tail.isTrusted { return tail.bpm }
        if let intro = info.intro, intro.isTrusted { return intro.bpm }
        return nil
    }

    func request(_ track: Track, model: AppModel) {
        guard shown(track) == nil, !measuring.contains(track.id), !unmeasurable.contains(track.id),
              !queue.contains(where: { $0.id == track.id }),
              notLoaded[track.id].map({ Date().timeIntervalSince($0) >= Self.askAgain }) ?? true else { return }
        queue.append(track)
        pump(model)
    }

    /// The row went off screen before its turn: it isn't measured (scrolling through a long playlist asks nothing for
    /// the songs passed by).
    func cancel(_ track: Track) {
        queue.removeAll { $0.id == track.id }
    }

    private func pump(_ model: AppModel) {
        // YouTube refused this network for a while: measuring waits (the rows ask again when they show up).
        while running < 2, !queue.isEmpty, !YouTubeBotCheck.isPaused {
            let track = queue.removeFirst()
            // A tempo in a list is no reason to ask YouTube for a whole page of songs: a few at a time, the others when the
            // list is looked at again (`YouTubeRequests`). Songs kept on the iPhone are measured from their file.
            if track.provider != .soundcloud, !model.downloads.isDownloaded(track), !PlayedSongs.shared.has(track), !YouTubeRequests.tryExtra(.listBeats) { continue }
            running += 1
            measuring.insert(track.id)
            Task {
                let result = await tryMeasuring(track, model: model)
                measuring.remove(track.id)
                switch result {
                case .measured(let info): infos[track.id] = info
                case .unmeasurable: unmeasurable.insert(track.id)
                // No verdict: the row asks again when it shows up, or the network is back.
                case .notLoaded: notLoaded[track.id] = model.downloads.isOffline || YouTubeBotCheck.isPaused ? nil : Date()
                }
                running -= 1
                pump(model)
            }
        }
    }

    private enum Measurement {
        case measured(FlowInfo)
        /// Its audio is there but can't be measured (it only streams as HLS, or couldn't be decoded).
        case unmeasurable
        /// Its audio wasn't there (offline, the service didn't answer, YouTube's bot-check pause).
        case notLoaded
    }

    private func tryMeasuring(_ track: Track, model: AppModel, detailed: Bool = false) async -> Measurement {
        // What a row measured counts for a transition only where the same copy will play.
        let isSame = !detailed || model.playingCopy(track, exact: true) == model.playingCopy(track, exact: false)
        var known = isSame ? info(track) : nil
        if let known, !detailed || known.isDetailed { return .measured(known) }
        let playable = await model.flowPlayable(track, exact: detailed)
        if detailed { audio[track.id] = playable.map { FlowAnalyzer.key(for: $0.track) } }
        if !isSame, let playable {
            known = FlowAnalyzer.shared.cached(playable.track)
            if let known, known.isDetailed { return .measured(known) }
        }
        guard let found = playable, let stream = await Self.backgroundStream(found) else { return known.map { .measured($0) } ?? .notLoaded }
        if FlowAnalyzer.canMeasure(stream) {
            if let info = await FlowAnalyzer.shared.info(for: found.track, stream: stream, detailed: detailed) { return .measured(info) }
            if known == nil, FlowAnalyzer.shared.wasUnreached(found.track, stream: stream) { return .notLoaded }
        }
        if let known { return .measured(known) }
        // During the pause YouTube hands out no file to measure, which says nothing about the song.
        return YouTubeBotCheck.isPaused ? .notLoaded : .unmeasurable
    }

    /// For the editor: as a transition needs it (`FlowAnalyzer.info`).
    func measure(_ track: Track, model: AppModel) async -> FlowInfo? {
        guard case .measured(let info) = await tryMeasuring(track, model: model, detailed: true) else { return nil }
        infos[track.id] = info
        return info
    }

    /// The recording `measure` took for the song.
    func audioID(of track: Track) -> String { audio[track.id] ?? FlowAnalyzer.key(for: track) }

    /// The waveforms of the song's start and end, for the editor.
    func waveforms(_ track: Track, model: AppModel) async -> FlowWaveforms? {
        // (The editor closed meanwhile: nothing is kept for it.)
        guard let found = await model.flowPlayable(track, exact: true), let stream = await Self.backgroundStream(found), !Task.isCancelled else { return nil }
        keep(stream, for: track)
        guard FlowAnalyzer.canMeasure(stream) else { return nil }
        return await FlowAnalyzer.shared.waveforms(for: found.track, stream: stream)
    }

    /// The song's stream for measuring, looked up as background work: it never takes YouTube's one try during a
    /// bot-check pause (that's the played song's).
    private static func backgroundStream(_ found: (track: Track, engine: AVPlaybackEngine)) async -> PlayableStream? {
        try? await YouTubeBotCheck.$background.withValue(true) { try await found.engine.flowStream(for: found.track) }
    }

    /// The editor opened: the music pauses until it closes (`EditorPause`).
    func editorOpened(_ id: UUID, model: AppModel) {
        let stop: @MainActor () -> Void = { [weak self, weak model] in
            if let self, let model { stopPreview(model: model) }
        }
        model.player.endsPreview = stop
        preview.onEnd = stop
        model.player.editorOpened(id)
    }

    /// Plays the transition from `a` into `b` as `plan` lays it out; music that plays all the same (the listener wanted it, or
    /// a group does) pauses once it starts. One at a time: a new one replaces it, `stopPreview` ends it also while its songs
    /// are still being fetched.
    func startPreview(_ plan: FlowPlan, a: Track, b: Track, model: AppModel, failed: @escaping @MainActor () -> Void) {
        previewTask?.cancel()
        preview.stop()
        isLoadingPreview = true
        model.player.previewAsked()
        previewTask = Task {
            let streams = await previewStreams(a, b, model: model)
            // Stopped or closed meanwhile: whoever did that tidied up.
            guard !Task.isCancelled else { return }
            isLoadingPreview = false
            guard let streams else {
                // An earlier preview may have paused a group's music.
                stopPreview(model: model)
                return failed()
            }
            model.player.previewStarts()
            model.playback.audioSession.isPreviewing = true
            // Only what the deck shows: from where the first song comes into view to where the next one leaves it.
            let shown = TransitionDeck.margin(plan)
            preview.play(plan, a: streams.a, b: streams.b, before: shown, after: shown,
                         tempoA: model.player.tempo(of: a), tempoB: model.player.tempo(of: b))
        }
    }

    private func previewStreams(_ a: Track, _ b: Track, model: AppModel) async -> (a: PlayableStream, b: PlayableStream)? {
        guard let sa = await previewStream(a, model: model), !Task.isCancelled,
              let sb = await previewStream(b, model: model) else { return nil }
        return (sa, sb)
    }

    private func previewStream(_ track: Track, model: AppModel) async -> PlayableStream? {
        if let known = streams[track.id], (known.expiresAt?.timeIntervalSinceNow ?? .infinity) > 60 { return known }
        guard let found = await model.flowPlayable(track, exact: true), !Task.isCancelled,
              let stream = try? await found.engine.flowStream(for: found.track) else { return nil }
        keep(stream, for: track)
        return stream
    }

    private func keep(_ stream: PlayableStream, for track: Track) {
        streams[track.id] = stream
        if VocalReduction.canTap(stream) { untappable.remove(track.id) } else { untappable.insert(track.id) }
    }

    /// The editor closed, or a song of its preview didn't load: looked up anew the next time.
    func forgetStreams() { streams = [:] }

    func stopPreview(model: AppModel) {
        previewTask?.cancel()
        previewTask = nil
        isLoadingPreview = false
        preview.stop()
        model.playback.audioSession.isPreviewing = false
        model.player.previewEnded()
    }
}

/// The Flow switch of a playlist (or album): its songs blend like a mix, and each one shows its tempo and the way
/// into the next.
struct FlowPlaylistToggle: View {
    let context: PlaybackContext
    @Environment(AppModel.self) private var model

    var body: some View {
        let settings = model.playback.settings
        let on = settings.isFlowOn(context)
        Button {
            settings.setFlow(!on, for: context)
        } label: {
            Label {
                on ? Text("Flow On") : Text("Flow")
            } icon: {
                Image(systemName: on ? "wand.and.stars.inverse" : "wand.and.stars")
            }
            .font(.subheadline.weight(.semibold))
        }
        .buttonStyle(.plain)
        .foregroundStyle(on ? Color.songless : .secondaryText)
        .accessibilityValue(on ? Text("On") : Text("Off"))
        .accessibilityHint("Songs of this playlist blend into each other like a mix.")
    }
}

/// Under a song in a Flow playlist: its tempo, and the transition into the next song with a button to edit it.
struct FlowSongLine: View {
    let track: Track
    let next: Track?
    @Environment(AppModel.self) private var model
    @State private var editing = false

    var body: some View {
        let lab = FlowLab.shared
        let settings = model.playback.settings
        HStack(spacing: 10) {
            HStack(spacing: 4) {
                Image(systemName: "metronome")
                if let bpm = lab.bpm(track) {
                    Text("\(Int(bpm.rounded())) BPM").monospacedDigit()
                } else if lab.measuring.contains(track.id) {
                    ProgressView().controlSize(.mini)
                } else if lab.shown(track) != nil {
                    // Measured, and there is none. A song that couldn't be loaded or measured keeps the dash.
                    Text("No steady beat")
                } else {
                    Text("– BPM")
                }
            }
            .foregroundStyle(.secondaryText)
            if let next {
                Spacer(minLength: 0)
                Button { editing = true } label: {
                    let edited = settings.transition(from: track.id, to: next.id) != nil
                    let choice = settings.transition(from: track.id, to: next.id) ?? settings.transition(after: track.id) ?? settings.defaultTransition
                    HStack(spacing: 4) {
                        Image(systemName: edited ? "slider.horizontal.3" : choice.style.symbol)
                        transitionLine(choice)
                        Image(systemName: "chevron.right").font(.caption2.weight(.bold))
                    }
                }
                .buttonStyle(.plain)
                .foregroundStyle(Color.songless)
                .accessibilityLabel(Text("Edit Transition"))
            }
        }
        .font(.caption.weight(.medium))
        .lineLimit(1)
        .onAppear { lab.request(track, model: model) }
        .onDisappear { lab.cancel(track) }
        .onChange(of: model.downloads.isOffline) { _, offline in
            if !offline { lab.request(track, model: model) }
        }
        .sheet(isPresented: $editing) {
            if let next { TransitionEditor(a: track, b: next).sheetToasts() }
        }
    }
}

/// Edits the transition from one song into the next, laid out like a DJ deck: the ending song's waveform above, the
/// next one's below, the stretch they play together as a box with the volume and EQ curves in it and the preview
/// button in its middle. Drag a song to move it, the box's right edge to change the length.
///
/// Flow Classic and Flow Experimental are both here, whichever is on: it opens with the one these songs would play with now,
/// each keeps what was changed in it while the editor is open, and what is saved plays as it was heard here.
struct TransitionEditor: View {
    let a: Track
    let b: Track
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    /// The Flow that is shown, and what is picked for each of the two.
    @State private var version = FlowVersion.classic
    @State private var choice = TransitionChoice()
    @State private var gentle = TransitionChoice()
    /// Flow Experimental's way, once one is picked (Another Variant, a song moved); nil: the one it would play.
    @State private var way: FlowBlend?
    /// What is kept for the two songs, and how the editor opened.
    @State private var saved: TransitionChoice?
    @State private var opened: Picked?
    /// The ways each Flow played last when the editor opened: it shows what would play now.
    @State private var recent: (blends: [FlowBlend]?, ways: [FlowRecipe]?)
    @State private var planned = PlanMemory()
    @State private var showsWhy = false
    @State private var infoA: FlowInfo?
    @State private var infoB: FlowInfo?
    @State private var wavesA: FlowWaveforms?
    @State private var wavesB: FlowWaveforms?
    @State private var loading = true
    @State private var previewFailed = false
    /// The page under the deck; the deck shows its curves.
    @State private var page: TransitionPage? = .volume
    /// The page whose curves are being drawn by hand in the deck (Customize).
    @State private var editing: TransitionPage?
    @State private var restart: Task<Void, Never>?
    /// This editor, for the music it pauses.
    @State private var id = UUID()
    /// Cancel with changes not saved: asked before they go.
    @State private var askDiscard = false
    /// The pages under the deck grow with the text size (larger text was cut off at a fixed height).
    @ScaledMetric(relativeTo: .footnote) private var pagesHeight: CGFloat = 440

    var body: some View {
        let plan = currentPlan
        VStack(spacing: 0) {
            topBar
            ScrollView {
                VStack(spacing: 0) {
                    versionPicker
                        .padding(.horizontal, 18)
                        .padding(.vertical, 8)
                    SongHeader(track: a, bpm: FlowLab.shared.bpm(a), unmatched: tempoUnmatched)
                        .padding(.horizontal, 18)
                        .padding(.top, 8)
                    Group {
                        if let plan {
                            TransitionDeck(plan: plan, wavesA: wavesA, wavesB: wavesB, infoA: infoA, infoB: infoB,
                                           choice: version == .classic ? $choice : movedGently, layer: version == .classic ? page ?? .volume : .volume,
                                           editing: editing, preview: FlowLab.shared.preview, rateA: rates.a, picksLength: version == .classic)
                        } else if loading {
                            VStack(spacing: 10) {
                                ProgressView()
                                Text("Measuring the beat…").font(.footnote).foregroundStyle(.secondaryText)
                            }
                        } else {
                            Text("These two songs can't be measured right now (offline, or the service didn't give the audio).")
                                .font(.footnote).foregroundStyle(.secondaryText).multilineTextAlignment(.center).padding(.horizontal, 30)
                        }
                    }
                    .frame(height: 330)
                    .padding(.vertical, 14)
                    SongHeader(track: b, bpm: FlowLab.shared.bpm(b), unmatched: tempoUnmatched)
                        .padding(.horizontal, 18)
                    if previewFailed {
                        Text("Couldn't load the songs for the preview.").font(.caption).foregroundStyle(.red).padding(.top, 8)
                    }
                    if let plan {
                        actions(plan).padding(.top, 20)
                        WayCard(plan: plan, a: a, b: b, rateA: rates.a).padding(.horizontal, 18).padding(.top, 20)
                        if !plan.reasons.isEmpty { why(plan.reasons).padding(.horizontal, 18).padding(.top, 14) }
                    }
                    // Lengths in beats and the parts to pick by hand are Flow Classic's.
                    if version == .classic {
                        presets.padding(.top, 26)
                        pages(plan).padding(.top, 22)
                    }
                }
                .padding(.bottom, 30)
            }
            .scrollBounceBehavior(.basedOnSize)
            // Drawing curves: the finger moves the points, not the page.
            .scrollDisabled(editing != nil)
        }
        .background(Color(white: 0.07).ignoresSafeArea())
        .preferredColorScheme(.dark)
        // Swiping it away would lose the changes too.
        .interactiveDismissDisabled(edited)
        .confirmationDialog("Discard your changes to this transition?", isPresented: $askDiscard, titleVisibility: .visible) {
            Button("Discard", role: .destructive) { dismiss() }
        }
        .onAppear {
            // First what plays now, which the pause changes: a running transition ends with it.
            if opened == nil {
                open()
                model.transitionEditorOpens()
            }
            FlowLab.shared.editorOpened(id, model: model)
        }
        .background(ClosedWatch { [id = id, model = model] in model.player.editorClosed(id) })
        .task { await load() }
        // (Also when something only covers it: the preview stops, the music stays paused.)
        .onDisappear {
            restart?.cancel()
            FlowLab.shared.stopPreview(model: model)
            FlowLab.shared.forgetStreams()
        }
        // A changed transition plays again from its start, as it now is.
        .onChange(of: picked) { restartPreview() }
        .onChange(of: FlowLab.shared.preview.hasFailed) { _, failed in
            // Found, but it didn't load: the next try looks the songs up anew.
            guard failed else { return }
            previewFailed = true
            FlowLab.shared.forgetStreams()
            FlowLab.shared.stopPreview(model: model)
        }
    }

    // MARK: Parts

    private var versionPicker: some View {
        Picker("Flow Version", selection: Binding(get: { version }, set: { version = $0; editing = nil })) {
            // Names, the same in every language, as in Settings.
            Text(verbatim: "Classic").tag(FlowVersion.classic)
            Text(verbatim: "Experimental").tag(FlowVersion.experimental)
        }
        .pickerStyle(.segmented)
        .labelsHidden()
        .accessibilityLabel(Text("Flow Version"))
    }

    /// Under the songs: the preview once more, and Flow Experimental's other ways. Under each other where the text is large.
    private func actions(_ plan: FlowPlan) -> some View {
        let ways = version == .experimental ? variants : []
        return VStack(spacing: 8) {
            ViewThatFits(in: .horizontal) {
                HStack(spacing: 10) { buttons(plan, ways) }
                VStack(spacing: 10) { buttons(plan, ways) }
            }
            if version == .experimental {
                Group {
                    if ways.count < 2 {
                        Text("Flow found no other way that suits these songs.")
                    } else if let i = ways.firstIndex(where: { $0.score?.blend == plan.score?.blend }) {
                        Text("Variant \(i + 1) of \(ways.count)").monospacedDigit()
                    }
                }
                .font(.footnote).foregroundStyle(.secondaryText).multilineTextAlignment(.center)
            }
        }
        .frame(maxWidth: .infinity)
        .padding(.horizontal, 18)
    }

    @ViewBuilder
    private func buttons(_ plan: FlowPlan, _ ways: [FlowPlan]) -> some View {
        action("Play Again", "arrow.counterclockwise") { playAgain(plan) }
        if version == .experimental {
            action("Another Variant", "shuffle") { nextVariant(after: plan, of: ways) }
                .disabled(ways.count < 2)
                .opacity(ways.count < 2 ? 0.45 : 1)
        }
    }

    private func action(_ title: LocalizedStringKey, _ symbol: String, _ act: @escaping () -> Void) -> some View {
        Button(action: act) {
            // (May wrap: with the largest text one of them is wider than the page.)
            Label(title, systemImage: symbol).font(.subheadline.weight(.semibold))
                .multilineTextAlignment(.center)
                .padding(.horizontal, 16)
                .padding(.vertical, 8)
                .frame(minHeight: 44)
                .background(Color.white.opacity(0.1), in: .capsule)
        }
        .buttonStyle(.plain)
    }

    private func why(_ reasons: [FlowReason]) -> some View {
        DisclosureGroup(isExpanded: $showsWhy) {
            VStack(alignment: .leading, spacing: 8) {
                ForEach(reasons, id: \.self) { reason in
                    HStack(alignment: .firstTextBaseline, spacing: 8) {
                        Text(verbatim: "·").accessibilityHidden(true)
                        Text(reason.text)
                    }
                }
            }
            .font(.footnote).foregroundStyle(.secondaryText)
            .frame(maxWidth: .infinity, alignment: .leading)
            .padding(.top, 10)
        } label: {
            Text("Why This Transition").font(.subheadline.weight(.semibold)).foregroundStyle(.white)
        }
        .tint(.white)
        .padding(.horizontal, 18)
        .padding(.vertical, 14)
        .background(Color.white.opacity(0.075), in: .rect(cornerRadius: 22))
    }

    private var topBar: some View {
        let settings = model.playback.settings
        return HStack(spacing: 12) {
            Button { if edited { askDiscard = true } else { dismiss() } } label: {
                Image(systemName: "xmark").font(.system(size: 17, weight: .semibold)).frame(width: 44, height: 44)
            }
            .buttonStyle(.plain)
            .background(Color.white.opacity(0.08), in: .circle)
            .accessibilityLabel(Text("Cancel"))
            Spacer()
            if let plan = currentPlan {
                let playing = FlowLab.shared.isPreviewing
                // Until the first sound: fetching the songs, then getting both players ready.
                let starting = FlowLab.shared.isLoadingPreview || FlowLab.shared.preview.isStarting
                Button { togglePreview(plan) } label: {
                    Image(systemName: playing ? "stop.fill" : "play.fill")
                        .font(.system(size: 16, weight: .bold))
                        .contentTransition(.symbolEffect(.replace))
                        .opacity(starting ? 0 : 1)
                        .overlay { if starting { ProgressView().tint(.black) } }
                        .frame(width: 44, height: 44)
                        .foregroundStyle(playing ? Color.black : .white)
                        .background(playing ? Color.songless : Color.white.opacity(0.08), in: .circle)
                }
                .buttonStyle(.plain)
                .accessibilityLabel(playing ? Text("Stop Preview") : Text("Preview Transition"))
                .accessibilityValue(starting ? String(localized: "Loading", bundle: .app) : "")
            }
            Menu {
                Button("Reset Positions", systemImage: "arrow.uturn.backward") {
                    withAnimation(.snappy) {
                        if version == .classic { choice.outShift = 0; choice.inShift = 0 } else { gentle.outShift = 0; gentle.inShift = 0 }
                    }
                }
                .disabled(current.outShift == 0 && current.inShift == 0)
                Button("Back to Automatic", systemImage: "wand.and.stars", role: .destructive) {
                    settings.setTransition(nil, from: songA, to: songB)
                    dismiss()
                }
                .disabled(settings.transition(from: songA, to: songB) == nil)
            } label: {
                Image(systemName: "ellipsis").font(.system(size: 17, weight: .semibold)).frame(width: 44, height: 44)
                    .background(Color.white.opacity(0.08), in: .circle)
            }
            .buttonStyle(.plain)
            .accessibilityLabel("More Options")
            Button {
                settings.setTransition(kept, from: songA, to: songB)
                dismiss()
            } label: {
                Text("Save").font(.body.weight(.semibold)).padding(.horizontal, 22).frame(height: 44)
            }
            .buttonStyle(.plain)
            .foregroundStyle(changed ? Color.black : .secondaryText)
            .background(changed ? Color.songless : Color.white.opacity(0.08), in: .capsule)
            .disabled(!changed)
        }
        .padding(.horizontal, 18)
        .padding(.top, 14)
        .padding(.bottom, 6)
    }

    private var presets: some View {
        VStack(spacing: 12) {
            HStack(spacing: 12) {
                Rectangle().fill(Color.white.opacity(0.12)).frame(height: 1)
                Text("Presets").font(.subheadline).foregroundStyle(.secondaryText).fixedSize()
                Rectangle().fill(Color.white.opacity(0.12)).frame(height: 1)
            }
            .padding(.horizontal, 18)
            ScrollView(.horizontal, showsIndicators: false) {
                HStack(spacing: 10) {
                    if choice.mix != nil {
                        HStack(spacing: 7) {
                            Image(systemName: "slider.horizontal.3").font(.subheadline.weight(.semibold))
                            Text("Custom").font(.body.weight(.medium))
                        }
                        .padding(.horizontal, 18)
                        .frame(height: 48)
                        .foregroundStyle(Color.black)
                        .background(Color.white, in: .rect(cornerRadius: 12))
                        .accessibilityAddTraits(.isSelected)
                    }
                    ForEach(TransitionStyle.allCases, id: \.self) { style in
                        let picked = choice.style == style && choice.mix == nil
                        Button {
                            withAnimation(.snappy) {
                                choice.style = style
                                choice.mix = nil
                                // Flow (Automatic) picks the length too; another preset keeps the length as it is.
                                if style == .auto { choice.beats = TransitionChoice.automaticBeats }
                            }
                        } label: {
                            HStack(spacing: 7) {
                                if style == .auto || picked { Image(systemName: style.symbol).font(.subheadline.weight(.semibold)) }
                                Text(style.title).font(.body.weight(.medium))
                            }
                            .padding(.horizontal, 18)
                            .frame(height: 48)
                            .foregroundStyle(picked ? Color.black : .white)
                            .background(picked ? Color.white : Color.white.opacity(0.1), in: .rect(cornerRadius: 12))
                        }
                        .buttonStyle(.plain)
                        .accessibilityAddTraits(picked ? .isSelected : [])
                    }
                }
                .padding(.horizontal, 18)
            }
            (choice.mix == nil ? Text(choice.style.detail) : Text("Your own mix of volume, EQ, filter and effect.")).font(.footnote).foregroundStyle(.secondaryText)
                .frame(maxWidth: .infinity, alignment: .leading).padding(.horizontal, 18)
        }
    }

    /// The parts of the transition as pages to swipe through, each a list of ways to do it.
    private func pages(_ plan: FlowPlan?) -> some View {
        let mix = choice.mix ?? plan?.mix ?? .of(choice.style)
        let locked = choice.style == .cut && choice.mix == nil
        return VStack(spacing: 14) {
            ScrollView(.horizontal) {
                LazyHStack(spacing: 10) {
                    ForEach(TransitionPage.allCases, id: \.self) { p in
                        Group {
                            switch p {
                            case .volume:
                                MixCard(color: TransitionDeck.volumeColor, title: Text("Volume"), options: TransitionMix.Volume.allCases,
                                        selected: mix.volume, locked: locked, label: \.title,
                                        custom: mix.customVolume != nil, editing: editing == .volume,
                                        customize: { customize(.volume, plan) }, done: { finishEditing() }) { v in
                                    set(mix) { $0.volume = v; $0.customVolume = nil }
                                }
                            case .eq:
                                MixCard(color: TransitionDeck.eqColor, title: Text("EQ"), options: TransitionMix.EQ.allCases,
                                        selected: mix.eq, locked: locked, label: \.title,
                                        custom: mix.customEQ != nil, editing: editing == .eq,
                                        customize: { customize(.eq, plan) }, done: { finishEditing() }) { v in
                                    set(mix) { $0.eq = v; $0.customEQ = nil }
                                }
                            case .filter:
                                MixCard(color: TransitionDeck.filterColor, title: Text("Filter"), options: TransitionMix.Filter.allCases,
                                        selected: mix.filter, locked: locked, label: \.title,
                                        custom: mix.customFilter != nil, editing: editing == .filter,
                                        customize: { customize(.filter, plan) }, done: { finishEditing() }) { v in
                                    set(mix) { $0.filter = v; $0.customFilter = nil }
                                }
                            case .effect:
                                MixCard(color: TransitionDeck.effectColor, title: Text("Effect"), options: TransitionMix.Effect.allCases,
                                        selected: mix.effect, locked: locked, label: \.title) { v in set(mix) { $0.effect = v } }
                            case .timing:
                                timingCard(plan)
                            }
                        }
                        .containerRelativeFrame(.horizontal) { width, _ in width - 44 }
                        .id(p)
                    }
                }
                .scrollTargetLayout()
            }
            .scrollTargetBehavior(.viewAligned)
            .scrollPosition(id: $page)
            .scrollDisabled(editing != nil)
            .contentMargins(.horizontal, 22, for: .scrollContent)
            .scrollIndicators(.hidden)
            .frame(height: min(max(440, pagesHeight), 900))
            HStack(spacing: 9) {
                ForEach(TransitionPage.allCases, id: \.self) { p in
                    Circle().fill(Color.white.opacity((page ?? .volume) == p ? 0.95 : 0.3)).frame(width: 8, height: 8)
                        .onTapGesture { withAnimation(.snappy) { page = p } }
                }
            }
            .accessibilityHidden(true)
        }
    }

    /// A part changed: the transition is kept part by part from now on (Custom).
    private func set(_ current: TransitionMix, _ change: (inout TransitionMix) -> Void) {
        var mix = current
        change(&mix)
        withAnimation(.snappy) {
            if choice.style == .auto { choice.style = .blend }
            choice.mix = mix
            editing = nil
        }
    }

    /// Customize: the page's curves become points to drag in the deck, starting from what the preset does.
    private func customize(_ part: TransitionPage, _ plan: FlowPlan?) {
        guard let plan, let key = TransitionDeck.curveKey(part) else { return }
        var mix = choice.mix ?? plan.mix
        if mix[keyPath: key] == nil {
            let level: (FlowLayers) -> (Double, Double) = switch part {
            case .eq: { (Double(TransitionDeck.eqLevel($0.eqA)), Double(TransitionDeck.eqLevel($0.eqB))) }
            case .filter: { (Double(TransitionDeck.eqLevel($0.filterA)), Double(TransitionDeck.eqLevel($0.filterB))) }
            default: { (Double($0.volumeA), Double($0.volumeB)) }
            }
            mix[keyPath: key] = CurvePair(a: .sampled { level(plan.layers(at: $0 * plan.length)).0 },
                                          b: .sampled { level(plan.layers(at: $0 * plan.length)).1 })
        }
        withAnimation(.snappy) {
            if choice.style == .auto { choice.style = .blend }
            choice.mix = mix
            page = part
            editing = part
        }
    }

    private func finishEditing() {
        withAnimation(.snappy) { editing = nil }
    }

    private func timingCard(_ plan: FlowPlan?) -> some View {
        VStack(alignment: .leading, spacing: 0) {
            CardTitle(color: .white, title: Text("Timing"))
            VStack(spacing: 0) {
                DetailRow(color: .white, title: Text("Length")) {
                    Menu {
                        Picker("Length", selection: Binding(get: { max(TransitionChoice.automaticBeats, choice.beats) },
                                                            set: { choice.beats = $0 })) {
                            ForEach(TransitionChoice.lengthOptions, id: \.self) { beats in
                                lengthTitle(beats).tag(beats)
                            }
                        }
                    } label: {
                        HStack(spacing: 6) {
                            Self.lengthLine(choice, plan: plan, noBeat: infoA?.tail?.isTrusted != true, rateA: rates.a)
                            Image(systemName: "chevron.down").font(.caption.weight(.semibold))
                        }
                    }
                    .disabled(choice.style == .cut)
                }
                DetailRow(color: .songless, title: Text("Tempo")) {
                    if let plan, abs(plan.rate / rates.b - 1) > 0.0005 {
                        Text("Matched, next song \(String(format: "%+.1f %%", (plan.rate / rates.b - 1) * 100))")
                    } else if tempoUnmatched {
                        Text("Too far apart to match")
                    } else {
                        Text("Same tempo")
                    }
                }
                Text("Drag a song sideways to move it, the right edge of the box to change how long they play together.")
                    .font(.footnote).foregroundStyle(.secondaryText)
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .padding(.top, 14)
                if choice.isAutomaticLength, choice.style != .cut {
                    Text("Flow picks how many beats each transition takes, to fit the two songs.")
                        .font(.footnote).foregroundStyle(.secondaryText)
                        .frame(maxWidth: .infinity, alignment: .leading)
                        .padding(.top, 8)
                }
            }
            .padding(.horizontal, 18)
            Spacer(minLength: 0)
        }
        .frame(maxHeight: .infinity, alignment: .top)
        .background(Color.white.opacity(0.075), in: .rect(cornerRadius: 22))
    }

    // MARK: State

    /// What was picked in the editor, for both Flows.
    private struct Picked: Equatable {
        var version: FlowVersion
        var choice: TransitionChoice
        var gentle: TransitionChoice
        var way: FlowBlend?
    }

    private var picked: Picked { Picked(version: version, choice: choice, gentle: gentle, way: way) }
    /// Something was changed since the editor opened: asked before it goes.
    private var edited: Bool { opened.map { $0 != picked } ?? false }
    /// There is something to save: what would be kept isn't kept yet.
    private var changed: Bool { saved != kept }

    private var current: TransitionChoice { version == .classic ? choice : gentle }

    /// What Save keeps: these songs go together this way again, whichever Flow is on.
    private var kept: TransitionChoice {
        var kept = currentPlan?.kept(current) ?? current
        // (A plain fade where nothing could be timed says nothing about whose it is.)
        kept.version = version
        if version == .experimental, kept.blend == nil { kept.blend = way }
        return kept
    }

    /// The songs as their transitions are kept: a stand-in counts as the song it stands for, as in playback.
    private var songA: String { DownloadCenter.songID(a) }
    private var songB: String { DownloadCenter.songID(b) }

    /// The tempos the two songs play at here.
    private var rates: (a: Double, b: Double) { (model.player.tempo(of: a).rate, model.player.tempo(of: b).rate) }

    /// A song moved with Flow Experimental: the way that is shown stays the one that is shown.
    private var movedGently: Binding<TransitionChoice> {
        Binding(get: { gentle }, set: { moved in
            if way == nil { way = currentPlan?.score?.blend }
            gentle = moved
        })
    }

    private var tempoUnmatched: Bool {
        guard let x = FlowLab.shared.bpm(a), let y = FlowLab.shared.bpm(b) else { return false }
        let ratios = [0.5, 1, 2].map { x * rates.a / (y * rates.b * $0) }
        return ratios.allSatisfy { abs($0 - 1) > FlowPlanner.maxBend }
    }

    /// The plans for what is picked, kept while nothing they are made from changes: the page asks for them several times each
    /// time it is drawn.
    private final class PlanMemory {
        struct Asked: Equatable {
            var a: FlowInfo, b: FlowInfo
            var end: TimeInterval
            var choice: TransitionChoice
            var way: FlowBlend?, saved: FlowBlend?
            /// Nil: Flow Classic.
            var taste: FlowTaste?
            var blends: [FlowBlend]?, ways: [FlowRecipe]?
            var effects: Bool
            var rateA: Double, rateB: Double
        }

        private var asked: Asked?
        private var answer: (plan: FlowPlan?, variants: [FlowPlan]) = (nil, [])

        func plans(_ new: Asked) -> (plan: FlowPlan?, variants: [FlowPlan]) {
            if new != asked {
                answer = Self.make(new)
                asked = new
            }
            return answer
        }

        private static func make(_ q: Asked) -> (plan: FlowPlan?, variants: [FlowPlan]) {
            var choice = q.choice
            choice.blend = q.way
            let variants = q.taste.map {
                FlowPlanner.variants(a: q.a, b: q.b, aEnd: q.end, choice: choice, effects: q.effects, rateA: q.rateA, rateB: q.rateB, taste: $0)
            } ?? []
            // A way just picked is its variant; the one that is kept, or none, is asked for as playback asks.
            if let way = q.way, way != q.saved, let variant = variants.first(where: { $0.score?.blend == way }) { return (variant, variants) }
            let plan = FlowPlanner.plan(a: q.a, b: q.b, aEnd: q.end, choice: choice, effects: q.effects, rateA: q.rateA, rateB: q.rateB,
                                        recent: q.ways, taste: q.taste, recentBlends: q.blends)
                // No beat to time it by: a plain fade over the last seconds, as in playback.
                ?? FlowPlanner.fallbackFade(aEnd: q.end, earliest: 0, inStart: q.b.lead, rateA: q.rateA, rateB: q.rateB)
            return (plan, variants)
        }
    }

    private var currentPlan: FlowPlan? { plans?.plan }
    private var variants: [FlowPlan] { plans?.variants ?? [] }

    private var plans: (plan: FlowPlan?, variants: [FlowPlan])? {
        guard let infoA, let infoB else { return nil }
        let whole = infoA.length ?? a.duration ?? 0
        guard whole > 0 else { return nil }
        // (Skip Silence: where its long quiet ending starts, as in playback.)
        let quiet = model.playback.settings.skipSilence ? SilenceAnalyzer.shared.cached(for: a, audioID: FlowLab.shared.audioID(of: a))?.endTime(duration: whole) : nil
        let end = model.player.trim(of: a).fitted(to: whole).end ?? min(whole, quiet ?? whole)
        let gently = version == .experimental, lab = FlowLab.shared
        // Left to Flow as it is: only then it varies its ways (`FlowVariety`).
        let varies = current.style == .auto && current.mix == nil && current.outShift == 0 && current.inShift == 0 && current.isAutomaticLength
        // (With Reduce Vocals, or a stream that can't have filters, only the volumes move, as in playback. Flow Classic's
        // parts are drawn as they are picked, as ever.)
        let effects = !gently || (VocalReduction.shared.amount == 0 && !lab.untappable.contains(a.id) && !lab.untappable.contains(b.id))
        return planned.plans(PlanMemory.Asked(a: infoA, b: infoB, end: end, choice: current, way: gently ? way : nil, saved: gently ? saved?.blend : nil,
                                              taste: gently ? model.playback.settings.flowTaste : nil, blends: gently && varies ? recent.blends : nil,
                                              ways: !gently && varies ? recent.ways : nil,
                                              effects: effects, rateA: rates.a, rateB: rates.b))
    }

    /// Opens with what the two songs would play with now.
    private func open() {
        let settings = model.playback.settings
        let own = settings.transition(from: songA, to: songB)
        let pickedBefore = own ?? settings.transition(after: songA)
        let start = pickedBefore ?? settings.defaultTransition
        // (A style or parts someone picked play as Flow Classic has them, whichever Flow is on.)
        let gently = settings.taste(for: start) != nil && start.style == .auto && start.mix == nil
        version = gently ? .experimental : .classic
        way = gently ? start.blend : nil
        gentle = gently ? start : TransitionChoice()
        choice = gently && (pickedBefore == nil || start.version == .experimental) ? settings.flowDefault : start
        // (Which Flow, and which way, stand on their own here.)
        gentle.version = nil; gentle.blend = nil
        choice.version = nil; choice.blend = nil
        // What was kept before there were two plays as the one that is on.
        saved = own.map { own in
            var own = own
            own.version = version
            if version == .classic { own.blend = nil }
            return own
        }
        opened = picked
        let repeating = RepeatTransition.isRepeat(a.id, b.id)
        recent = (FlowVariety.shared.blends(for: start, repeating: repeating), FlowVariety.shared.recent(for: start, repeating: repeating))
        // It is playing right now: what it was picked from, not what comes after it.
        if let mark = FlowMarker.shared.mark, mark.begun, mark.trackID == a.id, mark.nextID == b.id {
            if mark.blend != nil { recent.blends = recent.blends?.dropLast() } else if mark.recipe != nil { recent.ways = recent.ways?.dropLast() }
        }
    }

    private func load() async {
        let lab = FlowLab.shared
        async let ia = lab.measure(a, model: model)
        async let ib = lab.measure(b, model: model)
        // As in playback: up to the first song's own end, from the next one's own start.
        let (measuredA, measuredB) = await (ia, ib)
        infoA = measuredA?.ending(at: model.player.trim(of: a).fitted(to: measuredA?.length ?? a.duration).end
            ?? LoopedUploads.shared.pass(of: lab.audioID(of: a)))
        infoB = measuredB?.starting(at: model.player.trim(of: b).fitted(to: measuredB?.length ?? b.duration).start)
        // Two voices are kept apart, when the lyrics are here.
        infoA?.sung = SungLine.of(model.cachedLyrics(a) ?? nil)
        infoB?.sung = SungLine.of(model.cachedLyrics(b) ?? nil)
        loading = false
        async let wa = lab.waveforms(a, model: model)
        async let wb = lab.waveforms(b, model: model)
        let (fa, fb) = await (wa, wb)
        withAnimation(.easeOut(duration: 0.35)) { wavesA = fa; wavesB = fb }
    }

    private func togglePreview(_ plan: FlowPlan) {
        let lab = FlowLab.shared
        restart?.cancel()
        if lab.isPreviewing { lab.stopPreview(model: model); return }
        playAgain(plan)
    }

    /// From the start of the preview, with the songs already found.
    private func playAgain(_ plan: FlowPlan) {
        restart?.cancel()
        previewFailed = false
        FlowLab.shared.startPreview(plan, a: a, b: b, model: model) { previewFailed = true }
    }

    /// The next best way after the one that is shown; after the last one the best again.
    private func nextVariant(after plan: FlowPlan, of ways: [FlowPlan]) {
        guard ways.count > 1 else { return }
        let shown = ways.firstIndex { $0.score?.blend == plan.score?.blend } ?? -1
        withAnimation(.snappy) { way = ways[(shown + 1) % ways.count].score?.blend }
    }

    /// While the preview plays, a change starts it over (once the change has settled, so dragging a point doesn't
    /// restart it at every step).
    private func restartPreview() {
        guard FlowLab.shared.isPreviewing else { return }
        restart?.cancel()
        restart = Task {
            try? await Task.sleep(for: .milliseconds(350))
            guard !Task.isCancelled, FlowLab.shared.isPreviewing, let plan = currentPlan else { return }
            playAgain(plan)
        }
    }
}

/// Tells once the page it lies in is really gone. SwiftUI's `onDisappear` also runs when another page only covers it.
private struct ClosedWatch: UIViewControllerRepresentable {
    let closed: () -> Void

    func makeUIViewController(context: Context) -> Watcher { Watcher(closed) }
    func updateUIViewController(_ watcher: Watcher, context: Context) {}
    /// Closed while something covered it.
    static func dismantleUIViewController(_ watcher: Watcher, coordinator: ()) { watcher.closed() }

    final class Watcher: UIViewController {
        let closed: () -> Void

        init(_ closed: @escaping () -> Void) {
            self.closed = closed
            super.init(nibName: nil, bundle: nil)
        }

        @available(*, unavailable)
        required init?(coder: NSCoder) { fatalError() }

        override func loadView() {
            view = UIView()
            view.backgroundColor = .clear
            view.isUserInteractionEnabled = false
        }

        override func viewDidDisappear(_ animated: Bool) {
            super.viewDidDisappear(animated)
            if isGone { closed() }
        }

        /// The sheet, or a page below it, is being dismissed or was; covered, it still has the page that presents it.
        private var isGone: Bool {
            var sheet: UIViewController = self
            while let parent = sheet.parent { sheet = parent }
            guard sheet.presentingViewController != nil else { return true }
            var page: UIViewController? = sheet
            while let one = page {
                if one.isBeingDismissed { return true }
                page = one.presentingViewController
            }
            return false
        }
    }
}

/// Under the deck: what the way is called, what it does, how long it takes, and what is heard of each song meanwhile: both
/// volumes, and who has the bass, the middle and the highs. All of it asked of the plan itself (`atA`, `atB`), as playback does.
private struct WayCard: View {
    let plan: FlowPlan
    let a: Track
    let b: Track
    let rateA: Double

    // The deck's colors; the first one lighter, since these are lines on a dark card.
    private static let colorA = Color(red: 0.47, green: 0.58, blue: 1), colorB = TransitionDeck.colorsB.full
    private static let steps = 100

    /// What is heard of a song at one moment, each 0...1.
    private struct Heard { var volume = 0.0, bass = 0.0, middle = 0.0, highs = 0.0 }

    var body: some View {
        // From a little before to a little after it.
        let edge = 0.08
        let moments = (0...Self.steps).map { i in
            let t = (Double(i) / Double(Self.steps) * (1 + 2 * edge) - edge) * plan.length
            return (a: Self.heard(plan.atA(plan.outStart + t)), b: Self.heard(plan.atB(plan.inStart + t / rateA * plan.rate, rateA: rateA)))
        }
        VStack(alignment: .leading, spacing: 14) {
            VStack(alignment: .leading, spacing: 4) {
                HStack(alignment: .firstTextBaseline, spacing: 12) {
                    Text(plan.title).font(.title3.weight(.bold))
                    Spacer(minLength: 0)
                    if plan.style != .cut {
                        Text("\(Int((plan.length / rateA).rounded())) s").font(.subheadline.weight(.medium)).monospacedDigit().foregroundStyle(.secondaryText)
                            .fixedSize()
                    }
                }
                // (A style someone picked is described at its preset.)
                if plan.score != nil || plan.recipe != nil {
                    Text(plan.detail).font(.footnote).foregroundStyle(.secondaryText)
                }
            }
            .accessibilityElement(children: .combine)
            if plan.style != .cut {
                VStack(alignment: .leading, spacing: 4) {
                    legend(a, Self.colorA)
                    legend(b, Self.colorB)
                }
                .accessibilityHidden(true)
                part(Text("Volume")) {
                    Canvas { context, size in
                        Self.drawSpan(in: &context, size: size, edge: edge)
                        Self.drawLine(moments.map(\.a.volume), color: Self.colorA, in: &context, size: size)
                        Self.drawLine(moments.map(\.b.volume), color: Self.colorB, in: &context, size: size)
                    }
                    .frame(height: 64)
                }
                .accessibilityHidden(true)
                strip(Text("Bass Handover"), moments.map { ($0.a.bass, $0.b.bass) }, edge: edge)
                strip(Text("Middle"), moments.map { ($0.a.middle, $0.b.middle) }, edge: edge)
                strip(Text("Highs"), moments.map { ($0.a.highs, $0.b.highs) }, edge: edge)
                // What no strip shows, where the plan does it.
                if let score = plan.score, score.narrows || score.leavesIntoRoom {
                    space(score).font(.footnote).foregroundStyle(.secondaryText).fixedSize(horizontal: false, vertical: true)
                }
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .padding(18)
        .background(Color.white.opacity(0.075), in: .rect(cornerRadius: 22))
    }

    private func legend(_ track: Track, _ color: Color) -> some View {
        HStack(spacing: 8) {
            Capsule().fill(color).frame(width: 14, height: 4)
            Text(track.displayTitle).font(.caption).foregroundStyle(.secondaryText).lineLimit(1)
        }
    }

    /// Who has a band; VoiceOver hears when the next song takes it over.
    private func strip(_ title: Text, _ shares: [(a: Double, b: Double)], edge: Double) -> some View {
        part(title) {
            Canvas { context, size in
                Self.drawSpan(in: &context, size: size, edge: edge)
                Self.drawShares(shares, in: &context, size: size)
            }
            .frame(height: 22)
        }
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(title)
        .accessibilityValue(handover(shares, edge: edge))
    }

    /// Its width and its room, in one line.
    private func space(_ score: FlowScore) -> Text {
        let narrow = Text("This song gets narrower as it leaves."), room = Text("This song leaves into a short room.")
        guard score.narrows, score.leavesIntoRoom else { return score.narrows ? narrow : room }
        return Text("\(narrow) \(room)")
    }

    private func part(_ title: Text, @ViewBuilder _ drawing: () -> some View) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            title.font(.caption.weight(.semibold)).foregroundStyle(.secondaryText)
            drawing()
        }
    }

    /// When the next song has more of a band than this one, counted from the transition's start.
    private func handover(_ shares: [(a: Double, b: Double)], edge: Double) -> Text {
        guard let i = shares.firstIndex(where: { $0.b > $0.a }) else { return Text(verbatim: "") }
        let p = max(0, Double(i) / Double(Self.steps) * (1 + 2 * edge) - edge)
        return Text("\(String(format: "%.1f", p * plan.length / rateA)) s")
    }

    private static func heard(_ fx: FlowFX) -> Heard {
        let volume = Double(fx.gain * fx.body * fx.dry.squareRoot())
        var low = FlowFX(), high = FlowFX()
        low.highPass = fx.highPass
        high.lowPass = fx.lowPass
        return Heard(volume: volume, bass: volume * Double(fx.tone.bass * TransitionDeck.eqLevel(low)), middle: volume * fx.middle,
                     highs: volume * Double(fx.tone.air * TransitionDeck.eqLevel(high)))
    }

    /// Where the two play together, behind the lines.
    private static func drawSpan(in context: inout GraphicsContext, size: CGSize, edge: Double) {
        let left = size.width * edge / (1 + 2 * edge)
        context.fill(Path(roundedRect: CGRect(x: left, y: 0, width: size.width - 2 * left, height: size.height), cornerRadius: 5),
                     with: .color(.white.opacity(0.06)))
    }

    private static func drawLine(_ values: [Double], color: Color, in context: inout GraphicsContext, size: CGSize) {
        var path = Path()
        for (i, v) in values.enumerated() {
            let at = CGPoint(x: size.width * CGFloat(i) / CGFloat(steps), y: 2 + (size.height - 4) * CGFloat(1 - max(0, min(1, v))))
            if i == 0 { path.move(to: at) } else { path.addLine(to: at) }
        }
        context.stroke(path, with: .color(color), style: StrokeStyle(lineWidth: 2.5, lineCap: .round, lineJoin: .round))
    }

    /// Who has it: this song's part from the top, the next one's from the bottom, paler where little of it is left.
    private static func drawShares(_ values: [(a: Double, b: Double)], in context: inout GraphicsContext, size: CGSize) {
        let width = size.width / CGFloat(values.count)
        for (i, v) in values.enumerated() {
            let all = v.a * v.a + v.b * v.b
            guard all > 0.0001 else { continue }
            let x = width * CGFloat(i), split = size.height * CGFloat(v.a * v.a / all)
            context.fill(Path(CGRect(x: x, y: 0, width: width + 0.5, height: split)), with: .color(colorA.opacity(min(1, v.a))))
            context.fill(Path(CGRect(x: x, y: split, width: width + 0.5, height: size.height - split)), with: .color(colorB.opacity(min(1, v.b))))
        }
    }
}

private struct SongHeader: View {
    let track: Track
    let bpm: Double?
    let unmatched: Bool

    var body: some View {
        HStack(spacing: 14) {
            ArtworkView(artwork: track.artwork, points: 52)
                .frame(width: 52, height: 52)
                .clipShape(.rect(cornerRadius: 6))
            VStack(alignment: .leading, spacing: 3) {
                Text(track.displayTitle).font(.title3.weight(.medium)).lineLimit(1)
                Text(track.artistLine).font(.subheadline).foregroundStyle(.secondaryText).lineLimit(1)
            }
            Spacer(minLength: 8)
            VStack(alignment: .trailing, spacing: 4) {
                if let bpm {
                    HStack(spacing: 4) {
                        if unmatched { Image(systemName: "exclamationmark.circle.fill") }
                        Text("\(Int(bpm.rounded())) BPM").monospacedDigit()
                    }
                    .font(.subheadline.weight(.medium))
                    .foregroundStyle(unmatched ? Color.orange : .white)
                }
                if let d = track.duration {
                    Text(TransitionEditor.time(d)).font(.subheadline).monospacedDigit().foregroundStyle(.secondaryText)
                }
            }
        }
        .accessibilityElement(children: .combine)
    }
}

private struct DetailRow<Value: View>: View {
    let color: Color
    let title: Text
    @ViewBuilder let value: () -> Value

    var body: some View {
        HStack(spacing: 12) {
            RoundedRectangle(cornerRadius: 2).fill(color).frame(width: 4, height: 22)
            title.font(.body)
            Spacer(minLength: 12)
            value().font(.body).foregroundStyle(.secondaryText).lineLimit(1)
        }
        .padding(.vertical, 12)
        .overlay(alignment: .bottom) { Rectangle().fill(Color.white.opacity(0.07)).frame(height: 1) }
    }
}

extension TransitionEditor {
    /// The length as the timing page shows it: "16 beats · 7.5 s", with an automatic length the one Flow picked
    /// ("Automatic · 8 beats · 3.8 s"). Without a trusted beat at A's end (`noBeat`, as Windows' `NoBeat`) the songs
    /// just crossfade and its plan counts half seconds, so only the seconds: "8.0 s", "Automatic · 8.0 s".
    static func lengthLine(_ choice: TransitionChoice, plan: FlowPlan?, noBeat: Bool, rateA: Double = 1) -> Text {
        let seconds = plan.map { String(format: "%.1f", $0.length / rateA) }
        if choice.isAutomaticLength {
            guard let plan, let seconds, choice.style != .cut else { return Text("Automatic") }
            return noBeat ? Text("Automatic · \(seconds) s") : Text("Automatic · \(plan.beats) beats · \(seconds) s")
        }
        guard let seconds, choice.style != .cut else { return Text("\(choice.beats) beats") }
        return noBeat ? Text("\(seconds) s") : Text("\(choice.beats) beats · \(seconds) s")
    }

    static func time(_ t: TimeInterval) -> String {
        let s = max(0, Int(t.rounded()))
        return String(format: "%d:%02d", s / 60, s % 60)
    }
}

/// The two songs around the transition on one time line, centered on the box where they play together.
struct TransitionDeck: View {
    let plan: FlowPlan
    let wavesA: FlowWaveforms?
    let wavesB: FlowWaveforms?
    let infoA: FlowInfo?
    let infoB: FlowInfo?
    @Binding var choice: TransitionChoice
    /// Which part's curves are drawn over the box.
    let layer: TransitionPage
    /// The part whose curve points can be dragged (Customize).
    let editing: TransitionPage?
    let preview: FlowPreview
    /// The tempo the first song plays at (the plan is in its own time).
    var rateA = 1.0
    /// The length can be picked, in beats (Flow Classic).
    var picksLength = true
    @State private var drag: Drag?
    /// The curve point under the finger while customizing: which song's curve (0 the first, 1 the next) and which
    /// point; song -1 when the drag started away from every point.
    @State private var handle: (song: Int, index: Int)?
    /// How far each song has slid while dragged (points), on whole beats.
    @State private var slide: (a: CGFloat, b: CGFloat) = (0, 0)
    /// The beats the dragged song has moved by so far.
    @State private var snapped = 0

    /// How far the next song gets while the first one plays a second of its own.
    private var pace: Double { plan.rate / rateA }

    static let volumeColor = Color(red: 0.25, green: 0.71, blue: 0.91)
    static let eqColor = Color(red: 0.95, green: 0.76, blue: 0.19)
    static let filterColor = Color(red: 0.93, green: 0.5, blue: 0.88)
    static let effectColor = Color(red: 0.62, green: 0.5, blue: 1)
    static let colorsA = (full: Color(red: 0.17, green: 0.29, blue: 0.95), low: Color(red: 0.55, green: 0.33, blue: 0.16))
    static let colorsB = (full: Color(red: 0.89, green: 0.58, blue: 0.24), low: Color(red: 0.55, green: 0.33, blue: 0.13))

    private struct Drag {
        enum Kind { case a, b, length }
        var kind: Kind
        var choice: TransitionChoice
        var scale: CGFloat
        var length: TimeInterval
    }

    var body: some View {
        GeometryReader { geo in
            let w = geo.size.width, h = geo.size.height
            let scale = drag?.scale ?? Self.scale(width: w, plan: plan)
            let mid = w / 2
            // x of a time in the first song.
            let x = { (t: TimeInterval) -> CGFloat in mid + CGFloat(t - plan.outStart - plan.length / 2) * scale }
            let boxLeft = x(plan.outStart), boxRight = max(x(plan.outEnd), boxLeft + 6)
            let laneA = CGRect(x: 0, y: 30, width: w, height: h * 0.36)
            let laneB = CGRect(x: 0, y: h - 30 - h * 0.36, width: w, height: h * 0.36)
            let box = CGRect(x: boxLeft, y: 0, width: boxRight - boxLeft, height: h)
            // Each song is drawn wider than the deck so it can slide while dragged without showing an edge.
            let pad = w * 0.6
            ZStack(alignment: .topLeading) {
                RoundedRectangle(cornerRadius: 14).fill(Color.white.opacity(0.085))
                    .frame(width: box.width, height: box.height).offset(x: box.minX)
                // The first song: full before and in the box, faint after it, its beats behind it.
                Canvas { context, _ in
                    context.translateBy(x: pad, y: 0)
                    let range = (-pad)...(w + pad)
                    if let grid = infoA?.tail {
                        drawBeatLines(grid, in: &context, lane: laneA, range: range, x: { x(grid.time(ofBeat: $0)) })
                    }
                    if let wave = wavesA?.tail {
                        drawWave(wave, in: &context, lane: laneA, colors: Self.colorsA, range: range,
                                 time: { px in plan.outStart + plan.length / 2 + Double((px - mid) / scale) },
                                 faint: { $0 > boxRight })
                    } else if let grid = infoA?.tail {
                        drawBeats(grid, in: &context, lane: laneA, color: Self.colorsA.full, x: { x(grid.time(ofBeat: $0)) }, range: range, faint: { $0 > boxRight })
                    }
                }
                .frame(width: w + 2 * pad, height: h)
                .offset(x: -pad + slide.a)
                .allowsHitTesting(false)
                // The next song, placed where the plan starts it, at its bent tempo while in the box.
                Canvas { context, _ in
                    context.translateBy(x: pad, y: 0)
                    let range = (-pad)...(w + pad)
                    if let grid = infoB?.intro {
                        drawBeatLines(grid, in: &context, lane: laneB, range: range,
                                      x: { x(plan.outStart + (grid.time(ofBeat: $0) - plan.inStart) / pace) })
                    }
                    if let wave = wavesB?.intro {
                        drawWave(wave, in: &context, lane: laneB, colors: Self.colorsB, range: range,
                                 time: { px in plan.inStart + Double((px - boxLeft) / scale) * pace },
                                 faint: { $0 < boxLeft })
                    } else if let grid = infoB?.intro {
                        drawBeats(grid, in: &context, lane: laneB, color: Self.colorsB.full,
                                  x: { x(plan.outStart + (grid.time(ofBeat: $0) - plan.inStart) / pace) }, range: range, faint: { $0 < boxLeft })
                    }
                }
                .frame(width: w + 2 * pad, height: h)
                .offset(x: -pad + slide.b)
                .allowsHitTesting(false)
                Canvas { context, _ in
                    drawCurves(in: &context, box: box)
                    drawHandles(in: &context, box: box)
                }
                .allowsHitTesting(false)
                Playhead(preview: preview, start: boxLeft, scale: scale)
                    .allowsHitTesting(false)
                // Length handle on the box's right edge.
                if picksLength {
                    Capsule().fill(Color.white.opacity(drag?.kind == .length ? 0.9 : 0.35))
                        .frame(width: 5, height: 44)
                        .offset(x: box.maxX - 2.5, y: h / 2 - 22)
                }
                // Over the box: how long it is, the length Flow picked when it picks (the wand).
                if plan.style != .cut {
                    let labelWidth = max(box.width, 160)
                    lengthLabel
                        .frame(width: labelWidth)
                        .offset(x: box.midX - labelWidth / 2, y: 4)
                        .allowsHitTesting(false)
                }
            }
            // Top-leading: the songs are drawn wider than the deck, and a centered frame would shift everything left by
            // their overhang, the box with it.
            .frame(width: w, height: h, alignment: .topLeading)
            .clipped()
            .contentShape(.rect)
            .gesture(
                DragGesture(minimumDistance: editing == nil ? 6 : 0)
                    .onChanged { value in
                        if let part = editing {
                            moveHandle(part, value: value, box: box)
                            return
                        }
                        if drag == nil {
                            let p = value.startLocation
                            let kind: Drag.Kind = picksLength && abs(p.x - box.maxX) < 26 ? .length : (p.y < h / 2 ? .a : .b)
                            drag = Drag(kind: kind, choice: choice, scale: scale, length: plan.length)
                        }
                        guard let drag else { return }
                        let dx = value.translation.width
                        switch drag.kind {
                        case .a, .b:
                            // The song follows the finger and clicks onto the nearest beat, gliding there.
                            let step = beatWidth(drag.kind, scale: drag.scale)
                            let beats = Int((dx / step).rounded())
                            if beats != snapped {
                                snapped = beats
                                withAnimation(.spring(response: 0.24, dampingFraction: 0.78)) {
                                    if drag.kind == .a { slide.a = CGFloat(beats) * step } else { slide.b = CGFloat(beats) * step }
                                }
                            }
                        case .length:
                            guard choice.style != .cut else { return }
                            let wanted = (drag.length + Double(dx / drag.scale)) / max(0.05, plan.beat)
                            // The length shown now: the one Flow picked while it picks. Dragging to another one sets
                            // that length (Flow no longer picks it).
                            let shown = choice.isAutomaticLength ? plan.beats : choice.beats
                            let best = TransitionChoice.beatOptions.min { abs(Double($0) - wanted) < abs(Double($1) - wanted) } ?? shown
                            if best != shown { withAnimation(.snappy) { choice.beats = best } }
                        }
                    }
                    .onEnded { value in
                        if let part = editing {
                            // A tap, not a drag: a point where there is none, or the point tapped taken away.
                            if hypot(value.translation.width, value.translation.height) < 5 {
                                tapPoint(part, at: value.location, on: handle, box: box)
                            }
                            handle = nil
                            return
                        }
                        handle = nil
                        guard let drag else { return }
                        // The beats moved become the choice; the plan then draws the song where it already slid to.
                        var quiet = Transaction()
                        quiet.disablesAnimations = true
                        withTransaction(quiet) {
                            switch drag.kind {
                            case .a: choice.outShift = drag.choice.outShift - snapped
                            case .b: choice.inShift = drag.choice.inShift - snapped
                            case .length: break
                            }
                            slide = (0, 0)
                            snapped = 0
                            self.drag = nil
                        }
                    }
            )
            .sensoryFeedback(.selection, trigger: snapped)
            .sensoryFeedback(.selection, trigger: choice.beats)
            .accessibilityElement(children: .contain)
            .accessibilityHint(Text("Drag the upper song to move where the transition starts in it, the lower one to move where the next song comes in."))
        }
    }

    /// The length over the box: "16 beats · 7.5 s", after the wand when Flow picked it; only the seconds when the
    /// songs just crossfade without a beat (its plan counts half seconds then, as on Windows).
    private var lengthLabel: some View {
        let seconds = String(format: "%.1f", plan.length / rateA)
        let noBeat = infoA?.tail?.isTrusted != true || !picksLength
        return HStack(spacing: 4) {
            if choice.isAutomaticLength { Image(systemName: "wand.and.stars") }
            (noBeat ? Text("\(seconds) s") : Text("\(plan.beats) beats · \(seconds) s")).monospacedDigit()
        }
        .font(.caption2.weight(.semibold))
        .foregroundStyle(Color.white.opacity(drag?.kind == .length ? 0.9 : 0.55))
        .lineLimit(1)
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(choice.isAutomaticLength
            ? (noBeat ? Text("Automatic · \(seconds) s") : Text("Automatic · \(plan.beats) beats · \(seconds) s"))
            : (noBeat ? Text("\(seconds) s") : Text("\(plan.beats) beats · \(seconds) s")))
    }

    /// Points one beat of the dragged song takes in the deck.
    private func beatWidth(_ kind: Drag.Kind, scale: CGFloat) -> CGFloat {
        if kind == .a { return max(2, CGFloat(plan.beat) * scale) }
        // The next song's own beat (as the planner counts its shifts), drawn at its bent tempo.
        let period = infoB?.intro.flatMap { $0.isTrusted ? $0.period : nil } ?? plan.beat
        return max(2, CGFloat(period / pace) * scale)
    }

    /// Seconds of each song shown beside the box: the preview plays them, no more.
    static func margin(_ plan: FlowPlan) -> TimeInterval {
        (max(plan.length / 0.6, plan.length + 6) - plan.length) / 2
    }

    /// Points per second: the box takes about 60 % of the width, at least 3 s of each song shows beside it.
    static func scale(width: CGFloat, plan: FlowPlan) -> CGFloat {
        let shown = max(plan.length / 0.6, plan.length + 6)
        return width / CGFloat(max(1, shown))
    }

    /// One song's waveform as mirrored layers: everything in its color, the bass darker inside it, the highs as a thin
    /// bright core. `time` gives the song time under a pixel column.
    private func drawWave(_ wave: FlowWaveform, in context: inout GraphicsContext, lane: CGRect,
                          colors: (full: Color, low: Color), range: ClosedRange<CGFloat>,
                          time: (CGFloat) -> TimeInterval, faint: (CGFloat) -> Bool) {
        let step: CGFloat = 2
        let half = lane.height / 2, center = lane.midY
        var columns: [(x: CGFloat, full: CGFloat, low: CGFloat, high: CGFloat, faint: Bool)] = []
        var px = range.lowerBound
        while px <= range.upperBound {
            let t0 = time(px), t1 = time(px + step)
            let a = min(t0, t1), b = max(t0, t1)
            if b >= wave.start, a <= wave.end {
                columns.append((px, CGFloat(wave.peak(\.full, from: a, to: b)), CGFloat(wave.peak(\.low, from: a, to: b)),
                                CGFloat(wave.peak(\.high, from: a, to: b)), faint(px)))
            }
            px += step
        }
        func layer(_ value: (Int) -> CGFloat, color: Color, faintOpacity: Double) {
            // Split into runs of the same faintness so each run gets its opacity.
            var start = 0
            while start < columns.count {
                var end = start
                while end + 1 < columns.count, columns[end + 1].faint == columns[start].faint { end += 1 }
                var path = Path()
                path.move(to: CGPoint(x: columns[start].x, y: center))
                for i in start...end { path.addLine(to: CGPoint(x: columns[i].x, y: center - max(0.5, value(i) * half))) }
                for i in stride(from: end, through: start, by: -1) { path.addLine(to: CGPoint(x: columns[i].x, y: center + max(0.5, value(i) * half))) }
                path.closeSubpath()
                context.fill(path, with: .color(color.opacity(columns[start].faint ? faintOpacity : 1)))
                start = end + 1
            }
        }
        layer({ columns[$0].full }, color: colors.full, faintOpacity: 0.28)
        layer({ columns[$0].low * 0.8 }, color: colors.low, faintOpacity: 0.3)
        layer({ min(columns[$0].high * 1.4, columns[$0].full) * 0.35 }, color: Color.white.opacity(0.85), faintOpacity: 0.25)
    }

    /// The song's beats as thin lines behind it, the first beat of each bar brighter and taller.
    private func drawBeatLines(_ grid: BeatGrid, in context: inout GraphicsContext, lane: CGRect,
                               range: ClosedRange<CGFloat>, x: (Int) -> CGFloat) {
        let x0 = x(0), x1 = x(1)
        let step = x1 - x0
        guard step.isFinite, abs(step) >= 3 else { return }
        let first = Int(((range.lowerBound - x0) / step).rounded(.down)) - 1
        let last = Int(((range.upperBound - x0) / step).rounded(.up)) + 1
        guard last - first < 2000 else { return }
        var beats = Path(), bars = Path()
        for k in min(first, last)...max(first, last) {
            let px = x(k)
            guard range.contains(px) else { continue }
            if ((k - grid.barPhase) % 4 + 4) % 4 == 0 {
                bars.addRect(CGRect(x: px - 0.75, y: lane.minY - 8, width: 1.5, height: lane.height + 16))
            } else {
                beats.addRect(CGRect(x: px - 0.5, y: lane.minY + 4, width: 1, height: lane.height - 8))
            }
        }
        context.fill(beats, with: .color(.white.opacity(0.09)))
        context.fill(bars, with: .color(.white.opacity(0.22)))
    }

    /// Before the waveform has loaded: the measured beats as bars.
    private func drawBeats(_ grid: BeatGrid, in context: inout GraphicsContext, lane: CGRect, color: Color,
                           x: (Int) -> CGFloat, range: ClosedRange<CGFloat>, faint: (CGFloat) -> Bool) {
        let loudest = max(0.0001, grid.energy.max() ?? 1)
        for (k, e) in grid.energy.enumerated() {
            let px = x(k)
            guard range.contains(px) else { continue }
            let bar = max(2, CGFloat(e / loudest) * lane.height)
            context.fill(Path(roundedRect: CGRect(x: px - 1.5, y: lane.midY - bar / 2, width: 3, height: bar), cornerRadius: 1.5),
                         with: .color(color.opacity(faint(px) ? 0.25 : 0.6)))
        }
    }

    /// The page's curves over the box: the first song's from the top down, the next one's from the bottom up. Volume
    /// (blue), EQ (yellow), filter (pink) or the echo (purple: the song itself solid, its echo dashed).
    private func drawCurves(in context: inout GraphicsContext, box: CGRect) {
        guard box.width > 8, plan.style != .cut else { return }
        let inset: CGFloat = 10
        let top = box.minY + inset, bottom = box.maxY - inset
        let reach = (bottom - top) * 0.47
        var curveA = Path(), curveB = Path()
        let steps = 90
        for i in 0...steps {
            let p = Double(i) / Double(steps)
            let l = plan.layers(at: p * plan.length)
            let px = box.minX + CGFloat(p) * box.width
            let (a, b): (Float, Float) = switch layer {
            case .volume, .timing: (l.volumeA * l.effectA.dry.squareRoot(), l.volumeB)
            case .eq: (Self.eqLevel(l.eqA), Self.eqLevel(l.eqB))
            case .filter: (Self.eqLevel(l.filterA), Self.eqLevel(l.filterB))
            case .effect: (l.volumeA * l.effectA.dry.squareRoot(), l.effectA.echoDelay > 0 ? l.volumeA : 0)
            }
            let pa = CGPoint(x: px, y: top + (1 - CGFloat(a)) * reach)
            // On the effect page the second line is the first song's echo, drawn from the top as well.
            let pb = layer == .effect ? CGPoint(x: px, y: top + (1 - CGFloat(b)) * reach) : CGPoint(x: px, y: bottom - CGFloat(b) * reach)
            if i == 0 { curveA.move(to: pa); curveB.move(to: pb) } else { curveA.addLine(to: pa); curveB.addLine(to: pb) }
        }
        let color: Color = switch layer {
        case .volume, .timing: Self.volumeColor
        case .eq: Self.eqColor
        case .filter: Self.filterColor
        case .effect: Self.effectColor
        }
        let style = StrokeStyle(lineWidth: 2.5, lineCap: .round, lineJoin: .round)
        context.stroke(curveA, with: .color(color), style: style)
        if layer == .effect {
            guard plan.mix.effect != .none else { return }
            context.stroke(curveB, with: .color(color), style: StrokeStyle(lineWidth: 2.5, lineCap: .round, dash: [5, 6]))
        } else {
            context.stroke(curveB, with: .color(color), style: style)
        }
    }

    /// Where a part's hand-drawn curves are kept.
    static func curveKey(_ part: TransitionPage) -> WritableKeyPath<TransitionMix, CurvePair?>? {
        switch part {
        case .volume: \.customVolume
        case .eq: \.customEQ
        case .filter: \.customFilter
        case .effect, .timing: nil
        }
    }

    /// The box's drawing area: the first song's curve hangs from `top`, the next one's rises from `bottom`.
    private static func lanes(_ box: CGRect) -> (top: CGFloat, bottom: CGFloat, reach: CGFloat) {
        let top = box.minY + 10, bottom = box.maxY - 10
        return (top, bottom, (bottom - top) * 0.47)
    }

    private static func point(_ p: TransitionCurve.Point, song: Int, box: CGRect) -> CGPoint {
        let l = lanes(box)
        let x = box.minX + CGFloat(p.x) * box.width
        return song == 0 ? CGPoint(x: x, y: l.top + (1 - CGFloat(p.y)) * l.reach) : CGPoint(x: x, y: l.bottom - CGFloat(p.y) * l.reach)
    }

    /// The points of the curves being customized.
    private func drawHandles(in context: inout GraphicsContext, box: CGRect) {
        guard let part = editing, part == layer, let key = Self.curveKey(part), let pair = choice.mix?[keyPath: key] else { return }
        let color: Color = part == .eq ? Self.eqColor : part == .filter ? Self.filterColor : Self.volumeColor
        for (song, curve) in [pair.a, pair.b].enumerated() {
            for (i, p) in curve.points.enumerated() {
                let c = Self.point(p, song: song, box: box)
                let active = handle?.song == song && handle?.index == i
                let r: CGFloat = active ? 10 : 7.5
                let dot = Path(ellipseIn: CGRect(x: c.x - r, y: c.y - r, width: 2 * r, height: 2 * r))
                context.fill(dot, with: .color(.white))
                context.stroke(dot, with: .color(color), lineWidth: 3)
            }
        }
    }

    /// Drags the curve point nearest to where the finger went down: up and down sets its level, sideways its moment
    /// (between its neighbors; the first and last stay at the ends).
    private func moveHandle(_ part: TransitionPage, value: DragGesture.Value, box: CGRect) {
        guard let key = Self.curveKey(part), var mix = choice.mix, var pair = mix[keyPath: key] else { return }
        if handle == nil {
            var best: (song: Int, index: Int, distance: CGFloat) = (-1, -1, 34)
            for (song, curve) in [pair.a, pair.b].enumerated() {
                for (i, p) in curve.points.enumerated() {
                    let c = Self.point(p, song: song, box: box)
                    let d = hypot(c.x - value.startLocation.x, c.y - value.startLocation.y)
                    if d < best.distance { best = (song, i, d) }
                }
            }
            handle = (best.song, best.index)
        }
        guard let handle, handle.song >= 0 else { return }
        var curve = handle.song == 0 ? pair.a : pair.b
        let l = Self.lanes(box)
        let loc = value.location
        let y = handle.song == 0 ? 1 - (loc.y - l.top) / l.reach : (l.bottom - loc.y) / l.reach
        curve.points[handle.index].y = Double(max(0, min(1, y)))
        let last = curve.points.count - 1
        if handle.index > 0, handle.index < last {
            let x = Double((loc.x - box.minX) / max(1, box.width))
            curve.points[handle.index].x = max(curve.points[handle.index - 1].x + 0.03, min(curve.points[handle.index + 1].x - 0.03, x))
        }
        if handle.song == 0 { pair.a = curve } else { pair.b = curve }
        mix[keyPath: key] = pair
        choice.mix = mix
    }

    /// A tap while customizing: on a point between the ends it takes the point away; elsewhere in the box it adds one to
    /// the nearer song's curve (the first song's in the upper half), at the level tapped.
    private func tapPoint(_ part: TransitionPage, at loc: CGPoint, on tapped: (song: Int, index: Int)?, box: CGRect) {
        guard let key = Self.curveKey(part), var mix = choice.mix, var pair = mix[keyPath: key] else { return }
        if let tapped, tapped.song >= 0 {
            var curve = tapped.song == 0 ? pair.a : pair.b
            guard tapped.index > 0, tapped.index < curve.points.count - 1 else { return }
            curve.points.remove(at: tapped.index)
            if tapped.song == 0 { pair.a = curve } else { pair.b = curve }
        } else {
            guard box.contains(loc) else { return }
            let song = loc.y < box.midY ? 0 : 1
            var curve = song == 0 ? pair.a : pair.b
            let l = Self.lanes(box)
            let x = Double((loc.x - box.minX) / max(1, box.width))
            let y = song == 0 ? 1 - (loc.y - l.top) / l.reach : (l.bottom - loc.y) / l.reach
            guard x > 0.03, x < 0.97, !curve.points.contains(where: { abs($0.x - x) < 0.03 }) else { return }
            curve.points.append(TransitionCurve.Point(x: x, y: Double(max(0, min(1, y)))))
            curve.points.sort { $0.x < $1.x }
            if song == 0 { pair.a = curve } else { pair.b = curve }
        }
        mix[keyPath: key] = pair
        withAnimation(.snappy) { choice.mix = mix }
    }

    /// How much of the song's own sound passes its filters, 0...1: a high-pass at 220 Hz holds back all the bass, a
    /// low-pass falling to 200 Hz all the rest.
    static func eqLevel(_ fx: FlowFX) -> Float {
        var level: Float = 1
        if fx.highPass >= 20 { level = min(level, max(0, 1 - log(fx.highPass / 20) / log(11))) }
        if fx.lowPass >= 20, fx.lowPass <= 19000 { level = min(level, max(0, log(fx.lowPass / 200) / log(90))) }
        return level
    }
}

/// Where the preview is. A view of its own: it moves 60 times a second, and only this line is drawn that often, not the
/// songs behind it.
private struct Playhead: View {
    let preview: FlowPreview
    /// Where the transition starts in the deck.
    let start: CGFloat
    /// Points per second.
    let scale: CGFloat

    var body: some View {
        let position = preview.position
        Canvas { context, size in
            guard let position else { return }
            context.fill(Path(CGRect(x: start + CGFloat(position) * scale - 1.5, y: 4, width: 3, height: size.height - 8)), with: .color(.songless))
        }
    }
}

/// The pages under the deck.
enum TransitionPage: Hashable, CaseIterable {
    case volume, eq, filter, effect, timing
}

private struct CardTitle: View {
    let color: Color
    let title: Text
    var trailing: AnyView?

    var body: some View {
        VStack(spacing: 0) {
            HStack(spacing: 12) {
                RoundedRectangle(cornerRadius: 2).fill(color).frame(width: 5, height: 26)
                title.font(.title3.weight(.bold))
                    .accessibilityAddTraits(.isHeader)
                Spacer()
                if let trailing { trailing }
            }
            .padding(.horizontal, 18)
            .frame(height: 64)
            Rectangle().fill(Color.white.opacity(0.1)).frame(height: 1)
        }
    }
}

/// One page: a part of the transition and the ways to do it, the one in use checked.
private struct MixCard<Option: Hashable>: View {
    let color: Color
    let title: Text
    let options: [Option]
    let selected: Option
    let locked: Bool
    let label: KeyPath<Option, LocalizedStringKey>
    /// Drawn by hand (Customize) instead of a preset, and being drawn now.
    var custom = false
    var editing = false
    var customize: (() -> Void)?
    var done: (() -> Void)?
    let pick: (Option) -> Void

    var body: some View {
        VStack(spacing: 0) {
            CardTitle(color: color, title: title, trailing: headerButton)
            if editing {
                Text("Drag the points in the box: the upper line is this song, the lower one the next. Tap the box to add a point, tap a point to remove it.")
                    .font(.footnote).foregroundStyle(.secondaryText)
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .padding(.horizontal, 18).padding(.top, 12)
            }
            if locked {
                Text("A cut has no overlap to shape.")
                    .font(.footnote).foregroundStyle(.secondaryText)
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .padding(18)
                Spacer(minLength: 0)
            } else {
                ScrollView {
                    VStack(spacing: 0) {
                        if custom {
                            Button { customize?() } label: {
                                HStack(spacing: 12) {
                                    Text("Custom").font(.body)
                                    Spacer(minLength: 8)
                                    Image(systemName: "checkmark").font(.body.weight(.semibold)).foregroundStyle(Color.songless)
                                }
                                .padding(.horizontal, 18)
                                .frame(minHeight: 58)
                                .contentShape(.rect)
                            }
                            .buttonStyle(.plain)
                            .accessibilityAddTraits(.isSelected)
                        }
                        ForEach(options, id: \.self) { option in
                            let on = option == selected && !custom
                            Button { pick(option) } label: {
                                HStack(spacing: 12) {
                                    Text(option[keyPath: label]).font(.body).multilineTextAlignment(.leading)
                                    Spacer(minLength: 8)
                                    if on {
                                        Image(systemName: "checkmark").font(.body.weight(.semibold)).foregroundStyle(Color.songless)
                                    }
                                }
                                .padding(.horizontal, 18)
                                .frame(minHeight: 58)
                                .contentShape(.rect)
                            }
                            .buttonStyle(.plain)
                            .accessibilityAddTraits(on ? .isSelected : [])
                        }
                    }
                    .padding(.vertical, 4)
                }
                .scrollIndicators(.visible)
            }
        }
        .frame(maxHeight: .infinity, alignment: .top)
        .background(Color.white.opacity(0.075), in: .rect(cornerRadius: 22))
        .overlay {
            if editing { RoundedRectangle(cornerRadius: 22).strokeBorder(color.opacity(0.6), lineWidth: 1.5) }
        }
        .sensoryFeedback(.selection, trigger: selected)
    }

    private var headerButton: AnyView? {
        guard !locked, let customize else { return nil }
        return AnyView(
            Button { editing ? done?() : customize() } label: {
                (editing ? Text("Done") : Text("Customize")).font(.body.weight(.semibold))
            }
            .buttonStyle(.plain)
            .foregroundStyle(Color.songless)
        )
    }
}
