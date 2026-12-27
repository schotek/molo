import XCTest
@testable import Molo

final class TrafficTests: XCTestCase {
    func testTransportOnly() {
        var stats = SSHTraffic()
        stats.read("tcp4 127.0.0.1:8080<->*:*,Listen,,,", port: 22, time: 0)
        stats.read("tcp4 127.0.0.1:8080<->127.0.0.1:34222,Established,200,300,", port: 22, time: 0)
        XCTAssertTrue(stats.samples.isEmpty)
        let prefix = "tcp4 192.0.2.1:34100<->192.0.2.2:22,Established,"
        stats.read(prefix + "100,20,", port: 22, time: 1)
        stats.read("tcp4 127.0.0.1:8080<->127.0.0.1:22,Established,200,300,", port: 22, time: 2)
        stats.read(prefix + "500,80,", port: 22, time: 3)
        XCTAssertEqual(stats.samples.count, 2)
        XCTAssertEqual(stats.samples.last?.down, 200)
        XCTAssertEqual(stats.samples.last?.up, 30)
    }

    func testIPv6History() {
        var stats = SSHTraffic()
        for i in 0...100 {
            stats.read("tcp6 ::1.12345<->::1.2222,Established,\(i),10,", port: 2222, time: Double(i))
        }
        XCTAssertEqual(stats.samples.count, 61)
        XCTAssertEqual(stats.samples.last?.received, 100)
    }

    func testMasterPID() {
        XCTAssertEqual(SSHMonitor.parsePID("Master running (pid=123)\r\n"), 123)
        XCTAssertNil(SSHMonitor.parsePID("Control socket unavailable"))
    }

    @MainActor
    func testLoopback() async throws {
        guard ProcessInfo.processInfo.environment["MOLO_TEST_LOOPBACK"] == "1" else {
            throw XCTSkip("Set MOLO_TEST_LOOPBACK=1 for the local nettop integration test")
        }
        let listener = socket(AF_INET, SOCK_STREAM, 0)
        let client = socket(AF_INET, SOCK_STREAM, 0)
        defer { close(listener); close(client) }
        var address = sockaddr_in()
        address.sin_family = sa_family_t(AF_INET)
        address.sin_addr.s_addr = inet_addr("127.0.0.1")
        var length = socklen_t(MemoryLayout<sockaddr_in>.size)
        try withUnsafeMutablePointer(to: &address) { ptr in
            try ptr.withMemoryRebound(to: sockaddr.self, capacity: 1) { p in
                guard Darwin.bind(listener, p, length) == 0, listen(listener, 1) == 0,
                      getsockname(listener, p, &length) == 0, connect(client, p, length) == 0
                else { throw POSIXError(.ECONNREFUSED) }
            }
        }
        let server = accept(listener, nil, nil)
        defer { close(server) }
        let monitor = TrafficMonitor()
        monitor.start(pid: getpid(), port: Int(UInt16(bigEndian: address.sin_port)))
        defer { monitor.stop() }
        for _ in 0..<40 where monitor.traffic.samples.isEmpty { try await Task.sleep(for: .milliseconds(100)) }
        XCTAssertFalse(monitor.traffic.samples.isEmpty)
        _ = write(client, "hello", 5)
        _ = write(server, "reply!", 6)
        for _ in 0..<40 where monitor.traffic.samples.last?.received != 6 { try await Task.sleep(for: .milliseconds(100)) }
        XCTAssertEqual(monitor.traffic.samples.last?.received, 6)
        XCTAssertEqual(monitor.traffic.samples.last?.sent, 5)
        XCTAssertGreaterThan(monitor.traffic.samples.last?.down ?? 0, 0)
    }
}
