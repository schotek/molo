import AppKit

typealias JSONObject = [String: Any]

enum MCP {
    static let tools: [JSONObject] = {
        func define(_ name: String, _ description: String, _ required: [String] = [], _ optional: [String] = []) -> JSONObject {
            var fields: JSONObject = [:]
            for key in required + optional {
                switch key {
                case "replace": fields[key] = ["type": "boolean"]
                case "max_bytes", "offset", "timeout_seconds": fields[key] = ["type": "integer"]
                default: fields[key] = ["type": "string"]
                }
            }
            return ["name": name, "description": description,
                    "inputSchema": ["type": "object", "properties": fields, "required": required, "additionalProperties": false] as JSONObject]
        }
        return [
            define("list_hosts", "List hosts explicitly enabled for AI. Use IDs in subsequent requests."),
            define("list_tunnels", "List tunnels of enabled hosts. Status covers this MCP session."),
            define("start_tunnel", "Start a tunnel for this MCP session after local approval.", ["tunnel"]),
            define("stop_tunnel", "Stop a tunnel started by this MCP session after approval.", ["tunnel"]),
            define("list_files", "List a remote folder.", ["host"], ["path"]),
            define("read_file", "Read remote text, up to 524288 bytes.", ["host", "path"], ["offset", "max_bytes"]),
            define("run_command", "Execute a noninteractive SSH command after local approval.", ["host", "command"], ["timeout_seconds"]),
            define("write_file", "Write UTF-8 text after local approval.", ["host", "path", "content"], ["replace"]),
            define("upload", "Upload an absolute local path to a remote path after approval.", ["host", "path", "local_path"], ["replace"]),
            define("download", "Download a remote path to an absolute local path after approval.", ["host", "path", "local_path"], ["replace"])
        ]
    }()

    static func json(_ value: Any) throws -> String {
        String(decoding: try JSONSerialization.data(withJSONObject: value, options: [.sortedKeys, .withoutEscapingSlashes]), as: UTF8.self)
    }

    static func host(_ id: String, in store: Store) throws -> Host {
        guard let host = store.hosts.first(where: { $0.id == id && $0.ai && $0.valid }) else { throw FileProblem.invalid }
        return host
    }

    static func store() throws -> Store {
        try Store.decode(Store.read(Store.directory.appendingPathComponent("hosts.json")))
    }

    static func start() {
        Task.detached {
            while let line = readLine() {
                let response = await respond(line)
                if let response, let text = try? json(response) {
                    FileHandle.standardOutput.write(Data((text + "\n").utf8))
                }
            }
            await MainActor.run {
                for session in tunnels.values { session.stop() }
                exit(0)
            }
        }
    }

    static func respond(_ line: String) async -> JSONObject? {
        var result: JSONObject = ["jsonrpc": "2.0", "id": NSNull()]
        guard line.utf8.count <= 2097152, let request = try? JSONSerialization.jsonObject(with: Data(line.utf8)) as? JSONObject,
              let name = request["method"] as? String, request["jsonrpc"] as? String == "2.0" else {
            result["error"] = ["code": -32600, "message": "Invalid request"] as JSONObject
            return result
        }
        guard let id = request["id"] else { return nil }
        result["id"] = id
        let params = request["params"] as? JSONObject ?? [:]
        switch name {
        case "initialize":
            let requested = params["protocolVersion"] as? String ?? ""
            let versions = ["2024-11-05", "2025-03-26", "2025-06-18", "2025-11-25"]
            result["result"] = ["protocolVersion": versions.contains(requested) ? requested : "2025-06-18",
                                "capabilities": ["tools": JSONObject()], "serverInfo": ["name": "molo", "version": "1.0"]] as JSONObject
        case "ping": result["result"] = JSONObject()
        case "tools/list": result["result"] = ["tools": tools]
        case "tools/call":
            do {
                let text = try await call(params["name"] as? String ?? "", args: params["arguments"] as? JSONObject ?? [:])
                result["result"] = ["content": [["type": "text", "text": text]]]
            } catch {
                result["result"] = ["isError": true, "content": [["type": "text", "text": error.localizedDescription]]] as JSONObject
            }
        default: result["error"] = ["code": -32601, "message": "Method not found"] as JSONObject
        }
        return result
    }

