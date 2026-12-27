import SwiftUI
import CryptoKit

struct HostKey: Hashable {
    let type: String
    let encoded: String
    let fingerprint: String

    init?(_ line: String) {
        let fields = line.split(whereSeparator: \.isWhitespace)
        guard fields.count >= 3, !fields[0].hasPrefix("@"), !fields[0].hasPrefix("#"),
              let data = Data(base64Encoded: String(fields[2])), data.count > 4 else { return nil }
        let count = data.prefix(4).reduce(0) { $0 * 256 + Int($1) }
        guard count > 0, count < data.count - 4,
              String(decoding: data.dropFirst(4).prefix(count), as: UTF8.self) == fields[1],
              ["ssh-ed25519", "ssh-rsa", "ecdsa-sha2-nistp256", "ecdsa-sha2-nistp384", "ecdsa-sha2-nistp521"].contains(String(fields[1]))
        else { return nil }
        type = String(fields[1])
        encoded = data.base64EncodedString()
        fingerprint = "SHA256:" + Data(SHA256.hash(data: data)).base64EncodedString().replacingOccurrences(of: "=", with: "")
    }
}

struct KeyReview {
    let name: String
    let previous: Data?
    let old: [HostKey]
    let offered: [HostKey]
    let matched: Set<String>
    static var file: URL { Store.directory.appendingPathComponent("known_hosts") }

    static func check(_ host: Host) async throws -> Self {
        guard host.valid else { throw MoloError.invalidHost }
        func output(_ program: String, _ args: [String]) async throws -> String {
            var bytes = Data()
            _ = try await SSHMonitor.run(args, timeout: .seconds(12), program: "/usr/bin/" + program) {
                guard bytes.count + $0.count < 524288 else { return false }
                bytes.append($0)
                return true
            }
            try Task.checkCancellation()
            return String(decoding: bytes, as: UTF8.self)
        }
        let config = try await output("ssh", SSHMonitor.configurationArguments(host))
        guard let dest = SSHDestination(config), Host(address: dest.address).valid,
              !config.contains("\nhostkeyalias ") else { throw MoloError.invalidHost }
        let name = dest.port == 22 ? dest.address.lowercased() : "[\(dest.address.lowercased())]:\(dest.port)"
        let previous = try Store.read(file)
        var lines = Set<String>()
        var old = [HostKey]()
        for path in [file.path, NSHomeDirectory() + "/.ssh/known_hosts", "/etc/ssh/ssh_known_hosts"]
        where FileManager.default.fileExists(atPath: path) {
            let entries = try await output("ssh-keygen", ["-F", name, "-f", path])
            for line in entries.components(separatedBy: .newlines) {
                if let key = HostKey(line) {
                    if !old.contains(key) { old.append(key) }
                    if path == file.path { lines.insert(line) }
                }
            }
        }
        let scan = try await output("ssh-keyscan", ["-T", "5", "-t", "ed25519,ecdsa,rsa", "-p", String(dest.port), dest.address])
        let keys = scan.components(separatedBy: .newlines).compactMap(HostKey.init)
        guard !keys.isEmpty else { throw MoloError.invalidHost }
        return KeyReview(name: name, previous: previous, old: old, offered: keys, matched: lines)
    }

    func replacing(with key: HostKey) throws -> Data {
        guard offered.contains(key), let text = String(data: previous ?? Data(), encoding: .utf8) else { throw MoloError.invalidFile }
        var result = [String]()
        for line in text.components(separatedBy: "\n") {
            guard matched.contains(line), let first = line.split(whereSeparator: \.isWhitespace).first else {
                result.append(line); continue
            }
            if first.hasPrefix("|1|") { continue }
            let remaining = first.split(separator: ",").filter { $0.lowercased() != name }
            if !remaining.isEmpty { result.append(remaining.joined(separator: ",") + line.dropFirst(first.count)) }
        }
        if result.last == "" { result.removeLast() }
        result.append("\(name) \(key.type) \(key.encoded)\n")
        return Data(result.joined(separator: "\n").utf8)
    }

    func trust(_ key: HostKey) throws {
        guard try Store.read(Self.file) == previous else { throw MoloError.changed }
        try FileManager.default.createDirectory(at: Store.directory, withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])
        try Backup.write(replacing(with: key), to: Self.file)
    }
}

struct KeyReviewSheet: View {
    let host: Host
    @Environment(\.dismiss) private var dismiss
    @State private var review: KeyReview?
    @State private var selected: HostKey?
    @State private var verified = false
    @State private var failure: String?

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            Text("Check Server Key").font(.title2.bold())
            Text(host.endpoint).font(.headline)
            if let review {
                Text("Saved fingerprints").bold()
                if review.old.isEmpty { Text("No saved keys") }
                ForEach(review.old, id: \.self) { key in
                    Text(key.type + "  " + key.fingerprint).font(.callout.monospaced()).textSelection(.enabled)
                }
                Text("Keys presented by the server").bold()
                Picker("Server key", selection: $selected) {
                    ForEach(review.offered, id: \.self) { key in
                        Text((review.old.contains(key) ? "✓ " : "") + key.type + "  " + key.fingerprint)
                            .font(.callout.monospaced()).tag(Optional(key))
                    }
                }.pickerStyle(.radioGroup).labelsHidden().onChange(of: selected) { verified = false }
                Text("Verify the fingerprint independently with the administrator. This replaces the keys for this address in Molo only.").fixedSize(horizontal: false, vertical: true)
                Toggle("I verified the selected fingerprint", isOn: $verified)
            } else if failure == nil { ProgressView() }
            if let failure { Text(failure).foregroundStyle(.red) }
            HStack {
                Spacer()
                Button("Cancel") { dismiss() }.keyboardShortcut(.cancelAction)
                Button("Trust Selected Key") {
                    guard let review, let selected, verified else { return }
                    do { try review.trust(selected); dismiss() } catch { failure = error.localizedDescription }
                }.disabled(!verified || selected == nil)
            }
        }.padding(24).frame(width: 650)
        .task {
            do {
                let value = try await KeyReview.check(host)
                review = value
                selected = value.offered.first
            } catch { failure = String(localized: "Could not check the server key. A direct SSH connection is required.") }
        }
    }
}
