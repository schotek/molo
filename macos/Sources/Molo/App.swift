import SwiftUI

@main
enum EntryPoint {
    @MainActor static func main() {
        let env = ProcessInfo.processInfo.environment
        if let value = env["MOLO_ASKPASS_PID"], let pid = pid_t(value) {
            guard CommandLine.arguments.count == 2 else { exit(1) }
            exit(AskPass.run(CommandLine.arguments[1], env: env, application: pid))
        }
        let args = Array(CommandLine.arguments.dropFirst())
        switch args.first {
        case "mcp":
            let app = NSApplication.shared
            app.setActivationPolicy(.accessory)
            MCP.start()
            app.run()
        case "--version":
            print(Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String ?? "Molo")
        case "--help":
            print("Molo [open | list | connect HOST | sftp HOST | files HOST | tunnel ID | mcp | --version]")
        case "list":
            do {
                let store = try MCP.store()
                for host in store.hosts { print(host.id, host.name, host.endpoint) }
                for tunnel in store.tunnels { print(tunnel.id, tunnel.name, tunnel.forwarding) }
            } catch { exit(1) }
        default: MoloApp.main()
        }
    }
}

final class MoloDelegate: NSObject, NSApplicationDelegate {
    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool { false }
}

struct MoloApp: App {
    @NSApplicationDelegateAdaptor(MoloDelegate.self) private var delegate
    @StateObject private var hub = WorkspaceHub()
    @State private var transfer: Transfer?
    @State private var loaded = false
    @State private var choosingHost = false

    var body: some Scene {
        Window("Molo", id: "main") {
            Workspace(hub: hub, transfer: $transfer, loaded: $loaded, choosingHost: $choosingHost).frame(minWidth: 760, minHeight: 450)
        }.defaultSize(width: 1120, height: 720)
        .windowToolbarStyle(.unified(showsTitle: false))
        .commands {
            TerminalCommands(hub: hub)
            CommandGroup(after: .newItem) {
                Button("New Tab") { choosingHost = true }
                    .keyboardShortcut("t")
                    .disabled(!loaded || transfer != nil || choosingHost)
                Button("Import…") { transfer = .load }
                    .keyboardShortcut("i", modifiers: [.command, .shift])
                    .disabled(!loaded || transfer != nil)
                Button("Export…") { transfer = .export }
                    .keyboardShortcut("x", modifiers: [.command, .shift])
                    .disabled(!loaded || transfer != nil)
            }
        }
        MenuBarExtra {
            MoloMenu(hub: hub)
        } label: {
            Image(systemName: "terminal")
            if hub.connected > 0 { Text(String(hub.connected)) }
        }.menuBarExtraStyle(.window)
        Settings { MonitoringSettings() }
    }
}

enum Item: Identifiable {
    case host(Host), tunnel(Tunnel)
    var id: String {
        switch self {
        case .host(let h): return h.id
        case .tunnel(let t): return t.id
        }
    }
}

struct Workspace: View {
    private let file = Store.directory.appendingPathComponent("hosts.json")
    @ObservedObject var hub: WorkspaceHub
    private var store: Store {
        get { hub.store }
        nonmutating set { hub.store = newValue }
    }
    @State private var previous: Data?
    @Binding var transfer: Transfer?
    @Binding var loaded: Bool
    @Binding var choosingHost: Bool
    @State private var showTunnels = false
    @AppStorage("showAvailability") private var showAvailability = false
    @Environment(\.scenePhase) private var phase
    @StateObject private var availability = Availability()

    private struct Checks: Equatable {
        let enabled: Bool
        let active: Bool
        let targets: [String]
    }
    @AppStorage("collapsedHosts") private var collapsedHosts = Data()
    @AppStorage("collapsedTunnels") private var collapsedTunnels = Data()
    @State private var folderAction: FolderAction?
    @FocusState private var searching: Bool
    @Environment(\.colorScheme) private var scheme
    @State private var visibility: NavigationSplitViewVisibility = .all
    @State private var panelsOpen = true
    @State private var contentWidth: CGFloat = 840
    @State private var hostQuery = ""
    @State private var tunnelQuery = ""
    @State private var editor: Item?
    @State private var deletion: Item?
    @State private var checkingKey: Host?
    @State private var failure: String?
    private var sessions: [Session] {
        get { hub.sessions }
        nonmutating set { hub.sessions = newValue }
    }
    private var active: UUID? {
        get { hub.active }
        nonmutating set { hub.active = newValue }
    }
    private struct Split {
        let other: Session
        var stacked: Bool
    }
    @State private var splits: [UUID: Split] = [:]
    @State private var closingFiles: Session?

