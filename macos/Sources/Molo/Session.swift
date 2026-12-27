import SwiftUI
import SwiftTerm

@MainActor
final class Session: ObservableObject, Identifiable, LocalProcessTerminalViewDelegate {
    let id = UUID()
    let host: Host
    private var askPass: AskPass?
    private var retry: Task<Void, Never>?
    private var stopped = false
    private var automatic = false
    private var webTask: Task<Void, Never>?
    @Published private(set) var secureWeb: Bool?
    @Published private(set) var waiting = false
    var statusChanged: (() -> Void)?
    let connection: Connection
    lazy var terminal = LocalProcessTerminalView(frame: NSRect(x: 0, y: 0, width: 800, height: 500))
    let files: FileBrowser?
    private(set) var monitor = TrafficMonitor()
    @Published var exited = false {
        didSet { if exited { monitor.stop() } }
    }
    @Published private(set) var tunnelReady = false

    var tunnelStatus: LocalizedStringKey {
        if waiting { return "Reconnecting…" }
        if exited { return "Disconnected" }
        return tunnelReady ? "Connected" : "Connecting…"
    }

    var title: String {
        switch connection {
        case .shell: return host.name
        case .files: return String(localized: "Files") + " · " + host.name
        case .sftp: return "SFTP · " + host.name
        case .tunnel(let t): return "⇄ " + t.name
        }
    }

    init(_ host: Host, _ connection: Connection, unattended: Bool = false) throws {
        self.host = host
        self.connection = connection
        let args = try connection.arguments(host, sessionID: id)
        if case .files = connection {
            askPass = nil
            files = FileBrowser(host: host)
            return
        }
        files = nil
        automatic = unattended
        launch(unattended ? ["-o", "StrictHostKeyChecking=yes", "-o", "NumberOfPasswordPrompts=1"] + args : args)
    }

    private func launch(_ args: [String]) {
        askPass = AskPass(host: host)
        terminal.processDelegate = self
        var env = SwiftTerm.Terminal.getEnvironmentVariables()
        for key in ["PATH", "SSH_AUTH_SOCK"] {
            if let value = ProcessInfo.processInfo.environment[key] { env.append(key + "=" + value) }
        }
        env += askPass?.environment ?? []
        if automatic { env.append("MOLO_NO_TTY=1") }
        terminal.startProcess(executable: connection.executable, args: args, environment: env,
                              currentDirectory: NSHomeDirectory())
        if case .shell = connection, !exited {
            monitor.startShell(host, client: terminal.process.shellPid)
        } else if case .tunnel = connection, !exited {
            monitor.start(pid: terminal.process.shellPid, port: host.port)
        }
    }

    func resize(_ delta: CGFloat) {
        let size = min(40, max(8, terminal.font.pointSize + delta))
        terminal.font = NSFontManager.shared.convert(terminal.font, toSize: size)
    }

    func stop() {
        stopped = true
        retry?.cancel()
        webTask?.cancel()
        askPass?.invalidate()
        exited = true
        if let files { files.stop() }
        else { terminal.terminate() }
    }

    deinit { askPass?.invalidate() }

    func processTerminated(source: TerminalView, exitCode: Int32?) {
        guard source === terminal, !stopped else { return }
        askPass?.invalidate()
        monitor.stop()
        webTask?.cancel()
        guard tunnelReady, case .tunnel = connection else {
            exited = true
            statusChanged?()
            return
        }
        waiting = true
        statusChanged?()
        let host = host
        retry = Task { [weak self] in
            var delay = 3
            do {
                repeat {
                    try await Task.sleep(for: .seconds(delay))
                    delay = min(60, delay * 2)
                } while await SSHDestination.check(host) == .down
                try Task.checkCancellation()
                guard let self, !self.stopped else { return }
                let args = try self.connection.arguments(host, sessionID: self.id)
                self.automatic = true
                self.terminal = LocalProcessTerminalView(frame: NSRect(x: 0, y: 0, width: 800, height: 500))
                self.monitor = TrafficMonitor()
                self.tunnelReady = false
                self.waiting = false
                self.launch(["-o", "StrictHostKeyChecking=yes", "-o", "NumberOfPasswordPrompts=1",
                             "-o", "ConnectTimeout=15"] + args)
            } catch {
                guard !Task.isCancelled else { return }
                self?.waiting = false
                self?.exited = true
                self?.statusChanged?()
            }
        }
    }
    func processFailedToStart(source: TerminalView, error: LocalProcessError) { askPass?.invalidate(); exited = true }
    func sizeChanged(source: LocalProcessTerminalView, newCols: Int, newRows: Int) {}
    func setTerminalTitle(source: LocalProcessTerminalView, title: String) {
        guard case .tunnel(let tunnel) = connection, !exited, !tunnelReady,
              title == "molo-" + id.uuidString else { return }
        tunnelReady = true
        statusChanged?()
        if !automatic, tunnel.browser, tunnel.browserURL() != nil {
            webTask = Task { [weak self] in
                let secure = await tunnel.detectHTTPS()
                guard !Task.isCancelled, let self, !self.exited, !self.waiting,
                      let url = tunnel.browserURL(secure: secure) else { return }
                self.secureWeb = secure
                NSWorkspace.shared.open(url)
            }
        }
    }
    func hostCurrentDirectoryUpdate(source: TerminalView, directory: String?) {}
}

