import SwiftUI
import UIKit

/// Songless's colors, taken from the app icon: a glass ribbon in sea green on deep blue-black.
extension Color {
    /// The accent: buttons, the selected tab, toggles. Light sea green on dark, deeper on light backgrounds.
    static let songless = Color(UIColor { traits in
        traits.userInterfaceStyle == .dark
            ? UIColor(red: 0.494, green: 0.808, blue: 0.784, alpha: 1)   // #7ECEC8
            : UIColor(red: 0.125, green: 0.471, blue: 0.463, alpha: 1)   // #207876
    })
    /// The icon's tile: deep blue-black, for backgrounds that should feel like the app.
    static let songlessDeep = Color(red: 0.043, green: 0.075, blue: 0.098)        // #0B1319
    /// The ribbon's glow, for washes of color behind pages.
    static let songlessGlow = Color(red: 0.247, green: 0.420, blue: 0.435)        // #3F6B6F
}
