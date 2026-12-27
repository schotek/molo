import Foundation
import Security

protocol PasswordStore {
    func lookup(_ id: String) throws -> String?
    func add(_ id: String, password: String) throws
    func remove(_ id: String) throws
}

struct Keychain: PasswordStore {
    private func query(_ id: String) -> [CFString: Any] {
        [kSecClass: kSecClassGenericPassword, kSecAttrService: "com.schotek.molo.ssh",
         kSecAttrAccount: id]
    }

    func lookup(_ id: String) throws -> String? {
        var q = query(id)
        q[kSecReturnData] = true
        var item: CFTypeRef?
        let status = SecItemCopyMatching(q as CFDictionary, &item)
        if status == errSecItemNotFound { return nil }
        guard status == errSecSuccess, let bytes = item as? Data,
              let value = String(data: bytes, encoding: .utf8) else { throw BackupError.credentials }
        return value
    }

    func add(_ id: String, password: String) throws {
        var q = query(id)
        q[kSecValueData] = Data(password.utf8)
        q[kSecAttrLabel] = "Molo SSH · " + id
        guard SecItemAdd(q as CFDictionary, nil) == errSecSuccess else { throw BackupError.credentials }
    }

    func remove(_ id: String) throws {
        let status = SecItemDelete(query(id) as CFDictionary)
        guard status == errSecSuccess || status == errSecItemNotFound else { throw BackupError.credentials }
    }
}

extension Backup {
    static func collect(_ store: Store, directory: URL, includePasswords: Bool = true, vault: PasswordStore = Keychain()) throws -> Backup {
        var secrets = [String: String]()
        for h in store.hosts where includePasswords && !h.identity.isEmpty && secrets[h.identity] == nil {
            if let value = try vault.lookup(h.identity) { secrets[h.identity] = value }
        }
        let keys = try Store.read(directory.appendingPathComponent("known_hosts")) ?? Data()
        guard let text = String(data: keys, encoding: .utf8) else { throw BackupError.format }
        return Backup(hosts: store.hosts, tunnels: store.tunnels, passwords: secrets, knownHosts: text)
    }

    func merging(into current: Store, replace: Bool, includePasswords: Bool) -> ImportPlan {
        var plan = ImportPlan(store: current)
        var identities = [String: String]()
        var seen = Set<String>()
        let hostIndices = Dictionary(uniqueKeysWithValues: current.hosts.indices.map { (current.hosts[$0].id, $0) })
        let tunnelIndices = Dictionary(uniqueKeysWithValues: current.tunnels.indices.map { (current.tunnels[$0].id, $0) })
        func validID(_ id: String) -> Bool {
            id.range(of: #"^[A-Za-z0-9-]{1,64}\z"#, options: .regularExpression) != nil
        }
        for var host in hosts {
            guard validID(host.id), host.valid, seen.insert(host.id).inserted else { plan.skipped += 1; continue }
            let index = hostIndices[host.id]
            if index != nil && !replace { plan.kept += 1; continue }
            let old = index.map { current.hosts[$0] }
            let same = old?.address == host.address && old?.port == host.port && old?.username == host.username
            host.ai = same && old?.ai == true
            if host.folder.isEmpty { host.folder = old?.folder ?? "" }
            let given = host.identity
            host.identity = same ? old?.identity ?? "" : ""
            if includePasswords, !given.isEmpty, let password = passwords[given], !password.isEmpty,
               !password.unicodeScalars.contains(where: CharacterSet.controlCharacters.contains) {
                // Imported names must never select or overwrite a local Keychain entry.
                let id = identities[given] ?? UUID().uuidString
                identities[given] = id
                host.identity = id
                plan.secrets[id] = password
            }
            if let index { plan.store.hosts[index] = host; plan.replaced += 1 }
            else { plan.store.hosts.append(host); plan.added += 1 }
        }
        let ids = Set(plan.store.hosts.map(\.id))
        seen.removeAll()
        for tunnel in tunnels {
            guard validID(tunnel.id), tunnel.valid, ids.contains(tunnel.host), seen.insert(tunnel.id).inserted else {
                plan.skipped += 1
                continue
            }
            if let index = tunnelIndices[tunnel.id] {
                if replace { plan.store.tunnels[index] = tunnel; plan.replaced += 1 }
                else { plan.kept += 1 }
            } else { plan.store.tunnels.append(tunnel); plan.added += 1 }
        }
        return plan
    }

    func addingKeys(to existing: Data) -> Data {
        var names = Set<String>()
        for line in String(decoding: existing, as: UTF8.self).split(whereSeparator: \.isNewline) {
            let fields = line.split(whereSeparator: \.isWhitespace)
            let index = fields.first?.hasPrefix("@") == true ? 1 : 0
            if fields.indices.contains(index) {
                names.formUnion(fields[index].lowercased().split(separator: ",").map(String.init))
            }
        }
        var result = existing
        for line in knownHosts.split(whereSeparator: \.isNewline) {
            let fields = line.split(whereSeparator: \.isWhitespace)
            guard fields.count >= 3, fields[0].range(of: #"^[a-zA-Z0-9._:\[\]-]+\z"#, options: .regularExpression) != nil,
                  fields[1].hasPrefix("ssh-") || fields[1].hasPrefix("ecdsa-") || fields[1].hasPrefix("sk-"),
                  Data(base64Encoded: String(fields[2])) != nil,
                  names.insert(fields[0].lowercased()).inserted else { continue }
            if !result.isEmpty && result.last != 10 { result.append(10) }
            result.append(contentsOf: (fields.prefix(3).joined(separator: " ") + "\n").utf8)
        }
        return result
    }
}

struct ImportPlan {
    var store: Store
    var secrets = [String: String]()
    var added = 0, replaced = 0, kept = 0, skipped = 0

    func commit(file: URL, previous: Data?, trust: Backup?, vault: PasswordStore = Keychain()) throws -> Data {
        guard try Store.read(file) == previous else { throw MoloError.changed }
        let directory = file.deletingLastPathComponent()
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true,
                                                attributes: [.posixPermissions: 0o700])
        let keys = directory.appendingPathComponent("known_hosts")
        var addedIDs = [String]()
        var original: Data?
        var written: Data?
        do {
            for (id, value) in secrets {
                try vault.add(id, password: value)
                addedIDs.append(id)
            }
            if let trust {
                original = try Store.read(keys)
                let updated = trust.addingKeys(to: original ?? Data())
                if updated != (original ?? Data()) {
                    try Backup.write(updated, to: keys)
                    written = updated
                }
            }
            return try store.save(file, previous: previous)
        } catch {
            var failed = false
            for id in addedIDs {
                do { try vault.remove(id) } catch { failed = true }
            }
            if let written {
                guard try Store.read(keys) == written else { throw BackupError.rollback }
                if let original { try Backup.write(original, to: keys) }
                else { try FileManager.default.removeItem(at: keys) }
            }
            if failed { throw BackupError.rollback }
            throw error
        }
    }
}
