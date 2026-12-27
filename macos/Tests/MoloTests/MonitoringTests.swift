import XCTest
@testable import Molo

final class MonitoringTests: XCTestCase {
    func testStatsArriveWhilePipeIsStillOpen() async throws {
        let pipe = Pipe()
        let (output, writer) = AsyncStream<Data>.makeStream()
        SSHMonitor.forward(pipe.fileHandleForReading, to: writer)
        let first = expectation(description: "First sample before EOF")
        let second = expectation(description: "CPU delta before EOF")
        let reader = Task {
            var parser = StatsParser()
            for await bytes in output {
                guard let stats = parser.take(bytes) else { continue }
                if let cpu = stats.cpu {
                    XCTAssertEqual(cpu, 0.25)
                    second.fulfill()
                } else {
                    XCTAssertEqual(stats.memory.total, 102400)
                    first.fulfill()
                }
            }
        }
        let input = pipe.fileHandleForWriting
        try input.write(contentsOf: Data("molo-stats\n@\ncpu 1 0 0 9\nMemTotal: 100 kB\n.\n".utf8))
        await fulfillment(of: [first], timeout: 2)
        try input.write(contentsOf: Data("@\ncpu 2 0 0 12\nMemTotal: 100 kB\n.\n".utf8))
        await fulfillment(of: [second], timeout: 2)
        try input.close()
        reader.cancel()
        await reader.value
    }

    func testSplitLinesAndLinuxCounters() throws {
        var parser = StatsParser()
        let input = """
        Welcome!
        @
        molo-stats
        model name    : Some CPU
        cores 4
        @
        cpu 100 0 100 700 100 0 0 0 50 0
        load 0.10 0.20 0.30 1/100 4242
        MemTotal: 1000 kB
        MemFree: 100 kB
        MemAvailable: 750 kB
        SwapTotal: 400 kB
        SwapFree: 300 kB
        Filesystem 1024-blocks Used Available Capacity Mounted on
        /dev/sdb1 9000 900 8100 10% /mnt/velký disk
        udev 500 0 500 0% /dev
        /dev/loop1 50 50 0 100% /snap/x
        /dev/sda1 1000 390 610 39% /
        /dev/sda1 1000 390 610 39% /also
        overlay 1000 390 610 39% /var/lib/docker/x
        .
        """
        for byte in input.utf8 { XCTAssertNil(parser.take(Data([byte]))) }
        let first = try XCTUnwrap(parser.take(Data([10])))
        XCTAssertEqual(first.model, "Some CPU")
        XCTAssertEqual(first.cores, 4)
        XCTAssertEqual(first.load, "0.10  0.20  0.30")
        XCTAssertNil(first.cpu)
        XCTAssertEqual(first.memory.used, 250 * 1024)
        XCTAssertEqual(first.swap.used, 100 * 1024)
        XCTAssertEqual(first.disks.map(\.mount), ["/", "/mnt/velký disk"])
        XCTAssertEqual(first.disks[0].fraction, 0.39)
        let next = try XCTUnwrap(parser.take(Data("""
        @
        cpu 120 0 105 770 105 0 0 0 50 0
        MemTotal: 1000 kB
        MemFree: 100 kB
        Buffers: 200 kB
        Cached: 300 kB
        .

        """.utf8)))
        XCTAssertEqual(next.cpu, 0.25)
        XCTAssertEqual(next.memory.used, 400 * 1024)
        XCTAssertEqual(next.swap.total, 0)
        XCTAssertTrue(next.disks.isEmpty)
    }

    func testRejectsUnframedAndCorruptSamples() throws {
        var parser = StatsParser()
        XCTAssertNil(parser.take(Data("@\nMemTotal: 100 kB\n.\n".utf8)))
        XCTAssertNil(parser.take(Data("molo-stats\n@\nMemTotal: -2 kB\n.\n".utf8)))
        XCTAssertNil(parser.take(Data(repeating: 65, count: 100_000)))
        let sample = try XCTUnwrap(parser.take(Data("\n@\nMemTotal: 100 kB\nMemAvailable: 400 kB\noverlay 100 50 50 50% /\n.\n".utf8)))
        XCTAssertEqual(sample.memory.used, 0)
        XCTAssertEqual(sample.disks.first?.mount, "/")
    }

