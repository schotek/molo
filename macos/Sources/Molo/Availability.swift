import Foundation
import Network
import SwiftUI

enum Reachability: Equatable {
    case up, down, unknown

    var description: String {
        switch self {
        case .up: return String(localized: "SSH port reachable")
        case .down: return String(localized: "SSH port unreachable")
        case .unknown: return String(localized: "Availability unknown or connection via proxy")
        }
    }
}

struct SSHDestination: Equatable {
    let address: String
    let port: UInt16

    init?(_ configuration: String) {
        var hostname: String?
        var number: UInt16?
        for line in configuration.split(whereSeparator: \.isNewline) {
            let pair = line.split(maxSplits: 1, whereSeparator: \.isWhitespace)
            guard pair.count == 2 else { continue }
            let value = pair[1].trimmingCharacters(in: .whitespaces)
            switch pair[0] {
            case "hostname": hostname = value
            case "port": number = UInt16(value)
            case "proxyjump", "proxycommand": if value.lowercased() != "none" { return nil }
            default: break
            }
        }
        guard let hostname, !hostname.isEmpty, let number, number > 0 else { return nil }
        address = hostname
        port = number
    }

    static func check(_ host: Host) async -> Reachability {
        guard host.valid else { return .unknown }
        var config = Data()
        let ok = try? await SSHMonitor.run(SSHMonitor.configurationArguments(host), timeout: .seconds(5)) {
            guard config.count + $0.count <= 256 * 1024 else { return false }
            config.append($0)
            return true
        }
        guard ok == true, !Task.isCancelled,
              let destination = SSHDestination(String(decoding: config, as: UTF8.self)) else { return .unknown }
        return await destination.connect()
    }

    func connect() async -> Reachability {
        guard let port = NWEndpoint.Port(rawValue: port), !Task.isCancelled else { return .unknown }
        let connection = NWConnection(host: NWEndpoint.Host(address), port: port, using: .tcp)
        let (events, sender) = AsyncStream<Reachability>.makeStream()
        connection.stateUpdateHandler = { state in
            switch state {
            case .ready: sender.yield(.up)
            case .failed, .cancelled: sender.yield(.down)
            default: break
            }
        }
        let deadline = Task {
            try await Task.sleep(for: .seconds(5))
            sender.yield(.down)
        }
        defer {
            deadline.cancel()
            connection.cancel()
            sender.finish()
        }
        connection.start(queue: .global(qos: .utility))
        for await event in events { return event }
        return .unknown
    }
}

@MainActor
final class Availability: ObservableObject {
    @Published private(set) var states = [String: Reachability]()
    private var checked = [String: ContinuousClock.Instant]()

    func watch(_ hosts: [Host], enabled: Bool, active: Bool,
               check: @escaping @Sendable (Host) async -> Reachability = { await SSHDestination.check($0) }) async {
        guard enabled else { states = [:]; checked = [:]; return }
        guard active else { return }
        let unique = Dictionary(hosts.map { ($0.endpoint, $0) }, uniquingKeysWith: { first, _ in first })
        checked = checked.filter { unique[$0.key] != nil }
        states = states.filter { unique[$0.key] != nil }
        while !Task.isCancelled {
            let now = ContinuousClock.now
            var pending = unique.values.filter { host in
                guard let last = checked[host.endpoint] else { return true }
                return last.duration(to: now) >= .seconds(60)
            }
            await withTaskGroup(of: (String, Reachability).self) { group in
                for _ in 0..<4 {
                    guard let next = pending.popLast() else { break }
                    group.addTask { (next.endpoint, await check(next)) }
                }
                for await (key, result) in group {
                    guard !Task.isCancelled else { break }
                    states[key] = result
                    checked[key] = .now
                    if let next = pending.popLast() {
                        group.addTask { (next.endpoint, await check(next)) }
                    }
                }
            }
            let next = checked.values.min()?.advanced(by: .seconds(60)) ?? .now.advanced(by: .seconds(60))
            do { try await Task.sleep(until: next, clock: .continuous) }
            catch { return }
        }
    }
}
