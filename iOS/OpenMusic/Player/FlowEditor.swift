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
    @ObservationIgnored private var queue: [Track] = []
    @ObservationIgnored private var running = 0
    @ObservationIgnored private var resumeAfterPreview = false

    func info(_ track: Track) -> FlowInfo? {
        if let known = infos[track.id] { return known }
        return FlowAnalyzer.shared.cached(track)
    }

    /// The song's tempo: the beat at its end, else at its start (only beats Flow trusts).
    func bpm(_ track: Track) -> Double? {
        guard let info = info(track) else { return nil }
        if let tail = info.tail, tail.isTrusted { return tail.bpm }
        if let intro = info.intro, intro.isTrusted { return intro.bpm }
        return nil
    }

    func request(_ track: Track, model: AppModel) {
        guard info(track) == nil, !measuring.contains(track.id), !unmeasurable.contains(track.id),
              !queue.contains(where: { $0.id == track.id }) else { return }
        queue.append(track)
        pump(model)
    }

    private func pump(_ model: AppModel) {
        while running < 2, !queue.isEmpty {
            let track = queue.removeFirst()
            running += 1
            measuring.insert(track.id)
            Task {
                let info = await measure(track, model: model)
                measuring.remove(track.id)
                if let info { infos[track.id] = info } else { unmeasurable.insert(track.id) }
                running -= 1
                pump(model)
            }
        }
    }

    func measure(_ track: Track, model: AppModel) async -> FlowInfo? {
        if let known = info(track) { return known }
        guard let found = await model.flowPlayable(track),
              let stream = try? await found.engine.flowStream(for: found.track), FlowAnalyzer.canMeasure(stream) else { return nil }
        return await FlowAnalyzer.shared.info(for: found.track, stream: stream)
    }

    /// Plays the transition from `a` into `b` as `plan` lays it out; the normal player pauses meanwhile.
    func startPreview(_ plan: FlowPlan, a: Track, b: Track, model: AppModel) async -> Bool {
        preview.stop()
        guard let fa = await model.flowPlayable(a), let fb = await model.flowPlayable(b),
              let sa = try? await fa.engine.flowStream(for: fa.track),
              let sb = try? await fb.engine.flowStream(for: fb.track) else { return false }
        if model.player.isPlaying {
            resumeAfterPreview = true
            model.player.pause()
        }
        preview.play(plan, a: sa, b: sb)
        return true
    }

    func stopPreview(model: AppModel) {
        preview.stop()
        if resumeAfterPreview {
            resumeAfterPreview = false
            model.player.resume()
        }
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
            withAnimation(.snappy) { settings.setFlow(!on, for: context) }
        } label: {
            Label {
                on ? Text("Flow On") : Text("Flow")
            } icon: {
                Image(systemName: on ? "wand.and.stars.inverse" : "wand.and.stars")
            }
            .font(.subheadline.weight(.semibold))
        }
        .buttonStyle(.plain)
        .foregroundStyle(on ? Color.accentColor : .secondaryText)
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
                } else if lab.unmeasurable.contains(track.id) || lab.info(track) != nil {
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
                    let choice = settings.transition(from: track.id, to: next.id) ?? settings.transition(after: track.id) ?? settings.flowDefault
                    HStack(spacing: 4) {
                        Image(systemName: edited ? "slider.horizontal.3" : choice.style.symbol)
                        transitionLine(choice)
                        Image(systemName: "chevron.right").font(.caption2.weight(.bold))
                    }
                }
                .buttonStyle(.plain)
                .foregroundStyle(Color.accentColor)
                .accessibilityLabel(Text("Edit Transition"))
            }
        }
        .font(.caption.weight(.medium))
        .lineLimit(1)
        .onAppear { lab.request(track, model: model) }
        .sheet(isPresented: $editing) {
            if let next { TransitionEditor(a: track, b: next) }
        }
    }
}

/// Edits the transition from one song into the next: where it starts in the first, where the second comes in, its
/// style and length, with a preview of just that moment.
struct TransitionEditor: View {
    let a: Track
    let b: Track
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @State private var choice = TransitionChoice()
    @State private var infoA: FlowInfo?
    @State private var infoB: FlowInfo?
    @State private var loading = true
    @State private var previewFailed = false
    @State private var dragStart: (o: Int, i: Int)?

