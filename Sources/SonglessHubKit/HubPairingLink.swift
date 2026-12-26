import Foundation
import SonglessLogic
#if canImport(CryptoKit)
import CryptoKit
#endif

/// `songless://pair?hub=<url>&code=<8 digits>&fp=<pin>&name=<hub name>`: everything a device needs to pair, for a QR
/// code or a link (section 4). `fp` is there when the hub terminates TLS with its own certificate; a device that pairs
/// from a link pins it from the start.
public struct HubPairingLink: Sendable, Hashable {
    public static let scheme = "songless"

    public var hubURL: URL
    public var code: String
    public var fingerprint: String?
    public var hubName: String?

    public init(hubURL: URL, code: String, fingerprint: String? = nil, hubName: String? = nil) {
        self.hubURL = hubURL
        self.code = HubPairingCode.normalize(code)
        self.fingerprint = fingerprint
        self.hubName = hubName
    }

    /// Parses a link; nil when it isn't a pairing link with an http(s) hub and a code.
    public init?(_ text: String) {
        guard let components = URLComponents(string: text.trimmingCharacters(in: .whitespacesAndNewlines)),
              components.scheme?.lowercased() == Self.scheme, components.host?.lowercased() == "pair" else { return nil }
        var query: [String: String] = [:]
        for item in components.queryItems ?? [] where query[item.name] == nil {
            if let value = item.value { query[item.name] = value }
        }
        guard let hub = query["hub"], let code = query["code"], let url = URL(string: hub),
              let scheme = url.scheme?.lowercased(), scheme == "http" || scheme == "https", url.host != nil else { return nil }
        self.init(hubURL: url, code: code, fingerprint: query["fp"].flatMap { $0.isEmpty ? nil : $0 },
                  hubName: query["name"].flatMap { $0.isEmpty ? nil : $0 })
    }

    /// The link as text.
    public var string: String {
        var hub = hubURL.absoluteString
        while hub.hasSuffix("/") { hub.removeLast() }
        var text = "\(Self.scheme)://pair?hub=\(Self.escape(hub))&code=\(Self.escape(code))"
        if let fingerprint { text += "&fp=\(Self.escape(fingerprint))" }
        if let hubName { text += "&name=\(Self.escape(hubName))" }
        return text
    }

    /// Percent-encodes everything but unreserved characters (as .NET's `Uri.EscapeDataString`).
    public static func escape(_ value: String) -> String {
        var allowed = CharacterSet(charactersIn: "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789")
        allowed.insert(charactersIn: "-._~")
        return value.addingPercentEncoding(withAllowedCharacters: allowed) ?? value
    }
}

/// Pairing codes: 8 digits, shown `1234 5678`; spaces and dashes are ignored on input.
public enum HubPairingCode {
    public static let length = 8

    public static func normalize(_ code: String) -> String {
        String(code.filter { $0 != " " && $0 != "-" && $0 != "\u{00A0}" && $0 != "\u{2009}" && $0 != "\u{202F}" })
    }

    public static func format(_ code: String) -> String {
        let normalized = normalize(code)
        guard normalized.count == length else { return normalized }
        return "\(normalized.prefix(4)) \(normalized.suffix(4))"
    }

    public static func isWellFormed(_ code: String) -> Bool {
        let normalized = normalize(code)
        return normalized.count == length && normalized.allSatisfy { $0.isASCII && $0.isNumber }
    }
}

/// Certificate pins: base64 of SHA-256 over the certificate's SubjectPublicKeyInfo (HPKP's `pin-sha256`).
public enum HubFingerprint {
    /// The first 8 bytes in hex groups (`4EA3 D723 457A F949`), for people to compare by eye.
    public static func short(_ pin: String) -> String {
        guard let bytes = Data(base64Encoded: pin), !bytes.isEmpty else { return pin }
        let hex = bytes.prefix(8).map { String(format: "%02X", $0) }.joined()
        return stride(from: 0, to: hex.count, by: 4).map { offset -> String in
            let start = hex.index(hex.startIndex, offsetBy: offset)
            return String(hex[start..<hex.index(start, offsetBy: min(4, hex.count - offset))])
        }.joined(separator: " ")
    }

