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
        case .auto: "Listens to both songs and picks what suits them: how they meet, on which bar, and for how many beats."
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

extension FlowRecipe {
    /// What Automatic does with the two songs at hand.
    var detail: LocalizedStringKey {
        switch self {
        case .blend: TransitionStyle.blend.detail
        case .drop: "The next song builds up underneath, and its drop takes over."
        case .quick: "A short mix on one beat, then the next song has the bass."
        case .handover: "Highs, middle and bass pass to the next song one after another."
        case .wash: "This song sinks away under the next one, on one beat."
        case .lift: "This song thins out, then the next one comes in at full strength on its first beat."
        case .dive: "This song grows muffled, then the next one comes in at full strength on its first beat."
        case .trail: "This song stops on the next one's first beat, and its last sound trails off."
        case .sink: "This song sinks away while the quiet start of the next one comes up."
        case .playOut: "This song plays out, and the next one comes up under its quiet ending."
        case .cut: TransitionStyle.cut.detail
        }
    }
}

/// "Blend · 16 beats"; with an automatic length "Blend · Automatic Length", and Flow (Automatic) alone.
func transitionLine(_ choice: TransitionChoice) -> Text {
    if choice.style == .cut { return Text(choice.style.title) }
    if choice.isAutomaticLength {
        return choice.style == .auto ? Text(choice.style.title) : Text("\(Text(choice.style.title)) · Automatic Length")
    }
    return Text("\(Text(choice.style.title)) · \(choice.beats) beats")
}

/// A length to pick: "Automatic" (Flow picks it for each pair of songs) or "16 beats".
func lengthTitle(_ beats: Int) -> Text {
    beats <= TransitionChoice.automaticBeats ? Text("Automatic") : Text("\(beats) beats")
}

/// The transition after one song: its own, or the default (Flow) / none (Flow off).
struct TransitionMenu: View {
    let track: Track
    /// The touch area's side, where the menu is only its symbol.
    var area: CGFloat?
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
                        // Flow (Automatic) picks the length too; another style keeps the length as it was.
                        let beats = style == .auto ? TransitionChoice.automaticBeats : current.beats
                        settings.setTransition(TransitionChoice(style: style, beats: beats), after: track.id)
                    } label: {
                        Label(style.title, systemImage: own?.style == style ? "checkmark" : style.symbol)
                    }
                }
            } header: {
                Text("Into the Next Song")
            }
            if let own, own.style != .cut {
                Section("Length") {
                    ForEach(TransitionChoice.lengthOptions, id: \.self) { beats in
                        Button {
                            settings.setTransition(TransitionChoice(style: own.style, beats: beats), after: track.id)
                        } label: {
                            let on = beats == TransitionChoice.automaticBeats ? own.isAutomaticLength : own.beats == beats
                            checked(on) { lengthTitle(beats) }
                        }
                    }
                }
            }
        } label: {
            if let area { label(own).frame(width: area, height: area).contentShape(.rect) } else { label(own) }
        }
    }

    private func label(_ own: TransitionChoice?) -> some View {
        let settings = model.playback.settings
        return Label {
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

    @ViewBuilder
    private func checked(_ on: Bool, @ViewBuilder _ title: () -> Text) -> some View {
        if on { Label { title() } icon: { Image(systemName: "checkmark") } } else { title() }
    }
}

/// Settings › Transitions with Flow picked: the transition it uses unless a song has its own.
struct FlowSettingsSection: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        @Bindable var settings = model.playback.settings
        Section {
            Picker("Style", selection: Binding(get: { settings.flowDefault.style }, set: { style in
                // Flow (Automatic) picks the length too.
                var choice = settings.flowDefault
                choice.style = style
                if style == .auto { choice.beats = TransitionChoice.automaticBeats }
                settings.flowDefault = choice
            })) {
                ForEach(TransitionStyle.allCases, id: \.self) { Text($0.title).tag($0) }
            }
            if settings.flowDefault.style != .cut {
                Picker("Length", selection: Binding(get: { max(TransitionChoice.automaticBeats, settings.flowDefault.beats) },
                                                    set: { settings.flowDefault.beats = $0 })) {
                    ForEach(TransitionChoice.lengthOptions, id: \.self) { lengthTitle($0).tag($0) }
                }
            }
            Toggle("Show Transitions on the Progress Bar", isOn: $settings.flowMarker)
        } header: {
            Text("Flow")
        } footer: {
            VStack(alignment: .leading, spacing: 6) {
                Text("Songs flow into each other like a mix: Flow finds the beat at the end of one song and the start of the next, lines them up, bends the tempo a little and blends with filters. Each song can have its own transition in Playing Next.")
                Text(settings.flowDefault.style.detail)
                // Flow (Automatic)'s own text already says it picks the length.
                if settings.flowDefault.isAutomaticLength, settings.flowDefault.style != .auto, settings.flowDefault.style != .cut {
                    Text("Flow picks how many beats each transition takes, to fit the two songs.")
                }
                if settings.flowMarker { Text("The progress bar marks where the next song comes in and how long both play together.") }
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
        case .trail: "Trail Off"
        }
    }
}
