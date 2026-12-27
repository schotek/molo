import SwiftUI
import Combine

@MainActor
final class WorkspaceHub: ObservableObject {
    private var termination: AnyCancellable?

    init() {
        termination = NotificationCenter.default.publisher(for: NSApplication.willTerminateNotification)
            .sink { [weak self] _ in
                for session in self?.sessions ?? [] { session.stop() }
            }
    }

    var handledLaunch = false
    let commands = PassthroughSubject<TerminalAction, Never>()
    @Published var store = Store()
    @Published var active: UUID?
    @Published var sessions: [Session] = [] {
        didSet {
            for session in sessions where session.tunnelID != nil {
                session.statusChanged = { [weak self] in self?.objectWillChange.send() }
            }
        }
    }
    @Published var menuError: String?
    var connected: Int { sessions.filter { $0.tunnelReady && !$0.waiting && !$0.exited }.count }

    func tunnel(_ id: String) -> Session? { sessions.first { $0.tunnelID == id } }

    func remove(_ session: Session) {
        session.stop()
        sessions.removeAll { $0.id == session.id }
        if active == session.id { active = sessions.last?.id }
    }

    func start(_ host: Host, connection: Connection) throws {
        let session = try Session(host, connection)
        sessions.append(session)
        active = session.id
    }
}

extension Session {
    var tunnelID: String? {
        if case .tunnel(let tunnel) = connection { return tunnel.id }
        return nil
    }
}

struct MoloMenu: View {
    @ObservedObject var hub: WorkspaceHub
    @Environment(\.openWindow) private var openWindow
    @Environment(\.dismiss) private var dismiss
    @State private var query = ""

    private func show() {
        dismiss()
        openWindow(id: "main")
        NSApp.activate(ignoringOtherApps: true)
    }

    private func launch(_ host: Host, _ connection: Connection) {
        do { try hub.start(host, connection: connection); show() }
        catch { hub.menuError = error.localizedDescription }
    }

    var body: some View {
        VStack(spacing: 10) {
            HStack {
                Button("Open Molo", action: show)
                Spacer()
                Text("Active tunnels: \(hub.connected)").font(.caption)
            }
            TextField("Search hosts and tunnels", text: $query).textFieldStyle(.roundedBorder)
            ScrollView {
                VStack(alignment: .leading, spacing: 9) {
                    Text("Tunnels").font(.headline)
                    ForEach(hub.store.sidebar(tunnelsOnly: true, query: query).flatMap(\.entries), id: \.tunnel?.id) { row in
                        if let tunnel = row.tunnel {
                            HStack {
                                Button(tunnel.name) {
                                    if let session = hub.tunnel(tunnel.id) { hub.active = session.id; show() }
                                    else if !tunnel.unverified { launch(row.host, .tunnel(tunnel)) }
                                }.buttonStyle(.plain)
                                Spacer()
                                Toggle(tunnel.name, isOn: Binding(get: {
                                    hub.tunnel(tunnel.id).map { !$0.exited } ?? false
                                }, set: { start in
                                    if let session = hub.tunnel(tunnel.id) { hub.remove(session) }
                                    if start { launch(row.host, .tunnel(tunnel)) }
                                })).toggleStyle(.switch).labelsHidden().controlSize(.small)
                            }.disabled(tunnel.unverified)
                        }
                    }
                    Divider()
                    Text("Hosts").font(.headline)
                    ForEach(hub.store.sidebar(tunnelsOnly: false, query: query).flatMap(\.entries), id: \.host.id) { row in
                        Button(row.host.name, systemImage: "terminal") { launch(row.host, .shell) }
                            .buttonStyle(.plain).help(row.host.endpoint)
                    }
                }.lineLimit(1).frame(maxWidth: .infinity, alignment: .leading).padding(5)
            }
            if let error = hub.menuError { Text(error).foregroundStyle(.red) }
            Divider()
            Button("Quit Molo") { NSApp.terminate(nil) }
        }.padding(14).frame(width: 340, height: 460)
    }
}
