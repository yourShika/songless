import Foundation
#if canImport(FoundationNetworking)
import FoundationNetworking
#endif
#if canImport(Security)
import Security
#endif

/// What a socket reports, in order. `closed` is always the last event.
public enum HubSocketEvent: Sendable, Equatable {
    case opened
    case message(String)
    /// The close code the hub sent (nil when the connection just broke) and its reason.
    case closed(code: Int?, reason: String?)
}

/// One open (or opening) WebSocket.
public protocol HubSocket: Sendable {
    func send(_ text: String)
    /// Closes with `code` (1000 when going away normally). `closed` follows on the event stream.
    func close(code: Int)
}

/// Opens WebSockets to a hub. `URLSessionHubTransport` on Apple platforms; tests and the Linux check swap in their own.
public protocol HubTransport: Sendable {
    /// Opens `url` (`ws://` or `wss://`). With `pin`, a TLS certificate must carry exactly that key.
    func connect(to url: URL, pin: String?) -> (socket: any HubSocket, events: AsyncStream<HubSocketEvent>)
}

// MARK: - Certificate pinning

#if canImport(Security)
/// The pinning rule of section 3: with a pin, accept exactly that public key (no chain or host-name check); without,
/// the system decides.
enum HubTrust {
    static func pin(of trust: SecTrust) -> String? {
        guard let chain = SecTrustCopyCertificateChain(trust) as? [SecCertificate], let leaf = chain.first,
              let key = SecCertificateCopyKey(leaf), let raw = SecKeyCopyExternalRepresentation(key, nil) as Data? else { return nil }
        return HubFingerprint.pin(rawP256Key: raw)
    }

    static func decide(_ challenge: URLAuthenticationChallenge, pin: String?) -> (URLSession.AuthChallengeDisposition, URLCredential?) {
        guard challenge.protectionSpace.authenticationMethod == NSURLAuthenticationMethodServerTrust,
              let trust = challenge.protectionSpace.serverTrust, let pin else { return (.performDefaultHandling, nil) }
        if let actual = Self.pin(of: trust), HubFingerprint.matches(actual, pin) {
            return (.useCredential, URLCredential(trust: trust))
        }
        return (.cancelAuthenticationChallenge, nil)
    }
}
#endif

/// A URLSession delegate that applies the pin (or reads it, for `HubPairing.fetchPin`; `judge` also remembers a refusal, to
/// tell a certificate nobody trusts from a hub that doesn't answer).
class HubSessionDelegate: NSObject, URLSessionDelegate, @unchecked Sendable {
    enum Mode { case enforce(String?), judge(String?), capture }
    let mode: Mode
    private let lock = NSLock()
    private var captured: (pin: String?, systemTrusted: Bool)?
    private var hasRefused = false

    init(_ mode: Mode) { self.mode = mode }

    /// What a capture saw: the pin and whether the system would trust the certificate on its own.
    var capture: (pin: String?, systemTrusted: Bool)? { lock.withLock { captured } }
    /// `judge` didn't accept a certificate.
    var refused: Bool { lock.withLock { hasRefused } }

    #if canImport(Security)
    func urlSession(_ session: URLSession, didReceive challenge: URLAuthenticationChallenge,
                    completionHandler: @escaping @Sendable (URLSession.AuthChallengeDisposition, URLCredential?) -> Void) {
        switch mode {
        case .enforce(let pin):
            let (disposition, credential) = HubTrust.decide(challenge, pin: pin)
            completionHandler(disposition, credential)
        case .judge(let pin):
            var (disposition, credential) = HubTrust.decide(challenge, pin: pin)
            if pin == nil, challenge.protectionSpace.authenticationMethod == NSURLAuthenticationMethodServerTrust,
               let trust = challenge.protectionSpace.serverTrust, !SecTrustEvaluateWithError(trust, nil) {
                (disposition, credential) = (.cancelAuthenticationChallenge, nil)
            }
            if disposition == .cancelAuthenticationChallenge { lock.withLock { hasRefused = true } }
            completionHandler(disposition, credential)
        case .capture:
            guard challenge.protectionSpace.authenticationMethod == NSURLAuthenticationMethodServerTrust,
                  let trust = challenge.protectionSpace.serverTrust else { return completionHandler(.performDefaultHandling, nil) }
            let pin = HubTrust.pin(of: trust)
            let trusted = SecTrustEvaluateWithError(trust, nil)
            lock.withLock { captured = (pin, trusted) }
            // Nothing is sent: the request ends here.
            completionHandler(.cancelAuthenticationChallenge, nil)
        }
    }
    #endif
}