    var body: some View {
        let lab = FlowLab.shared
        let plan = currentPlan
        NavigationStack {
            ScrollView {
                VStack(alignment: .leading, spacing: 18) {
                    header
                    Group {
                        if loading {
                            HStack(spacing: 8) { ProgressView(); Text("Measuring the beat…") }
                                .frame(maxWidth: .infinity, minHeight: 170)
                        } else if let plan {
                            TransitionTimeline(plan: plan, infoA: infoA, infoB: infoB, position: lab.preview.position,
                                               dragA: { dx, beat in drag(out: dx, beat: beat) },
                                               dragB: { dx, beat in drag(in: dx, beat: beat) },
                                               dragEnded: { dragStart = nil })
                                .frame(height: 170)
                            shiftNotes(plan)
                        } else {
                            Text("These two songs can't be measured right now (offline, or the service didn't give the audio).")
                                .foregroundStyle(.secondaryText)
                                .frame(maxWidth: .infinity, minHeight: 120)
                        }
                    }
                    previewButton(plan)
                    styleSection
                    lengthSection(plan)
                }
                .padding(Metrics.gutter)
            }
            .navigationTitle("Transition")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("Cancel") { dismiss() } }
                ToolbarItem(placement: .confirmationAction) {
                    Button("Save") {
                        model.playback.settings.setTransition(choice, from: a.id, to: b.id)
                        dismiss()
                    }
                }
                ToolbarItem(placement: .bottomBar) {
                    Button("Back to Automatic", role: .destructive) {
                        model.playback.settings.setTransition(nil, from: a.id, to: b.id)
                        dismiss()
                    }
                    .disabled(model.playback.settings.transition(from: a.id, to: b.id) == nil)
                }
            }
        }
        .task {
            let settings = model.playback.settings
            choice = settings.transition(from: a.id, to: b.id) ?? settings.transition(after: a.id) ?? settings.flowDefault
            async let ia = lab.measure(a, model: model)
            async let ib = lab.measure(b, model: model)
            infoA = await ia
            infoB = await ib
            loading = false
        }
        .onDisappear { lab.stopPreview(model: model) }
    }

    private var currentPlan: FlowPlan? {
        guard let infoA, let infoB else { return nil }
        let end = infoA.length ?? a.duration ?? 0
        guard end > 0 else { return nil }
        if let plan = FlowPlanner.plan(a: infoA, b: infoB, aEnd: end, choice: choice) { return plan }
        // No beat to time it by: a plain fade over the last seconds, as in playback.
        let length = min(6, max(1, end / 4))
        return FlowPlan(style: .fade, outStart: end - length, outEnd: end, inStart: infoB.lead, rate: 1, beat: 0.5,
                        beats: max(1, Int(length / 0.5)))
    }

    private var header: some View {
        let lab = FlowLab.shared
        return VStack(alignment: .leading, spacing: 8) {
            songLine(a, bpm: lab.bpm(a), symbol: "arrow.down.right")
            songLine(b, bpm: lab.bpm(b), symbol: "arrow.up.right")
            if let plan = currentPlan, abs(plan.rate - 1) > 0.0005 {
                Text("Tempo of the next song bent by \(String(format: "%+.1f %%", (plan.rate - 1) * 100)) while they play together")
                    .font(.caption).foregroundStyle(.secondaryText)
            }
        }
    }

    private func songLine(_ track: Track, bpm: Double?, symbol: String) -> some View {
        HStack(spacing: 10) {
            ArtworkView(artwork: track.artwork, points: 40).clipShape(.rect(cornerRadius: 6))
            VStack(alignment: .leading, spacing: 2) {
                Text(track.title).font(.subheadline.weight(.semibold)).lineLimit(1)
                Text(track.artistLine).font(.caption).foregroundStyle(.secondaryText).lineLimit(1)
            }
            Spacer(minLength: 0)
            if let bpm { Text("\(Int(bpm.rounded())) BPM").font(.caption.weight(.semibold)).monospacedDigit() }
        }
    }

    private func shiftNotes(_ plan: FlowPlan) -> some View {
        HStack(alignment: .top) {
            VStack(alignment: .leading, spacing: 2) {
                Text("Starts at \(Self.time(plan.outStart)) in “\(a.title)”").lineLimit(1)
                Text("“\(b.title)” comes in at \(Self.time(plan.inStart))").lineLimit(1)
            }
            Spacer()
            if choice.outShift != 0 || choice.inShift != 0 {
                Button("Reset") { withAnimation { choice.outShift = 0; choice.inShift = 0 } }
                    .font(.caption.weight(.semibold))
            }
        }
        .font(.caption)
        .foregroundStyle(.secondaryText)
    }

    private func previewButton(_ plan: FlowPlan?) -> some View {
        let lab = FlowLab.shared
        let playing = lab.preview.isPlaying
        return VStack(alignment: .leading, spacing: 6) {
            Button {
                if playing { lab.stopPreview(model: model); return }
                guard let plan else { return }
                previewFailed = false
                Task { previewFailed = await !lab.startPreview(plan, a: a, b: b, model: model) }
            } label: {
                Label {
                    playing ? Text("Stop Preview") : Text("Preview Transition")
                } icon: {
                    Image(systemName: playing ? "stop.fill" : "play.fill")
                }
                    .font(.headline)
                    .frame(maxWidth: .infinity)
                    .padding(.vertical, 6)
            }
            .buttonStyle(.borderedProminent)
            .disabled(plan == nil)
            (previewFailed ? Text("Couldn't load the songs for the preview.") : Text("Plays from a few seconds before the transition to a few seconds after it."))
                .font(.caption).foregroundStyle(.secondaryText)
        }
    }

    private var styleSection: some View {
        VStack(alignment: .leading, spacing: 8) {
            Text("Style").font(.headline)
            ScrollView(.horizontal, showsIndicators: false) {
                HStack(spacing: 8) {
                    ForEach(TransitionStyle.allCases, id: \.self) { style in
                        let picked = choice.style == style
                        Button { withAnimation(.snappy) { choice.style = style } } label: {
                            Label(style.title, systemImage: style.symbol)
                                .font(.subheadline.weight(.semibold))
                                .padding(.horizontal, 12).padding(.vertical, 8)
                                .background(picked ? Color.accentColor.opacity(0.25) : Color.white.opacity(0.08), in: .capsule)
                                .overlay { Capsule().strokeBorder(picked ? Color.accentColor : .clear, lineWidth: 1) }
                        }
                        .buttonStyle(.plain)
                        .accessibilityAddTraits(picked ? .isSelected : [])
                    }
                }
            }
            Text(choice.style.detail).font(.caption).foregroundStyle(.secondaryText)
        }
    }

    private func lengthSection(_ plan: FlowPlan?) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack {
                Text("Length").font(.headline)
                Spacer()
                if let plan, choice.style != .cut {
                    Text("\(String(format: "%.1f", plan.length)) s").font(.subheadline).monospacedDigit().foregroundStyle(.secondaryText)
                }
            }
            Picker("Length", selection: $choice.beats) {
                ForEach(TransitionChoice.beatOptions, id: \.self) { Text("\($0) beats").tag($0) }
            }
            .pickerStyle(.segmented)
            .disabled(choice.style == .cut)
        }
    }

    /// A lane dragged sideways by `dx` points, one beat being `beat` points: the music under the overlap moves with it.
    private func drag(out dx: CGFloat, beat: CGFloat) {
        let start = dragStart ?? (choice.outShift, choice.inShift)
        dragStart = start
        choice.outShift = start.o - Int((dx / max(1, beat)).rounded())
    }

    private func drag(in dx: CGFloat, beat: CGFloat) {
        let start = dragStart ?? (choice.outShift, choice.inShift)
        dragStart = start
        choice.inShift = start.i - Int((dx / max(1, beat)).rounded())
    }

    static func time(_ t: TimeInterval) -> String {
        let s = max(0, Int(t.rounded()))
        return String(format: "%d:%02d", s / 60, s % 60)
    }
}

