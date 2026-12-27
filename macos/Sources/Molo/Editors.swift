import SwiftUI

struct HostEditor: View {
    @State var host: Host
    let store: Store
    let save: (ImportPlan) throws -> Void
    @State private var choice = PasswordEdit.keep
    @State private var password = ""
    @State private var all = false
    @State private var error: String?

    private var original: Host? { store.hosts.first { $0.id == host.id } }
    private var changed: Bool { original != nil && original?.endpoint != host.endpoint }
    private var shared: [Host] {
        store.hosts.filter { !$0.identity.isEmpty && $0.id != host.id && $0.identity == host.identity }
    }
    private var identities: [Host] {
        var seen = Set<String>()
        return store.hosts.filter { $0.id != host.id && !$0.identity.isEmpty && seen.insert($0.identity).inserted }
    }
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        VStack {
            Text("SSH Host").font(.title2)
            Form {
                TextField("Name", text: $host.label, prompt: Text("Optional"))
                TextField("Address", text: $host.address, prompt: Text("example.org"))
                PortField(title: "Port", port: $host.port)
                TextField("Username", text: $host.username, prompt: Text("SSH default"))
                TextField("Folder", text: $host.folder)
                Picker("Password", selection: $choice) {
                    Text(host.identity.isEmpty || changed ? "Use SSH defaults" : "Keep saved password").tag(PasswordEdit.keep)
                    Text("New password").tag(PasswordEdit.new)
                    if !host.identity.isEmpty { Text("Remove saved password").tag(PasswordEdit.clear) }
                    if !identities.isEmpty {
                        Section("Share password with") {
                            ForEach(identities) { other in
                                Text(other.name + " · " + other.endpoint).tag(PasswordEdit.share(other.identity))
                            }
                        }
                    }
                }
                if choice == .new {
                    SecureField("Save in Keychain", text: $password)
                    if !changed && !shared.isEmpty {
                        Toggle("Change for all sharing this password", isOn: $all)
                    }
                }
                if !shared.isEmpty && !changed && (choice == .keep || choice == .new) {
                    Text(shared.map(\.name).joined(separator: ", ")).font(.caption).foregroundStyle(.secondary)
                }
                if changed {
                    Text("Changing the connection resets the original password and AI access.").font(.caption)
                } else {
                    Toggle("Allow AI access via MCP", isOn: $host.ai)
                    if host.ai {
                        Text("AI can read remote files. Commands, transfers and tunnel changes require approval.")
                            .font(.caption).foregroundStyle(.secondary)
                    }
                }
                if let error { Text(error).foregroundStyle(.red) }
            }
            HStack {
                Button("Cancel") { dismiss() }.keyboardShortcut(.cancelAction)
                Button("Save") {
                    do { try save(store.editing(host, password: choice, value: password, all: all)) }
                    catch { self.error = error.localizedDescription }
                }.keyboardShortcut(.defaultAction).disabled(!host.valid || (choice == .new && password.isEmpty))
            }
        }.padding(24).frame(width: 420)
    }
}

struct TunnelEditor: View {
    @State var tunnel: Tunnel
    let hosts: [Host]
    let save: (Tunnel) -> Void
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        VStack {
            Text("SSH Tunnel").font(.title2)
            Form {
                TextField("Name", text: $tunnel.label)
                Picker("Host", selection: $tunnel.host) {
                    ForEach(hosts.sorted { $0.name < $1.name }) { host in
                        Text("\(host.name) · \(host.endpoint)").tag(host.id)
                    }
                }
                Picker("Direction", selection: $tunnel.remote) {
                    Text("Local → Remote").tag(false)
                    Text("Remote → Local").tag(true)
                }
                TextField("Listen on", text: $tunnel.bindAddress)
                PortField(title: "Listening port", port: $tunnel.bindPort)
                TextField("Destination", text: $tunnel.targetAddress)
                PortField(title: "Destination port", port: $tunnel.targetPort)
                if !tunnel.remote {
                    Toggle("Open in browser when connected", isOn: $tunnel.browser)
                }
            }
            if tunnel.unverified { Text("Check the forwarding direction before saving.").foregroundStyle(.orange) }
            HStack {
                Button("Cancel") { dismiss() }.keyboardShortcut(.cancelAction)
                Button("Save") {
                    tunnel.unverified = false
                    save(tunnel)
                }.keyboardShortcut(.defaultAction).disabled(!tunnel.valid)
            }
        }.padding(24).frame(width: 420)
    }
}

private struct PortField: View {
    let title: LocalizedStringKey
    @Binding var port: Int

    var body: some View {
        TextField(title, text: Binding(get: { port == 0 ? "" : String(port) },
                                       set: { port = Int($0) ?? 0 }))
    }
}

enum FolderAction: Identifiable {
    case move(Host), rename(String), remove(String)

    var id: String {
        switch self {
        case .move(let host): return "move-" + host.id
        case .rename(let folder): return "rename-" + folder
        case .remove(let folder): return "remove-" + folder
        }
    }
}

struct FolderEditor: View {
    let action: FolderAction
    let save: (String) -> Void
    @State private var name = ""
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        VStack(alignment: .leading, spacing: 16) {
            if case .remove(let folder) = action {
                Text("Remove “\(folder)”?").font(.headline)
                Text("The hosts and their tunnels will stay in the list.")
            } else {
                Text("Folder").font(.headline)
                TextField("Name", text: $name)
                    .onAppear { if case .rename(let folder) = action { name = folder } }
            }
            HStack {
                Spacer()
                Button("Cancel") { dismiss() }.keyboardShortcut(.cancelAction)
                if case .remove = action {
                    Button("Remove Folder", role: .destructive) { save("") }
                } else {
                    Button("Save") { save(name) }.keyboardShortcut(.defaultAction)
                        .disabled(Store.folderName(name).isEmpty)
                }
            }
        }.padding(24).frame(width: 380)
    }
}
