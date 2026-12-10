import Foundation
import Observation

/// A hub seen on the LAN through mDNS (section 14). The TXT record's pin is only a hint: mDNS isn't authenticated, so
/// pairing still compares the fingerprint (or uses a pairing link).
public struct DiscoveredHub: Sendable, Hashable, Identifiable {
    /// The hub id from the TXT record, else the service name.
    public var id: String
    /// The service instance name (the hub's name).
    public var name: String
    /// `http(s)://<IPv4>:<port>`, once resolved.
    public var url: URL?
    public var tls: Bool
    public var fingerprintHint: String?

    public init(id: String, name: String, url: URL?, tls: Bool, fingerprintHint: String?) {
        self.id = id
        self.name = name
        self.url = url
        self.tls = tls
        self.fingerprintHint = fingerprintHint
    }
}

#if canImport(Network)
import Network

/// Browses `_songless._tcp` on the local network and resolves each hub to an IPv4 address. Browsing needs
/// `NSBonjourServices` (and asks for local network access the first time).
@MainActor
@Observable
public final class HubBrowser {
    public private(set) var hubs: [DiscoveredHub] = []
    public private(set) var isBrowsing = false
    /// Why browsing doesn't work (local network access denied, …); nil while it does.
    public private(set) var failure: String?

    @ObservationIgnored private var browser: NWBrowser?
    @ObservationIgnored private var resolvers: [String: NWConnection] = [:]
    @ObservationIgnored private var found: [String: DiscoveredHub] = [:]

    public init() {}

    public func start() {
        guard browser == nil else { return }
        let parameters = NWParameters()
        parameters.includePeerToPeer = false
        let browser = NWBrowser(for: .bonjourWithTXTRecord(type: HubProtocol.serviceType, domain: nil), using: parameters)
        browser.stateUpdateHandler = { [weak self] state in
            MainActor.assumeIsolated { self?.browserState(state) }
        }
        browser.browseResultsChangedHandler = { [weak self] results, _ in
            MainActor.assumeIsolated { self?.update(results) }
        }
        self.browser = browser
        isBrowsing = true
        failure = nil
        browser.start(queue: .main)
    }

    public func stop() {
        browser?.cancel()
        browser = nil
        for connection in resolvers.values { connection.cancel() }
        resolvers = [:]
        isBrowsing = false
    }

    private func browserState(_ state: NWBrowser.State) {
        switch state {
        case .failed(let error):
            failure = error.localizedDescription
            isBrowsing = false
        case .waiting(let error):
            failure = error.localizedDescription
        case .ready:
            failure = nil
        default:
            break
        }
    }

    private func update(_ results: Set<NWBrowser.Result>) {
        var seen = Set<String>()
        for result in results {
            guard case .service(let name, _, _, _) = result.endpoint else { continue }
            var txt: [String: String] = [:]
            if case .bonjour(let record) = result.metadata { txt = record.dictionary }
            let key = name
            seen.insert(key)
            let tls = txt["tls"] == "1"
            var hub = found[key] ?? DiscoveredHub(id: txt["id"] ?? name, name: name, url: nil, tls: tls, fingerprintHint: nil)
            hub.id = txt["id"] ?? name
            hub.tls = tls
            hub.fingerprintHint = txt["fp"].flatMap { $0.isEmpty ? nil : $0 }
            found[key] = hub
            if hub.url == nil, resolvers[key] == nil { resolve(key, result.endpoint, tls: tls) }
        }
        for key in found.keys where !seen.contains(key) {
            found[key] = nil
            resolvers.removeValue(forKey: key)?.cancel()
        }
        publish()
    }

    /// Connects once over IPv4 to learn the address and port, then lets go.
    private func resolve(_ key: String, _ endpoint: NWEndpoint, tls: Bool) {
        let parameters = NWParameters.tcp
        if let ip = parameters.defaultProtocolStack.internetProtocol as? NWProtocolIP.Options { ip.version = .v4 }
        let connection = NWConnection(to: endpoint, using: parameters)
        resolvers[key] = connection
        connection.stateUpdateHandler = { [weak self, weak connection] state in
            MainActor.assumeIsolated {
                guard let self, let connection else { return }
                switch state {
                case .ready:
                    if case .hostPort(let host, let port) = connection.currentPath?.remoteEndpoint,
                       let address = Self.text(host) {
                        var c = URLComponents()
                        c.scheme = tls ? "https" : "http"
                        c.host = address
                        c.port = Int(port.rawValue)
                        if let url = c.url, var hub = self.found[key] {
                            hub.url = url
                            self.found[key] = hub
                            self.publish()
                        }
                    }
                    connection.cancel()
                    self.resolvers[key] = nil
                case .failed, .cancelled:
                    if self.resolvers[key] === connection { self.resolvers[key] = nil }
                default:
                    break
                }
            }
        }
        connection.start(queue: .main)
    }

    private static func text(_ host: NWEndpoint.Host) -> String? {
        switch host {
        case .ipv4(let address):
            return address.rawValue.map(String.init).joined(separator: ".")
        case .name(let name, _):
            return name
        case .ipv6(let address):
            // Without the interface scope; IPv4 is asked for, so this is rare.
            let text = "\(address)"
            return text.split(separator: "%").first.map(String.init)
        @unknown default:
            return nil
        }
    }

    private func publish() {
        hubs = found.values.sorted { $0.name.localizedCaseInsensitiveCompare($1.name) == .orderedAscending }
    }
}
#endif
