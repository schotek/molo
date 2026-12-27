import SwiftUI
import UniformTypeIdentifiers

enum Transfer: String, Identifiable {
    case load, export
    var id: String { rawValue }
}

struct TransferView: View {
    let mode: Transfer
    let file: URL
    let store: Store
    let previous: Data?
    let completed: (Store, Data) -> Void
    @Environment(\.dismiss) private var dismiss
    @State private var encrypted = true
    @State private var password = ""
    @State private var confirmation = ""
    @State private var locked: Data?
    @State private var backup: Backup?
    @State private var replace = false
    @State private var trust = false
    @State private var includePasswords = true
    @State private var busy = false
    @State private var errorText: String?
    @State private var source = ""

    var body: some View {
        VStack(alignment: .leading, spacing: 16) {
            Text(mode == .load ? LocalizedStringKey("Import") : LocalizedStringKey("Export"))
                .font(.title2.bold())
            if !source.isEmpty { Text(source).foregroundStyle(.secondary).lineLimit(1) }
            if mode == .export {
                exportOptions
            } else if let backup {
                preview(backup)
            } else if let locked {
                SecureField("Backup password", text: $password)
                actions("Unlock", disabled: password.isEmpty) {
                    let secret = password
                    run { try Backup.unpack(locked, password: secret) } success: {
                        self.locked = nil
                        password = ""
                        backup = $0
                    }
                }
            } else {
                Text("Choose a Molo backup, hosts.json or a decrypted Termius folder.")
                actions("Choose…") { choose() }
            }
            if busy { ProgressView().controlSize(.small) }
            if let errorText { Text(errorText).foregroundStyle(.red).textSelection(.enabled) }
        }
        .padding(24).frame(width: 470).disabled(busy).interactiveDismissDisabled(busy)
    }

    private func actions(_ title: LocalizedStringKey, disabled: Bool = false,
                         action: @escaping () -> Void) -> some View {
        HStack {
            Spacer()
            Button("Cancel") { dismiss() }.keyboardShortcut(.cancelAction)
            Button(title, action: action).disabled(disabled).keyboardShortcut(.defaultAction)
        }
    }

    private var exportOptions: some View {
        Group {
            Text("Export hosts, tunnels and Molo’s known server keys.")
            Toggle("Include saved passwords", isOn: $includePasswords)
            Toggle("Encrypt with a password", isOn: $encrypted)
            if encrypted {
                SecureField("Backup password", text: $password)
                SecureField("Confirm password", text: $confirmation)
                if !confirmation.isEmpty && password != confirmation {
                    Text("Passwords do not match.").foregroundStyle(.red)
                }
            } else {
                Text("Anyone with the file can read its contents, including any exported passwords.")
                    .foregroundStyle(.red)
            }
            actions("Save…", disabled: encrypted && (password.isEmpty || password != confirmation)) {
                let panel = NSSavePanel()
                panel.nameFieldStringValue = "Molo.molo"
                panel.allowedContentTypes = [UTType(filenameExtension: "molo") ?? .data]
                guard panel.runModal() == .OK, let url = panel.url else { return }
                let secret = encrypted ? password : ""
                let include = includePasswords
                let directory = file.deletingLastPathComponent()
                run {
                    guard try Store.read(file) == previous else { throw MoloError.changed }
                    let target = url.resolvingSymlinksInPath().path.lowercased()
                    for name in ["hosts.json", "known_hosts"] {
                        let reserved = directory.appendingPathComponent(name).resolvingSymlinksInPath()
                        guard target != reserved.path.lowercased() else { throw BackupError.destination }
                    }
                    let export = try Backup.collect(store, directory: directory, includePasswords: include)
                    try Backup.write(export.pack(password: secret), to: url)
                } success: { _ in dismiss() }
            }
        }
    }

    private func preview(_ backup: Backup) -> some View {
        let plan = backup.merging(into: store, replace: replace, includePasswords: includePasswords)
        return VStack(alignment: .leading, spacing: 12) {
            Text("Hosts: \(backup.hosts.count) · Tunnels: \(backup.tunnels.count)")
            if plan.kept + plan.replaced > 0 {
                Toggle("Replace entries with matching IDs", isOn: $replace)
            }
            if !backup.passwords.isEmpty {
                Toggle("Save imported passwords in Keychain", isOn: $includePasswords)
            }
            if !backup.knownHosts.isEmpty {
                Toggle("Trust new server keys from this file", isOn: $trust)
                Text("Only enable this for a trusted backup. Existing Molo keys are kept.")
                    .font(.caption).foregroundStyle(.secondary)
            }
            Divider()
            Text("Add \(plan.added) · Replace \(plan.replaced) · Keep \(plan.kept) · Skip \(plan.skipped)")
            if plan.skipped > 0 {
                Text("Invalid or duplicate entries will be skipped.").foregroundStyle(.orange)
            }
            actions("Import", disabled: plan.added + plan.replaced == 0 && !trust) {
                let keys = trust ? backup : nil
                run { try plan.commit(file: file, previous: previous, trust: keys) } success: { bytes in
                    completed(plan.store, bytes)
                    dismiss()
                }
            }
        }
    }

    private func choose() {
        let panel = NSOpenPanel()
        panel.canChooseDirectories = true
        panel.canChooseFiles = true
        panel.allowsMultipleSelection = false
        guard panel.runModal() == .OK, let url = panel.url else { return }
        source = url.lastPathComponent
        run { () throws -> (Backup?, Data?) in
            if url.hasDirectoryPath { return (try Backup.termius(url), nil) }
            let data = try Backup.read(url)
            if url.pathExtension.lowercased() == "json",
               let object = try JSONSerialization.jsonObject(with: data) as? [String: Any],
               object["format"] == nil {
                let store = try Store.decode(data)
                return (Backup(hosts: store.hosts, tunnels: store.tunnels, passwords: [:], knownHosts: ""), nil)
            }
            if try Backup.encrypted(data) { return (nil, data) }
            return (try Backup.unpack(data, password: ""), nil)
        } success: { result in
            backup = result.0
            locked = result.1
        }
    }

    private func run<T>(_ work: @escaping () throws -> T, success: @escaping (T) -> Void) {
        busy = true
        errorText = nil
        Task { @MainActor in
            defer { busy = false }
            do { success(try await Task.detached(priority: .userInitiated, operation: work).value) }
            catch { errorText = error.localizedDescription }
        }
    }
}
