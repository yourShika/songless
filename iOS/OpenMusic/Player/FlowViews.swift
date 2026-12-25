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

extension FlowRecipe {
    /// What Flow Classic's way is called where there is no room to describe it.
    var title: LocalizedStringKey {
        switch self {
        case .blend: "Blend"
        case .drop: "Drop In"
        case .quick: "Quick Mix"
        case .handover: "Handover"
        case .wash: "Wash Out"
        case .lift: "Lift"
        case .dive: "Dive"
        case .trail: "Trail Off"
        case .sink: "Sink Away"
        case .playOut: "Play Out"
        case .cut: TransitionStyle.cut.title
        }
    }
}

extension FlowVersion {
    var title: LocalizedStringKey {
        switch self {
        case .classic: "Flow Classic"
        case .experimental: "Flow Experimental (Beta)"
        }
    }

    var detail: LocalizedStringKey {
        switch self {
        case .classic: "The mix as you know it. A change applies from the next transition."
        case .experimental: "A gentler way to mix: top, middle and bass change over at their own pace, without loud effects. Still being worked on. A change applies from the next transition."
        }
    }
}

extension FlowCharacter {
    var title: LocalizedStringKey {
        switch self {
        case .natural: "Natural"
        case .balanced: "Balanced"
        case .creative: "Creative"
        }
    }

    var detail: LocalizedStringKey {
        switch self {
        case .natural: "As unnoticed as possible."
        case .balanced: "Between unnoticed and mixed."
        case .creative: "Mixes more audibly and with more variety."
        }
    }
}

extension FlowLength {
    var title: LocalizedStringKey {
        switch self {
        case .automatic: "Automatic"
        case .short: "Short (up to 4 s)"
        case .medium: "Medium (4 to 10 s)"
        case .long: "Long (9 s and more)"
        }
    }
}

extension FlowBlend {
    var title: LocalizedStringKey {
        switch self {
        case .silk: "Silk Blend"
        case .harmonic: "Harmonic Blend"
        case .bass: "Smooth Bass Transfer"
        case .floating: "Floating"
        case .layered: "Layered Blend"
        case .vocal: "Vocal Safe"
        case .outro: "Natural Outro"
        case .invisible: "Invisible"
        case .bridge: "Energy Bridge"
        case .rhythm: "Rhythm Blend"
        case .separation: "Soft Separation"
        case .ambient: "Ambient Blend"
        }
    }

    var detail: LocalizedStringKey {
        switch self {
        case .silk: "The two songs melt into each other, all of the sound almost together."
        case .harmonic: "Beats and keys fit, so both play together for a long time, the next one first softly underneath."
        case .bass: "The next song comes in without its bass, then takes it over on a bar."
        case .floating: "This song dies away while the next one rises from the background."
        case .layered: "First the top, then the middle, then the bass goes to the next song."
        case .vocal: "The voices change over where nobody sings."
        case .outro: "The ending is heard almost to its end, with the next song coming in under it."
        case .invisible: "A short, plain crossfade. These songs need no more."
        case .bridge: "One song is much louder than the other, so their levels meet first."
        case .rhythm: "On one beat and brief: the drums change over within a beat."
        case .separation: "These songs don't go together: this one leaves, a breath, then the next one comes."
        case .ambient: "Calm music without a beat: very long and very slow."
        }
    }
}

extension FlowReason {
    var text: LocalizedStringKey {
        switch self {
        case .kept: "You kept this way for these two songs."
        case .sameBeat: "Both songs run on one beat."
        case .temposApart: "Their tempos are too far apart to match."
        case .noBeat: "At least one song has no steady beat."
        case .keysFit: "Their keys go together."
        case .keysClash: "Their keys clash, so they are together only briefly."
        case .bothBass: "Both have strong bass, so only one plays it at a time."
        case .voices: "The voices keep out of each other's way."
        case .quietEnding: "This song has a quiet ending."
        case .quietStart: "The next song starts quietly."
        case .levelsApart: "One song is much louder than the other."
        case .calm: "Both songs are calm there."
        case .alike: "The songs already go together well."
        case .notMeasured: "Not everything could be measured, so it stays simple."
        }
    }
}

extension FlowPlan {
    /// What the way it goes is called, whichever Flow made it.
    var title: LocalizedStringKey { score?.blend.title ?? recipe?.title ?? style.title }
    var detail: LocalizedStringKey { score?.blend.detail ?? recipe?.detail ?? style.detail }
}

extension FlowMark {
    /// The way it goes; one made for the two songs is the listener's own, whatever it came from.
    var title: LocalizedStringKey { isOwn ? "Your Transition" : blend?.title ?? recipe?.title ?? style.title }
}

extension PlaybackSettings {
    /// The transition of songs nothing is kept for: Flow Classic's default, or what Flow Experimental makes of them.
    var defaultTransition: TransitionChoice { FlowTaste.defaultChoice(version: flowVersion, classic: flowDefault) }
}

