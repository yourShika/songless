import Foundation

/// What YouTube's account answer (`account/account_menu`) says about the saved sign-in when it names no account.
/// Windows has the same rule (OpenMusic.Core's SignInAnswer).
public enum SignInAnswer {
    /// Whether the answer itself says nobody is signed in. Anything else without an account is an answer Songless
    /// can't read, which says nothing about the sign-in.
    public static func saysSignedOut(_ root: [String: Any]) -> Bool {
        guard let context = root["responseContext"] as? [String: Any] else { return false }
        if (context["mainAppWebResponseContext"] as? [String: Any])?["loggedOut"] as? Bool == true { return true }
        for service in context["serviceTrackingParams"] as? [[String: Any]] ?? [] {
            for param in service["params"] as? [[String: Any]] ?? [] where param["key"] as? String == "logged_in" {
                return param["value"] as? String == "0"
            }
        }
        return false
    }
}
