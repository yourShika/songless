import Foundation

/// The accent color's shades, made from one color: the same hue in seven steps of lightness, so text on it and the accent
/// on its backdrop read in the dark and the light appearance whatever color it is (`light2` fills on dark, `dark1` on
/// light). Worked out in OKLCH, where a step in lightness looks the same for every hue. The C# twin is `AccentShades` in
/// windows/src/OpenMusic.Core/Support; both are tested on Fixtures/accent-cases.json.
public struct AccentShades: Hashable, Sendable {
    /// sRGB, 0 to 255.
    public struct RGB: Hashable, Sendable {
        public var r, g, b: UInt8

        public init(_ r: UInt8, _ g: UInt8, _ b: UInt8) {
            self.r = r
            self.g = g
            self.b = b
        }

        /// "#RRGGBB" (or "#AARRGGBB", the alpha left out); nil for anything else.
        public init?(hex: String) {
            guard hex.hasPrefix("#") else { return nil }
            let digits = hex.count == 9 ? hex.dropFirst(3) : hex.count == 7 ? hex.dropFirst() : ""
            guard digits.count == 6, digits.allSatisfy(\.isHexDigit), let v = UInt32(digits, radix: 16) else { return nil }
            self.init(UInt8(v >> 16 & 0xFF), UInt8(v >> 8 & 0xFF), UInt8(v & 0xFF))
        }

        public var hex: String {
            "#" + [r, g, b].map { v in
                let s = String(v, radix: 16, uppercase: true)
                return s.count == 1 ? "0" + s : s
            }.joined()
        }
    }

    public var light3, light2, light1, base, dark1, dark2, dark3: RGB

    /// The app's own sea green, as the icon has it.
    public static let songless = AccentShades(light3: RGB(0xA9, 0xE2, 0xDE), light2: RGB(0x7E, 0xCE, 0xC8), light1: RGB(0x52, 0xA8, 0xA3),
                                              base: RGB(0x2F, 0x8C, 0x88), dark1: RGB(0x20, 0x78, 0x76), dark2: RGB(0x17, 0x5E, 0x5C),
                                              dark3: RGB(0x0F, 0x44, 0x43))

    /// The setting's values besides a color ("#RRGGBB"): from the playing song (on Windows, the color scheme first), and
    /// the sea green.
    public static let automatic = "auto"
    public static let own = "songless"

    /// What the setting may hold; anything else counts as automatic.
    public static func valid(_ choice: String?) -> String {
        guard let choice else { return automatic }
        return choice == own ? own : RGB(hex: choice)?.hex ?? automatic
    }

    private static let gray = 0.03

    public static func from(_ color: RGB) -> AccentShades {
        let (chroma, hue) = chromaAndHue(color)
        // A gray stays one; a color is made clear enough to stand out, but never shrill.
        let c = chroma < gray ? chroma : min(0.15, max(0.08, chroma))
        return AccentShades(light3: at(0.89, c * 0.6, hue), light2: at(0.82, c, hue), light1: at(0.73, c, hue), base: at(0.62, c, hue),
                            dark1: at(0.5, c, hue), dark2: at(0.42, c * 0.9, hue), dark3: at(0.33, c * 0.8, hue))
    }

    /// The most colorful of these (the first of equals), or nil when all are gray.
    public static func pick(_ colors: [RGB]) -> RGB? {
        var best: RGB?
        var most = gray
        for color in colors {
            let chroma = chromaAndHue(color).chroma
            if chroma > most {
                most = chroma
                best = color
            }
        }
        return best
    }

    /// Black or white, whichever reads better as text on this color (WCAG contrast).
    public static func text(on fill: RGB) -> RGB {
        let l = luminance(fill)
        return (l + 0.05) / 0.05 >= 1.05 / (l + 0.05) ? RGB(0, 0, 0) : RGB(0xFF, 0xFF, 0xFF)
    }

    /// WCAG's contrast between two colors, 1 to 21.
    static func contrast(_ a: RGB, _ b: RGB) -> Double {
        let x = luminance(a), y = luminance(b)
        return (max(x, y) + 0.05) / (min(x, y) + 0.05)
    }

    private static func luminance(_ c: RGB) -> Double {
        func lin(_ v: UInt8) -> Double {
            let x = Double(v) / 255
            return x <= 0.04045 ? x / 12.92 : pow((x + 0.055) / 1.055, 2.4)
        }
        return 0.2126 * lin(c.r) + 0.7152 * lin(c.g) + 0.0722 * lin(c.b)
    }

    private static func chromaAndHue(_ color: RGB) -> (chroma: Double, hue: Double) {
        func lin(_ v: UInt8) -> Double {
            let x = Double(v) / 255
            return x <= 0.04045 ? x / 12.92 : pow((x + 0.055) / 1.055, 2.4)
        }
        let r = lin(color.r), g = lin(color.g), b = lin(color.b)
        let l: Double = cbrt(0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b)
        let m: Double = cbrt(0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b)
        let s: Double = cbrt(0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b)
        let a: Double = 1.9779984951 * l - 2.4285922050 * m + 0.4505937099 * s
        let bb: Double = 0.0259040371 * l + 0.7827717662 * m - 0.8086757660 * s
        return ((a * a + bb * bb).squareRoot(), atan2(bb, a))
    }

    /// That lightness and hue, with as much of the chroma as sRGB can show there.
    private static func at(_ lightness: Double, _ chroma: Double, _ hue: Double) -> RGB {
        var c = chroma
        let slack = 0.0005
        for i in 0..<40 {
            let a = c * cos(hue), b = c * sin(hue)
            let l: Double = pow(lightness + 0.3963377774 * a + 0.2158037573 * b, 3)
            let m: Double = pow(lightness - 0.1055613458 * a - 0.0638541728 * b, 3)
            let s: Double = pow(lightness - 0.0894841775 * a - 1.2914855480 * b, 3)
            let red: Double = 4.0767416621 * l - 3.3077115913 * m + 0.2309699292 * s
            let green: Double = -1.2684380046 * l + 2.6097574011 * m - 0.3413193965 * s
            let blue: Double = -0.0041960863 * l - 0.7034186147 * m + 1.7076147010 * s
            if i < 39, min(red, green, blue) < -slack || max(red, green, blue) > 1 + slack {
                c *= 0.95
                continue
            }
            return RGB(encoded(red), encoded(green), encoded(blue))
        }
        return RGB(0, 0, 0)
    }

    private static func encoded(_ value: Double) -> UInt8 {
        let x = min(1, max(0, value))
        return UInt8(((x <= 0.0031308 ? x * 12.92 : 1.055 * pow(x, 1 / 2.4) - 0.055) * 255).rounded())
    }
}
