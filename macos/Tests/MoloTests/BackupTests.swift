import XCTest
@testable import Molo

private final class Vault: PasswordStore {
    var values = [String: String]()
    var failAfter = Int.max
    func lookup(_ id: String) throws -> String? { values[id] }
    func add(_ id: String, password: String) throws {
        guard values.count < failAfter else { throw BackupError.credentials }
        values[id] = password
    }
    func remove(_ id: String) throws { values[id] = nil }
}

final class BackupTests: XCTestCase {
    let dir = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
    var file: URL { dir.appendingPathComponent("hosts.json") }
    let host = Host(id: "1", label: "Server", address: "example.org", identity: "shared", ai: true)
    var backup: Backup {
        Backup(hosts: [host, Host(id: "2", address: "::1", identity: host.identity)],
               tunnels: [Tunnel(id: "t", host: host.id)], passwords: ["shared": "synthetic"],
               knownHosts: "example.org ssh-ed25519 YWJj\n")
    }

    override func tearDown() {
        try? FileManager.default.removeItem(at: dir)
        super.tearDown()
    }

    func testOpenSSLFixture() throws {
        // Node crypto.scryptSync + aes-256-gcm with the Linux v1 parameters.
        let bytes = Data(#"{"format":"molo-export","version":1,"encryption":"scrypt+aes-256-gcm","salt":"BwcHBwcHBwcHBwcHBwcHBw==","nonce":"CQkJCQkJCQkJCQkJ","data":"JTtTPCFmdIXhftnsJLcHHOolmEsAiRKyERCpQyAZqB/3MDqASJ+26uBHEJITZBsd0BHjXPGHVhxRJtfcnIRn4klM/BPRXU09iS2xLB/PdF7LPpsEHsCC9KwGvLkQ/t4JwnWEjcjaQ2V1QMmRKxkS/M+enkBfQRnH"}"#.utf8)
        XCTAssertEqual(try Backup.unpack(bytes, password: "Příliš".decomposedStringWithCanonicalMapping)
            .passwords["test"], "čaj")
        XCTAssertThrowsError(try Backup.unpack(bytes, password: "wrong"))
    }

    func testExport() throws {
        for password in ["", "secret"] {
            let bytes = try backup.pack(password: password)
            XCTAssertEqual(try Backup.encrypted(bytes), !password.isEmpty)
            let decoded = try Backup.unpack(bytes, password: password)
            XCTAssertEqual(decoded.passwords, backup.passwords)
            XCTAssertEqual(decoded.knownHosts, backup.knownHosts)
            XCTAssertEqual(decoded.tunnels.first?.id, "t")
            XCTAssertEqual(decoded.hosts.first?.name, "Server")
            if !password.isEmpty {
                XCTAssertNil(bytes.range(of: Data("synthetic".utf8)))
                XCTAssertNotEqual(bytes, try backup.pack(password: password))
                var object = try XCTUnwrap(JSONSerialization.jsonObject(with: bytes) as? [String: Any])
                var data = try XCTUnwrap(Data(base64Encoded: object["data"] as! String))
                data[0] ^= 1
                object["data"] = data.base64EncodedString()
                XCTAssertThrowsError(try Backup.unpack(JSONSerialization.data(withJSONObject: object), password: password))
            }
        }
        XCTAssertThrowsError(try Backup.unpack(Data("{}".utf8), password: ""))
        XCTAssertThrowsError(try Backup.encrypted(Data(count: Backup.limit + 1)))
    }

    func testMergeAndCollect() throws {
        let vault = Vault()
        var incoming = backup
        incoming.hosts.append(host)
        incoming.tunnels.append(Tunnel(host: "missing"))
        let old = Store(hosts: [Host(id: "1", address: "old", identity: "shared", folder: "Work")])
        let keep = incoming.merging(into: old, replace: false, includePasswords: false)
        XCTAssertEqual(keep.kept, 1)
        XCTAssertEqual(keep.skipped, 2)
        XCTAssertEqual(keep.store.hosts.first?.address, "old")
        XCTAssertEqual(keep.store.hosts.last?.identity, "")
        let plan = incoming.merging(into: old, replace: true, includePasswords: true)
        XCTAssertEqual(plan.replaced, 1)
        XCTAssertEqual(plan.added, 2)
        XCTAssertEqual(plan.store.hosts.first?.folder, "Work")
        XCTAssertFalse(plan.store.hosts[0].ai)
        XCTAssertNotEqual(plan.store.hosts[0].identity, "shared")
        XCTAssertEqual(plan.store.hosts[0].identity, plan.store.hosts[1].identity)
        let bytes = try plan.commit(file: file, previous: nil, trust: backup, vault: vault)
        XCTAssertNil(bytes.range(of: Data("synthetic".utf8)))
        XCTAssertEqual(vault.values.count, 1)
        let collected = try Backup.collect(plan.store, directory: dir, vault: vault)
        XCTAssertEqual(collected.passwords, plan.secrets)
        XCTAssertEqual(collected.knownHosts, backup.knownHosts)
        XCTAssertTrue(try Backup.collect(plan.store, directory: dir, includePasswords: false, vault: vault).passwords.isEmpty)
        let path = dir.appendingPathComponent("test.molo")
        try Backup.write(collected.pack(password: ""), to: path)
        XCTAssertEqual(try FileManager.default.attributesOfItem(atPath: path.path)[.posixPermissions] as? Int, 0o600)
        XCTAssertThrowsError(try plan.commit(file: file, previous: nil, trust: nil, vault: vault))
    }

    func testFailureRollsBackPasswords() throws {
        let vault = Vault()
        vault.failAfter = 1
        let plan = ImportPlan(store: Store(), secrets: ["a": "x", "b": "y"])
        XCTAssertThrowsError(try plan.commit(file: file, previous: nil, trust: nil, vault: vault))
        XCTAssertTrue(vault.values.isEmpty)
        XCTAssertNil(try Store.read(file))
    }

    func testTrust() {
        var incoming = backup
        incoming.knownHosts += "* ssh-rsa QUJD\n@cert-authority * ssh-rsa QUJD\nnew ssh-ed25519 QUJD\n"
        let old = "EXAMPLE.org ssh-ed25519 QUJD"
        XCTAssertEqual(incoming.addingKeys(to: Data(old.utf8)), Data((old + "\nnew ssh-ed25519 QUJD\n").utf8))
    }

    func testTermius() throws {
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: false)
        let json = """
        {"hosts":[{"local_id":1,"address":"example.org","ssh_config":{"local_id":2}}],
         "ssh_configs":[{"local_id":2,"identity":{"local_id":3}}],
         "ssh_identities":[{"local_id":3,"username":"root","password":{"secret":"s"}}],
         "pf_rules":[{"local_id":4,"host":{"local_id":1},"pf_type":"Remote Rule","local_port":1000,
         "remote_port":80,"hostname":"localhost"}]}
        """
        try Data(json.utf8).write(to: dir.appendingPathComponent("termius.json"))
        try Data(#"{"s":"value"}"#.utf8).write(to: dir.appendingPathComponent("secrets.json"))
        let result = try Backup.termius(dir)
        XCTAssertEqual(result.hosts.first?.username, "root")
        XCTAssertEqual(result.passwords["3"], "value")
        XCTAssertEqual(result.tunnels.first?.unverified, true)
    }
}

final class LoginTests: XCTestCase {
    let host = Host(id: "one", label: "Alpha", address: "example.org", username: "test", identity: "shared", folder: "Office")

