import Foundation
import Combine

struct SSHTraffic {
    struct Sample {
        let time: Double
        let received, sent: Int64
        let down, up: Double
    }

    private(set) var samples: [Sample] = []
    private var socket: String?
    var current: Sample? {
        guard let last = samples.last, ProcessInfo.processInfo.systemUptime - last.time < 4 else { return nil }
        return last
    }

    // nettop also lists the listener and every forwarded client. Follow only
    // the original SSH transport, including when a client uses the same port.
    mutating func read(_ line: String, port: Int, time: Double) {
        let fields = line.split(separator: ",", omittingEmptySubsequences: false)
        guard fields.count >= 4, fields[1] == "Established",
              let received = Int64(fields[2]), let sent = Int64(fields[3]) else { return }
        let name = String(fields[0])
        let separator = name.hasPrefix("tcp6 ") ? "." : ":"
        guard name.hasPrefix("tcp"), name.hasSuffix(separator + String(port)),
              socket == nil || socket == name else { return }
        socket = name
        let last = samples.last
        let elapsed = time - (last?.time ?? time)
        guard last == nil || elapsed > 0 else { return }
        func rate(_ value: Int64, _ previous: Int64?) -> Double {
            guard let previous, elapsed > 0 else { return 0 }
            return Double(max(0, value - previous)) / elapsed
        }
        samples.append(Sample(time: time, received: received, sent: sent,
                              down: rate(received, last?.received), up: rate(sent, last?.sent)))
        samples.removeAll { $0.time < time - 60 }
    }
}

@MainActor
final class TrafficMonitor: ObservableObject {
    @Published private(set) var connecting = false
    @Published private(set) var traffic = SSHTraffic()
    private let process = Process()
    private var reader: Task<Void, Never>?

    func startShell(_ host: Host, client: pid_t) {
        reader = Task { [weak self] in
            guard let pid = try? await SSHMonitor.masterPID(host), !Task.isCancelled else { return }
            self?.connecting = false
            self?.start(pid: pid, port: host.port, client: client)
        }
    }

    func start(pid: pid_t, port: Int, client: pid_t = 0) {
        guard pid > 0 else { return }
        // nettop block-buffers CSV on a pipe. A PTY delivers each second immediately.
        var master: Int32 = -1, slave: Int32 = -1
        guard openpty(&master, &slave, nil, nil, nil) == 0 else { return }
        let input = FileHandle(fileDescriptor: master, closeOnDealloc: true)
        let output = FileHandle(fileDescriptor: slave, closeOnDealloc: true)
        defer { try? output.close() }
        process.executableURL = URL(fileURLWithPath: "/usr/bin/nettop")
        process.arguments = ["-n", "-m", "tcp", "-x", "-p", String(pid), "-L", "0",
                             "-s", "1", "-J", "state,bytes_in,bytes_out"]
        // ControlPersist can fork after TCP setup. Include the originating process too.
        if client > 0, client != pid { process.arguments?.append(contentsOf: ["-p", String(client)]) }
        process.standardOutput = output
        process.standardError = FileHandle.nullDevice
        process.standardInput = FileHandle.nullDevice
        do { try process.run() } catch { return }
        reader = Task { [weak self] in
            var counters = SSHTraffic()
            do {
                for try await line in input.bytes.lines {
                    guard !Task.isCancelled, self != nil else { return }
                    let previous = counters.samples.last?.time
                    counters.read(line, port: port, time: ProcessInfo.processInfo.systemUptime)
                    if previous != counters.samples.last?.time { self?.traffic = counters }
                }
            } catch { return }
        }
    }

    func stop() {
        reader?.cancel()
        if process.isRunning { process.terminate() }
    }

    deinit {
        reader?.cancel()
        if process.isRunning { process.terminate() }
    }
}
