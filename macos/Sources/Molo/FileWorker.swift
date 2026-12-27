import Foundation

struct FolderContents {
    let path: String
    var entries: [FileEntry] = []
}

enum FileSide { case local, remote }

actor FileWorker {
    private let host: Host
    private var channel: SFTP?
    private let manager = FileManager.default

    init(host: Host, channel: SFTP? = nil) {
        self.host = host
        self.channel = channel
    }

    func stop() { channel?.stop(); channel = nil }

    private func remote() throws -> SFTP {
        if let channel, channel.connected { return channel }
        let client = try SFTP(host: host)
        channel = client
        return client
    }

    func folder(_ side: FileSide, path: String) throws -> FolderContents {
        try Task.checkCancellation()
        guard !path.isEmpty, !path.utf8.contains(0) else { throw FileProblem.invalid }
        if side == .remote {
            let client = try remote()
            let actual = try client.resolve(path)
            return FolderContents(path: actual, entries: FileEntry.ordered(try client.list(actual)))
        }
        let actual = (path as NSString).expandingTildeInPath
        guard actual.hasPrefix("/") else { throw FileProblem.invalid }
        let urls = try manager.contentsOfDirectory(at: URL(fileURLWithPath: actual), includingPropertiesForKeys: nil)
        let entries = urls.compactMap { try? localEntry($0) }
        return FolderContents(path: (actual as NSString).standardizingPath, entries: FileEntry.ordered(entries))
    }

    private func localEntry(_ url: URL) throws -> FileEntry {
        var info = stat()
        guard lstat(url.path, &info) == 0 else { throw POSIXError(POSIXErrorCode(rawValue: errno) ?? .EIO) }
        return FileEntry(name: url.lastPathComponent, mode: UInt32(info.st_mode),
                         size: UInt64(max(0, info.st_size)), modified: Date(timeIntervalSince1970: Double(info.st_mtimespec.tv_sec)))
    }

    func droppedItems(_ urls: [URL]) throws -> [CopyItem] {
        try urls.map { url in
            try Task.checkCancellation()
            guard url.isFileURL, url.path.hasPrefix("/"), FileEntry.valid(url.lastPathComponent),
                  url.host == nil || url.host == "" || url.host == "localhost" else { throw FileProblem.invalid }
            return CopyItem(try localEntry(url), source: url.deletingLastPathComponent().path)
        }
    }

    func create(_ side: FileSide, folder: String, name: String, replacing old: String? = nil) throws {
        guard FileEntry.valid(name), old.map(FileEntry.valid) ?? true else { throw FileProblem.invalid }
        let target = FileEntry.join(folder, name)
        if side == .remote {
            let server = try remote()
            if let old { try server.rename(FileEntry.join(folder, old), target) }
            else { try server.mkdir(target) }
        } else if let old {
            try manager.moveItem(atPath: FileEntry.join(folder, old), toPath: target)
        } else {
            try manager.createDirectory(atPath: target, withIntermediateDirectories: false)
        }
    }

    func delete(_ side: FileSide, folder: String, items: [FileEntry]) throws {
        for entry in items {
            try Task.checkCancellation()
            guard FileEntry.valid(entry.name) else { throw FileProblem.invalid }
            let path = FileEntry.join(folder, entry.name)
            if side == .local {
                try manager.trashItem(at: URL(fileURLWithPath: path), resultingItemURL: nil)
            } else {
                try remote().remove(path, directory: entry.directory)
            }
        }
    }

    func copy(_ items: [FileEntry], from side: FileSide, source: String, target: String,
              progress: (String, UInt64, UInt64) -> Void) throws -> Int {
        try copy(items.map { CopyItem($0, source: source) }, from: side, target: target, depth: 0, progress: progress)
    }

    private func copy(_ items: [CopyItem], from side: FileSide, target: String,
                      depth: Int, progress: (String, UInt64, UInt64) -> Void) throws -> Int {
        guard depth < 64 else { throw FileProblem.invalid }
        let destination: FileSide = side == .local ? .remote : .local
        let server = try remote()
        var skipped = 0
        for request in items {
            try Task.checkCancellation()
            let item = request.entry
            guard FileEntry.valid(item.name), FileEntry.valid(request.name) else { throw FileProblem.invalid }
            let from = FileEntry.join(request.source, item.name)
            let to = FileEntry.join(target, request.name)
            if item.directory {
                if side == .local, try !localEntry(URL(fileURLWithPath: from)).directory { throw FileProblem.invalid }
                let children = try folder(side, path: from)
                try create(destination, folder: target, name: request.name)
                skipped += try copy(children.entries.map { CopyItem($0, source: from) }, from: side, target: to,
                                    depth: depth + 1, progress: progress)
                continue
            }
            guard item.regular else { skipped += 1; continue }
            progress(item.name, 0, item.size)
            let temp = FileEntry.join(target, ".molo-" + UUID().uuidString)
            if side == .local {
                let fd = open(from, O_RDONLY | O_NOFOLLOW | O_NONBLOCK)
                guard fd >= 0 else { throw POSIXError(POSIXErrorCode(rawValue: errno) ?? .EIO) }
                let input = FileHandle(fileDescriptor: fd, closeOnDealloc: true)
                defer { try? input.close() }
                var info = stat()
                guard fstat(fd, &info) == 0, info.st_mode & S_IFMT == S_IFREG else { throw FileProblem.invalid }
                try server.upload(input, to: temp, size: item.size) { progress(item.name, $0, item.size) }
                do {
                    try Task.checkCancellation()
                    if request.replace { try server.replace(temp, to) }
                    else { try server.rename(temp, to) }
                }
                catch { try? server.remove(temp, directory: false); throw error }
            } else {
                let fd = open(temp, O_WRONLY | O_CREAT | O_EXCL, 0o600)
                guard fd >= 0 else { throw POSIXError(POSIXErrorCode(rawValue: errno) ?? .EIO) }
                let output = FileHandle(fileDescriptor: fd, closeOnDealloc: true)
                defer { try? output.close(); unlink(temp) }
                try server.download(from, to: output, size: item.size) { progress(item.name, $0, item.size) }
                try output.close()
                try Task.checkCancellation()
                if request.replace, try !localEntry(URL(fileURLWithPath: to)).regular { throw FileProblem.invalid }
                guard renamex_np(temp, to, request.replace ? 0 : UInt32(RENAME_EXCL)) == 0 else {
                    if errno == EEXIST { throw FileProblem.exists }
                    throw POSIXError(POSIXErrorCode(rawValue: errno) ?? .EIO)
                }
            }
        }
        return skipped
    }
}

