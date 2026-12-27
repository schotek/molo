import Foundation

struct SidebarEntry: Identifiable {
    let host: Host
    let tunnel: Tunnel?
    var id: String { tunnel.map { "tunnel-" + $0.id } ?? "host-" + host.id }
    var name: String { tunnel?.name ?? host.name }
}

struct SidebarSection {
    let folder: String
    let entries: [SidebarEntry]
}

extension Store {
    func sidebar(tunnelsOnly: Bool, query: String) -> [SidebarSection] {
        let entries: [SidebarEntry]
        if tunnelsOnly {
            let byID = Dictionary(uniqueKeysWithValues: hosts.map { ($0.id, $0) })
            entries = tunnels.compactMap { tunnel in
                byID[tunnel.host].map { SidebarEntry(host: $0, tunnel: tunnel) }
            }
        } else {
            entries = hosts.map { SidebarEntry(host: $0, tunnel: nil) }
        }
        let matches = entries.filter { row in
            let values = [row.host.name, row.host.endpoint, row.host.folder, row.name, row.tunnel?.forwarding ?? ""]
            return query.isEmpty || values.contains { $0.range(of: query, options: [.caseInsensitive, .diacriticInsensitive]) != nil }
        }
        let groups = Dictionary(grouping: matches, by: \.host.folder)
        return groups.keys.sorted().map { folder in
            SidebarSection(folder: folder, entries: groups[folder, default: []].sorted {
                $0.name.localizedStandardCompare($1.name) == .orderedAscending
            })
        }
    }
}

extension Store {
    var folders: [String] {
        Set(hosts.map(\.folder)).filter { !$0.isEmpty }.sorted { $0.localizedStandardCompare($1) == .orderedAscending }
    }

    static func folderName(_ typed: String) -> String {
        let singleLine = typed.split(whereSeparator: \.isWhitespace).joined(separator: " ")
        return String(singleLine.filter { character in
            !character.unicodeScalars.contains { CharacterSet.controlCharacters.contains($0) }
        }.prefix(100)).trimmingCharacters(in: .whitespaces)
    }

    func knownFolder(_ typed: String, excluding: (Host) -> Bool) -> String {
        let name = Self.folderName(typed)
        return hosts.first { !excluding($0) && $0.folder.caseInsensitiveCompare(name) == .orderedSame }?.folder ?? name
    }

    mutating func renameFolder(_ folder: String, to typed: String) {
        guard !folder.isEmpty else { return }
        let name = knownFolder(typed) { $0.folder == folder }
        for index in hosts.indices where hosts[index].folder == folder { hosts[index].folder = name }
    }
}
