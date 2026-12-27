import Foundation

extension MCP {
    static func command(_ host: Host, args: JSONObject) async throws -> String {
        guard let command = args["command"] as? String, !command.isEmpty, !command.utf8.contains(0) else { throw FileProblem.invalid }
        let seconds = args["timeout_seconds"] as? Int ?? 60
        guard (1...600).contains(seconds) else { throw FileProblem.invalid }
        var arguments = try Connection.files.arguments(host)
        guard let index = arguments.firstIndex(of: "-T") else { throw FileProblem.invalid }
        arguments.removeSubrange(index...)
        arguments += ["-T", "--", host.address, command]
        var env = ProcessInfo.processInfo.environment.filter { ["HOME", "USER", "PATH", "SSH_AUTH_SOCK"].contains($0.key) }
        let helper = AskPass(host: host)
        defer { helper?.invalidate() }
        for item in helper?.environment ?? [] {
            let pair = item.split(separator: "=", maxSplits: 1, omittingEmptySubsequences: false)
            env[String(pair[0])] = String(pair[1])
        }
        env["MOLO_NO_TTY"] = "1"
        var data = Data()
        var code: Int32?
        _ = try await SSHMonitor.run(arguments, timeout: .seconds(seconds), includeErrors: true,
                                     environment: env, status: { code = $0 }) { bytes in
            guard data.count + bytes.count <= 1048576 else { return false }
            data.append(bytes)
            return true
        }
        guard let code else { throw FileProblem.disconnected }
        return try json(["exit_code": code, "output": String(decoding: data, as: UTF8.self)] as JSONObject)
    }

    static func fileAction(_ action: String, host: Host, args: JSONObject) async throws -> String {
        let path = args["path"] as? String ?? (action == "list_files" ? "." : "")
        guard !path.isEmpty, !path.utf8.contains(0) else { throw FileProblem.invalid }
        let server = try SFTP(host: host)
        defer { server.stop() }
        switch action {
        case "list_files":
            return try json(server.list(path).map { ["name": $0.name, "directory": $0.directory, "size": $0.size] as JSONObject })
        case "read_file":
            let offset = args["offset"] as? Int ?? 0
            guard offset >= 0 else { throw FileProblem.invalid }
            return try server.text(path, offset: UInt64(offset), limit: args["max_bytes"] as? Int ?? 65536)
        case "write_file", "upload", "download": break
        default: throw FileProblem.invalid
        }
        let worker = FileWorker(host: host, channel: server)
        let download = action == "download"
        let side: FileSide = download ? .remote : .local
        let local: String
        var temporary: URL?
        defer { if let temporary { try? FileManager.default.removeItem(at: temporary) } }
        if action == "write_file" {
            guard let text = args["content"] as? String else { throw FileProblem.invalid }
            let folder = FileManager.default.temporaryDirectory.appendingPathComponent("molo-write-" + UUID().uuidString)
            try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: false, attributes: [.posixPermissions: 0o700])
            temporary = folder
            let url = folder.appendingPathComponent("content")
            try Backup.write(Data(text.utf8), to: url)
            local = url.path
        } else {
            guard let value = args["local_path"] as? String, value.hasPrefix("/"), !value.utf8.contains(0) else { throw FileProblem.invalid }
            local = value
        }
        let target = (download ? local : path) as NSString
        let parent = target.deletingLastPathComponent
        guard FileEntry.valid(target.lastPathComponent) else { throw FileProblem.invalid }
        var item: CopyItem
        if download {
            let source = (path as NSString).deletingLastPathComponent
            item = CopyItem(try server.attributes(path), source: source.isEmpty ? "." : source)
        } else {
            let entries = try await worker.droppedItems([URL(fileURLWithPath: local)])
            guard let entry = entries.first else { throw FileProblem.invalid }
            item = entry
        }
        guard item.entry.regular || item.entry.directory else { throw FileProblem.invalid }
        let destination = try await worker.folder(download ? .local : .remote, path: parent.isEmpty ? "." : parent)
        item.name = target.lastPathComponent
        if let existing = destination.entries.first(where: { $0.id == Data(item.name.utf8) }) {
            guard args["replace"] as? Bool == true, item.entry.regular, existing.regular else { throw FileProblem.exists }
            item.replace = true
        }
        let report = try await worker.transfer([item], from: side, target: destination.path) { _ in }
        return try json(["bytes": report.bytes, "skipped": report.skipped] as JSONObject)
    }
}