struct Console: NSViewRepresentable {
    let session: Session

    func makeNSView(context: Context) -> LocalProcessTerminalView {
        let view = session.terminal
        DispatchQueue.main.async { view.window?.makeFirstResponder(view) }
        return view
    }

    func updateNSView(_ view: LocalProcessTerminalView, context: Context) {}
}

struct SessionPane: View {
    @ObservedObject var session: Session
    let split: Bool
    let openSplit: (Bool) -> Void
    let reconnect: () -> Void
    let closePane: () -> Void
    @State private var checkingKey = false
    @State private var passwordError = false
    @Environment(\.colorScheme) private var scheme
    @AppStorage("showStats") private var showStats = true

    var body: some View {
        VStack(spacing: 0) {
            if session.tunnelReady, case .tunnel(let tunnel) = session.connection {
                TunnelDashboard(monitor: session.monitor, tunnel: tunnel, exited: session.exited || session.waiting)
            } else {
                Console(session: session)
                    .contextMenu {
                        Button("Copy") { session.terminal.copy(NSNull()) }
                        Button("Paste") { session.terminal.paste(NSNull()) }
                        if case .shell = session.connection {
                            Divider()
                            Button("Side by Side") { openSplit(false) }
                            Button("Top and Bottom") { openSplit(true) }
                        }
                        Divider()
                        Button("Larger Text") { session.resize(1) }
                        Button("Smaller Text") { session.resize(-1) }
                        Button("Default Size") { session.terminal.resetFontSize() }
                    }
                    .padding(5)
                    .background(Color.black)
            }
            Divider()
            if showStats, !session.exited, case .shell = session.connection {
                ServerStatsBar(host: session.host)
            }
            HStack {
                Text(session.host.endpoint).font(.system(.caption, design: .monospaced)).lineLimit(1).help(session.host.endpoint)
                Spacer()
                if case .shell = session.connection, !session.exited {
                    TrafficRates(monitor: session.monitor)
                }
                if case .tunnel(let tunnel) = session.connection {
                    Text(session.tunnelStatus).fixedSize()
                    if session.tunnelReady && !session.waiting && !session.exited, let url = tunnel.browserURL(secure: session.secureWeb) {
                        Menu {
                            if let http = tunnel.browserURL(secure: false) { Link(http.absoluteString, destination: http) }
                            if let https = tunnel.browserURL(secure: true) { Link(https.absoluteString, destination: https) }
                        } label: {
                            Label("Open in Browser", systemImage: "globe")
                        } primaryAction: {
                            NSWorkspace.shared.open(url)
                        }
                        .fixedSize()
                    }
                }
                if !session.tunnelReady && !session.exited && !session.host.identity.isEmpty {
                    Button("Type Password", systemImage: "key") {
                        guard let secret = try? Keychain().lookup(session.host.identity) else {
                            passwordError = true
                            return
                        }
                        session.terminal.window?.makeFirstResponder(session.terminal)
                        session.terminal.send(txt: secret)
                    }
                    .labelStyle(.iconOnly)
                    .help("Type the saved password without pressing Return.")
                    .alert("Password unavailable in Keychain.", isPresented: $passwordError) {
                        Button("OK") {}
                    }
                }
                if session.exited {
                    Button("Check Server Key…") { checkingKey = true }
                        .sheet(isPresented: $checkingKey) { KeyReviewSheet(host: session.host) }
                    Button("Reconnect", action: reconnect)
                }
                if !session.tunnelReady {
                    Menu {
                        Button("Larger Text") { session.resize(1) }
                        Button("Smaller Text") { session.resize(-1) }
                        Button("Default Size") { session.terminal.resetFontSize() }
                    } label: { Image(systemName: "textformat.size") }
                    .menuStyle(.borderlessButton).fixedSize().help("Text Size")
                }
                if split {
                    Button("Close Pane", systemImage: "xmark.circle", action: closePane)
                        .labelStyle(.iconOnly).help("Close Pane")
                }
            }.padding(8)
        }
        .background(BrowserColors(scheme: scheme).bar)
    }
}
