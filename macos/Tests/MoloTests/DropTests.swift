import XCTest
@testable import Molo

final class DropTests: XCTestCase {
    func testFinderBatch() async throws {
        let fm = FileManager.default
        let root = fm.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? fm.removeItem(at: root) }
        let a = root.appendingPathComponent("a")
        let b = root.appendingPathComponent("b")
        let remote = root.appendingPathComponent("server")
        let folder = a.appendingPathComponent("data.2026")
        for dir in [folder, b, remote, remote.appendingPathComponent("data.2026")] {
            try fm.createDirectory(at: dir, withIntermediateDirectories: true)
        }
        let name = "report.txt"
        try Data([1]).write(to: a.appendingPathComponent(name))
        try Data([2]).write(to: b.appendingPathComponent(name))
        try Data([3]).write(to: remote.appendingPathComponent(name))
        try Data([4]).write(to: folder.appendingPathComponent(".hidden"))
        try Data([5]).write(to: b.appendingPathComponent("report (2).txt"))
        let link = b.appendingPathComponent("link")
        try fm.createSymbolicLink(at: link, withDestinationURL: folder)
        let server = try SFTP(program: "/usr/libexec/sftp-server", arguments: ["-d", remote.path])
        let worker = FileWorker(host: Molo.Host(address: "example.test"), channel: server)
        let target = try await worker.folder(.remote, path: ".")
        let input = try await worker.droppedItems([a.appendingPathComponent(name), b.appendingPathComponent(name),
                                                   b.appendingPathComponent("report (2).txt"), folder, link])
        let plan = CopyPlan(input, from: .local, to: target)
        XCTAssertEqual(plan.skipped, 1)
        XCTAssertEqual(plan.conflicts, [name, name, "data.2026"])
        XCTAssertEqual(plan.nonconflicting.map(\.name), ["report (2).txt"])
        XCTAssertEqual(plan.items.map(\.name), ["report (3).txt", "report (4).txt", "report (2).txt", "data.2026 (2)"])
        let report = try await worker.transfer(plan.items, from: .local, target: plan.target) { _ in }
        XCTAssertEqual(report.bytes, 4)
        for (file, byte) in [(name, 3), ("report (2).txt", 5), ("report (3).txt", 1),
                             ("report (4).txt", 2), ("data.2026 (2)/.hidden", 4)] {
            XCTAssertEqual(try Data(contentsOf: remote.appendingPathComponent(file)), Data([UInt8(byte)]))
        }
        XCTAssertFalse(fm.fileExists(atPath: remote.appendingPathComponent("link").path))
        XCTAssertEqual(try Data(contentsOf: a.appendingPathComponent(name)), Data([1]))
        await worker.stop()
    }

    func testRefuseWebURL() async throws {
        let worker = FileWorker(host: Molo.Host(address: "example.test"))
        do {
            _ = try await worker.droppedItems([URL(string: "https://example.test/test")!])
            XCTFail("Expected a local file URL")
        } catch FileProblem.invalid {}
    }

    func testLocalNames() {
        let item = FileEntry(name: "ReadMe", mode: 0o100600, size: 2, modified: nil)
        let existing = FileEntry(name: "README", mode: 0o100600, size: 2, modified: nil)
        let target = FolderContents(path: "/tmp", entries: [existing])
        let source = [CopyItem(item, source: "/home")]
        XCTAssertEqual(CopyPlan(source, from: .remote, to: target).items.first?.name, "ReadMe (2)")
        XCTAssertEqual(CopyPlan(source, from: .local, to: target).items.first?.name, "ReadMe")
    }
}