// MARK: - URLSession WebSocket

/// `URLSessionWebSocketTask` with the pin applied. Apple platforms (swift-corelibs-foundation's needs a libcurl with
/// WebSocket support, which Linux distributions don't ship).
public struct URLSessionHubTransport: HubTransport {
    public init() {}

    public func connect(to url: URL, pin: String?) -> (socket: any HubSocket, events: AsyncStream<HubSocketEvent>) {
        let (stream, continuation) = AsyncStream.makeStream(of: HubSocketEvent.self, bufferingPolicy: .unbounded)
        let socket = URLSessionHubSocket(url: url, pin: pin, continuation: continuation)
        socket.start()
        return (socket, stream)
    }
}

final class URLSessionHubSocket: HubSessionDelegate, HubSocket, URLSessionWebSocketDelegate, @unchecked Sendable {
    // Mutable state is guarded by `stateLock`. URLSession calls the delegate on its own serial queue.
    private let stateLock = NSLock()
    private var session: URLSession?
    private var task: URLSessionWebSocketTask?
    private var finished = false
    private let continuation: AsyncStream<HubSocketEvent>.Continuation
    private let url: URL

    init(url: URL, pin: String?, continuation: AsyncStream<HubSocketEvent>.Continuation) {
        self.url = url
        self.continuation = continuation
        super.init(.enforce(pin))
    }

    func start() {
        let configuration = URLSessionConfiguration.ephemeral
        configuration.timeoutIntervalForRequest = 15
        #if canImport(Darwin)
        configuration.waitsForConnectivity = false
        #endif
        let session = URLSession(configuration: configuration, delegate: self, delegateQueue: nil)
        let task = session.webSocketTask(with: url)
        task.maximumMessageSize = HubProtocol.maxMessageBytes + 1024
        stateLock.withLock {
            self.session = session
            self.task = task
        }
        task.resume()
    }

    func send(_ text: String) {
        let task = stateLock.withLock { self.task }
        task?.send(.string(text)) { [weak self] error in
            if let error { self?.finish(code: nil, reason: "send failed: \(error.localizedDescription)") }
        }
    }

    func close(code: Int) {
        let task = stateLock.withLock { self.task }
        task?.cancel(with: URLSessionWebSocketTask.CloseCode(rawValue: code) ?? .normalClosure, reason: nil)
        finish(code: code, reason: "closed by this device")
    }

    private func receive() {
        let task = stateLock.withLock { self.task }
        task?.receive { [weak self] result in
            guard let self else { return }
            switch result {
            case .success(.string(let text)):
                self.yield(.message(text))
                self.receive()
            case .success(.data):
                // Binary frames are a protocol error; the hub never sends them.
                self.receive()
            case .success:
                self.receive()
            case .failure(let error):
                let (code, reason) = self.closeInfo(of: task)
                self.finish(code: code, reason: reason ?? error.localizedDescription)
            }
        }
    }

    /// The close frame's code and reason, once one arrived.
    private func closeInfo(of task: URLSessionWebSocketTask?) -> (Int?, String?) {
        guard let task, task.closeCode.rawValue != 0 else { return (nil, nil) }
        return (task.closeCode.rawValue, task.closeReason.map { String(decoding: $0, as: UTF8.self) })
    }

    private func yield(_ event: HubSocketEvent) {
        let done = stateLock.withLock { finished }
        if !done { continuation.yield(event) }
    }

    private func finish(code: Int?, reason: String?) {
        let session: URLSession? = stateLock.withLock {
            guard !finished else { return nil }
            finished = true
            let s = self.session
            self.session = nil
            self.task = nil
            return s
        }
        guard let session else { return }
        continuation.yield(.closed(code: code, reason: reason))
        continuation.finish()
        session.invalidateAndCancel()
    }

    func urlSession(_ session: URLSession, webSocketTask: URLSessionWebSocketTask, didOpenWithProtocol protocol: String?) {
        yield(.opened)
        receive()
    }

    func urlSession(_ session: URLSession, webSocketTask: URLSessionWebSocketTask, didCloseWith closeCode: URLSessionWebSocketTask.CloseCode, reason: Data?) {
        finish(code: closeCode.rawValue, reason: reason.map { String(decoding: $0, as: UTF8.self) })
    }

    func urlSession(_ session: URLSession, task: URLSessionTask, didCompleteWithError error: (any Error)?) {
        let (code, reason) = closeInfo(of: task as? URLSessionWebSocketTask)
        finish(code: code, reason: reason ?? error?.localizedDescription ?? "connection ended")
    }
}
