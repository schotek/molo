import QtQuick
import QtQuick.Controls
import QtQuick.Controls.Material
import QtQuick.Layouts

// A terminal in its place in the window, with the bar that shows once its ssh
// has ended.
Item {
    id: frame

    required property var entry
    // Asks before it cuts a live connection.
    signal closeRequested()

    readonly property bool live: loader.item !== null && loader.item.running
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
        if (live)
            loader.item.focusTerminal()
        else
            reconnectButton.forceActiveFocus()
    }
    function copy() { loader.item.copy() }
    function paste() { loader.item.paste() }
    function reconnect() {
        loader.active = false
        loader.active = true
        takeFocus()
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
            sourceComponent: TerminalPane {
                hostId: frame.entry.host
                onEntered: workspace.focusPane(frame.entry.id)
                onEnded: if (hasKeyboard) reconnectButton.forceActiveFocus()
            }
        }

        // Under the terminal, so what ssh said last stays readable.
        Rectangle {
            objectName: "ended"
            Layout.fillWidth: true
            Layout.preferredHeight: 56
            visible: !frame.live
            color: Qt.alpha(theme.accent, 0.12)

            RowLayout {
                anchors.fill: parent
                anchors.leftMargin: 16
                anchors.rightMargin: 12
                spacing: 8

                Label {
                    Layout.fillWidth: true
                    text: qsTr("Disconnected")
                    elide: Text.ElideRight
                }
                Button {
                    text: qsTr("Close")
                    flat: true
                    Material.roundedScale: theme.radius
                    onClicked: frame.closeRequested()
                }
                AccentButton {
                    id: reconnectButton
                    text: qsTr("Connect again")
                    onClicked: frame.reconnect()
                }
            }
        }
    }
}