    @MainActor static var tunnels: [String: Session] = [:]

    @MainActor static func approve(_ action: String, host: Host, args: JSONObject) throws {
        let prompt = NSAlert()
        prompt.messageText = String(localized: "Allow this MCP request?")
        prompt.informativeText = host.endpoint + "  ·  " + action
        let scroll = NSScrollView(frame: NSRect(x: 0, y: 0, width: 570, height: 240))
        scroll.hasVerticalScroller = true
        let text = NSTextView(frame: scroll.bounds)
        text.isEditable = false
        text.isRichText = false
        text.font = .monospacedSystemFont(ofSize: 13, weight: .regular)
        text.isVerticallyResizable = true
        text.textContainer?.widthTracksTextView = true
        text.string = try json(args).unicodeScalars.map {
            $0.properties.generalCategory == .format ? "\\u{\(String($0.value, radix: 16))}" : String($0)
        }.joined()
        scroll.documentView = text
        prompt.accessoryView = scroll
        prompt.addButton(withTitle: String(localized: "Deny")).keyEquivalent = "\u{1b}"
        let allow = prompt.addButton(withTitle: String(localized: "Allow Once"))
        allow.keyEquivalent = "\r"
        allow.keyEquivalentModifierMask = .command
        let timer = Timer(timeInterval: 300, repeats: false) { _ in
            MainActor.assumeIsolated { NSApp.abortModal() }
        }
        RunLoop.main.add(timer, forMode: .modalPanel)
        defer { timer.invalidate() }
        NSApp.activate(ignoringOtherApps: true)
        guard prompt.runModal() == .alertSecondButtonReturn else { throw CocoaError(.userCancelled) }
    }

    @MainActor static func call(_ action: String, args: JSONObject) async throws -> String {
        guard tools.contains(where: { $0["name"] as? String == action }) else { throw FileProblem.invalid }
        let snapshot = try store()
        let permitted = snapshot.hosts.filter { $0.valid && $0.ai }
        let allowed = snapshot.tunnels.filter { tunnel in
            permitted.contains { $0.id == tunnel.host } && tunnel.valid && !tunnel.unverified
        }
        if action == "list_hosts" {
            return try json(permitted.map { ["id": $0.id, "name": $0.name, "endpoint": $0.endpoint] })
        }
        if action == "list_tunnels" {
            return try json(allowed.map { ["id": $0.id, "name": $0.name, "host": $0.host,
                "forwarding": $0.forwarding, "remote": $0.remote, "active": tunnels[$0.id]?.tunnelReady == true && tunnels[$0.id]?.exited == false] as JSONObject })
        }
        let tunnel = allowed.first { $0.id == args["tunnel"] as? String }
        let switching = action == "start_tunnel" || action == "stop_tunnel"
        let target = try host((switching ? tunnel?.host : args["host"] as? String) ?? "", in: snapshot)
        if action != "read_file" && action != "list_files" {
            var details = args
            if switching, let tunnel {
                details = ["name": tunnel.name, "remote": tunnel.remote, "forwarding": tunnel.forwarding]
            }
            try approve(action, host: target, args: details)
            let current = try store()
            guard try host(target.id, in: current).endpoint == target.endpoint,
                  try host(target.id, in: current).identity == target.identity else { throw MoloError.changed }
            if switching, var tunnel {
                guard current.tunnels.contains(where: { $0.id == tunnel.id && $0.host == target.id &&
                    $0.forwarding == tunnel.forwarding && $0.remote == tunnel.remote && !$0.unverified }) else { throw MoloError.changed }
                if action == "stop_tunnel" {
                    tunnels.removeValue(forKey: tunnel.id)?.stop()
                    return "Stopped"
                }
                if tunnels[tunnel.id]?.exited == false { return "Already started" }
                tunnel.browser = false
                tunnels[tunnel.id] = try Session(target, .tunnel(tunnel), unattended: true)
                return "Starting"
            }
        }
        if action == "run_command" { return try await command(target, args: args) }
        return try await fileAction(action, host: target, args: args)
    }
}
