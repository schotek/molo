import Foundation
import CryptoKit

struct Host: Codable, Identifiable {
    var id = UUID().uuidString
    var label = "", address = "", port = 22, username = "", identity = "", ai = false, folder = ""
    var name: String { label.isEmpty ? address : label }
    var endpoint: String { (username.isEmpty ? "" : username + "@") + bracket(address) + ":\(port)" }
    var valid: Bool {
        validAddress(address) && (1...65535).contains(port) &&
        (username.isEmpty || username.range(of: #"^[a-zA-Z0-9_][a-zA-Z0-9_.@-]*\z"#, options: .regularExpression) != nil)
    }
}

private func validAddress(_ value: String) -> Bool {
    value.range(of: #"^[a-zA-Z0-9_:][a-zA-Z0-9_.:-]*\z"#, options: .regularExpression) != nil
}

private func bracket(_ address: String) -> String {
    address.contains(":") ? "[\(address)]" : address
}

struct Tunnel: Codable, Identifiable {
    var id = UUID().uuidString
    var label = ""
    var host: String
    var remote = false
    var bindAddress = "127.0.0.1", bindPort = 8080, targetAddress = "localhost", targetPort = 80
    var unverified = false, browser = true
    var valid: Bool {
        (bindAddress.isEmpty || bindAddress == "*" || validAddress(bindAddress)) && validAddress(targetAddress) &&
        (1...65535).contains(bindPort) && (1...65535).contains(targetPort)
    }
    var forwarding: String { "\(bracket(bindAddress)):\(bindPort):\(bracket(targetAddress)):\(targetPort)" }
    var name: String { label.isEmpty ? forwarding : label }

    func browserURL(secure: Bool? = nil) -> URL? {
        guard valid, !unverified, !remote else { return nil }
        let address: String
        switch bindAddress {
        case "", "*", "0.0.0.0": address = "127.0.0.1"
        case "::": address = "::1"
        default: address = bindAddress
        }
        let scheme = (secure ?? (targetPort % 1000 == 443)) ? "https" : "http"
        return URL(string: "\(scheme)://\(bracket(address)):\(bindPort)/")
    }
}

enum Connection {
    case shell, sftp, files, tunnel(Tunnel)

    // Keep the socket short enough for sockaddr_un, and separate credentials
    // even for two entries connecting to the same user and address.
    private static let instance = UUID().uuidString
    func controlPath(_ host: Host) -> String {
        let key = [Self.instance, host.id, host.endpoint, host.identity].joined(separator: "\0")
        let token = SHA256.hash(data: Data(key.utf8)).prefix(12).map { String(format: "%02x", $0) }.joined()
        return FileManager.default.temporaryDirectory.appendingPathComponent("m-" + token).path
    }

    var executable: String {
        if case .sftp = self { return "/usr/bin/sftp" }
        return "/usr/bin/ssh"
    }

    func arguments(_ host: Host, sessionID: UUID = UUID()) throws -> [String] {
        guard host.valid else { throw MoloError.invalidHost }
        var args = ["-o", "ServerAliveInterval=15", "-o", "Port=\(host.port)"]
        if !host.username.isEmpty { args += ["-o", "User=" + host.username] }
        let keys = Store.directory.appendingPathComponent("known_hosts").path
        if FileManager.default.fileExists(atPath: keys) {
            let path = keys.replacingOccurrences(of: "\\", with: "\\\\")
                .replacingOccurrences(of: "\"", with: "\\\"").replacingOccurrences(of: "%", with: "%%")
            args += ["-o", "UserKnownHostsFile=\"\(path)\" ~/.ssh/known_hosts ~/.ssh/known_hosts2"]
        }
        switch self {
        case .shell:
            args += ["-o", "ControlMaster=auto", "-o", "ControlPersist=60", "-o", "ControlPath=" + controlPath(host)]
        case .files:
            return args + ["-o", "ControlMaster=no", "-o", "ControlPath=" + controlPath(host),
                           "-o", "ConnectTimeout=15", "-o", "StrictHostKeyChecking=yes",
                           "-o", "NumberOfPasswordPrompts=1", "-T", "-s", "--", host.address, "sftp"]
        case .sftp:
            args += ["-o", "ControlPath=" + controlPath(host)]
            return args + ["--", bracket(host.address)]
        case .tunnel(let t):
            guard t.valid, !t.unverified, t.host == host.id else { throw MoloError.invalidTunnel }
            args += ["-N", t.remote ? "-R" : "-L", t.forwarding,
                     "-o", "ControlPath=none", "-o", "ExitOnForwardFailure=yes",
                     "-o", "PermitLocalCommand=yes",
                     // OSC 2 reports readiness to this terminal without parsing SSH diagnostics.
                     "-o", "LocalCommand=echo Tunnel connected && /usr/bin/printf '\\033]2;molo-\(sessionID.uuidString)\\007'"]
        }
        return args + ["--", host.address]
    }
}

enum MoloError: String, LocalizedError {
    case invalidHost = "Check the address, username and port."
    case invalidTunnel = "Check the tunnel addresses, ports and direction."
    case invalidFile = "Unsupported hosts.json version or duplicate identifiers."
    case changed = "hosts.json changed on disk. Reopen Molo before saving."
    var errorDescription: String? { rawValue }
}

struct Store: Codable {
    var version = 1
    var hosts: [Host] = []
    var tunnels: [Tunnel] = []

    mutating func removeHost(_ id: String) {
        hosts.removeAll { $0.id == id }
        tunnels.removeAll { $0.host == id }
    }

    static var directory: URL {
        if let path = ProcessInfo.processInfo.environment["MOLO_DATA_DIR"], !path.isEmpty {
            return URL(fileURLWithPath: path, isDirectory: true)
        }
        return FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
            .appendingPathComponent("molo")
    }

    static func read(_ file: URL) throws -> Data? {
        do { return try Data(contentsOf: file) }
        catch CocoaError.fileReadNoSuchFile { return nil }
    }

    static func decode(_ data: Data?) throws -> Store {
        guard let data else { return Store() }
        let store = try JSONDecoder().decode(Store.self, from: data)
        guard store.version == 1, Set(store.hosts.map(\.id)).count == store.hosts.count,
              Set(store.tunnels.map(\.id)).count == store.tunnels.count else { throw MoloError.invalidFile }
        return store
    }

    func save(_ file: URL, previous: Data?) throws -> Data {
        guard try Self.read(file) == previous else { throw MoloError.changed }
        try FileManager.default.createDirectory(at: file.deletingLastPathComponent(),
                                                withIntermediateDirectories: true,
                                                attributes: [.posixPermissions: 0o700])
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.prettyPrinted, .sortedKeys]
        let bytes = try encoder.encode(self)
        try Backup.write(bytes, to: file)
        return bytes
    }
}

// Older v1 records predate folders, browser preferences and AI permissions.
extension Host {
    init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        id = try c.decode(String.self, forKey: .id)
        address = try c.decode(String.self, forKey: .address)
        label = try c.decodeIfPresent(String.self, forKey: .label) ?? ""
        username = try c.decodeIfPresent(String.self, forKey: .username) ?? ""
        port = try c.decodeIfPresent(Int.self, forKey: .port) ?? 22
        identity = try c.decodeIfPresent(String.self, forKey: .identity) ?? ""
        folder = try c.decodeIfPresent(String.self, forKey: .folder) ?? ""
        ai = try c.decodeIfPresent(Bool.self, forKey: .ai) ?? false
    }
}

extension Tunnel {
    init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        id = try c.decode(String.self, forKey: .id)
        label = try c.decodeIfPresent(String.self, forKey: .label) ?? ""
        host = try c.decode(String.self, forKey: .host)
        remote = try c.decode(Bool.self, forKey: .remote)
        bindAddress = try c.decode(String.self, forKey: .bindAddress)
        bindPort = try c.decode(Int.self, forKey: .bindPort)
        targetAddress = try c.decode(String.self, forKey: .targetAddress)
        targetPort = try c.decode(Int.self, forKey: .targetPort)
        unverified = try c.decodeIfPresent(Bool.self, forKey: .unverified) ?? false
        browser = try c.decodeIfPresent(Bool.self, forKey: .browser) ?? true
    }
}