/// Both songs around the transition on one time line (the first song's): each beat as a bar as loud as it is, the
/// first song above, the next below where the plan puts it, the stretch they play together marked.
private struct TransitionTimeline: View {
    let plan: FlowPlan
    let infoA: FlowInfo?
    let infoB: FlowInfo?
    let position: TimeInterval?
    let dragA: (CGFloat, CGFloat) -> Void
    let dragB: (CGFloat, CGFloat) -> Void
    let dragEnded: () -> Void

    var body: some View {
        GeometryReader { geo in
            let w = geo.size.width, h = geo.size.height
            let from = plan.outStart - 8, to = plan.outEnd + 8
            let scale = w / max(1, to - from)
            let x = { (t: TimeInterval) in CGFloat((t - from) * scale) }
            let lane = (h - 16) / 2
            ZStack(alignment: .topLeading) {
                Canvas { context, _ in
                    // Where they play together.
                    let overlap = CGRect(x: x(plan.outStart), y: 0, width: max(2, x(plan.outEnd) - x(plan.outStart)), height: h)
                    context.fill(Path(roundedRect: overlap, cornerRadius: 6), with: .color(.accentColor.opacity(0.16)))
                    if let grid = infoA?.tail {
                        draw(grid, in: &context, top: 0, height: lane, color: .white,
                             at: { grid.time(ofBeat: $0) }, fadeAfter: plan.outEnd, x: x, w: w)
                    }
                    if let grid = infoB?.intro {
                        draw(grid, in: &context, top: lane + 16, height: lane, color: .accentColor,
                             at: { plan.outStart + (grid.time(ofBeat: $0) - plan.inStart) / plan.rate }, fadeBefore: plan.outStart, x: x, w: w)
                    }
                    if let position {
                        let px = x(plan.outStart + position)
                        context.fill(Path(CGRect(x: px - 1, y: 0, width: 2, height: h)), with: .color(.white))
                    }
                }
                Color.clear.contentShape(.rect).frame(height: lane)
                    .gesture(DragGesture(minimumDistance: 4)
                        .onChanged { dragA($0.translation.width, CGFloat(plan.beat) * scale) }
                        .onEnded { _ in dragEnded() })
                Color.clear.contentShape(.rect).frame(height: lane).offset(y: lane + 16)
                    .gesture(DragGesture(minimumDistance: 4)
                        .onChanged { dragB($0.translation.width, CGFloat(plan.beat / plan.rate) * scale) }
                        .onEnded { _ in dragEnded() })
            }
            .accessibilityElement()
            .accessibilityLabel(Text("Transition timeline"))
            .accessibilityHint(Text("Drag the upper song to move where the transition starts in it, the lower one to move where the next song comes in."))
        }
    }

