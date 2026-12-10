import Foundation

/// One message in either direction: `{"type":…, "id":…, "re":…, "data":{…}}` (section 5).
public struct HubEnvelope: Sendable {
    public var type: String
    /// Set by the sender of a request that wants a reply.
    public var id: String?
    /// Set on a reply: the `id` it answers.
    public var re: String?
    /// The message as received, so `data` can be read as whatever the type calls for.
    let raw: Data

    /// Reads one message. Throws when it isn't a JSON object with a `type`.
    public static func parse(_ text: String) throws -> HubEnvelope {
        let raw = Data(text.utf8)
        let header = try JSONDecoder().decode(Header.self, from: raw)
        return HubEnvelope(type: header.type, id: header.id, re: header.re, raw: raw)
    }

    /// `data` as `T`; nil when it is missing or doesn't have that shape.
    public func data<T: Decodable>(as type: T.Type) -> T? {
        (try? JSONDecoder().decode(Body<T>.self, from: raw))?.data
    }

    /// A message with a payload.
    public static func encode<T: Encodable>(_ type: String, id: String? = nil, re: String? = nil, data: T) throws -> String {
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.withoutEscapingSlashes]
        return String(decoding: try encoder.encode(Outgoing(type: type, id: id, re: re, data: data)), as: UTF8.self)
    }

    /// A message without a payload.
    public static func encode(_ type: String, id: String? = nil, re: String? = nil) -> String {
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.withoutEscapingSlashes]
        let data = (try? encoder.encode(Outgoing<Empty>(type: type, id: id, re: re, data: nil))) ?? Data()
        return String(decoding: data, as: UTF8.self)
    }

    private struct Header: Decodable {
        var type: String
        var id: String?
        var re: String?
    }

    private struct Body<T: Decodable>: Decodable {
        var data: T?
    }

    private struct Outgoing<T: Encodable>: Encodable {
        var type: String
        var id: String?
        var re: String?
        var data: T?
    }

    private struct Empty: Encodable {}
}

/// A failure the hub reported (an `error` reply or an HTTP error body), or one of this library's own
/// (`disconnected`, `pinMismatch`, `insecureAddress`).
public struct HubError: Error, Sendable, Equatable, CustomStringConvertible {
    public var code: String
    public var message: String?
    /// For `commandFailed`: the target's reason (`providerUnavailable`, `playbackFailed`, …).
    public var reason: String?
    public var retryAfterMs: Int64?
    /// The HTTP status of a failed request, if it was one.
    public var status: Int?

    public init(_ code: String, _ message: String? = nil, reason: String? = nil, retryAfterMs: Int64? = nil, status: Int? = nil) {
        self.code = code
        self.message = message
        self.reason = reason
        self.retryAfterMs = retryAfterMs
        self.status = status
    }

    init(_ data: ErrorData, status: Int? = nil) {
        self.init(data.code, data.message, reason: data.reason, retryAfterMs: data.retryAfterMs, status: status)
    }

    public var description: String {
        var text = code
        if let reason { text += " (\(reason))" }
        if let message { text += ": \(message)" }
        return text
    }

    public static let disconnected = HubError(HubErrorCode.disconnected, "not connected to the hub")
}