struct FileProgress {
    let name: String
    let done, size: UInt64
    let rate: Double
    var remaining: TimeInterval? {
        rate > 0 && size > done ? Double(size - done) / rate : nil
    }
}

struct CopyReport {
    let skipped: Int
    let bytes: UInt64
    let elapsed: TimeInterval
    var average: Double { elapsed > 0 ? Double(bytes) / elapsed : 0 }
}

extension FileWorker {
    func preview(_ item: FileEntry, side: FileSide, folder: String,
                 progress: @Sendable (FileProgress) -> Void) throws -> FilePreview {
        let preview = try FilePreview(item: item, side: side, folder: folder)
        if side == .remote {
            _ = try transfer([item], from: side, source: folder,
                             target: preview.url.deletingLastPathComponent().path, progress: progress)
            try manager.setAttributes([.posixPermissions: 0o400], ofItemAtPath: preview.url.path)
        }
        return preview
    }

    func transfer(_ items: [FileEntry], from side: FileSide, source: String, target: String,
                  progress: @Sendable (FileProgress) -> Void) throws -> CopyReport {
        try transfer(items.map { CopyItem($0, source: source) }, from: side, target: target, progress: progress)
    }

    func transfer(_ items: [CopyItem], from side: FileSide, target: String,
                  progress: @Sendable (FileProgress) -> Void) throws -> CopyReport {
        let start = ProcessInfo.processInfo.systemUptime
        var sample = start
        var last: UInt64 = 0
        var total: UInt64 = 0
        let skipped = try copy(items, from: side, target: target, depth: 0) { name, done, size in
            let now = ProcessInfo.processInfo.systemUptime
            if done == 0 { sample = now; last = 0 }
            let interval = now - sample
            guard done == 0 || done >= size || interval >= 0.3 else { return }
            let delta = done - last
            total += delta
            progress(FileProgress(name: name, done: done, size: size,
                                  rate: interval > 0 ? Double(delta) / interval : 0))
            sample = now
            last = done
        }
        return CopyReport(skipped: skipped, bytes: total, elapsed: ProcessInfo.processInfo.systemUptime - start)
    }
}