    private func draw(_ grid: BeatGrid, in context: inout GraphicsContext, top: CGFloat, height: CGFloat, color: Color,
                      at time: (Int) -> TimeInterval, fadeAfter: TimeInterval? = nil, fadeBefore: TimeInterval? = nil,
                      x: (TimeInterval) -> CGFloat, w: CGFloat) {
        let loudest = max(0.0001, grid.energy.max() ?? 1)
        let barWidth = max(1.5, (x(time(1)) - x(time(0))) * 0.6)
        for (k, e) in grid.energy.enumerated() {
            let t = time(k)
            let px = x(t)
            guard px > -barWidth, px < w + barWidth else { continue }
            let bar = max(2, CGFloat(e / loudest) * height)
            var shade = color.opacity(0.85)
            if let fadeAfter, t > fadeAfter { shade = color.opacity(0.25) }
            if let fadeBefore, t < fadeBefore { shade = color.opacity(0.25) }
            let rect = CGRect(x: px - barWidth / 2, y: top + (height - bar) / 2, width: barWidth, height: bar)
            context.fill(Path(roundedRect: rect, cornerRadius: barWidth / 2), with: .color(shade))
            if ((k - grid.barPhase) % 4 + 4) % 4 == 0 {
                context.fill(Path(CGRect(x: px - 0.5, y: top, width: 1, height: height)), with: .color(.white.opacity(0.12)))
            }
        }
    }
}