    /// The DER header of a P-256 SubjectPublicKeyInfo, before the 65-byte uncompressed point.
    static let p256Header: [UInt8] = [0x30, 0x59, 0x30, 0x13, 0x06, 0x07, 0x2a, 0x86, 0x48, 0xce, 0x3d, 0x02, 0x01,
                                      0x06, 0x08, 0x2a, 0x86, 0x48, 0xce, 0x3d, 0x03, 0x01, 0x07, 0x03, 0x42, 0x00]

    /// The pin of a P-256 key given as `04 || X || Y` (what `SecKeyCopyExternalRepresentation` returns). nil for other
    /// keys: the hub's own certificate is always P-256.
    public static func pin(rawP256Key raw: Data) -> String? {
        guard raw.count == 65, raw.first == 0x04 else { return nil }
        return pin(subjectPublicKeyInfo: Data(p256Header) + raw)
    }

    public static func pin(subjectPublicKeyInfo spki: Data) -> String {
        sha256(spki).base64EncodedString()
    }

    static func sha256(_ data: Data) -> Data {
        #if canImport(CryptoKit)
        Data(SHA256.hash(data: data))
        #else
        SHA256Fallback.hash(data)
        #endif
    }

    /// Compares two pins without leaking where they differ.
    public static func matches(_ a: String, _ b: String) -> Bool {
        let x = Array(a.utf8), y = Array(b.utf8)
        guard x.count == y.count else { return false }
        var diff: UInt8 = 0
        for i in x.indices { diff |= x[i] ^ y[i] }
        return diff == 0
    }
}

/// Addresses people type, and which ones this app may use.
public enum HubAddress {
    /// Base URLs to try for what someone typed, in order: "192.168.1.5", "hub.local:7843", "https://hub.tailnet.ts.net".
    /// Without a scheme a local address tries https, then http, on the default port (a Tailscale name without a port also
    /// https on 443, where `tailscale serve` puts it); any other host only https on 443.
    public static func candidates(_ input: String) -> [URL] {
        var text = input.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !text.isEmpty else { return [] }
        while text.hasSuffix("/") { text.removeLast() }
        let lower = text.lowercased()
        let explicit = lower.hasPrefix("http://") || lower.hasPrefix("https://")
        guard let parsed = URLComponents(string: explicit ? text : "https://\(text)"), let host = parsed.host, !host.isEmpty else { return [] }
        let local = isLocal(host: host)
        func url(_ scheme: String, defaultPort: Bool = true) -> URL? {
            var c = URLComponents()
            c.scheme = scheme
            c.host = host
            c.port = parsed.port ?? (local && defaultPort ? HubProtocol.defaultPort : nil)
            c.path = parsed.path == "/" ? "" : parsed.path
            return c.url
        }
        if explicit { return [url(lower.hasPrefix("https://") ? "https" : "http")].compactMap { $0 }.filter(isAllowed) }
        if isTailnet(host: host), parsed.port == nil { return [url("https"), url("https", defaultPort: false), url("http")].compactMap { $0 } }
        return (local ? [url("https"), url("http")] : [url("https")]).compactMap { $0 }
    }

    /// Whether this app may talk to `url`: https anywhere, plain http only on the local network.
    public static func isAllowed(_ url: URL) -> Bool {
        switch url.scheme?.lowercased() {
        case "https", "wss": url.host != nil
        case "http", "ws": url.host.map(isLocal(host:)) ?? false
        default: false
        }
    }

