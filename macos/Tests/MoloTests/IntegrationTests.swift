import XCTest
@testable import Molo

final class IntegrationTests: XCTestCase {
    let a = Molo.Host(id: "a", address: "example.test", identity: "shared", ai: true)
    let b = Molo.Host(id: "b", address: "other.test", identity: "shared")

    func testPasswordsAndPermissions() throws {
        let store = Store(hosts: [a, b])
        let single = try store.editing(a, password: .new, value: "temporary", all: false)
        XCTAssertEqual(single.store.hosts[1].identity, "shared")
        XCTAssertEqual(single.secrets[single.store.hosts[0].identity], "temporary")
        let all = try store.editing(a, password: .new, value: "new", all: true)
        XCTAssertEqual(all.store.hosts[0].identity, all.store.hosts[1].identity)
        XCTAssertNotEqual(all.store.hosts[0].identity, "shared")
        XCTAssertThrowsError(try store.editing(a, password: .share("arbitrary"), value: "", all: false))
        XCTAssertThrowsError(try store.editing(a, password: .new, value: "\n", all: false))
        let clear = try store.editing(a, password: .clear, value: "", all: false)
        XCTAssertTrue(clear.store.hosts[0].identity.isEmpty)
        let share = try clear.store.editing(a, password: .share("shared"), value: "", all: false)
        XCTAssertEqual(share.store.hosts[0].identity, "shared")
        var changed = a
        changed.address = "different.test"
        let moved = try store.editing(changed, password: .keep, value: "", all: false)
        XCTAssertFalse(moved.store.hosts[0].ai)
        XCTAssertTrue(moved.store.hosts[0].identity.isEmpty)
    }

    func testKeyReviewPreservesAliases() throws {
        func sample(_ n: UInt8) -> String {
            var bytes = Data([0,0,0,11])
            bytes.append(Data("ssh-ed25519".utf8))
            bytes.append(Data([0,0,0,32]))
            bytes.append(Data(repeating: n, count: 32))
            return "ssh-ed25519 " + bytes.base64EncodedString()
        }
        let line = "host,alias " + sample(1)
        let old = try XCTUnwrap(HostKey(line))
        let new = try XCTUnwrap(HostKey("host " + sample(2)))
        let check = KeyReview(name: "host", previous: Data(("# Test\n" + line + "\n").utf8),
                              old: [old], offered: [new], matched: [line])
        XCTAssertNotEqual(old.fingerprint, new.fingerprint)
        XCTAssertThrowsError(try check.replacing(with: old))
        let output = try check.replacing(with: new)
        XCTAssertEqual(String(decoding: output, as: UTF8.self), "# Test\nalias " + sample(1) + "\nhost " + sample(2) + "\n")
        XCTAssertNil(HostKey("host ssh-ed25519 invalid"))
    }

    func testMCP() async throws {
        let store = Store(hosts: [a,b])
        XCTAssertThrowsError(try MCP.host("b", in: store))
        XCTAssertEqual(try MCP.host("a", in: store).id, "a")
        let info = await MCP.respond(#"{"jsonrpc":"2.0","id":42,"method":"tools/list"}"#)
        let result = info?["result"] as? JSONObject
        XCTAssertEqual((result?["tools"] as? [JSONObject])?.count, 10)
        let ignored = await MCP.respond(#"{"jsonrpc":"2.0","method":"notifications/initialized"}"#)
        XCTAssertNil(ignored)
        let wrong = await MCP.respond(#"{"jsonrpc":"2.0","method":"unknown","id":1}"#)
        XCTAssertNotNil(wrong?["error"])
    }

    func testConfirmedReplacement() async throws {
        let fm = FileManager.default
        let root = fm.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        let remote = root.appendingPathComponent("remote")
        try fm.createDirectory(at: remote, withIntermediateDirectories: true)
        defer { try? fm.removeItem(at: root) }
        let local = root.appendingPathComponent("sample")
        let original = remote.appendingPathComponent("sample")
        try Data("start".utf8).write(to: original)
        try Data("uploaded".utf8).write(to: local)
        let server = try SFTP(program: "/usr/libexec/sftp-server", arguments: ["-d", remote.path])
        let worker = FileWorker(host: a, channel: server)
        let items = try await worker.droppedItems([local])
        let folder = try await worker.folder(.remote, path: ".")
        let plan = CopyPlan(items, from: .local, to: folder)
        XCTAssertTrue(plan.canReplace)
        XCTAssertFalse(CopyPlan(items + items, from: .local, to: folder).canReplace)
        _ = try await worker.transfer(plan.replacing, from: .local, target: folder.path) { _ in }
        XCTAssertEqual(try server.text(original.path, offset: 2, limit: 3), "loa")
        try Data("downloaded".utf8).write(to: original)
        let source = try await worker.folder(.remote, path: ".")
        let destination = try await worker.folder(.local, path: root.path)
        let download = CopyPlan(source.entries.map { CopyItem($0, source: source.path) }, from: .remote, to: destination)
        _ = try await worker.transfer(download.replacing, from: .remote, target: root.path) { _ in }
        XCTAssertEqual(try Data(contentsOf: local), Data("downloaded".utf8))
        await worker.stop()
    }
}
