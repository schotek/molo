import SwiftUI

struct FilesView: View {
    @ObservedObject var browser: FileBrowser

    @State private var dropping = false
    @FocusState private var panel: FileSide?

    var body: some View {
        VStack(spacing: 0) {
            HSplitView {
                FilePanel(browser: browser, side: .local, selection: $browser.localSelection, panel: $panel)
                FilePanel(browser: browser, side: .remote, selection: $browser.remoteSelection, panel: $panel)
                    .contentShape(Rectangle())
                    .dropDestination(for: URL.self, isEnabled: !browser.busy && browser.remote.path != ".") { urls, _ in
                        dropping = false
                        browser.upload(urls)
                    }
                    .dropConfiguration { _ in DropConfiguration(operation: .copy) }
                    .onDropSessionUpdated { session in
                        dropping = session.phase == .entering || session.phase == .active
                    }
                    .overlay {
                        if dropping {
                            RoundedRectangle(cornerRadius: 12)
                                .fill(Color.accentColor.opacity(0.08))
                                .strokeBorder(Color.accentColor, lineWidth: 2)
                                .padding(4)
                                .overlay {
                                    Label("Upload here", systemImage: "icloud.and.arrow.up")
                                        .padding().background(.regularMaterial, in: Capsule())
                                }
                                .allowsHitTesting(false)
                        }
                    }
            }.disabled(browser.busy)
            Divider()
            HStack {
                if browser.busy {
                    if let transfer = browser.transfer {
                        Text(transfer.name).lineLimit(1).truncationMode(.middle)
                        ProgressView(value: Double(transfer.done), total: Double(max(1, transfer.size)))
                            .frame(maxWidth: 180)
                        Text(ByteCountFormatter.string(fromByteCount: Int64(clamping: transfer.done), countStyle: .file))
                        if transfer.rate > 0 {
                            Text(speed(transfer.rate)).monospacedDigit()
                        }
                        if let remaining = transfer.remaining {
                            Label(Duration.seconds(remaining.rounded(.up)).formatted(.time(pattern: .minuteSecond)),
                                  systemImage: "timer").monospacedDigit().help("Time left for this file")
                        }
                    } else {
                        ProgressView().controlSize(.small)
                        Text("Working…")
                    }
                    Spacer()
                    if browser.copying { Button("Cancel") { browser.cancel() } }
                } else {
                    if let error = browser.error {
                        Text(error).foregroundStyle(.red).lineLimit(3).textSelection(.enabled).help(error)
                    } else if let message = browser.message {
                        Text(message)
                    } else {
                        Text(browser.host.endpoint).foregroundStyle(.secondary).lineLimit(1)
                    }
                    Spacer()
                    Toggle("Hidden files", isOn: $browser.showHidden)
                    Button("Refresh", systemImage: "arrow.clockwise") { browser.refresh() }
                        .keyboardShortcut("r")
                }
            }.font(.callout).padding(10)
        }
        .onAppear { browser.start() }
        .alert("Some names are already in use", isPresented: Binding(
            get: { browser.conflict != nil },
            set: { if !$0 { browser.conflict = nil } }
        ), presenting: browser.conflict) { plan in
            Button("Keep Both") { browser.resolve(plan, keepBoth: true) }
            if plan.canReplace {
                Button("Replace Files", role: .destructive) { browser.resolve(plan, keepBoth: false, replace: true) }
            }
            if !plan.nonconflicting.isEmpty {
                Button("Skip Conflicts") { browser.resolve(plan, keepBoth: false) }
            }
            Button("Cancel", role: .cancel) {}
        } message: { plan in
            Text(plan.target + "\n\n" + plan.conflicts.prefix(5).joined(separator: "\n")
                 + (plan.conflicts.count > 5 ? "\n…" : "") + "\n\n"
                 + String(localized: "Keep Both adds a number to each conflicting copy. Existing files stay unchanged.")
                 + (plan.canReplace ? "\n" + String(localized: "Replace Files replaces the originals with private copies. Ownership and permissions may change.") : ""))
        }
        .sheet(item: $browser.preview) { FilePreviewSheet(preview: $0) }
    }
}

private struct FilePanel: View {
    @ObservedObject var browser: FileBrowser
    let side: FileSide
    @Binding var selection: Set<Data>
    let panel: FocusState<FileSide?>.Binding
    @FocusState private var pathFocused: Bool
    @State private var typedPath = ""
    @State private var editing = false
    @State private var oldName: String?
    @State private var newName = ""
    @State private var deletion = false

    private var local: Bool { side == .local }
    private var path: String { browser.contents(side).path }
    private var picked: [FileEntry] { browser.selected(side) }
    private var copyTitle: LocalizedStringKey { local ? "Upload" : "Download" }
    private var canCopy: Bool {
        !picked.isEmpty && browser.remote.path != "." && picked.allSatisfy { $0.regular || $0.directory }
    }

    private func edit(_ old: String?) {
        oldName = old
        newName = old ?? ""
        editing = true
    }

    private func open(_ item: FileEntry) {
        if item.regular {
            browser.showPreview(item, on: side)
        } else if item.directory || item.link {
            browser.navigate(side, to: FileEntry.join(path, item.name))
        }
    }