    private var addTitle: LocalizedStringKey {
        showTunnels && !store.hosts.isEmpty ? "Add Tunnel" : "Add Host"
    }

    private func add() {
        if showTunnels, let host = store.hosts.first {
            editor = .tunnel(Tunnel(host: host.id))
        } else {
            editor = .host(Host())
        }
    }

    private func expanded(_ folder: String) -> Binding<Bool> {
        let saved = showTunnels ? $collapsedTunnels : $collapsedHosts
        let filtering = !(showTunnels ? tunnelQuery : hostQuery).isEmpty
        func collapsed() -> Set<String> {
            (try? JSONDecoder().decode(Set<String>.self, from: saved.wrappedValue)) ?? []
        }
        return Binding(get: { filtering || !collapsed().contains(folder) }, set: { open in
            guard !filtering else { return }
            var names = collapsed()
            if open { names.remove(folder) } else { names.insert(folder) }
            saved.wrappedValue = (try? JSONEncoder().encode(names)) ?? Data()
        })
    }

    private func rows(_ section: SidebarSection) -> some View {
        ForEach(section.entries) { entry in
            if let tunnel = entry.tunnel { tunnelRow(tunnel, host: entry.host) }
            else { hostRow(entry.host) }
        }
    }

    private var current: Session? { sessions.first { $0.id == active } }
    private var currentIndex: Int? { sessions.firstIndex { $0.id == active } }
    private var palette: BrowserColors { BrowserColors(scheme: scheme) }
    private var query: String { showTunnels ? tunnelQuery : hostQuery }

    private func search(_ tunnels: Bool) {
        showTunnels = tunnels
        visibility = .all
        searching = true
    }

    private func submitSearch() {
        guard !query.isEmpty,
              let row = store.sidebar(tunnelsOnly: showTunnels, query: query).first?.entries.first else { return }
        if let tunnel = row.tunnel { selectTunnel(tunnel, host: row.host) }
        else if NSEvent.modifierFlags.contains(.shift), let current, case .shell = current.connection, splits[current.id] == nil {
            split(current, host: row.host, stacked: false)
        } else { open(row.host, .shell) }
        searching = false
    }

    private func adjacent(_ offset: Int) {
        guard let i = currentIndex, sessions.indices.contains(i + offset) else { return }
        activate(sessions[i + offset])
    }

    private func activate(_ session: Session) {
        searching = false
        if showTunnels { tunnelQuery = "" } else { hostQuery = "" }
        active = session.id
        if session.files == nil {
            DispatchQueue.main.async {
                session.terminal.window?.makeFirstResponder(session.terminal)
            }
        }
    }

    private func requestClose(_ session: Session) {
        if session.files?.copying == true { closingFiles = session }
        else { close(session) }
    }

    private func folderHeader(_ folder: String) -> some View {
        let open = expanded(folder)
        return HStack {
            Button { open.wrappedValue.toggle() } label: {
                HStack(spacing: 5) {
                    Image(systemName: open.wrappedValue ? "chevron.down" : "chevron.right")
                        .font(.caption2.bold()).frame(width: 11)
                    Text(folder).lineLimit(1)
                    if showTunnels && !open.wrappedValue {
                        let group = sessions.filter { $0.tunnelID != nil && $0.host.folder == folder }
                        if !group.isEmpty {
                            Circle().fill(group.contains(where: { $0.exited }) ? Color.red :
                                group.contains(where: { $0.waiting || !$0.tunnelReady }) ? Color.orange : Color.green)
                                .frame(width: 7, height: 7)
                        }
                    }
                    Spacer(minLength: 0)
                }.contentShape(Rectangle())
            }.buttonStyle(.plain)
            Menu {
                Button("Rename Folder…") { folderAction = .rename(folder) }
                Button("Remove Folder…") { folderAction = .remove(folder) }
            } label: { Image(systemName: "ellipsis") }
            .menuStyle(.borderlessButton).menuIndicator(.hidden).fixedSize()
        }
        .font(.callout.weight(.medium)).foregroundStyle(palette.heading)
        .padding(.horizontal, 10).frame(height: 27).padding(.top, 6)
    }

