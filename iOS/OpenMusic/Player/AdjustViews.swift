import OpenMusicCore
import SwiftUI

// The song playing now at its own tempo, and where a song starts and ends. Windows: TempoPanel.cs, TrimHandles.cs,
// MediaMenus.Adjust.cs.

/// What of it is open in Now Playing.
@MainActor
@Observable
final class AdjustState {
    static let shared = AdjustState()
    var showsTempo = false
    /// The song whose handles show on the progress bar, until another one plays or Done.
    private var editing: String?

    func editsTrim(of track: Track?) -> Bool { editing != nil && editing == track?.settingsID }
    func editTrim(of track: Track?) { editing = track?.settingsID }
}

/// "1.25×", in the app's language ("1,25×").
func tempoLabel(_ rate: Double) -> String {
    rate.formatted(.number.precision(.fractionLength(0...2)).locale(AppLanguage.locale)) + "×"
}

extension AppModel {
    /// Start Here and End Here in the song's menu, with Undo.
    func trimHere(_ track: Track, start: Bool) {
        // The song may have changed while the menu was open.
        guard player.current?.settingsID == track.settingsID else { return }
        changeTrim(of: track) {
            guard let seconds = start ? player.startHere() : player.endHere() else { return nil }
            let at = Scrubber.format(seconds)
            return start ? String(localized: "From now on this song starts at \(at).", bundle: .app)
                : String(localized: "From now on this song ends at \(at).", bundle: .app)
        }
    }

    func removeTrim(of track: Track) {
        AdjustState.shared.editTrim(of: nil)
        changeTrim(of: track) {
            player.setTrim(.none, for: track) ? String(localized: "The song plays from start to end again.", bundle: .app) : nil
        }
    }

    /// `change` returns what to say about it, nil when nothing changed.
    private func changeTrim(of track: Track, _ change: () -> String?) {
        let before = player.trim(of: track)
        guard let text = change() else { return }
        show(Toast(text: text, undo: { [weak self] in self?.player.setTrim(before, for: track) }))
    }
}

/// Tempo & Pitch and Start and End in Now Playing's menu.
struct AdjustMenu: View {
    let track: Track
    @Environment(AppModel.self) private var model

    var body: some View {
        let player = model.player
        if player.canSetTempo {
            Button {
                AdjustState.shared.showsTempo = true
            } label: {
                Label("Tempo & Pitch", systemImage: "gauge.with.dots.needle.67percent")
                if player.rate != 1 { Text(verbatim: tempoLabel(player.rate)) }
            }
        }
        // In sync every device plays the song whole.
        if !player.isInSync {
            Menu("Start and End", systemImage: "arrow.left.and.right") {
                Button("Start Here", systemImage: "arrow.right.to.line") { model.trimHere(track, start: true) }
                Button("End Here", systemImage: "arrow.left.to.line") { model.trimHere(track, start: false) }
                Divider()
                Button("Set on the Progress Bar", systemImage: "slider.horizontal.below.rectangle") {
                    AdjustState.shared.editTrim(of: track)
                    model.show(AppModel.Toast(text: String(localized: "Drag the two handles on the progress bar to where the song should start and end.", bundle: .app),
                                              symbol: "arrow.left.and.right"))
                }
                RemoveTrimButton(track: track)
            }
        }
    }
}

/// Remove Start and End, for a song that has any.
struct RemoveTrimButton: View {
    let track: Track
    @Environment(AppModel.self) private var model

    var body: some View {
        if !model.player.trim(of: track).isEmpty {
            Button("Remove Start and End", systemImage: "arrow.uturn.backward") { model.removeTrim(of: track) }
        }
    }
}

