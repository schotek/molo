import SwiftUI

enum TerminalAction: CaseIterable {
    case duplicate, previous, next, left, right, up, down, larger, smaller, reset, password, reconnect, close

    var item: (LocalizedStringKey, KeyEquivalent, EventModifiers) {
        let shift: EventModifiers = [.command, .shift]
        switch self {
        case .duplicate: return ("Duplicate Terminal", "t", shift)
        case .previous: return ("Previous Tab", .tab, [.control, .shift])
        case .next: return ("Next Tab", .tab, .control)
        case .left: return ("Focus Left Pane", .leftArrow, shift)
        case .right: return ("Focus Right Pane", .rightArrow, shift)
        case .up: return ("Focus Top Pane", .upArrow, shift)
        case .down: return ("Focus Bottom Pane", .downArrow, shift)
        case .larger: return ("Larger Text", "+", .command)
        case .smaller: return ("Smaller Text", "-", .command)
        case .reset: return ("Default Size", "0", .command)
        case .password: return ("Type Password", "k", shift)
        case .reconnect: return ("Reconnect", "r", shift)
        case .close: return ("Close Tab", "w", shift)
        }
    }
}

struct TerminalCommands: Commands {
    @ObservedObject var hub: WorkspaceHub
    var body: some Commands {
        CommandMenu("Terminal") {
            ForEach(TerminalAction.allCases, id: \.self) { action in
                let item = action.item
                Button(item.0) { hub.commands.send(action) }
                    .keyboardShortcut(item.1, modifiers: item.2)
                    .disabled(hub.active == nil)
            }
        }
    }
}