    private func category(_ tunnels: Bool) -> some View {
        Button {
            showTunnels = tunnels
        } label: {
            HStack(spacing: 9) {
                Image(systemName: tunnels ? "arrow.left.arrow.right" : "server.rack")
                    .foregroundStyle(Color.accentColor).frame(width: 18)
                Text(tunnels ? "Tunnels" : "Hosts")
                Spacer()
                Text(String(tunnels ? store.tunnels.count : store.hosts.count))
                    .font(.callout.monospacedDigit()).foregroundStyle(palette.heading)
            }
            .padding(.horizontal, 10).frame(height: 32)
            .background(showTunnels == tunnels ? palette.selected : .clear, in: RoundedRectangle(cornerRadius: 9))
            .contentShape(Rectangle())
        }.buttonStyle(.plain)
    }

    private var sidebar: some View {
        let sections = store.sidebar(tunnelsOnly: showTunnels, query: query)
        return ScrollViewReader { reader in
            ScrollView {
                LazyVStack(alignment: .leading, spacing: 2) {
                    Button { panelsOpen.toggle() } label: {
                        HStack(spacing: 9) {
                            Image(systemName: "macbook").foregroundStyle(Color.accentColor).frame(width: 18)
                            Text("Tabs").fontWeight(.semibold)
                            Text(String(sessions.count)).foregroundStyle(palette.heading)
                            Spacer()
                            Image(systemName: panelsOpen ? "chevron.down" : "chevron.right")
                                .font(.caption.bold()).foregroundStyle(palette.heading)
                        }
                        .padding(.horizontal, 10).frame(height: 34)
                        .background(palette.selected, in: RoundedRectangle(cornerRadius: 10))
                    }.buttonStyle(.plain)
                    if panelsOpen {
                        ForEach(sessions) { session in
                            BrowserTabRow(session: session, title: tabTitle(session), selected: session.id == active,
                                          select: { activate(session) }, close: { requestClose(session) })
                                .padding(.leading, 14).id(session.id)
                        }
                    }
                    Text("Saved").font(.callout.weight(.medium)).foregroundStyle(palette.heading)
                        .padding(.leading, 10).padding(.top, 20).padding(.bottom, 3)
                    category(false)
                    category(true)
                    if sections.isEmpty {
                        if query.isEmpty {
                            Button(addTitle, systemImage: "plus", action: add)
                                .buttonStyle(.plain).padding(10).disabled(!loaded)
                        } else {
                            Text("No results").foregroundStyle(.secondary).padding(10)
                        }
                    }
                    ForEach(sections, id: \.folder) { section in
                        if section.folder.isEmpty {
                            rows(section)
                        } else {
                            folderHeader(section.folder)
                            if expanded(section.folder).wrappedValue { rows(section) }
                        }
                    }
                }
                .padding(.horizontal, 9).padding(.vertical, 10)
            }
            .onChange(of: active) { _, id in
                if let id, panelsOpen { reader.scrollTo(id) }
            }
        }
        .background(palette.background.ignoresSafeArea())
        .navigationSplitViewColumnWidth(min: 200, ideal: 246, max: 440)
        .toolbar {
            Button(addTitle, systemImage: "plus.square.on.square", action: add)
                .keyboardShortcut("n").help(Text(addTitle)).disabled(!loaded)
        }
    }

