import SwiftUI

struct BrowserColors {
    let scheme: ColorScheme
    var bar: Color { Color(white: scheme == .dark ? 0.18 : 0.83) }
    var background: Color {
        scheme == .dark ? Color(red: 0.13, green: 0.15, blue: 0.18)
                        : Color(red: 0.923, green: 0.937, blue: 0.952)
    }
    var selected: Color {
        scheme == .dark ? Color.white.opacity(0.14) : Color.black.opacity(0.085)
    }
    var heading: Color {
        scheme == .dark ? Color(white: 0.76) : Color(red: 0.33, green: 0.36, blue: 0.40)
    }
}

struct BrowserTabRow: View {
    @ObservedObject var session: Session
    let title: String
    let selected: Bool
    let select: () -> Void
    let close: () -> Void
    @State private var hovering = false
    @Environment(\.colorScheme) private var scheme

    private var symbol: String {
        switch session.connection {
        case .shell: return "terminal.fill"
        case .files: return "folder.fill"
        case .sftp: return "externaldrive.connected.to.line.below"
        case .tunnel: return "arrow.left.arrow.right"
        }
    }

    var body: some View {
        HStack(spacing: 4) {
            Button(action: select) {
                HStack(spacing: 9) {
                    Image(systemName: symbol).frame(width: 18)
                        .foregroundStyle(session.exited ? Color.secondary : Color.accentColor)
                    Text(title).lineLimit(1).fontWeight(selected ? .medium : .regular)
                    Spacer(minLength: 0)
                }.contentShape(Rectangle())
            }
            Button("Close", systemImage: "xmark", action: close)
                .labelStyle(.iconOnly).font(.caption.bold()).frame(width: 18, height: 22)
                .opacity(selected || hovering ? 1 : 0).help("Close")
        }
        .buttonStyle(.plain)
        .padding(.leading, 10).padding(.trailing, 7).frame(height: 32)
        .background(selected ? BrowserColors(scheme: scheme).selected :
                        hovering ? Color.primary.opacity(0.05) : .clear, in: RoundedRectangle(cornerRadius: 9))
        .onHover { hovering = $0 }
        .help(session.host.endpoint)
        .contextMenu { Button("Close", action: close) }
    }
}

struct SavedRow<Content: View, Actions: View>: View {
    @ViewBuilder let content: () -> Content
    @ViewBuilder let actions: () -> Actions
    @State private var hovering = false

    var body: some View {
        HStack(spacing: 6) {
            content()
            actions()
                .menuIndicator(.hidden)
                .foregroundStyle(.secondary)
        }
        .padding(.horizontal, 9).frame(minHeight: 32)
        .lineLimit(1)
        .background(hovering ? Color.primary.opacity(0.065) : .clear, in: RoundedRectangle(cornerRadius: 8))
        .onHover { hovering = $0 }
    }
}

struct AddressField: View {
    let session: Session?
    let tunnels: Bool
    @Binding var query: String
    var focused: FocusState<Bool>.Binding
    let submit: () -> Void

    var body: some View {
        HStack(spacing: 8) {
            Image(systemName: focused.wrappedValue || session == nil ? "magnifyingglass" : "terminal")
                .foregroundStyle(.secondary)
            ZStack {
                if query.isEmpty && !focused.wrappedValue {
                    if let session {
                        Text(session.host.endpoint).lineLimit(1).truncationMode(.middle)
                    } else {
                        Text(tunnels ? "Search tunnels" : "Search hosts").foregroundStyle(.secondary)
                    }
                }
                TextField("", text: $query)
                    .accessibilityLabel(tunnels ? "Search tunnels" : "Search hosts")
                    .textFieldStyle(.plain)
                    .focused(focused)
                    .onSubmit(submit)
                    .onExitCommand { query = ""; focused.wrappedValue = false }
            }
            if !query.isEmpty {
                Button("Clear", systemImage: "xmark.circle.fill") { query = "" }
                    .buttonStyle(.plain).labelStyle(.iconOnly)
            } else if let session {
                Button("Copy Address", systemImage: "doc.on.doc") {
                    NSPasteboard.general.clearContents()
                    NSPasteboard.general.setString(session.host.endpoint, forType: .string)
                }.buttonStyle(.plain).labelStyle(.iconOnly).help("Copy Address")
            } else {
                Color.clear.frame(width: 14, height: 1)
            }
        }
        .font(.body).padding(.horizontal, 13).frame(height: 34)
        .glassEffect(.regular, in: Capsule())
        .overlay(Capsule().strokeBorder(focused.wrappedValue ? Color.accentColor : .clear, lineWidth: 2))
    }
}

struct HostChooser: View {
    let store: Store
    let connect: (Host) -> Void
    @Environment(\.dismiss) private var dismiss
    @State private var query = ""
    @FocusState private var focused: Bool

    var body: some View {
        let matches = store.sidebar(tunnelsOnly: false, query: query).flatMap(\.entries)
        VStack(spacing: 12) {
            Text("New Tab").font(.headline)
            TextField("Search hosts", text: $query)
                .focused($focused)
                .onSubmit { if let first = matches.first { connect(first.host) } }
            List(matches) { entry in
                Button { connect(entry.host) } label: {
                    HStack {
                        Image(systemName: "terminal").foregroundStyle(Color.accentColor)
                        Text(entry.host.name)
                        Spacer()
                        Text(entry.host.endpoint).font(.caption).foregroundStyle(.secondary)
                    }.lineLimit(1).contentShape(Rectangle())
                }.buttonStyle(.plain)
            }
            .overlay {
                if matches.isEmpty { Text(store.hosts.isEmpty ? "No Hosts" : "No results") }
            }
            Button("Cancel") { dismiss() }.keyboardShortcut(.cancelAction)
        }
        .padding(18).frame(width: 480, height: 380)
        .onAppear { focused = true }
    }
}

struct TunnelControls: View {
    @ObservedObject var session: Session
    let restart: () -> Void
    let stop: () -> Void

    var body: some View {
        HStack(spacing: 6) {
            if session.exited {
                Image(systemName: "exclamationmark.triangle.fill").foregroundStyle(.orange)
            } else if !session.tunnelReady || session.waiting {
                ProgressView().controlSize(.small)
            } else if case .tunnel(let tunnel) = session.connection, let url = tunnel.browserURL(secure: session.secureWeb) {
                Button("Open in Browser", systemImage: "globe") { NSWorkspace.shared.open(url) }
                    .buttonStyle(.plain).labelStyle(.iconOnly).help(url.absoluteString)
            } else {
                Image(systemName: "checkmark.circle.fill").foregroundStyle(.green)
            }
            Toggle(session.exited ? "Reconnect" : "Close Tunnel", isOn: Binding(
                get: { !session.exited },
                set: { start in
                    if start { restart() } else { stop() }
                }
            ))
            .toggleStyle(.switch).controlSize(.small).labelsHidden()
        }
        .help(session.tunnelStatus)
    }
}