/// "Blend · 16 beats"; with an automatic length "Blend · Automatic Length", Flow (Automatic) alone, and a way of Flow
/// Experimental kept for the songs by its name. `isOwn`: made for two songs, "Your Transition · Blend · 16 beats"
/// (`TransitionChoice.wording`).
func transitionLine(_ choice: TransitionChoice, isOwn: Bool = false) -> Text { transitionLine(choice.wording(isOwn: isOwn)) }

func transitionLine(_ words: TransitionWording) -> Text {
    let way = words.isCustom ? Text("Custom") : (words.blend?.title ?? words.style?.title).map { Text($0) }
    let own = Text("Your Transition")
    let line = words.isOwn ? way.map { Text("\(own) · \($0)") } ?? own : way ?? Text(TransitionStyle.auto.title)
    if let beats = words.beats { return Text("\(line) · \(beats) beats") }
    return words.saysAutomaticLength ? Text("\(line) · Automatic Length") : line
}

/// A length to pick: "Automatic" (Flow picks it for each pair of songs) or "16 beats".
func lengthTitle(_ beats: Int) -> Text {
    beats <= TransitionChoice.automaticBeats ? Text("Automatic") : Text("\(beats) beats")
}

/// The transition after one song: its own, or the default (Flow) / none (Flow off).
struct TransitionMenu: View {
    let track: Track
    /// The song after it: with a transition made for the two, that one plays, whatever is picked here.
    var next: Track?
    /// The touch area's side, where the menu is only its symbol.
    var area: CGFloat?
    @Environment(AppModel.self) private var model

    var body: some View {
        let settings = model.playback.settings
        let id = DownloadCenter.songID(track)
        let own = settings.transition(after: id)
        let pair = next.flatMap { settings.transition(from: id, to: DownloadCenter.songID($0)) }
        let current = own ?? settings.defaultTransition
        Menu {
            Section {
                Button {
                    settings.setTransition(nil, after: id)
                } label: {
                    checked(own == nil) { Text(settings.flow ? "Like All Songs" : "No Transition") }
                }
                ForEach(TransitionStyle.allCases, id: \.self) { style in
                    Button {
                        // Flow (Automatic) picks the length too; another style keeps the length as it was.
                        let beats = style == .auto ? TransitionChoice.automaticBeats : current.beats
                        settings.setTransition(TransitionChoice(style: style, beats: beats), after: id)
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
                            settings.setTransition(TransitionChoice(style: own.style, beats: beats), after: id)
                        } label: {
                            let on = beats == TransitionChoice.automaticBeats ? own.isAutomaticLength : own.beats == beats
                            checked(on) { lengthTitle(beats) }
                        }
                    }
                }
            }
        } label: {
            if let area { label(own, pair).frame(width: area, height: area).contentShape(.rect) } else { label(own, pair) }
        }
    }

    private func label(_ own: TransitionChoice?, _ pair: TransitionChoice?) -> some View {
        let settings = model.playback.settings
        return Label {
            if let pair {
                transitionLine(pair, isOwn: true)
            } else if let own {
                transitionLine(own)
            } else if settings.flow {
                transitionLine(settings.defaultTransition)
            } else {
                Text("Transition")
            }
        } icon: {
            Image(systemName: pair != nil ? "slider.horizontal.3" : (own ?? (settings.flow ? settings.defaultTransition : nil))?.style.symbol ?? "arrow.triangle.merge")
        }
    }

    @ViewBuilder
    private func checked(_ on: Bool, @ViewBuilder _ title: () -> Text) -> some View {
        if on { Label { title() } icon: { Image(systemName: "checkmark") } } else { title() }
    }
}

/// Settings › Transitions with Flow picked: which Flow, and what belongs to it. Each keeps its own settings.
struct FlowSettingsSection: View {
    @Environment(AppModel.self) private var model
    /// The slider while a finger moves it: saved when it lets go, so nothing is planned again on the way.
    @State private var intensity: Double?
    @State private var dragsIntensity = false
    @State private var showsAdvanced = false

    var body: some View {
        @Bindable var settings = model.playback.settings
        Section {
            Picker("Flow Version", selection: $settings.flowVersion.animation()) {
                ForEach(FlowVersion.allCases, id: \.self) { Text($0.title).tag($0) }
            }
        } header: {
            Text("Flow")
        } footer: {
            Text(settings.flowVersion.detail)
        }
        switch settings.flowVersion {
        case .classic: classic(settings)
        case .experimental: experimental(settings)
        }
        Section {
            Toggle("Show Transitions on the Progress Bar", isOn: $settings.flowMarker)
        } footer: {
            if settings.flowMarker { Text("The progress bar marks where the next song comes in and how long both play together.") }
        }
    }