    @ToolbarContentBuilder
    private var browserToolbar: some ToolbarContent {
        ToolbarItemGroup(placement: .navigation) {
            Button("Previous Tab", systemImage: "chevron.left") { adjacent(-1) }
                .keyboardShortcut("[", modifiers: [.command, .shift])
                .disabled((currentIndex ?? 0) <= 0).help("Previous Tab")
            Button("Next Tab", systemImage: "chevron.right") { adjacent(1) }
                .keyboardShortcut("]", modifiers: [.command, .shift])
                .disabled((currentIndex ?? 0) >= sessions.count - 1).help("Next Tab")
        }
        ToolbarItem(placement: .principal) {
            AddressField(session: current, tunnels: showTunnels, query: showTunnels ? $tunnelQuery : $hostQuery,
                         focused: $searching, submit: submitSearch)
                .frame(width: min(680, max(125, contentWidth - 360)))
        }.sharedBackgroundVisibility(.hidden)
        ToolbarItemGroup(placement: .primaryAction) {
            if let session = current { tabTools(session) }
            Button("New Tab", systemImage: "plus") { choosingHost = true }
                .disabled(!loaded || transfer != nil || choosingHost)
                .help("New Tab")
            Menu {
                ForEach(sessions) { session in
                    Button { activate(session) } label: {
                        Label(tabTitle(session), systemImage: session.id == active ? "checkmark" : "rectangle")
                    }
                }
                if let session = current {
                    Button("Close Tab") { requestClose(session) }
                    Divider()
                }
                Button(addTitle, action: add)
                Button("Search hosts") { search(false) }.keyboardShortcut("f", modifiers: [.command, .shift])
                Button("Search tunnels") { search(true) }.keyboardShortcut("p", modifiers: [.command, .shift])
                Divider()
                Button("Import…") { transfer = .load }
                Button("Export…") { transfer = .export }
                SettingsLink { Label("Settings…", systemImage: "gearshape") }
            } label: { Label("Tabs and Actions", systemImage: "square.on.square") }
            .menuIndicator(.hidden).help("Tabs and Actions").disabled(!loaded)
        }
    }