    var body: some View {
        VStack(spacing: 8) {
            HStack {
                Label(local ? String(localized: "This Mac") : browser.host.name,
                      systemImage: local ? "desktopcomputer" : "server.rack")
                    .font(.headline).lineLimit(1)
                Spacer()
                Button("New Folder", systemImage: "folder.badge.plus") { edit(nil) }
                    .labelStyle(.iconOnly).help("New Folder")
                Button("Refresh", systemImage: "arrow.clockwise") { browser.navigate(side, to: path) }
                    .labelStyle(.iconOnly).help("Refresh")
            }
            HStack {
                Button("Parent Folder", systemImage: "arrow.up") {
                    browser.navigate(side, to: (path as NSString).deletingLastPathComponent)
                }.labelStyle(.iconOnly).disabled(path == "/" || path == ".").help("Parent Folder")
                Button("Home", systemImage: "house") {
                    browser.navigate(side, to: local ? NSHomeDirectory() : ".")
                }.labelStyle(.iconOnly).help("Home")
                TextField("Path", text: $typedPath)
                    .focused($pathFocused)
                    .onSubmit { browser.navigate(side, to: typedPath) }
                    .onChange(of: path, initial: true) { _, value in typedPath = value }
            }
            table
            HStack {
                Button("Quick Look", systemImage: "eye") {
                    if let item = picked.first { open(item) }
                }
                .labelStyle(.iconOnly).disabled(picked.count != 1 || picked.first?.regular != true)
                .help("Quick Look")
                Button("Rename", systemImage: "pencil") { edit(picked.first?.name) }
                    .labelStyle(.iconOnly).disabled(picked.count != 1).help("Rename")
                Button("Delete", systemImage: "trash") { deletion = true }
                    .labelStyle(.iconOnly).disabled(picked.isEmpty).help("Delete")
                Spacer()
                Button(copyTitle, systemImage: local ? "arrow.right" : "arrow.left") { browser.copy(side) }
                    .buttonStyle(.glassProminent).disabled(!canCopy)
            }
        }
        .padding(10).frame(minWidth: 215)
        .alert(oldName == nil ? "New Folder" : "Rename", isPresented: $editing) {
            TextField("Name", text: $newName)
            Button("Cancel", role: .cancel) {}
            Button("Save") { browser.edit(side, old: oldName, name: newName) }
                .disabled(!FileEntry.valid(newName) || newName == oldName)
        }
        .confirmationDialog(local ? "Move selection to Trash?" : "Permanently delete selection on the server?",
                            isPresented: $deletion, titleVisibility: .visible) {
            Button("Delete", role: .destructive) { browser.delete(side, items: picked) }
        } message: {
            Text(picked.prefix(5).map(\.name).joined(separator: "\n") + (picked.count > 5 ? "\n…" : ""))
        }
    }

    private var table: some View {
        Table(browser.visible(side), selection: $selection) {
            TableColumn("Name") { item in
                HStack {
                    Image(systemName: item.directory ? "folder.fill" : item.link ? "link" : "doc")
                        .foregroundStyle(item.directory ? Color.accentColor : .secondary)
                    Text(item.name).lineLimit(1).truncationMode(.middle)
                }.help(item.name)
            }
            TableColumn("Size") { item in
                if item.regular {
                    Text(ByteCountFormatter.string(fromByteCount: Int64(clamping: item.size), countStyle: .file))
                        .monospacedDigit().foregroundStyle(.secondary)
                }
            }.width(min: 65, ideal: 82, max: 100)
            TableColumn("Modified") { item in
                if let date = item.modified { Text(date, style: .date).foregroundStyle(.secondary) }
            }.width(min: 80, ideal: 100, max: 120)
        }
        .contextMenu(forSelectionType: Data.self) { ids in
            if ids.count == 1, let entry = browser.visible(side).first(where: { ids.contains($0.id) }) {
                if entry.directory || entry.link { Button("Open") { open(entry) } }
                if entry.regular { Button("Quick Look") { open(entry) } }
                Button("Rename") { edit(entry.name) }
            }
            Button("New Folder") { edit(nil) }
        } primaryAction: { ids in
            if ids.count == 1, let entry = browser.visible(side).first(where: { ids.contains($0.id) }) {
                open(entry)
            }
        }
        .focused(panel, equals: side)
        .onKeyPress(phases: .down) { press in
            if press.key == .tab && press.modifiers.intersection([.command, .control, .option]).isEmpty {
                panel.wrappedValue = local ? .remote : .local
                return .handled
            }
            guard !browser.busy, press.modifiers.intersection([.command, .control, .option, .shift]).isEmpty
            else { return .ignored }
            let key = press.key
            func function(_ code: Int) -> KeyEquivalent { KeyEquivalent(Character(UnicodeScalar(code)!)) }
            switch key {
            case .space, function(NSF3FunctionKey):
                guard picked.count == 1, let item = picked.first, item.regular else { return .ignored }
                open(item)
            case .return:
                guard picked.count == 1, let item = picked.first else { return .ignored }
                open(item)
            case "/": pathFocused = true
            case .delete:
                if path != "/" && path != "." {
                    browser.navigate(side, to: (path as NSString).deletingLastPathComponent)
                }
            case function(NSF2FunctionKey):
                if picked.count == 1 { edit(picked.first?.name) }
            case function(NSF5FunctionKey):
                if canCopy { browser.copy(side) }
            case function(NSF7FunctionKey): edit(nil)
            case function(NSF8FunctionKey), .deleteForward:
                if !picked.isEmpty { deletion = true }
            default: return .ignored
            }
            return .handled
        }
    }
}