/// The tempo in steps of 0.05, whether the pitch stays, and whether it is remembered for this song.
struct TempoSheet: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        let player = model.player
        let tempo = player.tempo
        NavigationStack {
            Form {
                Section {
                    VStack(spacing: 12) {
                        Text(verbatim: tempoLabel(tempo.rate))
                            .font(.system(.largeTitle, design: .rounded, weight: .bold).monospacedDigit())
                            .contentTransition(.numericText())
                            .accessibilityHidden(true)
                        HStack(spacing: 4) {
                            step("minus", "Slower", -1)
                            Slider(value: Binding(get: { tempo.rate }, set: { player.setTempo(SongTempo(rate: $0, keepPitch: tempo.keepPitch)) }),
                                   in: SongTempo.range, step: SongTempo.step) { Text("Tempo") }
                                .accessibilityValue(tempoLabel(tempo.rate))
                            step("plus", "Faster", 1)
                        }
                        .buttonStyle(.borderless)
                    }
                    .padding(.vertical, 4)
                    Button("Back to 1×") { player.resetTempo() }
                        .disabled(tempo.isNormal && !player.remembersTempo)
                }
                Section {
                    Toggle("Keep Pitch", isOn: Binding(get: { tempo.keepPitch }, set: { player.setTempo(SongTempo(rate: tempo.rate, keepPitch: $0)) }))
                } footer: {
                    Text("When off, the pitch goes up and down with the tempo, as on a record player.")
                }
                Section {
                    Toggle("Remember for This Song", isOn: Binding(get: { player.remembersTempo }, set: { player.rememberTempo($0) }))
                } footer: {
                    Text("Otherwise the tempo holds for every song until you go back to 1× or close Songless.")
                }
            }
            .disabled(!player.canSetTempo)
            .navigationTitle("Tempo & Pitch")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .confirmationAction) { Button("Done") { dismiss() } }
            }
        }
        .presentationDetents([.medium, .large])
    }

    private func step(_ symbol: String, _ name: LocalizedStringKey, _ steps: Int) -> some View {
        Button { model.player.setTempo(model.player.tempo.moved(steps)) } label: {
            Image(systemName: symbol).fontWeight(.semibold).frame(width: 44, height: 44).contentShape(.rect)
        }
        .accessibilityLabel(name)
    }
}

/// Between the times under the progress bar while the song doesn't play at 1x: a tap goes back to 1x, touch and hold
/// opens Tempo & Pitch. Done takes its place while the handles of Start and End show, and Flow's line for the moment it
/// has something to say (`FlowLine`). Nothing otherwise.
private struct AdjustBadge: View {
    /// How far it is from the times to the buttons below them.
    let gap: CGFloat
    @Environment(AppModel.self) private var model
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        // Makes way for Flow's line as that comes, and is back as it goes.
        let givesWay = model.player.rate != 1 && model.flowNow != nil
        ZStack { badge(givesWay: givesWay) }
            .animation(.easeInOut(duration: reduceMotion ? FlowMarkMotion.calmSeconds : FlowMarkMotion.wordsSeconds), value: givesWay)
    }

    @ViewBuilder private func badge(givesWay: Bool) -> some View {
        let player = model.player
        if AdjustState.shared.editsTrim(of: player.current) {
            Button { AdjustState.shared.editTrim(of: nil) } label: { chip(Text("Done")) }
                .buttonStyle(PressScale())
        } else if player.rate != 1, !givesWay {
            let label = tempoLabel(player.rate)
            Menu {
                Button("Tempo & Pitch", systemImage: "gauge.with.dots.needle.67percent") { AdjustState.shared.showsTempo = true }
                Button("Back to 1×", systemImage: "arrow.uturn.backward") { player.resetTempo() }
            } label: {
                chip(Text(verbatim: label))
            } primaryAction: {
                player.resetTempo()
            }
            .accessibilityLabel(String(localized: "Tempo \(label)", bundle: .app))
            .accessibilityHint("Back to 1×")
            .transition(.opacity)
        }
    }

    private func chip(_ text: Text) -> some View {
        text.font(.caption.weight(.bold).monospacedDigit())
            .foregroundStyle(.white)
            .padding(.horizontal, 10)
            .padding(.vertical, 3)
            .background(.white.opacity(0.18), in: .capsule)
            // What can be touched is the chip and the gap below it, not above it: there the bar is dragged.
            .padding(.bottom, gap - 3)
            .frame(minWidth: 60)
            .contentShape(.rect)
    }
}

/// One of the song's own ends on the progress bar: a bracket with a grip above the bar while it can be dragged.
private struct TrimHandle: View {
    let isStart: Bool
    let seconds: TimeInterval
    let length: TimeInterval
    let width: CGFloat
    let set: (TimeInterval) -> Void
    @Environment(\.swipeDownToClose) private var closing
    @State private var drag: ScrubDrag?

