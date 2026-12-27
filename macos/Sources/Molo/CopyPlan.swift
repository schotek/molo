import Foundation

struct CopyItem {
    let entry: FileEntry
    let source: String
    var name: String
    var replace = false

    init(_ entry: FileEntry, source: String) {
        self.entry = entry
        self.source = source
        name = entry.name
    }
}

struct CopyPlan: Identifiable {
    let id = UUID()
    let side: FileSide
    let target: String
    let items: [CopyItem]
    let conflicts: [String]
    let skipped: Int
    let canReplace: Bool

    init(_ input: [CopyItem], from side: FileSide, to destination: FolderContents) {
        self.side = side
        target = destination.path
        let valid = input.filter { $0.entry.regular || $0.entry.directory }
        skipped = input.count - valid.count
        // Remote filenames are byte strings. Compare local targets conservatively
        // because the default Mac filesystem ignores case and normalization.
        func key(_ name: String) -> Data {
            Data((side == .local ? name : name.lowercased().precomposedStringWithCanonicalMapping).utf8)
        }
        let existing = Set(destination.entries.filter(\.regular).map(\.id))
        var incoming = Set<Data>()
        var allowed = true
        var used = Set(destination.entries.map { key($0.name) })
        var reserved = used.union(valid.map { key($0.name) })
        var collisions: [String] = []
        var result: [CopyItem] = []
        for var item in valid {
            let name = item.entry.name
            if !incoming.insert(key(name)).inserted { allowed = false }
            if !used.insert(key(name)).inserted {
                if !item.entry.regular || !existing.contains(item.entry.id) { allowed = false }
                collisions.append(name)
                let ext = item.entry.directory ? "" : (name as NSString).pathExtension
                let base = ext.isEmpty ? name : (name as NSString).deletingPathExtension
                var index = 2
                repeat {
                    item.name = "\(base) (\(index))" + (ext.isEmpty ? "" : "." + ext)
                    index += 1
                } while !reserved.insert(key(item.name)).inserted
            }
            result.append(item)
        }
        items = result
        conflicts = collisions
        canReplace = allowed && !collisions.isEmpty
    }

    var replacing: [CopyItem] {
        guard canReplace else { return [] }
        return items.map { item in
            var request = item
            request.replace = item.name != item.entry.name
            request.name = item.entry.name
            return request
        }
    }

    var nonconflicting: [CopyItem] { items.filter { $0.name == $0.entry.name } }
}
