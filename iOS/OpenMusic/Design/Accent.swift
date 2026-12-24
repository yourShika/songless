import OpenMusicCore
import SwiftUI
import UIKit

/// Settings › Accent Color: buttons, switches, the selected tab, links. Automatic takes the playing song's color (gray
/// covers and silence leave Songless's sea green); or always the sea green, or a color of your own. `Color.songless` reads
/// it, and views that use that color redraw when it changes.
@Observable final class AccentStore {
    static let shared = AccentStore()
    static let defaultsKey = "app.accent"

    /// The colors Settings offers besides your own (the same as on Windows, AccentColor.Presets).
    static let presets: [(name: LocalizedStringKey, hex: String)] = [
        ("Red", "#E5484D"), ("Orange", "#F0803C"), ("Yellow", "#E5B800"), ("Green", "#3FB65F"),
        ("Blue", "#3D8BFD"), ("Purple", "#9B6BF2"), ("Pink", "#EC5FA4"), ("Gray", "#9A9EA6"),
    ]

    /// "auto", "songless" or "#RRGGBB" (`AccentShades.valid`).
    var choice: String {
        didSet {
            UserDefaults.standard.set(choice, forKey: Self.defaultsKey)
            refresh()
        }
    }

    /// The accent: light on dark, deep on light.
    private(set) var color: Color
    /// Text and symbols on something filled with the accent: black on the light shade, white on the deep one.
    private(set) var onColor: Color
    /// The wash of color behind pages, in the accent's hue.
    private(set) var glow: Color
    @ObservationIgnored private var current: AccentShades
    @ObservationIgnored private var song: AccentShades.RGB?

    private init() {
        let choice = AccentShades.valid(UserDefaults.standard.string(forKey: Self.defaultsKey))
        let shades = Self.shades(choice, song: nil)
        self.choice = choice
        current = shades
        color = Self.color(shades)
        onColor = Self.onColor(shades)
        glow = Self.glow(shades)
    }

    /// The playing song's palette, or nil when nothing plays or its cover has none.
    func follow(_ palette: ArtworkPalette?) {
        song = palette.map { Self.rgb($0.accent) }
        refresh()
    }

    /// After a restored backup wrote the setting.
    func reload() {
        let stored = AccentShades.valid(UserDefaults.standard.string(forKey: Self.defaultsKey))
        if stored != choice { choice = stored }
    }

    /// The color a choice gives now, for its swatch.
    func color(for choice: String) -> Color { Self.color(Self.shades(choice, song: song)) }

    private func refresh() {
        let next = Self.shades(choice, song: song)
        guard next != current else { return }
        current = next
        withAnimation(.easeInOut(duration: 0.5)) {
            color = Self.color(next)
            onColor = Self.onColor(next)
            glow = Self.glow(next)
        }
    }

    private static func shades(_ choice: String, song: AccentShades.RGB?) -> AccentShades {
        switch AccentShades.valid(choice) {
        case AccentShades.own: .songless
        case AccentShades.automatic: song.flatMap { AccentShades.pick([$0]) }.map(AccentShades.from) ?? .songless
        case let hex: AccentShades.RGB(hex: hex).map(AccentShades.from) ?? .songless
        }
    }

    private static func color(_ shades: AccentShades) -> Color {
        let dark = uiColor(shades.light2), light = uiColor(shades.dark1)
        return Color(UIColor { @Sendable traits in traits.userInterfaceStyle == .dark ? dark : light })
    }

    private static func onColor(_ shades: AccentShades) -> Color {
        let dark = uiColor(AccentShades.text(on: shades.light2)), light = uiColor(AccentShades.text(on: shades.dark1))
        return Color(UIColor { @Sendable traits in traits.userInterfaceStyle == .dark ? dark : light })
    }

    private static func glow(_ shades: AccentShades) -> Color {
        // The sea green's own is the ribbon's glow from the icon: #3F6B6F.
        shades == .songless ? Color(red: 0.247, green: 0.420, blue: 0.435) : Color(uiColor: uiColor(shades.dark1)).mix(with: Color(white: 0.4), by: 0.35)
    }

    static func uiColor(_ c: AccentShades.RGB) -> UIColor {
        UIColor(red: Double(c.r) / 255, green: Double(c.g) / 255, blue: Double(c.b) / 255, alpha: 1)
    }

    static func rgb(_ color: Color) -> AccentShades.RGB {
        let c = color.resolve(in: EnvironmentValues())
        func byte(_ x: Float) -> UInt8 { UInt8((min(1, max(0, x)) * 255).rounded()) }
        return .init(byte(c.red), byte(c.green), byte(c.blue))
    }
}

