import XCTest
@testable import Molo

final class FileTests: XCTestCase {
    private let host = Host(address: "example.org", username: "test")

    func testConnections() throws {
        let shell = try Connection.shell.arguments(host)
        let files = try Connection.files.arguments(host)
        let socket = try XCTUnwrap(shell.first { $0.hasPrefix("ControlPath=") })
        XCTAssertTrue(files.contains(socket))
        XCTAssertTrue(files.contains("StrictHostKeyChecking=yes"))
        XCTAssertEqual(files.suffix(4), ["-s", "--", host.address, "sftp"])
        var changed = host
        changed.identity = "different"
        XCTAssertFalse(try Connection.files.arguments(changed).contains(socket))
        for bad in ["", "/", ".", "..", "../x", "nested/f", "a\0b"] { XCTAssertFalse(FileEntry.valid(bad)) }
        XCTAssertTrue(FileEntry.valid("a [b] žluťoučký"))
    }

    func testFilePreviewAndProgress() async throws {
        let fm = FileManager.default
        let root = fm.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try fm.createDirectory(at: root, withIntermediateDirectories: false)
        defer { try? fm.removeItem(at: root) }
        let name = "Přehled 1.txt"
        let original = root.appendingPathComponent(name)
        let bytes = Data("náhled".utf8)
        try bytes.write(to: original)
        try bytes.write(to: root.appendingPathComponent("second.txt"))
        let server = try SFTP(program: "/usr/libexec/sftp-server", arguments: ["-d", root.path])
        let worker = FileWorker(host: host, channel: server)
        let files = try await worker.folder(.remote, path: ".")
        let item = try XCTUnwrap(files.entries.first { $0.name == name })
        var preview: FilePreview? = try await worker.preview(item, side: .remote, folder: files.path) { _ in }
        let url = try XCTUnwrap(preview?.url)
        let parent = url.deletingLastPathComponent()
        XCTAssertEqual(try Data(contentsOf: url), bytes)
        XCTAssertEqual(try fm.attributesOfItem(atPath: parent.path)[.posixPermissions] as? Int, 0o700)
        XCTAssertEqual(try fm.attributesOfItem(atPath: url.path)[.posixPermissions] as? Int, 0o400)
        preview = nil
        XCTAssertFalse(fm.fileExists(atPath: parent.path))
        var local: FilePreview? = try await worker.preview(item, side: .local, folder: root.path) { _ in }
        XCTAssertEqual(local?.url.path, original.path)
        local = nil
        XCTAssertEqual(try Data(contentsOf: original), bytes)
        let target = root.appendingPathComponent("copy")
        try fm.createDirectory(at: target, withIntermediateDirectories: false)
        let report = try await worker.transfer(files.entries, from: .remote, source: files.path,
                                               target: target.path) { _ in }
        XCTAssertEqual(report.bytes, UInt64(bytes.count * 2))
        XCTAssertGreaterThan(report.average, 0)
        XCTAssertEqual(FileProgress(name: name, done: 50, size: 150, rate: 25).remaining, 4)
        XCTAssertNil(FileProgress(name: name, done: 0, size: 150, rate: 0).remaining)
        await worker.stop()
    }

    func testLocalSFTP() async throws {
        let fm = FileManager.default
        let root = fm.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        let source = root.appendingPathComponent("source")
        let remote = root.appendingPathComponent("remote")
        let target = root.appendingPathComponent("target")
        defer { try? fm.removeItem(at: root) }
        for folder in [source, remote, target] {
            try fm.createDirectory(at: folder, withIntermediateDirectories: true)
        }
        let sub = source.appendingPathComponent("složka [1]")
        try fm.createDirectory(at: sub, withIntermediateDirectories: false)
        let name = "data !'$*.bin"
        let bytes = Data((0..<100003).map { UInt8(truncatingIfNeeded: $0) })
        try bytes.write(to: sub.appendingPathComponent(name))
        try Data().write(to: sub.appendingPathComponent(".hidden"))
        try fm.createSymbolicLink(at: sub.appendingPathComponent("link"), withDestinationURL: sub)
        let server = try SFTP(program: "/usr/libexec/sftp-server", arguments: ["-d", remote.path])
        let worker = FileWorker(host: host, channel: server)
        let start = try await worker.folder(.remote, path: ".")
        XCTAssertTrue(start.entries.isEmpty)
        let files = try await worker.folder(.local, path: source.path)
        let ignored = try await worker.copy(files.entries, from: .local, source: source.path,
                                            target: start.path) { _, _, _ in }
        XCTAssertEqual(ignored, 1)
        let uploaded = try await worker.folder(.remote, path: start.path)
        XCTAssertEqual(uploaded.entries.map(\.name), [sub.lastPathComponent])
        try await worker.create(.remote, folder: start.path, name: "test", replacing: sub.lastPathComponent)
        let renamed = try await worker.folder(.remote, path: start.path)
        _ = try await worker.copy(renamed.entries, from: .remote, source: start.path,
                                  target: target.path) { _, _, _ in }
        let saved = target.appendingPathComponent("test").appendingPathComponent(name)
        XCTAssertEqual(try Data(contentsOf: saved), bytes)
        XCTAssertEqual(try Data(contentsOf: target.appendingPathComponent("test/.hidden")), Data())

        let inside = try await worker.folder(.remote, path: start.path + "/test")
        try Data([1]).write(to: saved)
        do {
            _ = try await worker.copy(inside.entries.filter { $0.name == name }, from: .remote,
                                      source: inside.path, target: saved.deletingLastPathComponent().path) { _, _, _ in }
            XCTFail("Overwrote local destination")
        } catch FileProblem.exists {}
        XCTAssertEqual(try Data(contentsOf: saved), Data([1]))
        let changed = try await worker.folder(.local, path: saved.deletingLastPathComponent().path)
        do {
            _ = try await worker.copy(changed.entries.filter { $0.name == name }, from: .local,
                                      source: changed.path, target: inside.path) { _, _, _ in }
            XCTFail("Overwrote remote destination")
        } catch FileProblem.status {}
        XCTAssertEqual(try Data(contentsOf: remote.appendingPathComponent("test").appendingPathComponent(name)), bytes)
        try await worker.delete(.remote, folder: inside.path, items: inside.entries)
        try await worker.delete(.remote, folder: start.path, items: renamed.entries)
        let final = try await worker.folder(.remote, path: ".")
        XCTAssertTrue(final.entries.isEmpty)
        await worker.stop()
    }
}