    func testPasswordPrompts() {
        for prompt in ["Password:", "(test@example.org) Password: ", "test@example.org's password: "] {
            XCTAssertTrue(AskPass.isLogin(prompt, address: host.address, username: host.username))
        }
        for prompt in ["(test@example.org) New password: ", "One-time password:", "Passphrase:",
                       "test@jump.example's password:", "other@example.org's password:", "yes/no?"] {
            XCTAssertFalse(AskPass.isLogin(prompt, address: host.address, username: host.username))
        }
    }

    func testOnlyOncePerSession() throws {
        let vault = Vault()
        vault.values[host.identity] = "test-secret"
        XCTAssertNil(AskPass(host: Host(address: "example.org")))
        let ask = try XCTUnwrap(AskPass(host: host))
        defer { ask.invalidate() }
        let env = Dictionary(uniqueKeysWithValues: ask.environment.map {
            let pair = $0.split(separator: "=", maxSplits: 1)
            return (String(pair[0]), String(pair[1]))
        })
        XCTAssertFalse(ask.environment.joined().contains("test-secret"))
        XCTAssertNil(try AskPass.answer("Verification code:", env: env, vault: vault))
        XCTAssertEqual(try AskPass.answer("Password:", env: env, vault: vault), "test-secret")
        XCTAssertNil(try AskPass.answer("Password:", env: env, vault: vault))
    }

    func testSeparateSidebars() {
        let store = Store(hosts: [host, Host(address: "other")], tunnels: [Tunnel(label: "Web", host: host.id)])
        XCTAssertEqual(store.sidebar(tunnelsOnly: false, query: "").flatMap(\.entries).count, 2)
        XCTAssertTrue(store.sidebar(tunnelsOnly: false, query: "Web").isEmpty)
        let tunnels = store.sidebar(tunnelsOnly: true, query: "alpha")
        XCTAssertEqual(tunnels.first?.folder, "Office")
        XCTAssertEqual(tunnels.first?.entries.first?.tunnel?.label, "Web")
        XCTAssertTrue(store.sidebar(tunnelsOnly: true, query: "other").isEmpty)
    }
}