    var body: some View {
        let fraction = min(1, max(0, drag?.fraction ?? seconds / length))
        let x = width * fraction
        ZStack(alignment: isStart ? .bottomTrailing : .bottomLeading) {
            Color.clear
            VStack(spacing: 0) {
                Image(systemName: isStart ? "chevron.right" : "chevron.left")
                    .font(.system(size: 9, weight: .heavy))
                    .foregroundStyle(.black)
                    .frame(width: 18, height: 18)
                    .background(.white, in: .circle)
                Capsule().fill(.white).frame(width: 2.5, height: 16)
            }
            .frame(width: 18)
            .shadow(color: .black.opacity(0.3), radius: 2, y: 1)
        }
        .frame(width: 44, height: 44)
        .contentShape(.rect)
        .overlay(alignment: isStart ? .topTrailing : .topLeading) {
            if drag != nil {
                Text(verbatim: Scrubber.format(fraction * length))
                    .font(.caption.weight(.bold).monospacedDigit())
                    .foregroundStyle(.white)
                    .padding(.horizontal, 8)
                    .padding(.vertical, 3)
                    .background(.black.opacity(0.6), in: .capsule)
                    .fixedSize()
                    .offset(y: -22)
            }
        }
        .gesture(ScrubPan(drag: $drag, position: seconds / length, width: width, enabled: true, closing: closing) { set($0 * length) })
        // The line stands on the place itself; the touch area lies to its outer side, so close ends don't cover each other.
        .offset(x: isStart ? x - 44 + 9 : x - 9, y: 11 + 8 - 44)
        .sensoryFeedback(.selection, trigger: drag == nil)
        .accessibilityElement()
        .accessibilityLabel(isStart ? "Start of Song" : "End of Song")
        .accessibilityValue(Scrubber.format(seconds))
        .accessibilityAdjustableAction { direction in set(seconds + (direction == .increment ? 1 : -1)) }
    }
}

/// The song's own start and end over the progress bar: two thin marks, or the two handles while they are being set.
private struct TrimMarks: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        let player = model.player
        let length = player.duration ?? player.current?.duration ?? 0
        let trim = player.currentTrim
        let editing = AdjustState.shared.editsTrim(of: player.current) && !player.isInSync
        if length > SongTrim.minLength, editing || !trim.isEmpty, let track = player.current {
            GeometryReader { geo in
                ZStack(alignment: .topLeading) {
                    if editing {
                        TrimHandle(isStart: true, seconds: trim.start ?? 0, length: length, width: geo.size.width) {
                            player.setTrim(player.storedTrim.settingStart($0, length: length), for: track)
                        }
                        TrimHandle(isStart: false, seconds: trim.end ?? length, length: length, width: geo.size.width) {
                            player.setTrim(player.storedTrim.settingEnd($0, length: length), for: track)
                        }
                    } else {
                        ForEach([trim.start, trim.end].compactMap { $0 }, id: \.self) { seconds in
                            Capsule().fill(.white)
                                .frame(width: 2.5, height: 14)
                                .offset(x: geo.size.width * seconds / length - 1.25, y: ScrubBar.height / 2 - 7)
                        }
                        .allowsHitTesting(false)
                        .accessibilityHidden(true)
                    }
                }
            }
            .frame(height: ScrubBar.height)
        }
    }
}

extension View {
    /// On the progress bar in Now Playing: the song's own start and end, and its tempo. Draws nothing for a song without.
    /// `gap`: the space under the progress bar, up to the buttons.
    func songAdjustments(gap: CGFloat) -> some View {
        overlay(alignment: .top) { TrimMarks() }
            // Centered on the times; its touch area reaches through the gap below them, up to the buttons.
            .overlay(alignment: .bottom) { AdjustBadge(gap: gap).offset(y: gap) }
    }

    /// The sheet Tempo & Pitch opens over Now Playing.
    func tempoSheet() -> some View { modifier(TempoSheetHost()) }
}

private struct TempoSheetHost: ViewModifier {
    @State private var state = AdjustState.shared

    func body(content: Content) -> some View {
        content
            .sheet(isPresented: $state.showsTempo) { TempoSheet() }
            .onDisappear { state.editTrim(of: nil) }
    }
}
