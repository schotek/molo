import Foundation

extension Backup {
    static func termius(_ directory: URL) throws -> Backup {
        typealias Record = [String: Any]
        func object(_ name: String) throws -> Record {
            let bytes = try read(directory.appendingPathComponent(name))
            guard let json = try JSONSerialization.jsonObject(with: bytes) as? Record else { throw BackupError.format }
            return json
        }
        let data = try object("termius.json")
        let secrets = try object("secrets.json")
        func id(_ value: Any?) -> String {
            guard let number = (value as? Record)?["local_id"] as? Int else { return "" }
            return String(number)
        }
        func records(_ key: String) -> [String: Record] {
            var result = [String: Record]()
            for row in data[key] as? [Record] ?? [] where !id(row).isEmpty { result[id(row)] = row }
            return result
        }
        guard let rows = data["hosts"] as? [Record] else { throw BackupError.format }
        let configs = records("ssh_configs"), identities = records("ssh_identities")
        var backup = Backup(hosts: [], tunnels: [], passwords: [:], knownHosts: "")
        for row in rows {
            let config = configs[id(row["ssh_config"])]
            let identity = id(config?["identity"])
            let login = identities[identity]
            let address = (row["address"] as? String ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
            backup.hosts.append(Host(id: id(row), label: row["label"] as? String ?? "",
                                     address: config == nil ? "" : address, port: config?["port"] as? Int ?? 22,
                                     username: login?["username"] as? String ?? "", identity: identity))
            if let key = (login?["password"] as? Record)?["secret"] as? String, !key.isEmpty {
                guard let value = secrets[key] as? String, !value.isEmpty else { throw BackupError.format }
                backup.passwords[identity] = value
            }
        }
        for rule in data["pf_rules"] as? [Record] ?? [] {
            let remote = rule["pf_type"] as? String == "Remote Rule"
            backup.tunnels.append(Tunnel(id: id(rule), label: rule["label"] as? String ?? "",
                                         host: id(rule["host"]), remote: remote,
                                         bindAddress: rule["bound_address"] as? String ?? "",
                                         bindPort: rule["local_port"] as? Int ?? 0,
                                         targetAddress: rule["hostname"] as? String ?? "",
                                         targetPort: rule["remote_port"] as? Int ?? 0, unverified: remote))
        }
        let keys = directory.appendingPathComponent("known_hosts")
        if FileManager.default.fileExists(atPath: keys.path) {
            backup.knownHosts = String(decoding: try read(keys), as: UTF8.self)
        }
        return backup
    }
}
