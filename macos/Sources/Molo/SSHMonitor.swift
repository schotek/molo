import Foundation

// Both monitoring operations are noninteractive and never invoke Molo's
// password helper. A cancelled view task closes its child process and pipe.
enum SSHMonitor {
    static func statsArguments(_ host: Host) -> [String] {
        // If the master disappears between the socket check and ssh starting,
        // refuse the fallback connection instead of opening another login.
        ["-F", "/dev/null", "-T", "-S", Connection.shell.controlPath(host),
         "-o", "ControlMaster=no", "-o", "ProxyCommand=/usr/bin/false",
         "-o", "BatchMode=yes", "-o", "PreferredAuthentications=none",
         "--", host.address, ServerStats.command]
    }

    static func configurationArguments(_ host: Host) -> [String] {
        var args = ["-G", "-p", String(host.port)]
        if !host.username.isEmpty { args += ["-l", host.username] }
        return args + ["--", host.address]
    }

    static func forward(_ handle: FileHandle, to writer: AsyncStream<Data>.Continuation) {
        handle.readabilityHandler = { input in
            // read(upToCount:) can wait for the full count or EOF on macOS pipes.
            // A stats SSH channel stays open, so drain just the bytes ready now.
            let bytes = input.availableData
            if bytes.isEmpty {
                input.readabilityHandler = nil
                writer.finish()
            } else if case .dropped = writer.yield(bytes) {
                writer.finish()
            }
        }
    }

    static func run(_ arguments: [String], timeout: Duration? = nil, includeErrors: Bool = false, program: String = "/usr/bin/ssh",
                    environment: [String: String]? = nil, status: ((Int32) -> Void)? = nil,
                    receive: (Data) -> Bool) async throws -> Bool {
        try Task.checkCancellation()
        let process = Process()
        process.executableURL = URL(fileURLWithPath: program)
        process.arguments = arguments
        if let environment { process.environment = environment }
        process.standardInput = FileHandle.nullDevice
        process.standardError = FileHandle.nullDevice
        let pipe = Pipe()
        process.standardOutput = pipe
        if includeErrors { process.standardError = pipe }
        try process.run()
        let handle = pipe.fileHandleForReading
        let (output, writer) = AsyncStream<Data>.makeStream(bufferingPolicy: .bufferingOldest(32))
        forward(handle, to: writer)
        let deadline = Task {
            guard let timeout else { return }
            try await Task.sleep(for: timeout)
            writer.finish()
        }
        defer {
            deadline.cancel()
            handle.readabilityHandler = nil
            if process.isRunning { process.terminate() }
        }
        for await bytes in output {
            try Task.checkCancellation()
            if !receive(bytes) { return false }
        }
        try Task.checkCancellation()
        // EOF can arrive a little before Process records the exit status.
        for _ in 0..<10 where process.isRunning { try await Task.sleep(for: .milliseconds(10)) }
        if !process.isRunning { status?(process.terminationStatus) }
        return !process.isRunning && process.terminationStatus == 0
    }

    static func masterPID(_ host: Host) async throws -> pid_t {
        let socket = Connection.shell.controlPath(host)
        while true {
            try Task.checkCancellation()
            if FileManager.default.fileExists(atPath: socket) {
                var response = Data()
                let args = ["-F", "/dev/null", "-S", socket, "-O", "check", "--", host.address]
                if try await run(args, timeout: .seconds(2), includeErrors: true, receive: {
                    response.append($0)
                    return true
                }), let pid = parsePID(String(decoding: response, as: UTF8.self)) { return pid }
            }
            try await Task.sleep(for: .seconds(1))
        }
    }

    static func parsePID(_ text: String) -> pid_t? {
        guard let start = text.range(of: "Master running (pid=")?.upperBound,
              let end = text[start...].firstIndex(of: ")") else { return nil }
        return pid_t(text[start..<end])
    }

    static func observe(_ host: Host, publish: @escaping @MainActor (ServerStats) -> Void) async throws {
        guard host.valid else { return }
        let socket = Connection.shell.controlPath(host)
        while !FileManager.default.fileExists(atPath: socket) {
            try await Task.sleep(for: .milliseconds(500))
        }
        var parser = StatsParser()
        _ = try await run(statsArguments(host)) { bytes in
            if let value = parser.take(bytes) {
                Task { @MainActor in publish(value) }
            }
            return true
        }
    }
}
