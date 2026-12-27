import Foundation
import CLogin

// OpenSSH invokes the same signed executable as its askpass helper. The
// terminal stream (including remote output) never triggers a password lookup.
struct AskPass {
    let ticket: URL
    let environment: [String]

    init?(host: Host, executable: String = CommandLine.arguments[0]) {
        guard !host.identity.isEmpty else { return nil }
        ticket = FileManager.default.temporaryDirectory.appendingPathComponent("molo-\(UUID().uuidString)")
        guard FileManager.default.createFile(atPath: ticket.path, contents: Data(),
                                             attributes: [.posixPermissions: 0o600]) else { return nil }
        environment = ["SSH_ASKPASS=\(executable)", "SSH_ASKPASS_REQUIRE=force",
                       "MOLO_ASKPASS_PID=\(getpid())", "MOLO_TICKET=\(ticket.path)",
                       "MOLO_IDENTITY=\(host.identity)", "MOLO_ADDRESS=\(host.address)",
                       "MOLO_USERNAME=\(host.username)"]
    }

    func invalidate() { try? FileManager.default.removeItem(at: ticket) }

    static func isLogin(_ prompt: String, address: String, username: String) -> Bool {
        let text = prompt.trimmingCharacters(in: .whitespaces)
        if text.lowercased() == "password:" { return true }
        let parts = text.split(separator: "@", omittingEmptySubsequences: false)
        guard parts.count >= 2 else { return false }
        let prefix = parts.dropLast().joined(separator: "@")
        let user = prefix.hasPrefix("(") ? String(prefix.dropFirst()) : prefix
        guard !user.isEmpty, username.isEmpty || username == user else { return false }
        let expected = prefix.hasPrefix("(") ? "\(address)) password:" : "\(address)'s password:"
        return parts.last?.lowercased() == expected.lowercased()
    }

    static func answer(_ prompt: String, env: [String: String], vault: PasswordStore) throws -> String? {
        guard let address = env["MOLO_ADDRESS"], let username = env["MOLO_USERNAME"],
              let id = env["MOLO_IDENTITY"], let ticket = env["MOLO_TICKET"],
              isLogin(prompt, address: address, username: username),
              unlink(ticket) == 0 else { return nil }
        return try vault.lookup(id)
    }

    static func run(_ prompt: String, env: [String: String], application: pid_t) -> Int32 {
        if env["SSH_ASKPASS_PROMPT"] == "none" { return 0 }
        if molo_ssh_parent(application), env["SSH_ASKPASS_PROMPT"] == nil {
            if let password = try? answer(prompt, env: env, vault: Keychain()), !password.isEmpty {
                FileHandle.standardOutput.write(Data((password + "\n").utf8))
                return 0
            }
        }
        if env["MOLO_NO_TTY"] == "1" { return 1 }
        let echo = prompt.contains("(yes/no") || prompt.contains("'yes', 'no'")
        return molo_prompt(prompt, echo)
    }
}
