import QtQuick
import QtQuick.Controls
import QtQuick.Controls.Material
import QtQuick.Layouts

// A terminal, a host's files or a tunnel's traffic in its place in the window. Under a terminal, a
// bar shows once its ssh has ended.
Item {
    id: frame

    required property var entry
    // The window, for what files need to ask.
    required property var shell
    // Asks before it cuts a live connection.
    signal closeRequested()
    signal menuRequested()

    readonly property bool terminal: !entry.files && entry.tunnel === ""
    readonly property bool live: loader.item !== null && loader.item.running
    readonly property bool keyChanged: terminal && !live && loader.item !== null && loader.item.keyChanged
    readonly property bool wantsFocus: entry.focused

    objectName: "pane-" + entry.id
    x: Math.round(entry.x * parent.width)
    y: Math.round(entry.y * parent.height)
    width: Math.round((entry.x + entry.width) * parent.width) - x
    height: Math.round((entry.y + entry.height) * parent.height) - y
    visible: entry.shown

    onLiveChanged: workspace.setLive(entry.id, live)
    onWantsFocusChanged: if (wantsFocus) takeFocus()
    Component.onCompleted: if (wantsFocus) takeFocus()

    function takeFocus() {
        // Not there yet: it takes the focus once it is.
        if (!loader.item)
            return
        if (!terminal)
            loader.item.takeFocus()
        else if (live)
            loader.item.focusTerminal()
        else
            focusButton()
    }
    function focusButton() { (keyChanged ? keyButton : reconnectButton).forceActiveFocus() }
    function copy() { if (terminal) loader.item.copy() }
    function paste() { if (terminal) loader.item.paste() }
    function typePassword() { if (terminal && live) loader.item.typePassword() }
    function reconnect() {
        if (entry.files) {
            loader.item.refresh()
            return
        }
        if (!terminal)
            return
        loader.active = false
        loader.active = true
        takeFocus()
    }

    Component {
        id: terminalComponent
        TerminalPane {
            hostId: frame.entry.host
            hostName: frame.shell.hostName(frame.entry.host, frame.entry.name)
            onEntered: workspace.focusPane(frame.entry.id)
            onMenuRequested: frame.menuRequested()
            onEnded: if (hasKeyboard) frame.focusButton()
        }
    }
    Component {
        id: filesComponent
        FilesPane {
            hostId: frame.entry.host
            hostName: frame.shell.hostName(frame.entry.host, frame.entry.name)
            shell: frame.shell
            onEntered: workspace.focusPane(frame.entry.id)
            onTerminalRequested: workspace.show(frame.entry.host, hostName)
        }
    }
    Component {
        id: tunnelComponent
        TunnelPane {
            tunnelId: frame.entry.tunnel
            tunnel: frame.shell.tunnelsById[frame.entry.tunnel]
            tunnelName: tunnel ? tunnel.name : frame.entry.name
            shell: frame.shell
            onEntered: workspace.focusPane(frame.entry.id)
        }
    }

    ColumnLayout {
        anchors.fill: parent
        spacing: 0

        // Says which terminal has the keyboard, when there is a choice.
        Rectangle {
            Layout.fillWidth: true
            Layout.preferredHeight: 2
            visible: !frame.entry.alone
            color: frame.entry.focused ? theme.accent : "transparent"
        }

        Loader {
            id: loader
            Layout.fillWidth: true
            Layout.fillHeight: true
            onLoaded: if (!frame.terminal && frame.wantsFocus) frame.takeFocus()
            sourceComponent: frame.entry.files ? filesComponent : frame.terminal ? terminalComponent : tunnelComponent
        }

        // Under the terminal, so what ssh said last stays readable.
        Rectangle {
            objectName: "ended"
            Layout.fillWidth: true
            Layout.preferredHeight: 56
            visible: !frame.live && frame.terminal
            color: Qt.alpha(theme.accent, 0.12)

            RowLayout {
                anchors.fill: parent
                anchors.leftMargin: 16
                anchors.rightMargin: 12
                spacing: 8

                Label {
                    Layout.fillWidth: true
                    text: frame.keyChanged ? qsTr("The server's key has changed") : qsTr("Disconnected")
                    elide: Text.ElideRight
                }
                Button {
                    text: qsTr("Close")
                    flat: true
                    Material.roundedScale: theme.radius
                    onClicked: frame.closeRequested()
                }
                AccentButton {
                    id: keyButton
                    objectName: "checkKey"
                    visible: frame.keyChanged
                    enabled: !hostKeys.busy
                    text: hostKeys.busy ? qsTr("Asking the server…") : qsTr("Check the key…")
                    onClicked: hostKeys.look(frame.entry.host)
                }
                AccentButton {
                    id: reconnectButton
                    // It would only end the same way.
                    visible: !frame.keyChanged
                    text: qsTr("Connect again")
                    onClicked: frame.reconnect()
                }
            }
        }
    }
}
