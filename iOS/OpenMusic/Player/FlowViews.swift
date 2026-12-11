import OpenMusicCore
import SwiftUI

extension TransitionStyle {
    var title: LocalizedStringKey {
        switch self {
        case .auto: "Flow (Automatic)"
        case .blend: "Blend"
        case .filter: "Filter Sweep"
        case .echo: "Echo Out"
        case .cut: "Cut on the Beat"
        case .fade: "Crossfade"
        }
    }

    var detail: LocalizedStringKey {
        switch self {
        case .auto: "Picks for every pair of songs: a blend when their beats fit, an echo when they don't."
        case .blend: "The beats line up, the next song comes in without its bass, and the bass lines swap on a bar."
        case .filter: "The song closes through a falling filter while the next one opens from thin to full."
        case .echo: "The last beat echoes away while the next song starts on the bar."
        case .cut: "Straight into the next song, on the beat."
        case .fade: "A plain crossfade, without matching beats."
        }
    }

    var symbol: String {
        switch self {
        case .auto: "wand.and.stars"
        case .blend: "arrow.triangle.merge"
        case .filter: "camera.filters"
        case .echo: "dot.radiowaves.right"
        case .cut: "scissors"
        case .fade: "circle.lefthalf.filled"
        }
    }
}

/// "Blend · 16 beats".
func transitionLine(_ choice: TransitionChoice) -> Text {
    if choice.style == .cut { return Text(choice.style.title) }
    return Text("\(Text(choice.style.title)) · \(choice.beats) beats")
}

/// The transition after one song: its own, or the default (Flow) / none (Flow off).
struct TransitionMenu: View {
    let track: Track
    @Environment(AppModel.self) private var model

    var body: some View {
        let settings = model.playback.settings
        let own = settings.transition(after: track.id)
        let current = own ?? settings.flowDefault
        Menu {
            Section {
                Button {
                    settings.setTransition(nil, after: track.id)
                } label: {
                    checked(own == nil) { Text(settings.flow ? "Like All Songs" : "No Transition") }
                }
                ForEach(TransitionStyle.allCases, id: \.self) { style in
                    Button {
                        settings.setTransition(TransitionChoice(style: style, beats: current.beats), after: track.id)
                    } label: {
                        Label(style.title, systemImage: own?.style == style ? "checkmark" : style.symbol)
                    }
                }
            } header: {
                Text("Into the Next Song")
            }
            if let own, own.style != .cut {
                Section("Length") {
                    ForEach(TransitionChoice.beatOptions, id: \.self) { beats in
                        Button {
                            settings.setTransition(TransitionChoice(style: own.style, beats: beats), after: track.id)
                        } label: {
                            checked(own.beats == beats) { Text("\(beats) beats") }
                        }
                    }
                }
            }
        } label: {
            Label {
                if let own {
                    transitionLine(own)
                } else if settings.flow {
                    transitionLine(settings.flowDefault)
                } else {
                    Text("Transition")
                }
            } icon: {
                Image(systemName: (own ?? (settings.flow ? settings.flowDefault : nil))?.style.symbol ?? "arrow.triangle.merge")
            }
        }
    }

    @ViewBuilder
    private func checked(_ on: Bool, @ViewBuilder _ title: () -> Text) -> some View {
        if on { Label { title() } icon: { Image(systemName: "checkmark") } } else { title() }
    }
}

/// Settings › Transitions: Flow on or off, and the transition it uses unless a song has its own.
struct FlowSettingsSection: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        @Bindable var settings = model.playback.settings
        Section {
            Toggle(isOn: $settings.flow) {
                Label("Flow", systemImage: "wand.and.stars")
            }
            if settings.flow {
                Picker("Style", selection: $settings.flowDefault.style) {
                    ForEach(TransitionStyle.allCases, id: \.self) { Text($0.title).tag($0) }
                }
                if settings.flowDefault.style != .cut {
                    Picker("Length", selection: $settings.flowDefault.beats) {
                        ForEach(TransitionChoice.beatOptions, id: \.self) { Text("\($0) beats").tag($0) }
                    }
                }
                Toggle("Show Transitions on the Progress Bar", isOn: $settings.flowMarker)
            }
        } footer: {
            VStack(alignment: .leading, spacing: 6) {
                Text("Songs flow into each other like a mix: Flow finds the beat at the end of one song and the start of the next, lines them up, bends the tempo a little and blends with filters. Each song can have its own transition in Playing Next.")
                if settings.flow { Text(settings.flowDefault.style.detail) }
                if settings.flow, settings.flowMarker { Text("The progress bar marks where the next song comes in and how long both play together.") }
            }
        }
    }
}

extension TransitionMix.Volume {
    var title: LocalizedStringKey {
        switch self {
        case .seamless: "Seamless Crossfade"
        case .even: "Even Crossfade"
        case .overlap: "Overlap"
        case .linear: "Fade In and Out"
        case .hardIn: "Hard In, Fade Out"
        case .hardOut: "Fade In, Hard Out"
        case .earlyLate: "Next Song Early, This One Late"
        case .quickIn: "Quick In"
        }
    }
}

extension TransitionMix.EQ {
    var title: LocalizedStringKey {
        switch self {
        case .none: "None"
        case .swapMiddle: "Bass Swap in the Middle"
        case .swapEnd: "Bass Swap at the End"
        case .swapStart: "Bass Swap at the Start"
        case .gradual: "Three-Band Handover"
        case .quickCut: "Quick Bass Cut"
        }
    }
}

extension TransitionMix.Filter {
    var title: LocalizedStringKey {
        switch self {
        case .none: "None"
        case .lowPassOut: "Low-Pass Out"
        case .lowPassIn: "Low-Pass In"
        case .lowPassBoth: "Low-Pass In and Out"
        case .highPassOut: "High-Pass Out"
        case .highPassIn: "High-Pass In"
        case .lowPassOutHighPassIn: "Low-Pass Out, High-Pass In"
        case .lowPassInHighPassOut: "Low-Pass In, High-Pass Out"
        case .closeLate: "Close the Highs at the End"
        }
    }
}

extension TransitionMix.Effect {
    var title: LocalizedStringKey {
        switch self {
        case .none: "None"
        case .echo: "Echo Out"
        }
    }
}
