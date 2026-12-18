import OpenMusicCore
import SwiftUI

extension Equalizer.Preset {
    var title: LocalizedStringKey {
        switch self {
        case .flat: "Flat"
        case .bassBoost: "Bass Booster"
        case .bassReducer: "Bass Reducer"
        case .trebleBoost: "Treble Booster"
        case .trebleReducer: "Treble Reducer"
        case .vocal: "Vocal Booster"
        case .loudness: "Loudness"
        case .rock: "Rock"
        case .pop: "Pop"
        case .electronic: "Electronic"
        case .hipHop: "Hip-Hop"
        case .acoustic: "Acoustic"
        case .classical: "Classical"
        case .jazz: "Jazz"
        case .lateNight: "Late Night"
        case .smallSpeakers: "Small Speakers"
        }
    }
}

/// Settings › Equalizer: on or off, a preset, and ten bands to move by hand.
struct EqualizerPage: View {
    @Environment(AppModel.self) private var model
    @State private var eq = Equalizer.shared
    @AppStorage(SettingSharing.sameEqualizerKey) private var sameEverywhere = false
    @AppStorage(OutputEqualizers.key) private var perOutput = false

    private var sharesLibrary: Bool { model.hub?.isPaired == true && model.hub?.sharesLibrary == true }

    var body: some View {
        List {
            Section {
                Toggle("Equalizer", isOn: $eq.isOn)
            } footer: {
                Text("Works for YouTube Music, SoundCloud and downloaded songs. Spotify's audio is protected and plays as it comes.")
            }
            if sameEverywhere || model.hub?.isPaired == true {
                Section {
                    Toggle("Same Equalizer on All Devices", isOn: $sameEverywhere)
                        .onChange(of: sameEverywhere) { if sameEverywhere { model.sharing.equalizer?.turnedOn() } }
                        // It travels with the shared library.
                        .disabled(!sharesLibrary && !sameEverywhere)
                } footer: {
                    if !sharesLibrary {
                        Text("For this, “Share Playlists, Plays and More” has to be on in Settings › Devices & Hub.")
                    }
                    Text("What you change here also changes on your other devices that have this switched on, and the other way round. Leave it off if you listen with different headphones or speakers.")
                }
            }
            Section {
                Toggle("Remember per Output Device", isOn: $perOutput)
                    // From now on: the output playing now keeps what it sounds like.
                    .onChange(of: perOutput) { OutputEqualizers.shared.changed() }
            } footer: {
                Text("Headphones, speakers and the car each keep their own equalizer settings.")
            }
            Section("Preset") {
                ScrollView(.horizontal) {
                    HStack(spacing: 8) {
                        ForEach(Equalizer.Preset.allCases) { preset in
                            let on = eq.preset == preset
                            Button {
                                withAnimation(.snappy) { eq.apply(preset) }
                            } label: {
                                Text(preset.title)
                                    .font(.subheadline.weight(.semibold))
                                    .padding(.horizontal, 14)
                                    .padding(.vertical, 7)
                                    .foregroundStyle(on ? Color.onAccent : Color.primary)
                                    .background(on ? AnyShapeStyle(Color.songless.gradient) : AnyShapeStyle(.fill.tertiary), in: .capsule)
                            }
                            .buttonStyle(.plain)
                        }
                    }
                    .padding(.vertical, 4)
                }
                .scrollIndicators(.hidden)
                .listRowInsets(EdgeInsets(top: 6, leading: 16, bottom: 6, trailing: 16))
            }
            Section {
                VStack(spacing: 10) {
                    EQCurve(gains: eq.gains)
                        .frame(height: 64)
                    HStack(alignment: .bottom, spacing: 0) {
                        ForEach(Equalizer.frequencies.indices, id: \.self) { band in
                            BandSlider(band: band, eq: eq)
                                .frame(maxWidth: .infinity)
                        }
                    }
                }
                .padding(.vertical, 8)
                .opacity(eq.isOn ? 1 : 0.45)
                .disabled(!eq.isOn)
            } header: {
                Text(eq.preset.map { $0.title } ?? "Custom")
            } footer: {
                Text("Boosts lower the whole song a little first, so it doesn't distort.")
            }
        }
        .navigationTitle("Equalizer")
    }
}

/// One band: its gain, a vertical slider, and its frequency.
private struct BandSlider: View {
    let band: Int
    let eq: Equalizer
    private let height: CGFloat = 170

    var body: some View {
        let gain = eq.gains[band]
        VStack(spacing: 6) {
            Text(verbatim: gain == 0 ? "0" : String(format: "%+.1f", gain))
                .font(.caption2.monospacedDigit())
                .foregroundStyle(.secondary)
            Slider(value: Binding(get: { eq.gains[band] }, set: { eq.set(band: band, to: $0) }),
                   in: Equalizer.range, step: 0.5)
                .frame(width: height)
                .rotationEffect(.degrees(-90))
                .frame(width: 30, height: height)
                .tint(Color.songless)
            Text(verbatim: Self.label(Equalizer.frequencies[band]))
                .font(.caption2.weight(.semibold))
                .foregroundStyle(.secondary)
        }
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(Text(verbatim: Self.label(Equalizer.frequencies[band]) + "Hz"))
        .accessibilityValue(Text(verbatim: String(format: "%+.1f dB", gain)))
        .accessibilityAdjustableAction { direction in
            eq.set(band: band, to: gain + (direction == .increment ? 0.5 : -0.5))
        }
    }

    static func label(_ hz: Double) -> String { hz >= 1000 ? "\(Int(hz / 1000))k" : "\(Int(hz))" }
}

/// The gains as a smooth line over the bands, with the 0 dB line.
private struct EQCurve: View {
    let gains: [Double]

    var body: some View {
        Canvas { context, size in
            let mid = size.height / 2
            var zero = Path()
            zero.move(to: CGPoint(x: 0, y: mid))
            zero.addLine(to: CGPoint(x: size.width, y: mid))
            context.stroke(zero, with: .color(.secondary.opacity(0.4)), style: StrokeStyle(lineWidth: 1, dash: [3, 3]))
            guard gains.count > 1 else { return }
            let points = gains.enumerated().map { i, g in
                CGPoint(x: size.width * (CGFloat(i) + 0.5) / CGFloat(gains.count), y: mid - CGFloat(g / 12) * (mid - 4))
            }
            var line = Path()
            line.move(to: CGPoint(x: 0, y: points[0].y))
            line.addLine(to: points[0])
            for i in 1..<points.count {
                let a = points[i - 1], b = points[i]
                let c = (a.x + b.x) / 2
                line.addCurve(to: b, control1: CGPoint(x: c, y: a.y), control2: CGPoint(x: c, y: b.y))
            }
            line.addLine(to: CGPoint(x: size.width, y: points[points.count - 1].y))
            var fill = line
            fill.addLine(to: CGPoint(x: size.width, y: mid))
            fill.addLine(to: CGPoint(x: 0, y: mid))
            fill.closeSubpath()
            context.fill(fill, with: .color(Color.songless.opacity(0.18)))
            context.stroke(line, with: .color(Color.songless), style: StrokeStyle(lineWidth: 2.5, lineCap: .round))
        }
        .animation(.snappy, value: gains)
        .accessibilityHidden(true)
    }
}
