import Foundation

enum PasswordEdit: Hashable {
    case keep, clear, share(String), new
}

extension Store {
    func editing(_ host: Host, password: PasswordEdit, value: String, all: Bool) throws -> ImportPlan {
        guard host.valid else { throw MoloError.invalidHost }
        let old = hosts.first { $0.id == host.id }
        let unchanged = old?.endpoint == host.endpoint
        var plan = ImportPlan(store: self)
        var updated = host
        updated.folder = knownFolder(host.folder) { $0.id == host.id }
        if old != nil && !unchanged { updated.ai = false }
        switch password {
        case .keep: updated.identity = unchanged ? old?.identity ?? "" : ""
        case .clear: updated.identity = ""
        case .share(let id):
            guard !id.isEmpty, hosts.contains(where: { $0.identity == id && $0.id != host.id })
            else { throw BackupError.credentials }
            updated.identity = id
        case .new:
            guard !value.isEmpty, !value.unicodeScalars.contains(where: CharacterSet.controlCharacters.contains)
            else { throw BackupError.credentials }
            updated.identity = UUID().uuidString
            plan.secrets[updated.identity] = value
            if all, unchanged, let id = old?.identity, !id.isEmpty {
                for i in hosts.indices where hosts[i].identity == id {
                    plan.store.hosts[i].identity = updated.identity
                }
            }
        }
        if let index = hosts.firstIndex(where: { $0.id == host.id }) { plan.store.hosts[index] = updated }
        else { plan.store.hosts.append(updated) }
        return plan
    }
}