    /// The own network: loopback, private and link-local addresses, `.local` names and names without a dot, and the
    /// owner's Tailscale network (`isTailnet`), which reaches home from anywhere. C#: `LocalNetwork.IsLocal`.
    public static func isLocal(host raw: String) -> Bool {
        var host = raw.lowercased()
        if host.hasPrefix("["), host.hasSuffix("]") { host = String(host.dropFirst().dropLast()) }
        if let percent = host.firstIndex(of: "%") { host = String(host[..<percent]) }
        if isTailnet(host: host) { return true }
        if host == "localhost" || host.hasSuffix(".local") || host.hasSuffix(".local.") { return true }
        let parts = host.split(separator: ".", omittingEmptySubsequences: false)
        let octets = parts.compactMap { UInt8($0) }
        if parts.count == 4, octets.count == 4 {
            switch (octets[0], octets[1]) {
            case (10, _), (127, _), (192, 168), (169, 254): return true
            case (172, let b) where (16...31).contains(b): return true
            default: return false
            }
        }
        if host.contains(":") {
            return host == "::1" || host.hasPrefix("fe8") || host.hasPrefix("fe9") || host.hasPrefix("fea") || host.hasPrefix("feb")
                || host.hasPrefix("fc") || host.hasPrefix("fd")
        }
        // A single label ("hub") resolves on the LAN only.
        return !host.isEmpty && !host.contains(".") && host.allSatisfy { $0.isLetter || $0.isNumber || $0 == "-" }
    }

    /// Tailscale's addresses (100.64.0.0/10, fd7a:115c:a1e0::/48) and MagicDNS names (`*.ts.net`): only the owner's own
    /// devices are in that network, encrypted end to end. C#: `Tailnet.IsHost`.
    public static func isTailnet(host raw: String) -> Bool {
        var host = raw.lowercased()
        if host.hasPrefix("["), host.hasSuffix("]") { host = String(host.dropFirst().dropLast()) }
        while host.hasSuffix(".") { host.removeLast() }
        let parts = host.split(separator: ".", omittingEmptySubsequences: false)
        let octets = parts.compactMap { UInt8($0) }
        if parts.count == 4, octets.count == 4 { return octets[0] == 100 && octets[1] & 0xC0 == 64 }
        if host.contains(":") { return host.hasPrefix("fd7a:115c:a1e0:") }
        return host.hasSuffix(".ts.net") && host.count > ".ts.net".count
    }

    /// This device itself: nothing on the way could read along.
    static func isLoopback(host raw: String) -> Bool {
        var host = raw.lowercased()
        if host.hasPrefix("["), host.hasSuffix("]") { host = String(host.dropFirst().dropLast()) }
        let octets = host.split(separator: ".", omittingEmptySubsequences: false).map { UInt8($0) }
        return host == "localhost" || host == "::1" || (octets.count == 4 && !octets.contains(nil) && octets[0] == 127)
    }

    /// Scheme, host and port; https without one is 443.
    static func same(_ a: URL, _ b: URL) -> Bool {
        func parts(_ url: URL) -> (String, String, Int) {
            let scheme = url.scheme?.lowercased() ?? ""
            return (scheme, url.host?.lowercased() ?? "", url.port ?? (scheme == "https" ? 443 : 80))
        }
        return parts(a) == parts(b)
    }

    static func https(_ text: String?) -> URL? {
        guard let url = text.flatMap(URL.init(string:)), url.scheme?.lowercased() == "https", url.host?.isEmpty == false else { return nil }
        return url
    }

    /// The first address away from home this app may use (`HubWelcome.awayUrls`).
    static func away(_ urls: [String]?) -> URL? {
        (urls ?? []).lazy.compactMap { URL(string: $0) }.first(where: isAllowed)
    }

    /// The WebSocket URL of a hub: its base URL with `ws`/`wss` and `/v1/ws`.
    public static func webSocketURL(for hub: URL) -> URL? {
        guard var c = URLComponents(url: hub, resolvingAgainstBaseURL: false) else { return nil }
        c.scheme = c.scheme?.lowercased() == "https" ? "wss" : "ws"
        var path = c.path
        while path.hasSuffix("/") { path.removeLast() }
        c.path = path + HubProtocol.webSocketPath
        c.query = nil
        c.fragment = nil
        return c.url
    }

    /// `hub` + `path`, keeping a path prefix the hub may sit under (behind a proxy).
    public static func endpoint(_ hub: URL, _ path: String) -> URL {
        var base = hub.absoluteString
        while base.hasSuffix("/") { base.removeLast() }
        return URL(string: base + path) ?? hub
    }
}
