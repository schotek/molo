import Foundation

struct FileEntry: Identifiable {
    let name: String
    let mode: UInt32
    let size: UInt64
    let modified: Date?
    // Canonically equivalent names can be distinct on a Linux server.
    var id: Data { Data(name.utf8) }
    var directory: Bool { mode & 0o170000 == 0o040000 }
    var regular: Bool { mode & 0o170000 == 0o100000 }
    var link: Bool { mode & 0o170000 == 0o120000 }

    static func valid(_ name: String) -> Bool {
        !name.isEmpty && name != "." && name != ".." && !name.contains("/") && !name.utf8.contains(0)
    }

    static func join(_ folder: String, _ name: String) -> String {
        folder.hasSuffix("/") ? folder + name : folder + "/" + name
    }

    static func ordered(_ entries: [FileEntry]) -> [FileEntry] {
        entries.sorted {
            if $0.directory != $1.directory { return $0.directory }
            return $0.name.localizedStandardCompare($1.name) == .orderedAscending
        }
    }
}

enum FileProblem: LocalizedError {
    case packet, disconnected, invalid, exists, changed, status(UInt32, String)
    var errorDescription: String? {
        switch self {
        case .packet: return String(localized: "Invalid SFTP response.")
        case .disconnected: return String(localized: "Connection lost. Open an SSH terminal for this host to check the login, then reconnect.")
        case .invalid: return String(localized: "Invalid name or unsupported file type.")
        case .exists: return String(localized: "The destination already exists. Rename it before copying.")
        case .changed: return String(localized: "The file size changed during transfer.")
        case .status(let code, let message): return "SFTP \(code) · \(message)"
        }
    }
}

private func number<T: FixedWidthInteger>(_ n: T) -> Data {
    withUnsafeBytes(of: n.bigEndian) { Data($0) }
}

private func field(_ data: Data) -> Data { number(UInt32(data.count)) + data }
private func field(_ text: String) -> Data { field(Data(text.utf8)) }

private struct Packet {
    var bytes: Data
    mutating func take(_ n: Int) throws -> Data {
        guard n <= bytes.count else { throw FileProblem.packet }
        defer { bytes.removeFirst(n) }
        return bytes.prefix(n)
    }
    mutating func uint() throws -> UInt32 {
        try take(4).withUnsafeBytes { $0.loadUnaligned(as: UInt32.self).bigEndian }
    }
    mutating func blob() throws -> Data {
        let n = try uint()
        return try take(Int(n))
    }
    mutating func text() throws -> String {
        guard let value = String(data: try blob(), encoding: .utf8), !value.utf8.contains(0) else {
            throw FileProblem.packet
        }
        return value
    }
    mutating func attributes(_ name: String) throws -> FileEntry {
        let flags = try uint()
        let size = flags & 1 == 0 ? 0 : try take(8).withUnsafeBytes { $0.loadUnaligned(as: UInt64.self).bigEndian }
        if flags & 2 != 0 { _ = try take(8) }
        let mode = flags & 4 == 0 ? 0 : try uint()
        var modified: Date?
        if flags & 8 != 0 {
            _ = try uint()
            modified = Date(timeIntervalSince1970: TimeInterval(try uint()))
        }
        if flags & 0x80000000 != 0 {
            for _ in 0..<(try uint()) { _ = try blob(); _ = try blob() }
        }
        return FileEntry(name: name, mode: mode, size: size, modified: modified)
    }
}

// One SFTP v3 channel per files tab. Only the tab's serial worker uses it.
// All paths travel as length-prefixed fields, never as shell commands.
final class SFTP {
    private let process = Process()
    private let input = Pipe(), output = Pipe()
    private let askPass: AskPass?
    private var sequence: UInt32 = 0
    private let chunk = 32768
    var connected: Bool { process.isRunning }

    convenience init(host: Host) throws {
        try self.init(program: "/usr/bin/ssh", arguments: Connection.files.arguments(host),
                      askPass: AskPass(host: host))
    }

    init(program: String, arguments: [String], askPass: AskPass? = nil) throws {
        self.askPass = askPass
        process.executableURL = URL(fileURLWithPath: program)
        process.arguments = arguments
        process.standardInput = input
        process.standardOutput = output
        process.standardError = FileHandle.nullDevice
        var env = ProcessInfo.processInfo.environment.filter { ["HOME", "USER", "PATH", "SSH_AUTH_SOCK"].contains($0.key) }
        for item in askPass?.environment ?? [] {
            let pair = item.split(separator: "=", maxSplits: 1, omittingEmptySubsequences: false)
            env[String(pair[0])] = String(pair[1])
        }
        env["MOLO_NO_TTY"] = "1"
        process.environment = env
        _ = fcntl(input.fileHandleForWriting.fileDescriptor, F_SETNOSIGPIPE, 1)
        do {
            try process.run()
            try send(Data([1]) + number(UInt32(3)))
            var reply = try receive()
            guard try reply.take(1).first == 2, try reply.uint() == 3 else { throw FileProblem.packet }
        } catch {
            stop()
            throw error
        }
    }

    func stop() {
        askPass?.invalidate()
        try? input.fileHandleForWriting.close()
        if process.isRunning { process.terminate() }
    }

    deinit { stop() }

    private func send(_ payload: Data) throws {
        guard payload.count <= 1 << 20 else { throw FileProblem.invalid }
        try input.fileHandleForWriting.write(contentsOf: field(payload))
    }

    private func readExactly(_ count: Int) throws -> Data {
        let handle = output.fileHandleForReading
        var data = Data()
        while data.count < count {
            var descriptor = pollfd(fd: handle.fileDescriptor, events: Int16(POLLIN), revents: 0)
            let ready = poll(&descriptor, 1, 60_000)
            if ready < 0 && errno == EINTR { continue }
            guard ready > 0, let block = try handle.read(upToCount: count - data.count), !block.isEmpty else {
                stop()
                throw FileProblem.disconnected
            }
            data.append(block)
        }
        return data
    }

