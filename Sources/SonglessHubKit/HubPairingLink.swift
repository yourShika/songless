import Foundation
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

#if !canImport(CryptoKit)
/// SHA-256 for platforms without CryptoKit (the Linux test runs). FIPS 180-4.
enum SHA256Fallback {
    private static let k: [UInt32] = [
        0x428a2f98, 0x71374491, 0xb5c0fbcf, 0xe9b5dba5, 0x3956c25b, 0x59f111f1, 0x923f82a4, 0xab1c5ed5,
        0xd807aa98, 0x12835b01, 0x243185be, 0x550c7dc3, 0x72be5d74, 0x80deb1fe, 0x9bdc06a7, 0xc19bf174,
        0xe49b69c1, 0xefbe4786, 0x0fc19dc6, 0x240ca1cc, 0x2de92c6f, 0x4a7484aa, 0x5cb0a9dc, 0x76f988da,
        0x983e5152, 0xa831c66d, 0xb00327c8, 0xbf597fc7, 0xc6e00bf3, 0xd5a79147, 0x06ca6351, 0x14292967,
        0x27b70a85, 0x2e1b2138, 0x4d2c6dfc, 0x53380d13, 0x650a7354, 0x766a0abb, 0x81c2c92e, 0x92722c85,
        0xa2bfe8a1, 0xa81a664b, 0xc24b8b70, 0xc76c51a3, 0xd192e819, 0xd6990624, 0xf40e3585, 0x106aa070,
        0x19a4c116, 0x1e376c08, 0x2748774c, 0x34b0bcb5, 0x391c0cb3, 0x4ed8aa4a, 0x5b9cca4f, 0x682e6ff3,
        0x748f82ee, 0x78a5636f, 0x84c87814, 0x8cc70208, 0x90befffa, 0xa4506ceb, 0xbef9a3f7, 0xc67178f2,
    ]

    static func hash(_ data: Data) -> Data {
        var h: [UInt32] = [0x6a09e667, 0xbb67ae85, 0x3c6ef372, 0xa54ff53a, 0x510e527f, 0x9b05688c, 0x1f83d9ab, 0x5be0cd19]
        var message = [UInt8](data)
        let bitLength = UInt64(message.count) * 8
        message.append(0x80)
        while message.count % 64 != 56 { message.append(0) }
        for shift in stride(from: 56, through: 0, by: -8) { message.append(UInt8(truncatingIfNeeded: bitLength >> UInt64(shift))) }
        func rotr(_ x: UInt32, _ n: UInt32) -> UInt32 { (x >> n) | (x << (32 - n)) }
        var w = [UInt32](repeating: 0, count: 64)
        for chunk in stride(from: 0, to: message.count, by: 64) {
            for i in 0..<16 {
                let b = chunk + i * 4
                w[i] = UInt32(message[b]) << 24 | UInt32(message[b + 1]) << 16 | UInt32(message[b + 2]) << 8 | UInt32(message[b + 3])
            }
            for i in 16..<64 {
                let s0 = rotr(w[i - 15], 7) ^ rotr(w[i - 15], 18) ^ (w[i - 15] >> 3)
                let s1 = rotr(w[i - 2], 17) ^ rotr(w[i - 2], 19) ^ (w[i - 2] >> 10)
                w[i] = w[i - 16] &+ s0 &+ w[i - 7] &+ s1
            }
            var (a, b, c, d, e, f, g, hh) = (h[0], h[1], h[2], h[3], h[4], h[5], h[6], h[7])
            for i in 0..<64 {
                let s1 = rotr(e, 6) ^ rotr(e, 11) ^ rotr(e, 25)
                let ch = (e & f) ^ (~e & g)
                let t1 = hh &+ s1 &+ ch &+ k[i] &+ w[i]
                let s0 = rotr(a, 2) ^ rotr(a, 13) ^ rotr(a, 22)
                let maj = (a & b) ^ (a & c) ^ (b & c)
                let t2 = s0 &+ maj
                hh = g; g = f; f = e; e = d &+ t1; d = c; c = b; b = a; a = t1 &+ t2
            }
            h[0] = h[0] &+ a; h[1] = h[1] &+ b; h[2] = h[2] &+ c; h[3] = h[3] &+ d
            h[4] = h[4] &+ e; h[5] = h[5] &+ f; h[6] = h[6] &+ g; h[7] = h[7] &+ hh
        }
        var out = Data()
        for word in h { out.append(contentsOf: [UInt8(word >> 24), UInt8(truncatingIfNeeded: word >> 16), UInt8(truncatingIfNeeded: word >> 8), UInt8(truncatingIfNeeded: word)]) }
        return out
    }
}
#endif