    private func classic(_ settings: PlaybackSettings) -> some View {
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
        } footer: {
            VStack(alignment: .leading, spacing: 6) {
                Text("Songs flow into each other like a mix: Flow finds the beat at the end of one song and the start of the next, lines them up, bends the tempo a little and blends with filters. Each song can have its own transition in Playing Next.")
                Text(settings.flowDefault.style.detail)
                // Flow (Automatic)'s own text already says it picks the length.
                if settings.flowDefault.isAutomaticLength, settings.flowDefault.style != .auto, settings.flowDefault.style != .cut {
                    Text("Flow picks how many beats each transition takes, to fit the two songs.")
                }
            }
        }
    }

    private func experimental(_ settings: PlaybackSettings) -> some View {
        @Bindable var settings = settings
        return Section {
            Picker(selection: $settings.flowTaste.character) {
                ForEach(FlowCharacter.allCases, id: \.self) { Text($0.title).tag($0) }
            } label: {
                described("Character", settings.flowTaste.character.detail)
            }
            Picker("Length", selection: $settings.flowTaste.length) {
                ForEach(FlowLength.allCases, id: \.self) { Text($0.title).tag($0) }
            }
            intensityRow(settings)
            DisclosureGroup(isExpanded: $showsAdvanced) {
                toggle("Smart Bass Handover", "Only one song has the bass at a time.", $settings.flowTaste.bassHandover)
                toggle("Protect Vocals", "Doesn't cut lines off or let two voices sing at once. Needs synced lyrics.", $settings.flowTaste.protectVocals)
                toggle("Mind the Harmony", "Songs whose keys clash are together only briefly.", $settings.flowTaste.harmony)
                toggle("Even Out Loudness", "Looks for places where the music goes on without a dip or a jump.", $settings.flowTaste.evenLoudness)
                toggle("Prefer Natural Endings", "An ending that dies away is heard almost to its end.", $settings.flowTaste.naturalOutros)
                // The same setting as Flow Classic's and Crossfade's further down, which isn't shown twice.
                toggle(GaplessAlbumsText.title, GaplessAlbumsText.detail, $settings.gaplessAlbums)
            } label: {
                Text("Advanced")
            }
        }
    }

    private func intensityRow(_ settings: PlaybackSettings) -> some View {
        let shown = Int((intensity ?? Double(settings.flowTaste.intensity)).rounded())
        return VStack(alignment: .leading, spacing: 8) {
            LabeledContent("Effect Intensity") {
                Text(verbatim: percent(shown)).monospacedDigit().foregroundStyle(.secondaryText)
            }
            Slider(value: Binding(get: { intensity ?? Double(settings.flowTaste.intensity) }, set: { intensity = $0 }),
                   in: 0...100, step: 5) {
                Text("Effect Intensity")
            } onEditingChanged: { editing in
                dragsIntensity = editing
                if !editing { keepIntensity(settings) }
            }
            .accessibilityValue(Text(verbatim: percent(shown)))
            Text("How far apart top, middle and bass change over, and how much room a song leaves in. At 0 % only the volumes move.")
                .font(.footnote).foregroundStyle(.secondaryText)
        }
        .padding(.vertical, 4)
        // Moved without a finger (VoiceOver's swipes may not say when they are done), or the page is left meanwhile.
        .task(id: intensity) {
            guard intensity != nil, !dragsIntensity else { return }
            try? await Task.sleep(for: .milliseconds(600))
            if !Task.isCancelled, !dragsIntensity { keepIntensity(settings) }
        }
        .onDisappear { keepIntensity(settings) }
    }

    private func keepIntensity(_ settings: PlaybackSettings) {
        guard let moved = intensity else { return }
        intensity = nil
        let wanted = Int(moved.rounded())
        if settings.flowTaste.intensity != wanted { settings.flowTaste.intensity = wanted }
    }

    private func percent(_ value: Int) -> String { (Double(value) / 100).formatted(.percent.precision(.fractionLength(0)).locale(model.locale)) }

    private func toggle(_ title: LocalizedStringKey, _ detail: LocalizedStringKey, _ isOn: Binding<Bool>) -> some View {
        Toggle(isOn: isOn) { described(title, detail) }
    }

    private func described(_ title: LocalizedStringKey, _ detail: LocalizedStringKey) -> some View {
        VStack(alignment: .leading, spacing: 2) {
            Text(title)
            Text(detail).font(.footnote).foregroundStyle(.secondaryText)
        }
    }
}

/// The switch for albums that run on without a transition: its own section in Settings › Transitions, or, with Flow
/// Experimental, one of its advanced ones.
enum GaplessAlbumsText {
    static let title: LocalizedStringKey = "Don't Crossfade Within Albums"
    static let detail: LocalizedStringKey = "An album that plays in its order runs from song to song, as the record was made. Crossfade works for songs from YouTube Music; Spotify uses its own setting in the Spotify app."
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
