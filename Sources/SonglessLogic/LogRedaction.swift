import Foundation

/// What must not reach the log (Settings › Diagnostics, the file and what is shared from it): tokens, cookies, a sign-in's
/// code, and a hub's pairing code and link. The same rules as LogRedaction.cs on Windows and Android, checked against one
/// list: Tests/SonglessLogicTests/Fixtures/log-redaction.json (audit 2026-12-20, TECH-01).
public enum LogRedaction {
    private struct Rule: @unchecked Sendable {
        let regex: NSRegularExpression
        let template: String
        init(_ pattern: String, _ template: String, caseless: Bool = true, dotAll: Bool = false) {
            var options: NSRegularExpression.Options = caseless ? [.caseInsensitive] : []
            if dotAll { options.insert(.dotMatchesLineSeparators) }
            // The patterns are fixed and tested; one that didn't compile would be a programming error.
            regex = try! NSRegularExpression(pattern: pattern, options: options)
            self.template = template
        }
    }

    private static let rules: [Rule] = [
        Rule(#"("?(?:\w*_token|token|jwt|sealed|secret|key|cookie|refreshToken|accessToken|clientToken|deviceKey|proposedKey)"?\s*[:=]\s*")([^"]*)(")"#,
             "$1<redacted>$3"),
        // A token or a sign-in's code in an address: ?token=…, &code=… (an "error code 403" stays).
        Rule(##"([?&#](?:token|code)=)[^&\s"#]+"##, "$1<redacted>"),
        // access_token=…, refresh_token=…, oauth_token=…, in an address or a form.
        Rule(#"\b(\w*_token=)[^&\s"';#]+"#, "$1<redacted>"),
        Rule(#"\b(Bearer)\s+[A-Za-z0-9\-._~+/=]+"#, "$1 <redacted>"),
        // SoundCloud's header.
        Rule(#"\b(Authorization:\s*OAuth)\s+[^\s,;"]+"#, "$1 <redacted>"),
        // YouTube's signed header.
        Rule(#"\b(SAPISID\w*HASH)\s+[^\s,;"]+"#, "$1 <redacted>"),
        Rule(#"\b(SAPISID|APISID|SID|HSID|SSID|LOGIN_INFO|sp_dc|sp_key|__Secure-[0-9A-Za-z-]+)=[^;\s"]+"#, "$1=<redacted>", caseless: false),
        // songless://pair?hub=…&code=…
        Rule(#"\b(songless://pair)/?\?[^\s"]+"#, "$1?<redacted>"),
        // "Pairing code 1234 5678", as the hub logs it.
        Rule(#"\b(pairing code:?)\s+\d{4}[\s -]?\d{4}\b"#, "$1 <redacted>"),
        // Convex's "Object: {…}" echo of the arguments: nothing in it is needed to understand the error.
        Rule(#"Object: \{.*?\}\s*(?=\r?\nValidator:|$)"#, "Object: <arguments left out>", caseless: false, dotAll: true),
    ]

    public static func redact(_ text: String) -> String {
        guard !text.isEmpty else { return text }
        var text = text
        for rule in rules {
            let range = NSRange(text.startIndex..., in: text)
            text = rule.regex.stringByReplacingMatches(in: text, range: range, withTemplate: rule.template)
        }
        return text
    }
}
