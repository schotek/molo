import QtQuick
import QtQuick.Controls
import QtQuick.Controls.Material
import QtQuick.Layouts

// What can be done with the terminal in front, for those who don't know the
// keys. The same under the button beside the tabs and under the right button.
Menu {
    id: terminalMenu

    // The window, which does it.
    required property var shell
    property bool hasPassword: false
    readonly property bool inTerminal: !shell.inFiles && !shell.inTunnel

    width: 330
    // Drawn here, because Material's own let the terminal show through.
    background: Rectangle {
        color: theme.background
        border.color: Qt.alpha(theme.foreground, 0.3)
        radius: theme.radius
    }
    onAboutToShow: hasPassword = backend.host(workspace.focusedHost).hasPassword
    onClosed: if (shell.free) shell.focusPane()

    component Act: MenuItem {
        id: act
        property string keys
        implicitHeight: 38
        contentItem: RowLayout {
            LayoutMirroring.enabled: terminalMenu.shell.rightToLeft
            spacing: 16
            Label {
                Layout.fillWidth: true
                text: act.text
                elide: Text.ElideRight
                color: Qt.alpha(theme.foreground, act.enabled ? 1 : 0.4)
            }
            Label {
                text: act.keys
                font.pixelSize: 11
                color: Qt.alpha(theme.foreground, act.enabled ? 0.62 : 0.3)
            }
        }
    }

    Act {
        objectName: "copyItem"
        text: qsTr("Copy the selected text")
        keys: "Ctrl+Shift+C"
        enabled: terminalMenu.inTerminal
        onTriggered: terminalMenu.shell.pane().copy()
    }
    Act {
        objectName: "pasteItem"
        text: qsTr("Paste")
        keys: "Ctrl+Shift+V"
        enabled: terminalMenu.inTerminal
        onTriggered: terminalMenu.shell.pane().paste()
    }
    Act {
        objectName: "passwordItem"
        text: qsTr("Type the stored password")
        keys: "Ctrl+Shift+K"
        enabled: terminalMenu.inTerminal && terminalMenu.hasPassword
        onTriggered: terminalMenu.shell.pane().typePassword()
    }
    MenuSeparator {}
    Act {
        objectName: "besideItem"
        text: qsTr("Split side by side")
        keys: "Ctrl+Shift+D"
        enabled: !terminalMenu.shell.inTunnel
        onTriggered: terminalMenu.shell.splitPane(true)
    }
    Act {
        objectName: "belowItem"
        text: qsTr("Split top and bottom")
        keys: "Ctrl+Shift+S"
        enabled: !terminalMenu.shell.inTunnel
        onTriggered: terminalMenu.shell.splitPane(false)
    }
    MenuSeparator {}
    // Stays open, to try sizes out.
    Item {
        implicitHeight: 42
        RowLayout {
            anchors.fill: parent
            anchors.leftMargin: 16
            anchors.rightMargin: 8
            spacing: 0
            LayoutMirroring.enabled: terminalMenu.shell.rightToLeft
            LayoutMirroring.childrenInherit: true
            Label { Layout.fillWidth: true; text: qsTr("Text size"); elide: Text.ElideRight }
            ToolButton {
                objectName: "smaller"
                Layout.preferredWidth: 38
                Layout.preferredHeight: 38
                text: "−"
                font.pixelSize: 18
                focusPolicy: Qt.NoFocus
                Accessible.name: qsTr("Smaller text")
                onClicked: preferences.fontSize -= 1
            }
            Label {
                objectName: "textSize"
                Layout.preferredWidth: 28
                horizontalAlignment: Text.AlignHCenter
                text: { translator.language; return preferences.fontSize.toLocaleString(Qt.locale(), "f", 0) }
            }
            ToolButton {
                objectName: "bigger"
                Layout.preferredWidth: 38
                Layout.preferredHeight: 38
                text: "+"
                font.pixelSize: 18
                focusPolicy: Qt.NoFocus
                Accessible.name: qsTr("Bigger text")
                onClicked: preferences.fontSize += 1
            }
        }
    }
}
