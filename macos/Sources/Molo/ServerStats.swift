import Foundation

struct ServerStats {
    struct Usage {
        let used: Double
        let total: Double
        var fraction: Double { total > 0 ? min(1, max(0, used / total)) : 0 }
    }

    struct Disk {
        let mount: String
        let usage: Usage
        let fraction: Double
    }

    var model = ""
    var cores = 0
    var load = ""
    var cpu: Double?
    var memory = Usage(used: 0, total: 0)
    var swap = Usage(used: 0, total: 0)
    var disks = [Disk]()
    var updated = Date()

    // Fixed command, independent of all host and user input. Limit df to
    // local volumes where supported so a stalled network mount won't block it.
    static let command = """
    exec sh -c '[ -r /proc/stat ] && [ -r /proc/meminfo ] || exit 1; \
    LC_ALL=C; export LC_ALL; l=; df -kPl / >/dev/null 2>&1 && l=l; \
    echo molo-stats; grep "^model name" /proc/cpuinfo | head -n 1; \
    echo cores $(grep -c "^cpu[0-9]" /proc/stat); \
    while echo @; do head -n 1 /proc/stat; echo load $(cat /proc/loadavg); \
    grep -E "^(MemTotal|MemFree|MemAvailable|Buffers|Cached|SwapTotal|SwapFree):" /proc/meminfo; \
    df -kP$l 2>/dev/null; echo .; sleep 1; done'
    """
}

struct StatsParser {
    private var started = false
    private var sampling = false
    private var partial = Data()
    private var discarding = false
    private var previous: (total: Double, busy: Double)?
    private var memory = [String: Double]()
    private var disks = [String: ServerStats.Disk]()
    private var stats = ServerStats()

    // SSH can split a line anywhere, including in the middle of a UTF-8 character.
    mutating func take(_ data: Data) -> ServerStats? {
        var result: ServerStats?
        for byte in data {
            if byte == 10 {
                if !discarding, let value = line(String(decoding: partial, as: UTF8.self)
                    .trimmingCharacters(in: .whitespacesAndNewlines)) { result = value }
                partial.removeAll(keepingCapacity: true)
                discarding = false
            } else if partial.count < 65536 {
                partial.append(byte)
            } else {
                discarding = true
            }
        }
        return result
    }

    private mutating func line(_ text: String) -> ServerStats? {
        guard started else { started = text == "molo-stats"; return nil }
        if text == "@" {
            sampling = true
            memory.removeAll(keepingCapacity: true)
            disks.removeAll(keepingCapacity: true)
            return nil
        }
        let fields = text.split(whereSeparator: \.isWhitespace)
        guard let key = fields.first else { return nil }
        guard sampling else {
            if text.hasPrefix("model name"), let colon = text.firstIndex(of: ":") {
                stats.model = String(text[colon...].dropFirst().prefix(80)).trimmingCharacters(in: .whitespaces)
            } else if key == "cores", fields.count == 2, let cores = Int(fields[1]) {
                stats.cores = min(9999, max(0, cores))
            }
            return nil
        }
        if text == "." {
            sampling = false
            guard let total = memory["MemTotal:"], total > 0 else { return nil }
            let free = memory["MemAvailable:"] ?? (memory["MemFree:", default: 0]
                + memory["Buffers:", default: 0] + memory["Cached:", default: 0])
            let swap = memory["SwapTotal:", default: 0]
            stats.memory = .init(used: max(0, total - free), total: total)
            stats.swap = .init(used: max(0, swap - memory["SwapFree:", default: 0]), total: swap)
            stats.disks = disks.values.sorted { a, b in
                if (a.mount == "/") != (b.mount == "/") { return a.mount == "/" }
                if a.usage.total != b.usage.total { return a.usage.total > b.usage.total }
                return a.mount < b.mount
            }
            stats.updated = Date()
            return stats
        }
        if key == "cpu", fields.count >= 5 {
            // Guest ticks are included in user time. Idle includes iowait.
            let parts = fields.dropFirst().prefix(8)
            let ticks = parts.compactMap { UInt64($0).map(Double.init) }
            guard ticks.count == parts.count else { return nil }
            let total = ticks.reduce(0, +)
            let busy = total - ticks[3] - (ticks.count > 4 ? ticks[4] : 0)
            if let previous, total > previous.total {
                stats.cpu = min(1, max(0, (busy - previous.busy) / (total - previous.total)))
            } else if let previous, total < previous.total { stats.cpu = nil }
            previous = (total, busy)
        } else if key == "load", fields.count >= 4 {
            stats.load = String(fields[1...3].joined(separator: "  ").prefix(40))
        } else if fields.count == 3, fields[2] == "kB",
                  ["MemTotal:", "MemFree:", "MemAvailable:", "Buffers:", "Cached:", "SwapTotal:", "SwapFree:"].contains(key),
                  let kb = UInt64(fields[1]) {
            memory[String(key)] = Double(kb) * 1024
        } else if fields.count >= 6 {
            disk(fields)
        }
        return nil
    }

    private mutating func disk(_ fields: [Substring]) {
        guard let i = fields.firstIndex(where: { $0.hasSuffix("%") }), i >= 4, i + 1 < fields.count,
              fields[i+1].hasPrefix("/"), let capacity = UInt64(fields[i-3]), capacity > 0,
              let used = UInt64(fields[i-2]), let percent = UInt64(fields[i].dropLast()) else { return }
        let device = fields[..<(i-3)].joined(separator: " ")
        let mount = String(fields[(i+1)...].joined(separator: " ").prefix(200))
        if mount != "/" {
            guard disks[device] == nil, disks.count < 32, !device.hasPrefix("/dev/loop"),
                  !device.hasSuffix("tmpfs"), !["udev", "dev", "run", "none", "shm", "overlay", "efivarfs"].contains(device),
                  !["/dev", "/run", "/sys", "/proc", "/snap", "/boot/efi", "/efi"].contains(where: {
                      mount == $0 || mount.hasPrefix($0 + "/")
                  }) else { return }
        }
        guard disks.count < 32 || disks[device] != nil else { return }
        disks[device] = .init(mount: mount,
                              usage: .init(used: Double(used) * 1024, total: Double(capacity) * 1024),
                              fraction: min(1, Double(percent) / 100))
    }
}
