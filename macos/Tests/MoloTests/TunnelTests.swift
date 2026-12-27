import XCTest
@testable import Molo

final class TunnelTests: XCTestCase {
    func testLocalURLUsesListeningPortAndDestinationProtocol() {
        var tunnel = Tunnel(host: "host", bindPort: 9999, targetPort: 8443)
        XCTAssertEqual(tunnel.browserURL()?.absoluteString, "https://127.0.0.1:9999/")
        XCTAssertEqual(tunnel.browserURL(secure: false)?.scheme, "http")
        tunnel.targetPort = 80
        tunnel.bindAddress = "::"
        XCTAssertEqual(tunnel.browserURL()?.absoluteString, "http://[::1]:9999/")
        for address in ["", "*", "0.0.0.0"] {
            tunnel.bindAddress = address
            XCTAssertEqual(tunnel.browserURL()?.host, "127.0.0.1")
        }
    }

    func testNoBrowserForRemoteOrUnverifiedForwarding() {
        var tunnel = Tunnel(host: "host", remote: true)
        XCTAssertNil(tunnel.browserURL())
        tunnel.remote = false
        tunnel.unverified = true
        XCTAssertNil(tunnel.browserURL())
        tunnel.unverified = false
        tunnel.bindPort = 0
        XCTAssertNil(tunnel.browserURL())
    }

    func testReadySignalIsSessionSpecific() throws {
        let host = Molo.Host(address: "example.test")
        let connection = Connection.tunnel(Tunnel(host: host.id))
        let id = UUID()
        let args = try connection.arguments(host, sessionID: id)
        XCTAssertTrue(args.contains("ExitOnForwardFailure=yes"))
        XCTAssertTrue(args.contains { $0.contains("molo-" + id.uuidString) })
        XCTAssertFalse(try connection.arguments(host).contains { $0.contains(id.uuidString) })
    }
}
