import SwiftUI
import Quartz

final class FilePreview: Identifiable {
    let url: URL
    private let directory: URL?

    init(item: FileEntry, side: FileSide, folder: String) throws {
        guard item.regular, FileEntry.valid(item.name) else { throw FileProblem.invalid }
        if side == .remote {
            let temp = FileManager.default.temporaryDirectory.appendingPathComponent("molo-preview-" + UUID().uuidString)
            try FileManager.default.createDirectory(at: temp, withIntermediateDirectories: false,
                                                    attributes: [.posixPermissions: 0o700])
            directory = temp
            url = temp.appendingPathComponent(item.name)
        } else {
            directory = nil
            url = URL(fileURLWithPath: FileEntry.join(folder, item.name))
        }
    }

    deinit {
        if let directory { try? FileManager.default.removeItem(at: directory) }
    }
}

struct FilePreviewSheet: View {
    let preview: FilePreview
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        VStack(spacing: 0) {
            HStack {
                Text(preview.url.lastPathComponent).font(.headline).lineLimit(1).truncationMode(.middle)
                Spacer()
                Button("Close") { dismiss() }.keyboardShortcut(.cancelAction)
            }.padding()
            Divider()
            QuickLookContent(url: preview.url)
        }
        .frame(minWidth: 420, idealWidth: 780, minHeight: 300, idealHeight: 560)
        .onKeyPress(.space) { dismiss(); return .handled }
    }
}

private struct QuickLookContent: NSViewRepresentable {
    let url: URL

    func makeNSView(context: Context) -> QLPreviewView {
        let view = QLPreviewView(frame: .zero, style: .normal)!
        view.shouldCloseWithWindow = false
        view.previewItem = url as NSURL
        return view
    }

    func updateNSView(_ view: QLPreviewView, context: Context) {}
    static func dismantleNSView(_ view: QLPreviewView, coordinator: ()) { view.close() }
}