    var body: some View {
        NavigationSplitView(columnVisibility: $visibility) {
            sidebar
        } detail: {
            Group {
                if let session = current {
                    if let files = session.files {
                        FilesView(browser: files).id(session.id)
                    } else {
                        terminals(session)
                    }
                } else {
                    ContentUnavailableView {
                        Label("Molo", systemImage: "terminal")
                    } description: {
                        if showTunnels {
                            Text("Select a tunnel to start forwarding. Close its tab to stop it.")
                        } else {
                            Text("Select a host to open SSH or click its folder to browse files.")
                        }
                    } actions: {
                        Button(addTitle, action: add)
                            .buttonStyle(.glassProminent).disabled(!loaded)
                    }
                }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            .onGeometryChange(for: CGFloat.self) { $0.size.width } action: { contentWidth = $0 }
            .toolbar { browserToolbar }
            .toolbarBackground(palette.bar, for: .windowToolbar)
            .toolbarBackgroundVisibility(.visible, for: .windowToolbar)
        }
        .onReceive(hub.commands) { perform($0) }
        .onChange(of: searching) { _, focused in if focused { visibility = .all } }
        .task(id: Checks(enabled: showAvailability, active: phase == .active && loaded,
                         targets: store.hosts.map(\.endpoint))) {
            await availability.watch(store.hosts, enabled: showAvailability, active: phase == .active && loaded)
        }
        .onAppear {
            guard !loaded else { return }
            do {
                previous = try Store.read(file)
                store = try Store.decode(previous)
                loaded = true
                let args = Array(CommandLine.arguments.dropFirst())
                if !hub.handledLaunch, args.count == 2 {
                    hub.handledLaunch = true
                    if args[0] == "tunnel", let t = store.tunnels.first(where: { $0.id == args[1] }),
                       let host = store.hosts.first(where: { $0.id == t.host }) {
                        selectTunnel(t, host: host)
                    } else if ["open", "connect", "sftp", "files"].contains(args[0]),
                              let host = store.hosts.first(where: { $0.id == args[1] }) ?? store.hosts.first(where: { $0.name == args[1] }) {
                        open(host, args[0] == "sftp" ? .sftp : args[0] == "files" ? .files : .shell)
                    }
                }
            } catch { failure = error.localizedDescription }
        }
        .onDisappear {
            loaded = false
            for split in splits.values { split.other.stop() }
            splits.removeAll()
            for session in sessions where session.tunnelID == nil { hub.remove(session) }
        }
        .confirmationDialog("Stop the transfer and close this tab?", isPresented: Binding(
            get: { closingFiles != nil }, set: { if !$0 { closingFiles = nil } }
        ), titleVisibility: .visible, presenting: closingFiles) { session in
            Button("Stop Transfer", role: .destructive) { close(session) }
        }
        .sheet(isPresented: $choosingHost) {
            HostChooser(store: store) { host in
                choosingHost = false
                open(host, .shell)
            }
        }
        .sheet(item: $transfer) { mode in
            TransferView(mode: mode, file: file, store: store, previous: previous) { next, bytes in
                store = next
                previous = bytes
                hostQuery = ""
                tunnelQuery = ""
            }
        }
        .sheet(item: $folderAction) { action in
            FolderEditor(action: action) { name in
                folderAction = nil
                switch action {
                case .move(let host): move(host, to: name)
                case .rename(let folder), .remove(let folder):
                    var next = store
                    next.renameFolder(folder, to: name)
                    _ = persist(next)
                }
            }
        }
        .sheet(item: $checkingKey) { KeyReviewSheet(host: $0) }
        .sheet(item: $editor) { item in
            switch item {
            case .host(let host): HostEditor(host: host, store: store) { plan in
                previous = try plan.commit(file: file, previous: previous, trust: nil)
                let old = Set(store.hosts.map(\.identity))
                store = plan.store
                editor = nil
                hostQuery = ""
                showTunnels = false
                for id in old.subtracting(store.hosts.map(\.identity)) where !id.isEmpty {
                    do { try Keychain().remove(id) } catch { failure = error.localizedDescription }
                }
            }
            case .tunnel(let tunnel): TunnelEditor(tunnel: tunnel, hosts: store.hosts) { save(.tunnel($0)) }
            }
        }
        .alert("Molo", isPresented: Binding(get: { failure != nil }, set: { if !$0 { failure = nil } })) {
            Button("OK") {}
        } message: { Text(failure ?? "") }
        .confirmationDialog("Delete this entry?", isPresented: Binding(
            get: { deletion != nil }, set: { if !$0 { deletion = nil } }
        ), titleVisibility: .visible, presenting: deletion) { item in
            Button("Delete", role: .destructive) { save(item, delete: true) }
        } message: { item in
            switch item {
            case .host(let h): Text("Remove \(h.name) and its tunnels? Open sessions will stay running.")
            case .tunnel(let t): Text("Remove \(t.name)? Open sessions will stay running.")
            }
        }
    }

    private func hostRow(_ h: Host) -> some View {
        SavedRow {
            Button { open(h, .shell) } label: {
                HStack(spacing: 9) {
                    if showAvailability { AvailabilityDot(state: availability.states[h.endpoint]).frame(width: 18) }
                    else { Image(systemName: "server.rack").foregroundStyle(Color.accentColor).frame(width: 18) }
                    Text(h.name)
                    if h.ai { Text("AI").font(.caption.bold()).foregroundStyle(Color.accentColor) }
                    Spacer(minLength: 0)
                }.contentShape(Rectangle())
            }.buttonStyle(.plain).help(h.endpoint)
        } actions: {
            Button("Files", systemImage: "folder") { open(h, .files) }
                .buttonStyle(.plain).labelStyle(.iconOnly).help("Files")
            Menu {
                if let primary = sessions.first(where: { $0.id == active }),
                   case .shell = primary.connection, splits[primary.id] == nil {
                    Button("Open Beside Current Terminal") { split(primary, host: h, stacked: false) }
                    Button("Open Below Current Terminal") { split(primary, host: h, stacked: true) }
                }
                Button("Files") { open(h, .files) }
                Button("Open SFTP") { open(h, .sftp) }
                Button("Add Tunnel…") { editor = .tunnel(Tunnel(host: h.id)) }
                Divider()
                Menu("Move to Folder") {
                    Button("New Folder…") { folderAction = .move(h) }
                    if !h.folder.isEmpty { Button("No Folder") { move(h, to: "") } }
                    Divider()
                    ForEach(store.folders, id: \.self) { name in
                        Button(name) { move(h, to: name) }.disabled(name == h.folder)
                    }
                }
                Button("Check Server Key…") { checkingKey = h }
                Button("Edit Host…") { editor = .host(h) }
                Button("Delete Host…", role: .destructive) { deletion = .host(h) }
            } label: { Image(systemName: "ellipsis.circle") }
            .menuStyle(.borderlessButton).fixedSize()
        }
    }

    private func existingTunnel(_ tunnel: Tunnel) -> Session? {
        sessions.first { session in
            if case .tunnel(let t) = session.connection { return t.id == tunnel.id }
            return false
        }
    }

    private func selectTunnel(_ tunnel: Tunnel, host: Host) {
        if let session = existingTunnel(tunnel) { activate(session) }
        else if tunnel.unverified { editor = .tunnel(tunnel) }
        else { open(host, .tunnel(tunnel)) }
    }

    private func tunnelRow(_ tunnel: Tunnel, host: Host) -> some View {
        SavedRow {
            Button { selectTunnel(tunnel, host: host) } label: {
                HStack(spacing: 9) {
                    Image(systemName: tunnel.remote ? "arrow.left" : "arrow.right")
                        .foregroundStyle(Color.accentColor).frame(width: 18)
                    Text(tunnel.name)
                    Spacer(minLength: 0)
                }.contentShape(Rectangle())
            }.buttonStyle(.plain).help(host.name + " · " + tunnel.forwarding)
        } actions: {
            if let existing = existingTunnel(tunnel) {
                TunnelControls(session: existing, restart: {
                    if open(host, .tunnel(tunnel)) { close(existing) }
                }, stop: { close(existing) })
            } else {
                Toggle("Start Tunnel", isOn: Binding(get: { false }, set: { start in
                    if start { selectTunnel(tunnel, host: host) }
                }))
                .toggleStyle(.switch).controlSize(.small).labelsHidden().help("Start Tunnel")
            }
            Menu {
                Button("Edit Tunnel…") { editor = .tunnel(tunnel) }
                Button("Delete Tunnel…", role: .destructive) { deletion = .tunnel(tunnel) }
            } label: { Image(systemName: "ellipsis.circle") }
            .menuStyle(.borderlessButton).fixedSize()
        }
    }

    private func split(_ primary: Session, host: Host, stacked: Bool) {
        do {
            if splits[primary.id] != nil { splits[primary.id]?.stacked = stacked }
            else { splits[primary.id] = Split(other: try Session(host, .shell), stacked: stacked) }
        } catch { failure = error.localizedDescription }
    }

    @ViewBuilder
    private func terminals(_ primary: Session) -> some View {
        if let split = splits[primary.id] {
            if split.stacked {
                VSplitView {
                    pane(primary, primary)
                    pane(primary, split.other)
                }
            } else {
                HSplitView {
                    pane(primary, primary)
                    pane(primary, split.other)
                }
            }
        } else {
            pane(primary, primary)
        }
    }

    private func perform(_ action: TerminalAction) {
        guard let primary = current, NSApp.keyWindow?.sheetParent == nil, !searching else { return }
        let pair = splits[primary.id]
        let secondary = pair?.other
        let session = secondary != nil && secondary?.terminal.window?.firstResponder === secondary?.terminal ? secondary! : primary
        switch action {
        case .previous, .next:
            if let index = currentIndex {
                activate(sessions[(index + (action == .next ? 1 : sessions.count - 1)) % sessions.count])
            }
        case .close: requestClose(primary)
        case .left, .right, .up, .down:
            guard let pair, pair.stacked == (action == .up || action == .down) else { return }
            let target = action == .left || action == .up ? primary : pair.other
            target.terminal.window?.makeFirstResponder(target.terminal)
        case .duplicate: open(session.host, .shell)
        case .reconnect:
            if session.exited { reconnect(primary, session) }
        case .larger, .smaller, .reset, .password:
            guard session.files == nil, !session.tunnelReady else { return }
            if action == .password {
                guard !session.exited, session.terminal.window?.firstResponder === session.terminal,
                      !session.host.identity.isEmpty, let secret = try? Keychain().lookup(session.host.identity)
                else { NSSound.beep(); return }
                session.terminal.send(txt: secret)
            } else if action == .reset { session.terminal.resetFontSize() }
            else { session.resize(action == .larger ? 1 : -1) }
        }
    }

    private func reconnect(_ primary: Session, _ session: Session) {
        do {
            guard let index = sessions.firstIndex(where: { $0.id == primary.id }) else { return }
            let replacement = try Session(session.host, session.connection)
            if session === primary {
                splits[replacement.id] = splits.removeValue(forKey: primary.id)
                sessions[index] = replacement
                active = replacement.id
            } else if let pair = splits[primary.id] {
                splits[primary.id] = Split(other: replacement, stacked: pair.stacked)
            }
            session.stop()
        } catch { failure = error.localizedDescription }
    }

    private func pane(_ primary: Session, _ session: Session) -> some View {
        SessionPane(session: session, split: splits[primary.id] != nil, openSplit: { split(primary, host: session.host, stacked: $0) }, reconnect: {
            reconnect(primary, session)
        }, closePane: {
            guard let index = sessions.firstIndex(where: { $0.id == primary.id }),
                  let pair = splits.removeValue(forKey: primary.id) else { return }
            if session === primary {
                sessions[index] = pair.other
                active = pair.other.id
            }
            session.stop()
        }).id(session.id).frame(minWidth: 200, minHeight: 125)
    }

    @ViewBuilder
    private func tabTools(_ session: Session) -> some View {
        if case .shell = session.connection {
            Button("Files", systemImage: "folder") { open(session.host, .files) }
                .keyboardShortcut("o", modifiers: [.command, .shift]).help("Files")
            Button("Side by Side", systemImage: "rectangle.split.2x1") {
                split(session, host: session.host, stacked: false)
            }.keyboardShortcut("d", modifiers: [.command, .shift]).help("Side by Side")
            Button("Top and Bottom", systemImage: "rectangle.split.1x2") {
                split(session, host: session.host, stacked: true)
            }.keyboardShortcut("s", modifiers: [.command, .shift]).help("Top and Bottom")
        }
    }

    private func tabTitle(_ session: Session) -> String {
        guard let pair = splits[session.id] else { return session.title }
        return session.title + " | " + pair.other.title
    }

    @discardableResult
    private func open(_ host: Host, _ connection: Connection) -> Bool {
        do {
            let session = try Session(host, connection)
            sessions.append(session)
            panelsOpen = true
            activate(session)
            return true
        } catch { failure = error.localizedDescription; return false }
    }

    private func close(_ session: Session) {
        splits.removeValue(forKey: session.id)?.other.stop()
        hub.remove(session)
    }

    private func move(_ host: Host, to folder: String) {
        var next = host
        next.folder = folder
        save(.host(next))
    }

    private func persist(_ next: Store) -> Bool {
        do {
            previous = try next.save(file, previous: previous)
            store = next
            return true
        } catch {
            failure = error.localizedDescription
            return false
        }
    }

    private func save(_ item: Item, delete: Bool = false) {
        editor = nil
        var next = store
        switch item {
        case .host(var h):
            h.folder = store.knownFolder(h.folder) { $0.id == h.id }
            if delete { next.removeHost(h.id) }
            else if let i = next.hosts.firstIndex(where: { $0.id == h.id }) {
                let old = next.hosts[i]
                next.hosts[i] = h
                if old.address != h.address || old.username != h.username || old.port != h.port {
                    next.hosts[i].identity = ""
                    next.hosts[i].ai = false
                }
            }
            else { next.hosts.append(h) }
        case .tunnel(let t):
            next.tunnels.removeAll { $0.id == t.id }
            if !delete { next.tunnels.append(t) }
        }
        if persist(next), !delete {
            if case .tunnel = item { showTunnels = true; tunnelQuery = "" }
            else { showTunnels = false; hostQuery = "" }
        }
    }
}