/// The label of a button filled with the accent (`.glassProminent`, `.borderedProminent`), which the system would write
/// in white whatever the color; a disabled one keeps the system's gray.
private struct OnAccentLabel: ViewModifier {
    @Environment(\.isEnabled) private var isEnabled

    func body(content: Content) -> some View {
        content.foregroundStyle(isEnabled ? AnyShapeStyle(Color.onAccent) : AnyShapeStyle(.secondary))
    }
}

extension View {
    func onAccentLabel() -> some View { modifier(OnAccentLabel()) }
}

/// Hands the playing song's colors to the accent. An empty view of its own, so the root doesn't redraw with every song.
/// It sits beside the root, outside its environment, so it's handed the model: reading it from there stops the app.
struct AccentFollower: View {
    let model: AppModel

    var body: some View {
        let artwork = model.player.current?.artwork
        Color.clear
            .allowsHitTesting(false)
            .accessibilityHidden(true)
            .task(id: artwork?.shownURLNow(minPixels: 64)) {
                let palette = await ArtworkPalette.resolved(artwork)
                if !Task.isCancelled { AccentStore.shared.follow(palette) }
            }
    }
}

/// The app's own light or dark look (Settings › Accent Color › Appearance), whatever the iPhone is set to: every window of
/// the app takes it, sheets too. "system" follows the iPhone.
@MainActor
enum AppAppearance {
    static func apply(_ choice: String) {
        let style: UIUserInterfaceStyle = choice == "light" ? .light : choice == "dark" ? .dark : .unspecified
        for scene in UIApplication.shared.connectedScenes.compactMap({ $0 as? UIWindowScene }) {
            for window in scene.windows { window.overrideUserInterfaceStyle = style }
        }
    }
}

struct AccentSettingsPage: View {
    @Environment(AppModel.self) private var model
    private let store = AccentStore.shared
    private let columns = [GridItem(.adaptive(minimum: 64), spacing: 12)]

    private var isOwn: Bool {
        store.choice.hasPrefix("#") && !AccentStore.presets.contains { $0.hex == store.choice }
    }

    var body: some View {
        Form {
            Section {
                LazyVGrid(columns: columns, spacing: 16) {
                    swatch("Automatic", choice: AccentShades.automatic, symbol: "music.note")
                    swatch("Songless", choice: AccentShades.own)
                    ForEach(AccentStore.presets, id: \.hex) { preset in swatch(preset.name, choice: preset.hex) }
                }
                .padding(.vertical, 8)
                ColorPicker(selection: Binding {
                    // Your own as you picked it, not its shade: the picker would jump away from under the finger.
                    AccentShades.RGB(hex: store.choice).map { Color(uiColor: AccentStore.uiColor($0)) } ?? store.color(for: store.choice)
                } set: { picked in
                    store.choice = AccentStore.rgb(picked).hex
                }, supportsOpacity: false) {
                    HStack {
                        Text("Your Own")
                        if isOwn { Image(systemName: "checkmark").font(.body.weight(.semibold)).foregroundStyle(Color.songless) }
                    }
                }
            } footer: {
                Text("Buttons, switches and the playing song. Automatic takes the color from the song's cover; a gray cover gets Songless's sea green.")
            }
            Section("Appearance") {
                Picker("Appearance", selection: Binding { model.appearance } set: { model.appearance = $0 }) {
                    Text("Automatic").tag("system")
                    Text("Light").tag("light")
                    Text("Dark").tag("dark")
                }
                .pickerStyle(.segmented)
                .labelsHidden()
            }
        }
        .navigationTitle("Accent Color")
    }

    private func swatch(_ name: LocalizedStringKey, choice: String, symbol: String? = nil) -> some View {
        let picked = store.choice == choice
        let color = store.color(for: choice)
        return Button { store.choice = choice } label: {
            VStack(spacing: 6) {
                Circle().fill(color)
                    .frame(width: 44, height: 44)
                    .overlay {
                        if picked || symbol != nil {
                            Image(systemName: picked ? "checkmark" : symbol ?? "")
                                .font(.body.weight(.bold))
                                .foregroundStyle(Color(uiColor: .systemBackground))
                        }
                    }
                    .padding(4)
                    .overlay { if picked { Circle().strokeBorder(color, lineWidth: 2) } }
                Text(name).font(.caption).foregroundStyle(.secondaryText).lineLimit(1).minimumScaleFactor(0.7)
            }
            .frame(maxWidth: .infinity)
            .contentShape(.rect)
        }
        .buttonStyle(.plain)
        .accessibilityLabel(Text(name))
        .accessibilityAddTraits(picked ? .isSelected : [])
    }
}
