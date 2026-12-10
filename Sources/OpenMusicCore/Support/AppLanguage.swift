import Foundation
import Synchronization

/// The language picked in Settings › Language ("" follows the iPhone) and where text made in code is looked up.
///
/// SwiftUI text follows the choice at once through the root's `\.locale` (`AppLanguage.locale`). Text built as a
/// `String` uses `String(localized: "…", bundle: .app)`: `.app` is the chosen language's `.lproj`, so it follows the
/// choice too, as soon as it's made again. Foundation's own lookups and formatting (`Locale.current`) read
/// `AppleLanguages`, which takes effect at the next launch. iOS's per-app language (Settings › Apps › Songless ›
/// Language) writes the same `AppleLanguages`, so a choice made there wins at launch.
public enum AppLanguage {
    /// The app's languages, as their `.lproj` folders are named.
    public static let codes = ["en", "de", "pl"]
    public static let defaultsKey = "app.language"
    private static let appleLanguages = "AppleLanguages"

    /// The stored choice: "" (System), "en", "de" or "pl".
    public static var choice: String { state.withLock { $0.choice } }

    /// The language in use: the choice, or for System the best match for the iPhone's languages.
    public static var code: String { state.withLock { $0.code } }

    /// The `.lproj` bundle of the language in use (`String(localized: "…", bundle: .app)`).
    public static var bundle: Bundle { state.withLock { $0.bundle } }

    /// The locale for SwiftUI: the language in use with the iPhone's region, so dates and numbers keep its formats.
    public static var locale: Locale {
        let code = code
        if Locale.current.language.languageCode?.identifier == code { return .autoupdatingCurrent }
        if let region = Locale.current.region?.identifier { return Locale(identifier: "\(code)_\(region)") }
        return Locale(identifier: code)
    }

    /// Stores a choice and applies it to code lookups now and to the system's at the next launch.
    public static func set(_ choice: String) {
        let choice = codes.contains(choice) ? choice : ""
        UserDefaults.standard.set(choice, forKey: defaultsKey)
        if choice.isEmpty {
            UserDefaults.standard.removeObject(forKey: appleLanguages)
        } else {
            UserDefaults.standard.set([choice], forKey: appleLanguages)
        }
        state.withLock { $0 = resolve() }
    }

    private struct Resolved: @unchecked Sendable {
        var choice: String
        var code: String
        var bundle: Bundle
    }

    private static let state = Mutex<Resolved>(launch())

    /// At launch, iOS's per-app language (this app's own `AppleLanguages`) is the truth: it is what we wrote, or what
    /// the listener picked in the Settings app since.
    private static func launch() -> Resolved {
        let own = Bundle.main.bundleIdentifier
            .flatMap { UserDefaults.standard.persistentDomain(forName: $0)?[appleLanguages] as? [String] }
        let fromSystem = own?.first.flatMap { Locale(identifier: $0).language.languageCode?.identifier }
            .flatMap { codes.contains($0) ? $0 : nil } ?? ""
        if fromSystem != stored { UserDefaults.standard.set(fromSystem, forKey: defaultsKey) }
        return resolve()
    }

    private static var stored: String {
        let value = UserDefaults.standard.string(forKey: defaultsKey) ?? ""
        return codes.contains(value) ? value : ""
    }

    private static func resolve() -> Resolved {
        let choice = stored
        var code = choice
        if code.isEmpty {
            // With this app's override removed, AppleLanguages reads the iPhone's own list.
            let preferred = UserDefaults.standard.stringArray(forKey: appleLanguages) ?? Locale.preferredLanguages
            code = Bundle.preferredLocalizations(from: codes, forPreferences: preferred).first ?? "en"
        }
        let bundle = Bundle.main.path(forResource: code, ofType: "lproj").flatMap(Bundle.init(path:)) ?? .main
        return Resolved(choice: choice, code: code, bundle: bundle)
    }
}

extension Bundle {
    /// Strings in the language picked in Settings › Language: `String(localized: "…", bundle: .app)`.
    public static var app: Bundle { AppLanguage.bundle }
}