    private func receive() throws -> Packet {
        var prefix = Packet(bytes: try readExactly(4))
        let count = Int(try prefix.uint())
        guard (5...1_048_576).contains(count) else { throw FileProblem.packet }
        return Packet(bytes: try readExactly(count))
    }

    private func request(_ command: UInt8, _ body: Data, reply: UInt8) throws -> Packet {
        sequence &+= 1
        try send(Data([command]) + number(sequence) + body)
        var packet = try receive()
        let type = try packet.take(1).first
        guard try packet.uint() == sequence else { throw FileProblem.packet }
        if type == 101 {
            let code = try packet.uint()
            if code != 0 { throw FileProblem.status(code, try packet.text()) }
        }
        guard type == reply else { throw FileProblem.packet }
        return packet
    }

    private func check(_ command: UInt8, _ body: Data) throws {
        _ = try request(command, body, reply: 101)
    }

    private func withHandle<T>(_ command: UInt8, _ body: Data, _ use: (Data) throws -> T) throws -> T {
        var response = try request(command, body, reply: 102)
        let handle = field(try response.blob())
        let value: T
        do { value = try use(handle) }
        catch { try? check(4, handle); throw error }
        try check(4, handle)
        return value
    }

    func resolve(_ path: String) throws -> String {
        var response = try request(16, field(path), reply: 104)
        guard try response.uint() == 1 else { throw FileProblem.packet }
        let result = try response.text()
        guard result.hasPrefix("/") else { throw FileProblem.packet }
        return result
    }

    func list(_ path: String) throws -> [FileEntry] {
        try withHandle(11, field(path)) { handle in
            var entries = [FileEntry]()
            var seen = Set<Data>()
            while true {
                try Task.checkCancellation()
                let response: Packet
                do { response = try request(12, handle, reply: 104) }
                catch FileProblem.status(1, _) { return entries }
                var page = response
                let count = try page.uint()
                guard count > 0, count <= 100_000 else { throw FileProblem.packet }
                for _ in 0..<count {
                    let bytes = try page.blob()
                    _ = try page.blob() // longname
                    let name = String(data: bytes, encoding: .utf8) ?? ""
                    let entry = try page.attributes(name)
                    if FileEntry.valid(name), seen.insert(bytes).inserted { entries.append(entry) }
                }
            }
        }
    }

    func attributes(_ path: String) throws -> FileEntry {
        var response = try request(7, field(path), reply: 105)
        return try response.attributes((path as NSString).lastPathComponent)
    }

    func replace(_ temp: String, _ path: String) throws {
        guard try attributes(path).regular else { throw FileProblem.invalid }
        try check(200, field("posix-rename@openssh.com") + field(temp) + field(path))
    }

    func mkdir(_ path: String) throws { try check(14, field(path) + number(UInt32(0))) }
    func rename(_ from: String, _ to: String) throws { try check(18, field(from) + field(to)) }
    func remove(_ path: String, directory: Bool) throws { try check(directory ? 15 : 13, field(path)) }

    func upload(_ file: FileHandle, to path: String, size: UInt64, progress: (UInt64) -> Void) throws {
        let flags = UInt32(2 | 8 | 32) // write, create, exclusive
        let attrs = number(UInt32(4)) + number(UInt32(0o600))
        var created = false
        do {
            try withHandle(3, field(path) + number(flags) + attrs) { handle in
                created = true
                var offset: UInt64 = 0
                while let data = try file.read(upToCount: chunk), !data.isEmpty {
                    try Task.checkCancellation()
                    try check(6, handle + number(offset) + field(data))
                    offset += UInt64(data.count)
                    progress(offset)
                }
                guard offset == size else { throw FileProblem.changed }
            }
        } catch {
            if created { try? remove(path, directory: false) }
            throw error
        }
    }

    func download(_ path: String, to file: FileHandle, size: UInt64, progress: (UInt64) -> Void) throws {
        try withHandle(3, field(path) + number(UInt32(1)) + number(UInt32(0))) { handle in
            var offset: UInt64 = 0
            while true {
                try Task.checkCancellation()
                var reply: Packet
                do { reply = try request(5, handle + number(offset) + number(UInt32(chunk)), reply: 103) }
                catch FileProblem.status(1, _) { break }
                let data = try reply.blob()
                guard !data.isEmpty, data.count <= chunk else { throw FileProblem.packet }
                offset += UInt64(data.count)
                guard offset <= size else { throw FileProblem.changed }
                try file.write(contentsOf: data)
                progress(offset)
            }
            guard offset == size else { throw FileProblem.changed }
        }
    }
}

extension SFTP {
    func text(_ path: String, offset: UInt64, limit: Int) throws -> String {
        guard limit > 0, limit <= 524288, try attributes(path).regular else { throw FileProblem.invalid }
        return try withHandle(3, field(path) + number(UInt32(1)) + number(UInt32(0))) { handle in
            var data = Data()
            while data.count < limit {
                let position = offset + UInt64(data.count)
                var reply: Packet
                do { reply = try request(5, handle + number(position) + number(UInt32(min(chunk, limit - data.count))), reply: 103) }
                catch FileProblem.status(1, _) { break }
                let part = try reply.blob()
                guard !part.isEmpty, part.count <= min(chunk, limit - data.count) else { throw FileProblem.invalid }
                data.append(part)
            }
            guard !data.contains(0) else { throw FileProblem.invalid }
            return String(decoding: data, as: UTF8.self)
        }
    }
}