    func testMonitoringOnlyUsesExistingConnection() throws {
        let host = Molo.Host(address: "alias", port: 2222, username: "test")
        let path = Connection.shell.controlPath(host)
        let args = SSHMonitor.statsArguments(host)
        XCTAssertTrue(try Connection.shell.arguments(host).contains("ControlPath=" + path))
        XCTAssertTrue(args.contains(path))
        XCTAssertTrue(args.contains("BatchMode=yes"))
        XCTAssertTrue(args.contains("ProxyCommand=/usr/bin/false"))
        XCTAssertEqual(args.last, ServerStats.command)
        let check = Process()
        check.executableURL = URL(fileURLWithPath: "/bin/sh")
        check.arguments = ["-n", "-c", ServerStats.command]
        try check.run()
        check.waitUntilExit()
        XCTAssertEqual(check.terminationStatus, 0)
    }

    func testLocalSSHConfiguration() async throws {
        let args = SSHMonitor.configurationArguments(Molo.Host(address: "example.invalid", port: 2222, username: "test"))
        XCTAssertEqual(args.first, "-G")
        var data = Data()
        let ok = try await SSHMonitor.run(["-F", "/dev/null"] + args, timeout: .seconds(3)) {
            data.append($0)
            return true
        }
        XCTAssertTrue(ok)
        let destination = try XCTUnwrap(SSHDestination(String(decoding: data, as: UTF8.self)))
        XCTAssertEqual(destination.address, "example.invalid")
        XCTAssertEqual(destination.port, 2222)
        for setting in ["proxycommand some command", "proxyjump via", "port 0", "port 999999"] {
            XCTAssertNil(SSHDestination("hostname private\nport 22\n" + setting))
        }
    }

    @MainActor
    func testAvailabilityOptInAndCache() async throws {
        let model = Availability()
        let hosts = [Molo.Host(address: "one"), Molo.Host(address: "one"), Molo.Host(address: "two")]
        let checked = expectation(description: "One check per unique endpoint")
        checked.expectedFulfillmentCount = 2
        let check: @Sendable (Molo.Host) async -> Reachability = { host in
            checked.fulfill()
            return host.address == "one" ? .up : .down
        }
        await model.watch(hosts, enabled: false, active: true, check: check)
        await model.watch(hosts, enabled: true, active: false, check: check)
        XCTAssertTrue(model.states.isEmpty)
        let task = Task { await model.watch(hosts, enabled: true, active: true, check: check) }
        await fulfillment(of: [checked], timeout: 2)
        for _ in 0..<100 where model.states.count < 2 { try await Task.sleep(for: .milliseconds(5)) }
        task.cancel()
        await task.value
        XCTAssertEqual(model.states, ["one:22": .up, "two:22": .down])
        let second = Task { await model.watch(hosts, enabled: true, active: true, check: check) }
        try await Task.sleep(for: .milliseconds(50))
        second.cancel()
        await second.value
        await model.watch(hosts, enabled: false, active: true, check: check)
        XCTAssertTrue(model.states.isEmpty)
    }
}

final class HostFolderTests: XCTestCase {
    func testRenameMergeAndRemove() {
        var store = Store(hosts: [Molo.Host(id: "a", address: "one", folder: "Brno"),
                                  Molo.Host(id: "b", address: "two", folder: "Pražský tým"),
                                  Molo.Host(id: "c", address: "other")],
                          tunnels: [Tunnel(label: "Web", host: "a")])
        store.renameFolder("Brno", to: " pražský  \n tým ")
        XCTAssertEqual(store.folders, ["Pražský tým"])
        XCTAssertEqual(store.sidebar(tunnelsOnly: false, query: "prazsky").first?.entries.count, 2)
        XCTAssertEqual(store.sidebar(tunnelsOnly: true, query: "prazsky").first?.entries.first?.tunnel?.label, "Web")
        store.renameFolder("Pražský tým", to: "")
        XCTAssertTrue(store.folders.isEmpty)
        XCTAssertEqual(store.hosts.count, 3)
        XCTAssertEqual(store.tunnels.count, 1)
    }
}
