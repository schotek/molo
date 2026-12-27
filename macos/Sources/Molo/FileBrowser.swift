import SwiftUI

@MainActor
final class FileBrowser: ObservableObject {
    let host: Host
    private let worker: FileWorker
    @Published var local = FolderContents(path: NSHomeDirectory())
    @Published var remote = FolderContents(path: ".")
    @Published var localSelection = Set<Data>()
    @Published var remoteSelection = Set<Data>()
    @Published var showHidden = false
    @Published private(set) var busy = false
    @Published private(set) var copying = false
    @Published private(set) var transfer: FileProgress?
    @Published var conflict: CopyPlan?
    @Published var preview: FilePreview?
    private var operationID = UUID()
    private var clearMessage: Task<Void, Never>?
    @Published var message: String?
    @Published var error: String?
    private var running: Task<Void, Never>?
    private var started = false
    private var stopped = false

    init(host: Host) {
        self.host = host
        worker = FileWorker(host: host)
    }

    func start() {
        guard !started else { return }
        started = true
        refresh()
    }

    func stop() {
        stopped = true
        preview = nil
        clearMessage?.cancel()
        running?.cancel()
        Task { [worker] in await worker.stop() }
    }

    func cancel() { running?.cancel() }

    func contents(_ side: FileSide) -> FolderContents { side == .local ? local : remote }

    func visible(_ side: FileSide) -> [FileEntry] {
        contents(side).entries.filter { showHidden || !$0.name.hasPrefix(".") }
    }

    func selected(_ side: FileSide) -> [FileEntry] {
        let selection = side == .local ? localSelection : remoteSelection
        return visible(side).filter { selection.contains($0.id) }
    }

    private func run(_ operation: @escaping () async throws -> Void) {
        guard !busy, !stopped else { return }
        busy = true
        operationID = UUID()
        clearMessage?.cancel()
        message = nil
        error = nil
        running = Task {
            defer {
                busy = false
                copying = false
                transfer = nil
                running = nil
            }
            do { try await operation() }
            catch is CancellationError { message = String(localized: "Transfer cancelled.") }
            catch { self.error = error.localizedDescription }
        }
    }

    private func load(_ side: FileSide, path: String) async throws {
        let result = try await worker.folder(side, path: path)
        if side == .local { local = result; localSelection = [] }
        else { remote = result; remoteSelection = [] }
    }

    func navigate(_ side: FileSide, to path: String) {
        run { try await self.load(side, path: path) }
    }

    func refresh() {
        run {
            try await self.load(.local, path: self.local.path)
            try await self.load(.remote, path: self.remote.path)
        }
    }

    func edit(_ side: FileSide, old: String?, name: String) {
        let path = contents(side).path
        run {
            try await self.worker.create(side, folder: path, name: name, replacing: old)
            try await self.load(side, path: path)
        }
    }

    func delete(_ side: FileSide, items: [FileEntry]) {
        let path = contents(side).path
        run {
            do { try await self.worker.delete(side, folder: path, items: items) }
            catch {
                try? await self.load(side, path: path)
                throw error
            }
            try await self.load(side, path: path)
        }
    }

    private func reporter() -> @Sendable (FileProgress) -> Void {
        let id = operationID
        return { [weak self] value in
            DispatchQueue.main.async {
                guard let self, self.copying, self.operationID == id else { return }
                self.transfer = value
            }
        }
    }

    func showPreview(_ item: FileEntry, on side: FileSide) {
        let path = contents(side).path
        run {
            self.copying = side == .remote
            let result = try await self.worker.preview(item, side: side, folder: path, progress: self.reporter())
            try Task.checkCancellation()
            self.preview = result
        }
    }

    private func showSummary(_ report: CopyReport) {
        if report.skipped > 0 {
            self.message = String(localized: "Skipped links and special files: \(report.skipped)")
        } else {
            let bytes = ByteCountFormatter.string(fromByteCount: Int64(clamping: report.bytes), countStyle: .file)
            let time = Duration.seconds(report.elapsed).formatted(.time(pattern: .minuteSecond(padMinuteToLength: 1, fractionalSecondsLength: 1)))
            self.message = [String(localized: "Transfer complete."), bytes, time, speed(report.average)].joined(separator: " · ")
            self.clearMessage = Task { [weak self] in
                try? await Task.sleep(for: .seconds(10))
                if !Task.isCancelled { self?.message = nil }
            }
        }
    }

    func copy(_ side: FileSide) {
        let path = contents(side).path
        let items = selected(side).map { CopyItem($0, source: path) }
        guard !items.isEmpty else { return }
        run { try await self.prepare(items, from: side) }
    }

    func upload(_ urls: [URL]) {
        guard !urls.isEmpty, remote.path != "." else { return }
        run {
            let items = try await self.worker.droppedItems(urls)
            try await self.prepare(items, from: .local)
        }
    }

    private func prepare(_ items: [CopyItem], from side: FileSide) async throws {
        let destination: FileSide = side == .local ? .remote : .local
        let folder = try await worker.folder(destination, path: contents(destination).path)
        try Task.checkCancellation()
        let plan = CopyPlan(items, from: side, to: folder)
        if plan.conflicts.isEmpty { try await execute(plan, keepBoth: true) }
        else { conflict = plan }
    }

    func resolve(_ plan: CopyPlan, keepBoth: Bool, replace: Bool = false) {
        run { try await self.execute(plan, keepBoth: keepBoth, replace: replace) }
    }

    private func execute(_ plan: CopyPlan, keepBoth: Bool, replace: Bool = false) async throws {
        let destination: FileSide = plan.side == .local ? .remote : .local
        let items = replace ? plan.replacing : (keepBoth ? plan.items : plan.nonconflicting)
        guard !items.isEmpty else {
            message = String(localized: "No files copied.")
            return
        }
        copying = true
        do {
            let report = try await worker.transfer(items, from: plan.side, target: plan.target, progress: reporter())
            let skipped = plan.skipped + plan.items.count - items.count
            if skipped > 0 { message = String(localized: "Skipped items: \(skipped + report.skipped)") }
            else { showSummary(report) }
        } catch {
            guard !stopped else { throw error }
            // Reload partial results even when the transfer task was cancelled.
            let current = await Task { try? await self.worker.folder(destination, path: plan.target) }.value
            if let current {
                if destination == .local { local = current }
                else { remote = current }
            }
            throw error
        }
        try await load(destination, path: plan.target)
    }
}
