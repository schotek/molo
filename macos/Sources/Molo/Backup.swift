import Foundation
import CryptoKit
import CScrypt

enum BackupError: LocalizedError {
    case format, locked, oversized, encryption, destination, credentials, rollback

    var errorDescription: String? {
        switch self {
        case .format: return String(localized: "Invalid or unsupported backup.")
        case .locked: return String(localized: "Incorrect password or damaged backup.")
        case .oversized: return String(localized: "The backup exceeds 16 MiB.")
        case .encryption: return String(localized: "Could not derive the encryption key.")
        case .destination: return String(localized: "Choose a different destination.")
        case .credentials: return String(localized: "Could not access a saved password in Keychain.")
        case .rollback: return String(localized: "Import failed. Check Molo’s known_hosts and Keychain entries.")
        }
    }
}

struct Backup: Codable {
    static let limit = 16 * 1024 * 1024
    var format = "molo-export"
    var version = 1
    var hosts: [Host]
    var tunnels: [Tunnel]
    var passwords: [String: String]
    var knownHosts: String

    private struct Header: Decodable {
        let format: String
        let version: Int
        let encryption: String?
    }

    private struct Envelope: Codable {
        var format = "molo-export"
        var version = 1
        var encryption = "scrypt+aes-256-gcm"
        let salt: Data
        let nonce: Data
        let data: Data
    }

    static func read(_ url: URL) throws -> Data {
        guard try url.resourceValues(forKeys: [.isRegularFileKey]).isRegularFile == true else {
            throw BackupError.format
        }
        let file = try FileHandle(forReadingFrom: url)
        defer { try? file.close() }
        let bytes = try file.read(upToCount: limit + 1) ?? Data()
        guard bytes.count <= limit else { throw BackupError.oversized }
        return bytes
    }

    static func encrypted(_ bytes: Data) throws -> Bool {
        guard bytes.count <= limit else { throw BackupError.oversized }
        guard let header = try? JSONDecoder().decode(Header.self, from: bytes),
              header.format == "molo-export", header.version == 1 else { throw BackupError.format }
        guard let scheme = header.encryption else { return false }
        guard scheme == "scrypt+aes-256-gcm" else { throw BackupError.format }
        return true
    }

    private static func derive(_ password: String, _ salt: Data) throws -> SymmetricKey {
        let input = Array(password.precomposedStringWithCanonicalMapping.utf8)
        guard !input.isEmpty, salt.count == 16 else { throw BackupError.format }
        var key = [UInt8](repeating: 0, count: 32)
        guard molo_scrypt(input, input.count, Array(salt), &key) == 0 else { throw BackupError.encryption }
        return SymmetricKey(data: key)
    }

    func pack(password: String) throws -> Data {
        let encoder = JSONEncoder()
        let plain = try encoder.encode(self)
        guard plain.count <= Self.limit else { throw BackupError.oversized }
        if password.isEmpty { return plain }
        let salt = SymmetricKey(size: .bits128).withUnsafeBytes { Data($0) }
        let box = try AES.GCM.seal(plain, using: Self.derive(password, salt))
        let result = try encoder.encode(Envelope(salt: salt, nonce: Data(box.nonce),
                                                  data: box.ciphertext + box.tag))
        guard result.count <= Self.limit else { throw BackupError.oversized }
        return result
    }

    static func unpack(_ bytes: Data, password: String) throws -> Backup {
        var plain = bytes
        if try encrypted(bytes) {
            guard let box = try? JSONDecoder().decode(Envelope.self, from: bytes),
                  box.nonce.count == 12, box.salt.count == 16, box.data.count >= 16 else {
                throw BackupError.format
            }
            guard !password.isEmpty else { throw BackupError.locked }
            let key = try derive(password, box.salt)
            let sealed = try AES.GCM.SealedBox(nonce: AES.GCM.Nonce(data: box.nonce),
                                                ciphertext: box.data.dropLast(16), tag: box.data.suffix(16))
            do { plain = try AES.GCM.open(sealed, using: key) }
            catch { throw BackupError.locked }
        }
        guard try !encrypted(plain),
              let backup = try? JSONDecoder().decode(Backup.self, from: plain) else { throw BackupError.format }
        return backup
    }

    // Create a private file before writing even the first byte of a plaintext export.
    static func write(_ data: Data, to url: URL) throws {
        let temp = url.deletingLastPathComponent().appendingPathComponent(".molo-" + UUID().uuidString)
        let fd = open(temp.path, O_WRONLY | O_CREAT | O_EXCL, 0o600)
        guard fd >= 0 else { throw POSIXError(POSIXErrorCode(rawValue: errno) ?? .EIO) }
        defer { unlink(temp.path) }
        let file = FileHandle(fileDescriptor: fd, closeOnDealloc: true)
        try file.write(contentsOf: data)
        try file.synchronize()
        try file.close()
        guard rename(temp.path, url.path) == 0 else { throw POSIXError(POSIXErrorCode(rawValue: errno) ?? .EIO) }
    }
}

extension Backup {
    init(from decoder: Decoder) throws {
        let fields = try decoder.container(keyedBy: CodingKeys.self)
        format = try fields.decode(String.self, forKey: .format)
        version = try fields.decode(Int.self, forKey: .version)
        hosts = try fields.decode([Host].self, forKey: .hosts)
        tunnels = try fields.decodeIfPresent([Tunnel].self, forKey: .tunnels) ?? []
        passwords = try fields.decodeIfPresent([String: String].self, forKey: .passwords) ?? [:]
        knownHosts = try fields.decodeIfPresent(String.self, forKey: .knownHosts) ?? ""
    }
}
