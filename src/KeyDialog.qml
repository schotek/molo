import QtQuick
import QtQuick.Controls
import QtQuick.Controls.Material
import QtQuick.Layouts

// The key a server is known by and the one it shows now. Dismissing it leaves
// the known one in place.
Popup {
    id: dialog

    property var key: ({ host: "", name: "", type: "", fingerprint: "", known: [], file: "" })
    property string hostName: ""
    property bool rightToLeft: false

    function show(key, hostName) {
        dialog.key = key
        dialog.hostName = hostName
        open()
    }

    anchors.centerIn: Overlay.overlay
    modal: true
    focus: true
    padding: 24
    closePolicy: Popup.CloseOnEscape
    // Not on the other one: this is a question to read.
    onOpened: cancel.forceActiveFocus()
    background: Rectangle {
        color: theme.background
        border.color: Qt.alpha(theme.foreground, 0.3)
        radius: theme.radius
    }

    component Print: ColumnLayout {
        id: fingerprintBlock
        required property string type
        required property string fingerprint
        property bool strong: false
        spacing: 0
        Label {
            text: fingerprintBlock.type
            textFormat: Text.PlainText
            font.pixelSize: 11
            color: Qt.alpha(theme.foreground, 0.62)
        }
        Label {
            Layout.preferredWidth: 460
            text: fingerprintBlock.fingerprint
            textFormat: Text.PlainText
            font.family: "monospace"
            font.pixelSize: 13
            font.bold: fingerprintBlock.strong
            wrapMode: Text.WrapAnywhere
        }
    }

    ColumnLayout {
        spacing: 12
        LayoutMirroring.enabled: dialog.rightToLeft
        LayoutMirroring.childrenInherit: true

        Label {
            Layout.preferredWidth: 460
            text: qsTr("%1 has another key").arg(dialog.hostName)
            textFormat: Text.PlainText
            wrapMode: Text.Wrap
            font.pixelSize: 20
        }
        Label {
            Layout.preferredWidth: 460
            wrapMode: Text.Wrap
            text: qsTr("That is normal after the server was reinstalled or replaced. If you don't know of anything like that, somebody may have put another server in its place, to get your password.")
        }
        Label { text: qsTr("Known until now"); font.bold: true; visible: dialog.key.known.length > 0 }
        Repeater {
            model: dialog.key.known
            delegate: Print {
                required property var modelData
                type: modelData.type
                fingerprint: modelData.fingerprint
            }
        }
        Label { text: qsTr("Shown now"); font.bold: true }
        Print {
            objectName: "newKey"
            type: dialog.key.type
            fingerprint: dialog.key.fingerprint
            strong: true
        }
        Label {
            Layout.preferredWidth: 460
            wrapMode: Text.Wrap
            textFormat: Text.PlainText
            font.pixelSize: 12
            color: Qt.alpha(theme.foreground, 0.62)
            text: qsTr("To be sure, run this on the server itself, such as in its provider's console, and compare: %1").arg("ssh-keygen -lf " + dialog.key.file)
        }
        RowLayout {
            Layout.alignment: Qt.AlignRight
            spacing: 8
            Button {
                id: cancel
                text: qsTr("Cancel")
                flat: true
                Material.roundedScale: theme.radius
                onClicked: dialog.close()
                Keys.onReturnPressed: dialog.close()
                Keys.onEnterPressed: dialog.close()
            }
            AccentButton {
                objectName: "trustKey"
                text: qsTr("Trust the new key and connect")
                onClicked: {
                    hostKeys.trust()
                    dialog.close()
                }
            }
        }
    }
}
