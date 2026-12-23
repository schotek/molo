import QtQuick
import QMLTermWidget

// One ssh in one terminal. It starts when the pane is made and is hung up when
// the pane goes away, so a new connection is a new pane.
Rectangle {
    id: pane

    required property string hostId
    property alias running: session.alive
    readonly property bool hasKeyboard: terminal.activeFocus

    signal ended()
    // The keyboard arrived here, by a click or otherwise.
    signal entered()

    color: theme.background

    function focusTerminal() { terminal.forceActiveFocus() }
    function copy() { terminal.copyClipboard() }
    function paste() { terminal.pasteClipboard() }

    QMLTermWidget {
        id: terminal
        objectName: "terminal"
        anchors.fill: parent
        anchors.margins: 12
        font.family: "monospace"
        font.pointSize: 10
        colorScheme: terminalColors.scheme
        onActiveFocusChanged: if (activeFocus) pane.entered()
        // Terminals read left to right in every language.
        LayoutMirroring.enabled: false

        session: QMLTermSession {
            id: session
            property bool alive: false
            shellProgram: backend.program
            shellProgramArgs: ["connect", pane.hostId]
            onFinished: {
                alive = false
                pane.ended()
            }
        }

        Component.onCompleted: {
            session.alive = true
            session.startShellProgram()
        }

        // Only watches, so the press still reaches the terminal to select text.
        TapHandler {
            acceptedButtons: Qt.AllButtons
            gesturePolicy: TapHandler.DragThreshold
            onPressedChanged: if (pressed) terminal.forceActiveFocus()
        }

        // Where the view is in the scrollback, once there is some.
        Rectangle {
            readonly property real total: terminal.lines + terminal.scrollbarMaximum
            anchors.right: parent.right
            width: 4
            radius: Math.min(2, theme.radius)
            color: theme.colors.muted || theme.foreground
            opacity: 0.6
            visible: terminal.scrollbarMaximum > 0
            height: Math.max(24, terminal.height * terminal.lines / total)
            y: (terminal.height - height) * terminal.scrollbarCurrentValue / Math.max(1, terminal.scrollbarMaximum)
        }
    }
}
