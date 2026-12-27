import XCTest
@testable import Molo

final class StoreTests: XCTestCase {
    func testLinuxRoundTrip() throws {
        let json = Data("""
        {"version":1,"hosts":[{"id":"h","label":"Test","port":2222,"address":"host",
        "username":"me","identity":"shared","ai":true,"folder":"work"}],
        "tunnels":[{"id":"t","label":"web","host":"h","remote":false,"bindAddress":"127.0.0.1",
        "bindPort":8080,"targetAddress":"localhost","targetPort":80,"unverified":true,"browser":false}]}
        """.utf8)
        var store = try Store.decode(json)
        let encoded = try JSONEncoder().encode(store)
        XCTAssertEqual(try JSONSerialization.jsonObject(with: json) as? NSDictionary,
                       try JSONSerialization.jsonObject(with: encoded) as? NSDictionary)
        XCTAssertThrowsError(try Connection.tunnel(store.tunnels[0]).arguments(store.hosts[0]))
        store.removeHost("h")
        XCTAssertTrue(store.hosts.isEmpty && store.tunnels.isEmpty)
    }

    func testFileProtection() throws {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: dir) }
        let file = dir.appendingPathComponent("hosts.json")
        let bytes = try Store().save(file, previous: nil)
        XCTAssertEqual(try Store.read(file), bytes)
        let broken = Data("{".utf8)
        try broken.write(to: file)
        XCTAssertThrowsError(try Store.decode(Store.read(file)))
        XCTAssertThrowsError(try Store().save(file, previous: bytes))
        XCTAssertEqual(try Store.read(file), broken)
        XCTAssertThrowsError(try Store.decode(Data(#"{"version":2,"hosts":[],"tunnels":[]}"#.utf8)))
    }

    func testArguments() throws {
        var host = Host(address: "::1", port: 2222, username: "admin")
        XCTAssertEqual(try Connection.sftp.arguments(host).suffix(2), ["--", "[::1]"])
        XCTAssertTrue(try Connection.shell.arguments(host).contains("Port=2222"))
        let tunnel = Tunnel(host: host.id, remote: true, targetAddress: "::1")
        let args = try Connection.tunnel(tunnel).arguments(host)
        XCTAssertTrue(args.contains("-R"))
        XCTAssertTrue(args.contains("127.0.0.1:8080:[::1]:80"))
        host.address = "-V"
        XCTAssertThrowsError(try Connection.shell.arguments(host))
        host.address = "server"
        host.username = "user\nProxyCommand"
        XCTAssertThrowsError(try Connection.shell.arguments(host))
    }
}
