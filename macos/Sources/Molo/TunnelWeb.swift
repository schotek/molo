import Foundation
import Network
import Security

extension Tunnel {
    // Only probe tunnels for which the user opted into automatic browsing.
    // Ask the default TLS stack to handshake. No HTTP request or credentials
    // are sent. The browser handles any certificate warning itself.
    func detectHTTPS() async -> Bool {
        let fallback = targetPort % 1000 == 443
        guard browser, browserURL() != nil, let port = NWEndpoint.Port(rawValue: UInt16(bindPort)) else { return fallback }
        let address: String
        switch bindAddress {
        case "", "*", "0.0.0.0": address = "127.0.0.1"
        case "::": address = "::1"
        default: address = bindAddress
        }
        let connection = NWConnection(host: NWEndpoint.Host(address), port: port, using: .tls)
        let (events, sender) = AsyncStream<Bool>.makeStream()
        connection.stateUpdateHandler = { state in
            switch state {
            case .ready: sender.yield(true)
            case .failed(.tls(let status)):
                // Certificate errors indicate a TLS peer. Never downgrade a
                // configured HTTPS endpoint just because its certificate failed.
                let certificateErrors = [errSSLXCertChainInvalid, errSSLBadCert, errSSLUnknownRootCert,
                                         errSSLNoRootCert, errSSLCertExpired, errSSLCertNotYetValid,
                                         errSSLHostNameMismatch, errSSLPeerBadCert, errSSLPeerUnknownCA]
                sender.yield(fallback || certificateErrors.contains(status))
            case .failed, .cancelled: sender.yield(fallback)
            default: break
            }
        }
        let deadline = Task {
            try await Task.sleep(for: .seconds(4))
            sender.yield(fallback)
        }
        defer {
            connection.cancel()
            deadline.cancel()
            sender.finish()
        }
        connection.start(queue: .global(qos: .utility))
        for await event in events { return event }
        return fallback
    }
}
